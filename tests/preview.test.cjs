const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm');
const fs=require('node:fs');
const path=require('node:path');

function preview(getUserMedia=async()=>({getTracks:()=>[]})) {
  const elements=new Map(),sent=[];let ws,starts=0;
  const element=id=>{if(!elements.has(id))elements.set(id,{setPointerCapture(){},value:'hello'});return elements.get(id);};
  class Socket {constructor(){ws=this;this.readyState=1;}send(value){sent.push(value);}}
  class Audio {
    constructor(){this.currentTime=0;this.sampleRate=16000;this.state='running';this.audioWorklet={addModule:async()=>{}};}
    resume(){return Promise.resolve();}close(){this.state='closed';return Promise.resolve();}
    createBuffer(_channels,count,rate){return {duration:count/rate,getChannelData:()=>new Float32Array(count)};}
    createBufferSource(){return {connect(){},start(){starts++;},stop(){}};}
    createMediaStreamSource(){return {connect(){},disconnect(){}};}
  }
  const context={document:{getElementById:element},location:{host:'localhost'},WebSocket:Socket,
    AudioContext:Audio,AudioWorkletNode:class {constructor(){this.port={};}connect(){}disconnect(){}},
    navigator:{mediaDevices:{getUserMedia}},crypto:require('node:crypto').webcrypto,
    fetch:async()=>{throw Error('offline fixture');},setTimeout(){},window:{addEventListener(){}},
    Uint8Array,Uint32Array,DataView,Float32Array,console};
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../src/Desk.Bridge/wwwroot/app.js'),'utf8'),context);
  return {element,sent,get starts(){return starts;},message:data=>ws.onmessage({data})};
}
function pcm(id){const data=new Uint8Array(16);data.set([68,69,83,75,1,2,0,0]);new DataView(data.buffer).setUint32(8,id,true);return data.buffer;}
test('preview discards stale or canceled audio generations',async()=>{
  const p=preview();await p.message(JSON.stringify({type:'voice.output',streamId:7}));
  await p.message(pcm(6));assert.equal(p.starts,0);
  await p.message(pcm(7));assert.equal(p.starts,1);
  await p.message(JSON.stringify({type:'voice.cancelled',streamId:6}));
  await p.message(pcm(7));assert.equal(p.starts,2);
  await p.message(JSON.stringify({type:'voice.cancelled',streamId:7}));
  await p.message(pcm(7));assert.equal(p.starts,2);
  const corrupt=pcm(7);new Uint8Array(corrupt)[0]=0;await p.message(corrupt);assert.equal(p.starts,2);
});
test('releasing while microphone permission is pending never starts recognition',async()=>{
  let resolve,stopped=false;
  const p=preview(()=>new Promise(r=>{resolve=r;}));
  const pressing=p.element('talk').onpointerdown({preventDefault(){},pointerId:1});
  await new Promise(r=>setImmediate(r));p.element('talk').onpointerup();
  resolve({getTracks:()=>[{stop(){stopped=true;}}]});await pressing;
  assert.equal(stopped,true);assert.equal(p.sent.length,0);
});
test('pointer cancellation sends voice.cancel after a started recording',async()=>{
  const p=preview();await p.element('talk').onpointerdown({preventDefault(){},pointerId:1});
  p.element('talk').onpointercancel();
  assert.deepEqual(p.sent.map(s=>JSON.parse(s).type),['voice.begin','voice.cancel']);
});
