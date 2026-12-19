const $ = id => document.getElementById(id);
const post = (url, body) => fetch(url, {method:'POST', headers:{'Content-Type':'application/json','X-Desk-Client':'preview'}, body:JSON.stringify(body ?? {})});
let socket, inputContext, outputContext, source, recorder, mic, streamId=0, outputId=null, held=false, nextAudio=0, pressVersion=0, ready=false, began=false;
let activeNodes=[];
function stopAudio(){for(const n of activeNodes){try{n.stop();}catch{}} activeNodes=[]; nextAudio=0; outputId=null;}
function connect(){
  socket=new WebSocket(`ws://${location.host}/ws/preview`); socket.binaryType='arraybuffer';
  socket.onmessage=async e=>{
    if(typeof e.data==='string'){
      const m=JSON.parse(e.data);
      if(m.type==='voice.output'){stopAudio();outputId=m.streamId;}
      if(m.type==='voice.ready'&&held&&m.streamId===streamId){ready=true;}
      if(m.type==='voice.cancelled'&&m.streamId===outputId){stopAudio();}
      if(m.type==='voice.audioEnd'&&m.streamId===outputId){
        const wait=Math.max(0,nextAudio-(outputContext?.currentTime??0))*1000;
        setTimeout(()=>{if(socket.readyState===1&&m.streamId===outputId)socket.send(JSON.stringify({type:'voice.played',streamId:m.streamId}));},wait+100);
      } return;
    }
    const data=new DataView(e.data);
    if(data.byteLength<=12||(data.byteLength-12)%2||data.getUint32(0,false)!==0x4445534b||data.getUint8(4)!==1||data.getUint8(5)!==2||data.getUint32(8,true)!==outputId)return;
    const incomingId=outputId;
    if(!outputContext)outputContext=new AudioContext({sampleRate:24000});
    await outputContext.resume();
    if(incomingId!==outputId)return;
    const count=(data.byteLength-12)/2, buffer=outputContext.createBuffer(1,count,24000), target=buffer.getChannelData(0);
    for(let i=0;i<count;i++)target[i]=data.getInt16(12+i*2,true)/32768;
    const node=outputContext.createBufferSource();node.buffer=buffer;node.connect(outputContext.destination);
    nextAudio=Math.max(outputContext.currentTime+.035,nextAudio);node.start(nextAudio);nextAudio+=buffer.duration;
    activeNodes.push(node);node.onended=()=>{activeNodes=activeNodes.filter(n=>n!==node);};
  };
  socket.onclose=()=>{release(false);stopAudio();setTimeout(connect,2000);};
}
connect();
async function refresh(){
  try{const r=await fetch('/api/state');if(!r.ok)throw Error();const s=await r.json();
    $('connection').textContent='电脑端在线';$('screen').src=`/api/frame.png?t=${Date.now()}`;
    $('music').textContent=s.pluginStatus;$('board').textContent=s.device.connected?`${s.device.transport==='usb'?'USB':s.device.transport==='wifi'?'Wi-Fi':'设备'} 已连接`:'暂未连接';
    $('gpu').textContent=s.metrics.gpuName;$('speech').textContent=s.speechConfigured?'接口配置已保存，请完成分项测试':'请在下方配置语音接口';
    if($('cpu-temperature-status'))$('cpu-temperature-status').textContent=Number.isFinite(s.metrics.cpuTemperature)?`CPU ${Math.round(s.metrics.cpuTemperature)}°C · ${s.metrics.cpuTemperatureStatus}`:s.metrics.cpuTemperatureStatus||'CPU 温度暂未获取';
    const pc=s.computerAudio;
    if($('computer-audio-state')) {
      $('computer-audio-state').textContent=Number.isFinite(pc?.volume)?`Windows 默认扬声器 · ${pc.muted?'已静音 · ':''}${pc.volume}%`:(pc?.status||'等待电脑音量');
      $('computer-volume-save').disabled=!Number.isFinite(pc?.volume);$('computer-mute').disabled=!Number.isFinite(pc?.volume);
      $('computer-mute').textContent=pc?.muted?'取消静音':'静音';$('computer-mute').dataset.muted=String(!!pc?.muted);
      if(Number.isFinite(pc?.volume)&&document.activeElement!==$('computer-volume')&&!$('computer-volume').dataset.dirty)$('computer-volume').value=pc.volume;
    }
    $('talk').disabled=!s.speechConfigured;
    $('phase').textContent=({idle:s.wakeStatus||'空闲',listening:'正在听…',connecting:'正在连接语音服务…',thinking:'正在思考…',speaking:'正在回答…',error:'发生错误'})[s.chat.phase]??s.chat.phase;
    $('error').textContent=s.chat.error??'';if(s.chat.answer)$('answer').textContent=s.chat.answer;
  }catch{$('connection').textContent='电脑端已断开';}
  setTimeout(refresh,700);
}refresh();
$('check').onclick=async()=>{ $('check').disabled=true;try{const r=await post('/api/codex/check');const j=await r.json();$('account').textContent=j.status??j.error;}catch{$('account').textContent='连接失败';}finally{$('check').disabled=false;}};
$('chat').onsubmit=async e=>{e.preventDefault();stopAudio();if(!outputContext)outputContext=new AudioContext({sampleRate:24000});await outputContext.resume();$('answer').textContent='等待回答…';const r=await post('/api/chat',{text:$('question').value});if(!r.ok)$('error').textContent='发送失败，请检查输入和电脑端状态。';};
$('cancel').onclick=()=>{release(false);stopAudio();post('/api/cancel');};
async function press(e){
  e.preventDefault();if(held||socket.readyState!==1)return;held=true;$('talk').setPointerCapture(e.pointerId);stopAudio();
  const attempt=++pressVersion;ready=false;began=false;
  try{
    if(!outputContext)outputContext=new AudioContext({sampleRate:24000});await outputContext.resume();
    if(!held||attempt!==pressVersion)return;
    const acquired=await navigator.mediaDevices.getUserMedia({audio:{channelCount:1,echoCancellation:true,noiseSuppression:true}});
    if(!held||attempt!==pressVersion){acquired.getTracks().forEach(t=>t.stop());return;}
    mic=acquired;
    const context=new AudioContext({sampleRate:16000});inputContext=context;await context.audioWorklet.addModule('/recorder.js');
    if(!held||attempt!==pressVersion||socket.readyState!==1){acquired.getTracks().forEach(t=>t.stop());if(context.state!=='closed')await context.close();return;}
    if(context.sampleRate!==16000)throw Error('浏览器不支持所需的 16 kHz 录音采样率');
    streamId=crypto.getRandomValues(new Uint32Array(1))[0];
    socket.send(JSON.stringify({type:'voice.begin',streamId}));
    began=true;
    source=inputContext.createMediaStreamSource(mic);recorder=new AudioWorkletNode(inputContext,'pcm-recorder');
    recorder.port.onmessage=e=>{if(!held||!ready||attempt!==pressVersion||socket.readyState!==1)return;const b=new Uint8Array(12+e.data.byteLength);b.set([68,69,83,75,1,2,0,0]);new DataView(b.buffer).setUint32(8,streamId,true);b.set(new Uint8Array(e.data),12);socket.send(b);};
    source.connect(recorder);recorder.connect(inputContext.destination);$('talk').textContent='松开发送';
  }catch(err){if(attempt===pressVersion){$('error').textContent='麦克风不可用：'+err.message;release(false);}}
}
function release(send=true){if(!held)return;held=false;ready=false;++pressVersion;source?.disconnect();recorder?.disconnect();mic?.getTracks().forEach(t=>t.stop());inputContext?.close();inputContext=null;recorder=null;source=null;$('talk').textContent='电脑麦克风 · 按住说话';if(began&&socket.readyState===1)socket.send(JSON.stringify({type:send?'voice.end':'voice.cancel',streamId}));began=false;}
$('talk').onpointerdown=press;$('talk').onpointerup=()=>release();$('talk').onpointercancel=()=>release(false);window.addEventListener('blur',()=>release());
