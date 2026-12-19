"""Official Codex app-server transport for the desktop realtime adapter."""
import asyncio
import base64
import json
import os
from pathlib import Path
import re
import shutil
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]

def safe_error(value):
    value = re.sub(r'https?://\S+|wss?://\S+', '[endpoint]', str(value))
    value = re.sub(r'(?i)(bearer|token|secret|api.key)[\s=:]+[^\s,}]+', r'\1=[redacted]', value)
    return value[:400]

class Rpc:
    def __init__(self, native_oauth=False):
        self.pending = {}; self.events = asyncio.Queue(512); self.counter = 0
        self.process = None; self.tasks = []; self.errors = []
        self.native_oauth = native_oauth

    async def start(self):
        env = os.environ.copy()
        env.setdefault('USERPROFILE', str(Path.home()))
        for key in ('OPENAI_API_KEY', 'CODEX_API_KEY', 'OPENAI_BASE_URL'):
            env.pop(key, None)
        binary = shutil.which('codex.exe')
        if not binary:
            matches = list((Path(env['USERPROFILE']) / 'AppData/Local/OpenAI/Codex/bin').glob('*/codex.exe'))
            binary = str(max(matches, key=lambda p:p.stat().st_mtime))
        options = ['features.realtime_conversation=true', 'features.shell_tool=false', 'features.unified_exec=false',
                   'features.apps=false', 'features.plugins=false', 'features.browser_use=false', 'features.computer_use=false',
                   'agents.enabled=false', 'features.remote_control=false', 'features.hooks=false',
                   'web_search="disabled"', 'sandbox_mode="read-only"', 'approval_policy="never"', 'model_provider="openai"']
        config = Path(env.get('CODEX_HOME', str(Path(env['USERPROFILE'])/'.codex'))) / 'config.toml'
        if config.exists() and not self.native_oauth:
            for name in set(re.findall(r'^\s*\[mcp_servers\.("(?:[^"\\]|\\.)+"|\x27[^\x27]+\x27|[A-Za-z0-9_-]+)(?:\.[^\]\r\n]*)?\]', config.read_text(encoding='utf-8'), re.M)):
                options.append(f'mcp_servers.{name}.enabled=false')
        native = None
        if self.native_oauth:
            backup = Path(env['USERPROFILE']) / '.codex/cpa-native-oauth.json'
            native = json.loads(backup.read_text(encoding='utf-8-sig'))['native_auth']
            if isinstance(native, str): native = json.loads(native)
            tokens = native.get('tokens') or {}
            if not tokens.get('access_token') or not tokens.get('account_id'):
                raise RuntimeError('Stored native subscription login is incomplete')
            claims = json.loads(base64.urlsafe_b64decode(tokens['access_token'].split('.')[1]+'==='))
            if claims.get('exp', 0) < time.time()+120:
                raise RuntimeError('Stored native subscription login has expired; refresh it in the account owner app')
            env['CODEX_HOME'] = tempfile.mkdtemp(prefix='realtime-probe-home-', dir=ROOT/'.local')
            options.append('cli_auth_credentials_store="ephemeral"')
        command = [binary, 'app-server', '--listen', 'stdio://']
        for option in options: command.extend(['-c', option])
        workspace = ROOT/'.local/realtime-probe-workspace';workspace.mkdir(exist_ok=True)
        self.process = await asyncio.create_subprocess_exec(*command, cwd=workspace, env=env,
            stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            creationflags=0x08000000, limit=4*1024*1024)
        self.tasks = [asyncio.create_task(self.read()), asyncio.create_task(self.stderr())]
        await self.call('initialize', {'clientInfo':{'name':'rlcd_realtime_probe','version':'0.1.0'},'capabilities':{'experimentalApi':True}})
        await self.write({'method':'initialized','params':{}})
        if native:
            tokens = native['tokens']
            await self.call('account/login/start', {'type':'chatgptAuthTokens', 'accessToken':tokens['access_token'],
                'chatgptAccountId':tokens['account_id']})
            native = None
        cfg = (await self.call('config/read', {'includeLayers':False}))['config']
        if any(v.get('enabled', True) for v in cfg.get('mcp_servers', {}).values()):
            raise RuntimeError('Tool isolation check failed')
        account = (await self.call('account/read', {'refreshToken':False})).get('account') or {}
        if account.get('type') not in ('chatgpt','chatgptAuthTokens'):
            raise RuntimeError('A ChatGPT subscription login is required; no API key fallback is allowed')
        return {'authType':account['type'], 'plan':account.get('planType'), 'provider':cfg.get('model_provider')}

    async def stderr(self):
        while line := await self.process.stderr.readline():
            # Deliberately retain no raw Codex log, auth header or account detail.
            self.errors.append(safe_error(line.decode(errors='replace')))
            self.errors = self.errors[-3:]

    async def read(self):
        try:
            while line := await self.process.stdout.readline():
                msg = json.loads(line)
                if 'method' in msg:
                    if 'id' in msg:
                        await self.write({'id':msg['id'],'error':{'code':-32601,'message':'Voice probe does not permit tools or approvals'}})
                    elif self.events.full():
                        raise RuntimeError('Event queue overflow')
                    else: self.events.put_nowait(msg)
                elif msg.get('id') in self.pending:
                    fut=self.pending[msg['id']]
                    if not fut.done():
                        if 'error' in msg: fut.set_exception(RuntimeError(safe_error(msg['error'].get('message','RPC failed'))))
                        else: fut.set_result(msg.get('result',{}))
        except Exception as exc:
            for fut in self.pending.values():
                if not fut.done(): fut.set_exception(exc)
        finally:
            for fut in self.pending.values():
                if not fut.done(): fut.set_exception(RuntimeError('Codex process closed its output'))

    async def write(self, obj):
        self.process.stdin.write((json.dumps(obj,ensure_ascii=False)+'\n').encode());await self.process.stdin.drain()

    async def call(self, method, params, timeout=35):
        self.counter+=1;ident=self.counter;fut=asyncio.get_running_loop().create_future();self.pending[ident]=fut
        try:
            await self.write({'id':ident,'method':method,'params':params})
            return await asyncio.wait_for(fut,timeout)
        except TimeoutError:
            raise TimeoutError('Codex RPC timed out: '+method) from None
        finally:self.pending.pop(ident,None)

    async def close(self):
        if self.process:
            self.process.stdin.close()
            try: await asyncio.wait_for(self.process.wait(),5)
            except TimeoutError: self.process.kill();await self.process.wait()
        for task in self.tasks:task.cancel()
        await asyncio.gather(*self.tasks,return_exceptions=True)

