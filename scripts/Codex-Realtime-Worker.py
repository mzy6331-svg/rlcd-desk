"""One bounded voice turn over private stdin/stdout; no listener or recording files.

The desktop owns lifecycle and USB. This worker owns official subscription auth
and WebRTC, emitting PCM and transcripts only to its parent process.
"""
import array
import asyncio
import base64
import contextlib
from fractions import Fraction
import json
import sys
import time

from aiortc import RTCPeerConnection, RTCConfiguration, RTCSessionDescription, MediaStreamTrack
from av import AudioFrame, AudioResampler
from codex_realtime_rpc import Rpc, ROOT


def emit(kind, **fields):
    print(json.dumps({'type': kind, **fields}, ensure_ascii=True), flush=True)


class InputTrack(MediaStreamTrack):
    kind = 'audio'

    def __init__(self):
        super().__init__()
        self.pcm = bytearray()
        self.pts = 0
        self.started = None

    async def recv(self):
        if self.started is None: self.started = time.monotonic()
        await asyncio.sleep(max(0, self.started + self.pts/48000 - time.monotonic()))
        chunk = bytes(self.pcm[:960]).ljust(960, b'\0')
        del self.pcm[:960]
        frame = AudioFrame(format='s16', layout='mono', samples=960)
        frame.planes[0].update(b''.join(chunk[i:i+2]*2 for i in range(0, 960, 2)))
        frame.sample_rate = 48000
        frame.time_base = Fraction(1, 48000)
        frame.pts = self.pts
        self.pts += 960
        return frame


def input_pcm(request):
    rate = request.get('sampleRate', 24000)
    if rate not in (16000, 24000): raise ValueError('Unsupported input sample rate')
    pcm = base64.b64decode(request.get('pcm', ''), validate=True)
    if len(pcm) % 2 or len(pcm) > rate*2*30: raise ValueError('Invalid PCM length')
    if not pcm or rate == 24000: return pcm
    frame = AudioFrame(format='s16', layout='mono', samples=len(pcm)//2)
    frame.planes[0].update(pcm)
    frame.sample_rate = rate
    resampler = AudioResampler(format='s16', layout='mono', rate=24000)
    return b''.join(bytes(f.planes[0])[:f.samples*2] for f in resampler.resample(frame)+resampler.resample(None))


async def run(request):
    rpc = Rpc(native_oauth=True)
    pc = None
    consumers = []
    thread = None
    try:
        emit('phase', value='connecting')
        account = await rpc.start()
        if request.get('action') == 'check':
            emit('done', loggedIn=True, plan=account.get('plan'))
            return
        text = request.get('text', '')
        if not isinstance(text, str) or len(text) > 2000: raise ValueError('Invalid text')
        pcm = input_pcm(request)
        if not text and len(pcm) < 4800:
            emit('error', message='录音太短，请按住开发板 KEY 说话后再松开。')
            return
        result = await rpc.call('thread/start', {'model':'gpt-5.6-sol', 'modelProvider':'openai',
            'cwd':str(ROOT/'.local/realtime-probe-workspace'), 'ephemeral':True,
            'sandbox':'read-only', 'approvalPolicy':'never',
            'baseInstructions':'你是中文桌面语音助手。只进行自然语言问答，回答简洁。不使用工具，不访问文件，不操作电脑。',
            'developerInstructions':'请用中文简短回答，通常不超过三句话。不要调用工具或委派任务。'})
        thread = result['thread']['id']
        pc = RTCPeerConnection(RTCConfiguration(iceServers=[]))
        source = InputTrack()
        pc.addTrack(source)
        channel = pc.createDataChannel('oai-events')
        opened = asyncio.Event()
        enabled = False
        audio_bytes = 0
        last_loud = 0
        media_error = None

        @channel.on('open')
        def on_open(): opened.set()

        @pc.on('track')
        def on_track(track):
            async def consume():
                nonlocal audio_bytes, last_loud, media_error
                resampler = AudioResampler(format='s16', layout='mono', rate=24000)
                try:
                    while True:
                        frame = await track.recv()
                        for f in resampler.resample(frame):
                            data = bytes(f.planes[0])[:f.samples*2]
                            if not enabled: continue
                            peak = max(map(abs, array.array('h', data)), default=0)
                            if peak > 100: last_loud = time.monotonic()
                            if last_loud:
                                audio_bytes += len(data)
                                if audio_bytes > 48000*45:
                                    media_error = '回答过长，已停止本轮。请缩短问题后重试。'
                                    return
                                emit('audio', pcm=base64.b64encode(data).decode('ascii'))
                except Exception:
                    media_error = '语音连接中断，请重试。'
            consumers.append(asyncio.create_task(consume()))

        await pc.setLocalDescription(await pc.createOffer())
        await rpc.call('thread/realtime/start', {'threadId':thread, 'version':'v3', 'outputModality':'audio',
            'includeStartupContext':False, 'clientManagedHandoffs':True,
            'transport':{'type':'webrtc', 'sdp':pc.localDescription.sdp},
            'prompt':'你是中文桌面语音助手。用中文简短回答，通常不超过三句话，不调用工具、不委派任务。'}, timeout=45)
        started = False
        sdp = False
        deadline = time.monotonic()+45
        while not (started and sdp):
            event = await asyncio.wait_for(rpc.events.get(), max(.01, deadline-time.monotonic()))
            kind = event.get('method')
            params = event.get('params', {})
            if params.get('threadId') != thread: continue
            if kind in ('thread/realtime/error', 'thread/realtime/closed'): raise RuntimeError('Realtime unavailable')
            if kind == 'thread/realtime/started': started = True
            if kind == 'thread/realtime/sdp':
                await pc.setRemoteDescription(RTCSessionDescription(sdp=params['sdp'], type='answer'))
                sdp = True
        await asyncio.wait_for(opened.wait(), 20)
        enabled = True
        if text:
            await rpc.call('thread/realtime/appendText', {'threadId':thread, 'role':'user', 'text':text})
        else:
            source.pcm.extend(pcm)
        emit('phase', value='thinking')
        deadline = time.monotonic()+len(pcm)/48000+50
        while time.monotonic() < deadline:
            if media_error: raise RuntimeError(media_error)
            if audio_bytes and not source.pcm and time.monotonic()-last_loud > 2: break
            try: event = await asyncio.wait_for(rpc.events.get(), .1)
            except TimeoutError: continue
            kind = event.get('method')
            params = event.get('params', {})
            if params.get('threadId') != thread: continue
            if kind in ('thread/realtime/error', 'thread/realtime/closed'): raise RuntimeError('Realtime unavailable')
            if kind == 'thread/realtime/transcript/delta':
                emit('transcript', role=params.get('role', ''), text=params.get('delta', '')[:6000], final=False)
            elif kind == 'thread/realtime/transcript/done':
                emit('transcript', role=params.get('role', ''), text=params.get('text', '')[:6000], final=True)
        if audio_bytes < 4800:
            emit('error', message='没有收到语音回答。请靠近麦克风说话，松开 KEY 后等待，不要再次按键。')
            return
        enabled = False
        emit('done', pcmBytes=audio_bytes)
    except Exception as exc:
        # Never forward provider responses, auth details, arbitrary stderr or traceback to the website.
        message = 'ChatGPT 实时语音连接失败，请检查登录、网络及订阅可用额度后重试。'
        if isinstance(exc, FileNotFoundError): message = '没有找到原生 ChatGPT 登录，请先在原登录工具中登录 ChatGPT。'
        elif 'expired' in str(exc): message = '保存的 ChatGPT 登录已过期，请在原登录工具中重新登录后重试。'
        elif isinstance(exc, TimeoutError): message = 'ChatGPT 实时语音连接超时，请稍后重试。'
        elif isinstance(exc, ValueError): message = '录音或请求格式无效，请重试。'
        emit('error', message=message)
    finally:
        if thread:
            with contextlib.suppress(Exception): await rpc.call('thread/realtime/stop', {'threadId':thread}, timeout=5)
        if pc: await pc.close()
        for task in consumers: task.cancel()
        await asyncio.gather(*consumers, return_exceptions=True)
        await rpc.close()


if __name__ == '__main__':
    try:
        line = sys.stdin.buffer.readline(2_000_001)
        if len(line) > 2_000_000: raise ValueError('Request too large')
        request = json.loads(line)
        asyncio.run(asyncio.wait_for(run(request), 160))
    except Exception:
        emit('error', message='实时语音进程未能完成请求，请重试。')
