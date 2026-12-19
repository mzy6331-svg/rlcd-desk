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
async function listen(server){await new Promise(r=>server.listen(0,'127.0.0.1',r));return server.address().port;}

test('OpenAI-compatible configuration and USB voice protocol against isolated mock services', {timeout:60000}, async t=>{
  const requests=[];let mode='normal', fixtureError;
  const pcm=Buffer.alloc(2400);for(let i=0;i<pcm.length;i++)pcm[i]=i%121;
  const provider=http.createServer(async(req,res)=>{
    try {
      const chunks=[];for await(const part of req)chunks.push(part);
      const body=Buffer.concat(chunks);requests.push({url:req.url,auth:req.headers.authorization,body});
      if(mode==='error'){res.writeHead(401,{'Content-Type':'application/json'});res.end('{"error":"mock-secret-sensitive"}');return;}
      if(mode==='redirect'){res.writeHead(307,{Location:'/stolen'});res.end();return;}
      if(req.url.endsWith('/audio/transcriptions')){
        assert.match(req.headers['content-type'],/multipart\/form-data/);
        assert.ok(body.includes(Buffer.from('RIFF')));assert.ok(body.includes(Buffer.from('recording.wav')));
        if(mode==='slow-asr')await delay(800);
        res.setHeader('Content-Type','application/json');res.end(JSON.stringify({text:'测试问题'}));return;
      }
      const json=JSON.parse(body);
      if(req.url.endsWith('/audio/speech')){
        assert.equal(json.response_format,'pcm');assert.ok(json.input);assert.equal(json.voice,'fixture-voice');
        res.setHeader('Content-Type','application/octet-stream');
        if(mode==='bad-audio'){res.end(Buffer.concat([Buffer.from('RIFFxxxxWAVE'),pcm]));return;}
        // Deliberately split a sample across HTTP chunks.
        res.write(pcm.subarray(0,13));await delay(20);res.write(pcm.subarray(13,517));await delay(20);res.end(pcm.subarray(517));return;
      }
      assert.ok(req.url.endsWith('/chat/completions'));assert.equal(json.stream,true);assert.equal(json.model,'fixture-chat');
      if(mode==='json'){res.setHeader('Content-Type','application/json');res.end(JSON.stringify({choices:[{message:{content:'普通 JSON 回答。'}}]}));return;}
      res.setHeader('Content-Type','text/event-stream');
      const event=Buffer.from('data: '+JSON.stringify({choices:[{delta:{content:'连接成功。'},finish_reason:null}]})+'\n\n');
      const split=event.indexOf(Buffer.from('连'))+1;
      res.write(event.subarray(0,split));await delay(15);res.write(event.subarray(split));
      if(mode==='incomplete'){res.end();return;}
      res.end('data: {"choices":[{"delta":{},"finish_reason":"stop"}]}\n\ndata: [DONE]\n\n');
    }catch(e){fixtureError=e;res.writeHead(500);res.end();}
  });
  const providerPort=await listen(provider);
  const placeholder=http.createServer();const port=await listen(placeholder);await new Promise(r=>placeholder.close(r));
  const fixture=path.join(root,'.local','compatible-'+randomBytes(6).toString('hex'));
  fs.mkdirSync(path.join(fixture,'.local'),{recursive:true});const token=randomBytes(24).toString('hex');
  fs.writeFileSync(path.join(fixture,'.local','settings.json'),JSON.stringify({port,deviceToken:token,pluginToken:token}));
  const base=`http://127.0.0.1:${port}`, api=`http://127.0.0.1:${providerPort}/v1`;
  const headers={'Content-Type':'application/json','X-Desk-Client':'preview'};
  const post=(route,body)=>fetch(base+route,{method:'POST',headers,body:body===undefined?undefined:JSON.stringify(body)});
  const getConfig=()=>fetch(base+'/api/assistant/config').then(r=>r.json());
  const input={chatMode:'openai',chatModel:'fixture-chat',shared:{baseUrl:api,apiKey:'mock-secret-sensitive'},asr:{useShared:true,model:'fixture-asr'},tts:{useShared:true,model:'fixture-tts',voice:'fixture-voice'}};
  const start=()=>spawn(path.join(root,'.tools/dotnet/dotnet.exe'),[path.join(root,'src/Desk.Bridge/bin/Debug/net10.0-windows/Desk.Bridge.dll'),'--root',fixture,'--no-tray'],{windowsHide:true,stdio:'ignore'});
  let child=start(),ws;
  const ready=()=>until(async()=>{try{return(await fetch(base+'/api/health')).ok;}catch{return false;}});
  const stop=async()=>{const exited=new Promise(r=>child.once('exit',r));child.kill();await exited;};
  try {
    await ready();
    await t.test('local access, validation, encrypted persistence and key preservation',async()=>{
      assert.equal((await getConfig()).configured,false);
      assert.equal((await fetch(base+'/api/assistant/config',{method:'POST',body:'{}'})).status,403);
      assert.equal((await fetch(base+'/api/assistant/config',{method:'POST',headers:{...headers,Origin:'https://other.example'},body:'{}'})).status,403);
      assert.equal((await post('/api/assistant/config',{...input,shared:{baseUrl:api+'/chat/completions'}})).status,400);
      assert.equal((await post('/api/assistant/config',{...input,chatModel:null})).status,400);
      assert.equal((await post('/api/assistant/config',{...input,excess:'x'.repeat(33000)})).status,400);
      const response=await post('/api/assistant/config',input);const saved=await response.text();assert.equal(response.status,200,saved);
      assert.ok(!saved.includes('mock-secret-sensitive'));
      const stored=fs.readFileSync(path.join(fixture,'.local','assistant.json'),'utf8');
      assert.ok(!stored.includes('mock-secret-sensitive'));assert.ok(JSON.parse(stored).shared.protectedKey.length>50);
      input.shared.apiKey='';assert.equal((await post('/api/assistant/config',input)).status,200);
      assert.equal((await getConfig()).shared.hasApiKey,true);
      assert.equal((await post('/api/assistant/config',{...input,shared:{baseUrl:'https://different.example/v1'}})).status,400);
      await stop();child=start();await ready();assert.equal((await getConfig()).configured,true);
    });
    await t.test('chat SSE, JSON fallback and protected errors',async()=>{
      let r=await post('/api/assistant/test/chat');assert.equal(r.status,200);assert.equal((await r.json()).answer,'连接成功。');
      assert.equal(requests.at(-1).auth,'Bearer mock-secret-sensitive');
      mode='json';r=await post('/api/assistant/test/chat');assert.equal((await r.json()).answer,'普通 JSON 回答。');
      for(const failure of ['error','redirect','incomplete']){
        mode=failure;const before=requests.length;r=await post('/api/assistant/test/chat');assert.equal(r.status,502);assert.ok(!(await r.text()).includes('mock-secret-sensitive'));
        assert.equal(requests.length,before+1,'no redirect following or automatic duplicate calls');
      }
      mode='normal';
    });
    await t.test('separate speech endpoints, WAV upload and aligned PCM output',async()=>{
      input.asr={useShared:false,model:'fixture-asr',connection:{baseUrl:api+'/asr',apiKey:'mock-asr'}};
      input.tts={useShared:false,model:'fixture-tts',voice:'fixture-voice',connection:{baseUrl:api+'/tts',apiKey:'mock-tts'}};
      assert.equal((await post('/api/assistant/config',input)).status,200);
      assert.equal((await post('/api/assistant/test/asr')).status,200);assert.equal(requests.at(-1).auth,'Bearer mock-asr');
      assert.equal(requests.at(-1).url,'/v1/asr/audio/transcriptions');
      const r=await post('/api/assistant/test/tts');assert.equal(r.status,200);const wav=Buffer.from(await r.arrayBuffer());
      assert.equal(wav.readUInt32LE(24),24000);assert.equal(wav.readUInt16LE(22),1);assert.equal(wav.readUInt16LE(34),16);assert.deepEqual(wav.subarray(44),pcm);
      assert.equal(requests.at(-1).auth,'Bearer mock-tts');
      mode='bad-audio';assert.equal((await post('/api/assistant/test/tts')).status,502);mode='normal';
    });
    await t.test('device recording, answer playback and cancellation during recognition',async()=>{
      const messages=[];ws=new WebSocket(`ws://127.0.0.1:${port}/ws/device?token=${token}`);ws.binaryType='arraybuffer';ws.onmessage=e=>messages.push(e.data);
      await new Promise((resolve,reject)=>{ws.onopen=resolve;ws.onerror=reject;});
      const send=(type,id)=>ws.send(JSON.stringify({type,streamId:id,sampleRate:24000}));
      const found=(type,id)=>messages.some(m=>typeof m==='string'&&JSON.parse(m).type===type&&JSON.parse(m).streamId===id);
      async function record(id){send('voice.begin',id);await until(()=>found('voice.ready',id));const packet=Buffer.alloc(12+4800);packet.write('DESK');packet[4]=1;packet[5]=2;packet.writeUInt32LE(id,8);ws.send(packet);send('voice.end',id);}
      await record(100);await until(()=>found('voice.audioEnd',100));
      const frames=messages.filter(m=>m instanceof ArrayBuffer).map(m=>Buffer.from(m)).filter(m=>m[5]===2&&m.readUInt32LE(8)===100);
      assert.deepEqual(Buffer.concat(frames.map(f=>f.subarray(12))),pcm);send('voice.played',100);
      const state=await fetch(base+'/api/state').then(r=>r.json());assert.equal(state.chat.question,'测试问题');assert.equal(state.chat.answer,'连接成功。');
      const asr=requests.findLast(r=>r.url.endsWith('/audio/transcriptions'));const offset=asr.body.indexOf(Buffer.from('RIFF'));assert.equal(asr.body.readUInt32LE(offset+24),24000);
      mode='slow-asr';const before=requests.length;await record(101);await until(()=>requests.length>before);send('voice.cancel',101);await until(()=>found('voice.cancelled',101));await delay(1000);
      assert.equal(requests.length,before+1,'cancelled recognition must not start chat or playback');assert.equal(found('voice.output',101),false);
      mode='normal';
    });
    assert.ifError(fixtureError);
  } finally { ws?.close();await stop();provider.closeAllConnections();await new Promise(r=>provider.close(r)); }
});
