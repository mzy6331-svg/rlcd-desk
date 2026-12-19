"""Bounded live subscription voice probe. Never records the PC microphone or logs credentials.
Uses the installed Codex app-server schema; generated test speech may be saved locally.
"""
import argparse
import array
import base64
import asyncio
import contextlib
from fractions import Fraction
import json
import os
from pathlib import Path
import re
import shutil
import time
import tempfile
import wave

from codex_realtime_rpc import Rpc, safe_error, ROOT

async def probe(args):
    from aiortc import RTCPeerConnection, RTCConfiguration, RTCSessionDescription, MediaStreamTrack
    from av import AudioFrame, AudioResampler
    class Silence(MediaStreamTrack):
        kind='audio'
        def __init__(self):super().__init__();self.pts=0;self.started=None;self.pcm=bytearray()
        async def recv(self):
            if self.started is None:self.started=time.monotonic()
            await asyncio.sleep(max(0,self.started+self.pts/48000-time.monotonic()))
            frame=AudioFrame(format='s16',layout='mono',samples=960)
            chunk=bytes(self.pcm[:960]);del self.pcm[:960]
            chunk=chunk.ljust(960,b'\0')
            upsampled=b''.join(chunk[i:i+2]*2 for i in range(0,len(chunk),2))
            frame.planes[0].update(upsampled);frame.sample_rate=48000;frame.time_base=Fraction(1,48000);frame.pts=self.pts;self.pts+=960
            return frame
    rpc=Rpc(args.native_oauth);pc=RTCPeerConnection(RTCConfiguration(iceServers=[]));source=Silence();pc.addTrack(source);usb=None
    channel=pc.createDataChannel('oai-events');opened=asyncio.Event();audio=bytearray();seen=[];consumers=[];last_loud=0
    summary={'transport':args.transport,'version':args.version,'passed':False};thread=None
    @channel.on('open')
    def on_open():opened.set()
    @channel.on('message')
    def on_message(raw):
        try:
            event=json.loads(raw);kind=event.get('type','unknown')
            if kind not in seen:seen.append(kind)
        except ValueError:pass
    @pc.on('track')
    def on_track(track):
        async def consume():
            nonlocal last_loud
            resampler=AudioResampler(format='s16',layout='mono',rate=24000)
            try:
                while True:
                    frame=await track.recv()
                    for f in resampler.resample(frame):
                        pcm=bytes(f.planes[0])[:f.samples*2];samples=array.array('h',pcm)
                        if samples and max(map(abs,samples))>100:last_loud=time.monotonic()
                        if last_loud and len(audio)<48000*15:audio.extend(pcm)
            except Exception:pass
        consumers.append(asyncio.create_task(consume()))
    try:
        summary.update(await rpc.start());print(json.dumps({'stage':'authenticated',**summary}),flush=True)
        result=await rpc.call('thread/start',{'model':'gpt-5.6-sol','modelProvider':'openai','cwd':str(ROOT/'.local/realtime-probe-workspace'),
            'ephemeral':True,'sandbox':'read-only','approvalPolicy':'never','baseInstructions':'只做中文语音对话，不使用工具，不读取文件。',
            'developerInstructions':'这是设备语音测试，请简短作答。禁止委派任务或操作电脑。'})
        thread=result['thread']['id'];summary['threadCreated']=True
        transport={'type':'websocket'}
        if args.transport=='webrtc':
            await pc.setLocalDescription(await pc.createOffer());transport={'type':'webrtc','sdp':pc.localDescription.sdp}
        start=time.monotonic()
        await rpc.call('thread/realtime/start',{'threadId':thread,'version':args.version,'outputModality':'audio',
            'includeStartupContext':False,'clientManagedHandoffs':True,'transport':transport,
            'prompt':'你是中文语音助手。测试时只用中文简短回答，不调用工具、不委派任务。'},timeout=45)
        print(json.dumps({'stage':'realtime_start_accepted'}),flush=True)
        accepted=False;sdp=False;deadline=time.monotonic()+45
        while time.monotonic()<deadline:
            event=await asyncio.wait_for(rpc.events.get(),deadline-time.monotonic());kind=event.get('method','');p=event.get('params',{})
            if p.get('threadId')!=thread:continue
            if kind=='thread/realtime/error':raise RuntimeError(safe_error(p.get('message','Realtime error')))
            if kind=='thread/realtime/closed':raise RuntimeError('Realtime closed before usable media: '+safe_error(p.get('reason','unknown')))
            if kind=='thread/realtime/started':accepted=True
            if kind=='thread/realtime/sdp':await pc.setRemoteDescription(RTCSessionDescription(sdp=p['sdp'],type='answer'));sdp=True
            if accepted and (sdp or args.transport=='websocket'):break
        summary['handshakeSeconds']=round(time.monotonic()-start,2)
        if args.transport=='webrtc':await asyncio.wait_for(opened.wait(),20)
        print(json.dumps({'stage':'media_connected','seconds':summary['handshakeSeconds']}),flush=True)
        input_seconds=0
        if args.usb_record:
            from realtime_usb import UsbVoiceProbe
            usb=UsbVoiceProbe(args.usb_record);await usb.start()
            print(json.dumps({'stage':'ready_for_usb_key','timeoutSeconds':120}),flush=True)
            pcm=await usb.capture();input_seconds=len(pcm)/48000
            summary.update(inputBytes=len(pcm),inputSeconds=round(input_seconds,2),inputPeak=max(map(abs,array.array('h',pcm))))
            audio.clear();last_loud=0;source.pcm.extend(pcm)
            print(json.dumps({'stage':'usb_audio_submitted','seconds':input_seconds}),flush=True)
        else:
            await rpc.call('thread/realtime/appendText',{'threadId':thread,'role':'user','text':'请只用中文说：你好，开发板语音连接成功。'})
        deadline=time.monotonic()+input_seconds+40
        while time.monotonic()<deadline:
            if usb:usb.check()
            if audio and not source.pcm and time.monotonic()-last_loud>2:break
            if len(audio)>=48000*15:break
            try:event=await asyncio.wait_for(rpc.events.get(),.2)
            except TimeoutError:continue
            kind=event.get('method','');p=event.get('params',{})
            if p.get('threadId')!=thread:continue
            if kind=='thread/realtime/error':raise RuntimeError(safe_error(p.get('message','Realtime error')))
            if kind not in seen:seen.append(kind)
        samples=array.array('h',audio)
        summary.update(pcmBytes=len(audio),audioSeconds=round(len(audio)/48000,2),peak=max(map(abs,samples),default=0),events=seen)
        if len(audio)<4800:raise RuntimeError('No usable speech audio returned')
        if usb:
            summary['usbPlayback']=await usb.playback(audio)
            summary.update(passed=True,microphonePcmSaved=False)
        else:
            output=ROOT/'.local/codex-realtime-test.wav'
            with wave.open(str(output),'wb') as wav:
                wav.setnchannels(1);wav.setsampwidth(2);wav.setframerate(24000);wav.writeframes(audio)
            summary.update(passed=True,audioFile=str(output))
    except Exception as exc:
        summary.update(error=type(exc).__name__+': '+safe_error(exc),connectionState=pc.connectionState,events=seen,
            diagnostics=rpc.errors)
    finally:
        if usb:
            summary['usbEvents']=usb.history
            summary['usbHeartbeat']=usb.heartbeat
            summary['receivedPcmBytes']=len(audio)
            await usb.close()
        if thread:
            with contextlib.suppress(Exception):await rpc.call('thread/realtime/stop',{'threadId':thread},timeout=5)
        await pc.close()
        for task in consumers:task.cancel()
        await asyncio.gather(*consumers,return_exceptions=True)
        await rpc.close()
        suffix='-usb' if args.usb_record else ''
        (ROOT/f'.local/realtime-probe-{args.transport}-{args.version}{suffix}.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
        print(json.dumps(summary,ensure_ascii=False),flush=True)

if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--transport',choices=['webrtc','websocket'],default='webrtc');parser.add_argument('--version',choices=['v1','v2','v3'],default='v3');parser.add_argument('--native-oauth',action='store_true');parser.add_argument('--usb-record',metavar='COM_PORT')
    asyncio.run(probe(parser.parse_args()))
