const {test} = require('node:test');
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const {randomBytes} = require('node:crypto');
const root = path.resolve(__dirname, '..');
const delay = ms => new Promise(r=>setTimeout(r,ms));
async function until(fn) { for(let i=0;i<120;i++){const v=await fn();if(v)return v;await delay(100);}throw Error('Expected state timed out'); }

test('realtime desktop routing, PCM, cancellation and configuration isolation', {timeout:45000}, async t=>{
  const placeholder=http.createServer();await new Promise(r=>placeholder.listen(0,'127.0.0.1',r));
  const port=placeholder.address().port;await new Promise(r=>placeholder.close(r));
  const fixture=path.join(root,'.local','realtime-fixture-'+randomBytes(6).toString('hex'));
  for(const dir of ['.local','.tools','scripts'])fs.mkdirSync(path.join(fixture,dir),{recursive:true});
  // Same interpreter, isolated fake worker: no auth-file reads and no external requests.
  fs.symlinkSync(path.join(root,'.tools/voice-python'),path.join(fixture,'.tools/voice-python'),'junction');
  fs.writeFileSync(path.join(fixture,'scripts','Codex-Realtime-Worker.py'),`
import sys,json,base64,time,os
from pathlib import Path
request=json.loads(sys.stdin.buffer.readline())
root=Path(__file__).resolve().parents[1]
mode=(root/'mode.txt').read_text()
(root/'request.json').write_text(json.dumps({'sampleRate':request['sampleRate'],'bytes':len(base64.b64decode(request['pcm'])),'action':request['action']}))
(root/'worker.pid').write_text(str(os.getpid()))
def send(t,**kw): print(json.dumps({'type':t,**kw}),flush=True)
send('phase',value='connecting')
if mode=='slow': time.sleep(30)
if mode=='error': send('error',message='fixture realtime error');sys.exit(0)
if request['action']=='check': send('done',loggedIn=True);sys.exit(0)
send('transcript',role='user',text='USB question',final=True)
send('transcript',role='assistant',text='Realtime answer.',final=True)
pcm=bytes([0,8])*4800
for offset in range(0,len(pcm),960): send('audio',pcm=base64.b64encode(pcm[offset:offset+960]).decode())
if mode!='incomplete': send('done',pcmBytes=len(pcm))
`);
  fs.writeFileSync(path.join(fixture,'mode.txt'),'normal');
  const token=randomBytes(24).toString('hex');
  fs.writeFileSync(path.join(fixture,'.local','settings.json'),JSON.stringify({port,deviceToken:token,pluginToken:token}));
  const child=spawn(path.join(root,'.tools/dotnet/dotnet.exe'),[path.join(root,'src/Desk.Bridge/bin/Debug/net10.0-windows/Desk.Bridge.dll'),'--root',fixture,'--no-tray'],{windowsHide:true,stdio:'ignore'});
  const base='http://127.0.0.1:'+port;
  const post=(route,body)=>fetch(base+route,{method:'POST',headers:{'Content-Type':'application/json','X-Desk-Client':'preview'},body:body===undefined?undefined:JSON.stringify(body)});
  const config=()=>fetch(base+'/api/assistant/config').then(r=>r.json());
  let ws;
  try {
    await until(async()=>{try{return(await fetch(base+'/api/health')).ok;}catch{return false;}});
    await t.test('mode switch preserves API credentials and needs no speech models',async()=>{
      let r=await post('/api/assistant/config',{chatMode:'openai',chatModel:'unused',shared:{baseUrl:'http://127.0.0.1:1/v1',apiKey:'fixture-key'},asr:{model:'unused'},tts:{model:'unused'}});
      assert.equal(r.status,200);
      r=await post('/api/assistant/config',{chatMode:'codex-realtime'});assert.equal(r.status,200);
      const saved=await config();assert.equal(saved.chatMode,'codex-realtime');assert.equal(saved.shared.hasApiKey,true);assert.equal(saved.chatModel,'unused');
      assert.equal((await post('/api/assistant/test/asr')).status,400);
      assert.equal((await post('/api/assistant/test/unknown')).status,400);
      assert.equal((await post('/api/codex/check')).status,200);
      const wav=await post('/api/assistant/test/tts');assert.equal(wav.status,200);assert.equal(Buffer.from(await wav.arrayBuffer()).subarray(0,4).toString(),'RIFF');
    });
    const messages=[];ws=new WebSocket('ws://127.0.0.1:'+port+'/ws/device?token='+token);ws.binaryType='arraybuffer';
    ws.onmessage=e=>messages.push(e.data);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
    const send=(type,id)=>ws.send(JSON.stringify({type,streamId:id,sampleRate:24000}));
    const found=(type,id)=>messages.some(m=>typeof m==='string'&&JSON.parse(m).type===type&&JSON.parse(m).streamId===id);
    async function record(id){send('voice.begin',id);await until(()=>found('voice.ready',id));const p=Buffer.alloc(4812);p.write('DESK');p[4]=1;p[5]=2;p.writeUInt32LE(id,8);ws.send(p);send('voice.end',id);}
    await t.test('KEY protocol bypasses API ASR/TTS and streams valid 24 kHz audio',async()=>{
      await record(200);await until(()=>found('voice.audioEnd',200));
      const frames=messages.filter(m=>m instanceof ArrayBuffer).map(m=>Buffer.from(m)).filter(m=>m[5]===2&&m.readUInt32LE(8)===200);
      assert.equal(Buffer.concat(frames.map(m=>m.subarray(12))).length,9600);
      const r=JSON.parse(fs.readFileSync(path.join(fixture,'request.json')));assert.equal(r.bytes,4800);assert.equal(r.sampleRate,24000);
      const state=await fetch(base+'/api/state').then(r=>r.json());assert.equal(state.chat.question,'USB question');assert.equal(state.chat.answer,'Realtime answer.');
      send('voice.played',200);
    });
    await t.test('cancel stops the helper and prevents late playback',async()=>{
      fs.writeFileSync(path.join(fixture,'mode.txt'),'slow');
      const previous=fs.readFileSync(path.join(fixture,'worker.pid'),'utf8');
      await record(201);await until(()=>fs.readFileSync(path.join(fixture,'worker.pid'),'utf8')!==previous);
      const worker=Number(fs.readFileSync(path.join(fixture,'worker.pid'),'utf8'));
      send('voice.cancel',201);await until(()=>found('voice.cancelled',201));
      await until(()=>{try{process.kill(worker,0);return false;}catch{return true;}});
      assert.equal(found('voice.audioEnd',201),false);
    });
    await t.test('provider failure and incomplete streams terminate the board request',async()=>{
      for(const [id,mode] of [[202,'error'],[203,'incomplete']]){
        fs.writeFileSync(path.join(fixture,'mode.txt'),mode);await record(id);await until(()=>found('voice.cancelled',id));
        const s=await fetch(base+'/api/state').then(r=>r.json());assert.equal(s.chat.phase,'error');assert.equal(found('voice.audioEnd',id),false);
      }
    });
  } finally {
    ws?.close();const ended=new Promise(r=>child.once('exit',r));child.kill();await ended;
    // Keep this small, credential-free fixture as test evidence; do not recurse through the runtime junction.
  }
});
