const {test} = require('node:test');
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const {randomBytes} = require('node:crypto');
const net = require('node:net');

const root = path.resolve(__dirname, '..');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function until(fn, timeout = 10000) {
  const end = Date.now() + timeout;
  while(Date.now() < end) { const result = await fn(); if(result) return result; await delay(100); }
  throw Error('Timed out waiting for expected bridge state');
}
async function connect(url) {
  const ws = new WebSocket(url); ws.binaryType = 'arraybuffer';
  const messages=[]; ws.onmessage=e=>messages.push(e.data);
  await new Promise((resolve,reject)=>{ws.onopen=resolve;ws.onerror=()=>reject(Error('WebSocket connection failed'));});
  return {ws,messages};
}

test('isolated bridge: authentication, media timing, frames and disconnects', {timeout:30000}, async () => {
  const listener=net.createServer();await new Promise(resolve=>listener.listen(0,'127.0.0.1',resolve));
  const port=listener.address().port;await new Promise(resolve=>listener.close(resolve));
  const fixture=path.join(root,'.local','integration-'+randomBytes(6).toString('hex'));
  fs.mkdirSync(path.join(fixture,'.local'),{recursive:true});
  const token=randomBytes(24).toString('hex');
  fs.writeFileSync(path.join(fixture,'.local','settings.json'),JSON.stringify({port,pluginToken:token,deviceToken:token}));
  const child=spawn(path.join(root,'.tools/dotnet/dotnet.exe'),[process.env.DESK_BRIDGE_DLL||path.join(root,'src/Desk.Bridge/bin/Debug/net10.0-windows/Desk.Bridge.dll'),'--root',fixture,'--no-tray'],{windowsHide:true,stdio:'ignore',env:{...process.env,DASHSCOPE_API_KEY:''}});
  const sockets=[];const base=`http://127.0.0.1:${port}`;
  try {
    await until(async()=>{try{return (await fetch(base+'/api/health')).ok;}catch{return false;}});
    assert.equal((await fetch(base+'/api/cancel',{method:'POST'})).status,403);
    assert.deepEqual(await (await fetch(base+'/api/diagnostics/voice')).json(),[]);
    assert.equal((await fetch(base+'/api/cancel',{method:'POST',headers:{'X-Desk-Client':'preview',Origin:'http://untrusted.example'}})).status,403);
    await assert.rejects(connect(`ws://127.0.0.1:${port}/ws/device?token=wrong`));
    const music=await connect(`ws://127.0.0.1:${port}/ws/music?token=${token}`);sockets.push(music.ws);
    await until(()=>music.messages.some(m=>typeof m==='string'&&JSON.parse(m).type==='heartbeat.request'));
    const send=(type,fields={})=>music.ws.send(JSON.stringify({v:1,type,...fields}));
    const state=()=>fetch(base+'/api/state').then(r=>r.json());
    send('track',{trackId:'fixture-a',title:'自测歌曲',artist:'模拟数据',durationMs:60000});
    send('lyrics',{trackId:'fixture-a',lrc:'[00:01]第一句\n[00:03]第二句',status:'ready'});
    send('playback',{trackId:'fixture-a',positionMs:3500,playing:false});
    let s=await until(async()=>{const s=await state();return s.music.currentLyric==='第二句'&&s;});
    assert.equal(s.music.connected,true);assert.equal(s.music.positionMs,3500);
    const desktop=await (await fetch(base+'/api/desktop/context')).json();
    assert.equal(desktop.timeZone,'Asia/Shanghai');assert.match(desktop.dateLabel,/\d{4}年/);
    assert.equal(desktop.music.title,'自测歌曲');assert.equal(desktop.music.playing,false);
    const applications=await (await fetch(base+'/api/applications')).json();
    assert.deepEqual(applications.map(a=>a.id),['wechat','netease','edge','chatgpt']);
    assert.equal((await fetch(base+'/api/applications/edge/open',{method:'POST'})).status,403);
    assert.equal((await fetch(base+'/api/applications/cmd/open',{method:'POST',headers:{'X-Desk-Client':'preview'}})).status,400);
    assert.equal(await (await fetch(base+'/api/search/latest')).json(),null);
    assert.equal((await (await fetch(base+'/api/search/config')).json()).enabled,false);
    assert.equal((await fetch(base+'/api/search',{method:'POST',body:'{"query":"公开资料"}'})).status,403);
    assert.equal((await fetch(base+'/api/search/config',{method:'POST',body:'{"enabled":true}'})).status,403);
    const searchHeaders={'X-Desk-Client':'preview','Content-Type':'application/json'};
    for(const endpoint of ['/api/search','/api/browser/search'])
      assert.equal((await fetch(base+endpoint,{method:'POST',headers:searchHeaders,body:'{"query":""}'})).status,400);
    const unapproved=await fetch(base+'/api/search',{method:'POST',headers:searchHeaders,body:'{"query":"公开资料"}'});
    assert.equal(unapproved.status,502);assert.match((await unapproved.json()).error,/授权/);
    assert.equal((await (await fetch(base+'/api/search/latest')).json()).sources.length,0);
    send('playback',{trackId:'fixture-a',positionMs:1200,playing:false});
    await until(async()=>(await state()).music.currentLyric==='第一句');
    send('track',{trackId:'fixture-b',title:'新歌曲',artist:'模拟数据',durationMs:50000});
    send('lyrics',{trackId:'fixture-a',lrc:'[00:00]不应显示',status:'ready'});
    s=await until(async()=>{const s=await state();return s.music.trackId==='fixture-b'&&s;});
    assert.equal(s.music.currentLyric,'');
    const board=await connect(`ws://127.0.0.1:${port}/ws/device?token=${token}`);sockets.push(board.ws);
    board.ws.send(JSON.stringify({type:'heartbeat',temperature:24.5,humidity:51}));
    await until(async()=>(await state()).device.connected);
    const frame=await until(()=>board.messages.find(m=>m instanceof ArrayBuffer));
    const bytes=Buffer.from(frame);assert.equal(bytes.length,15012);assert.equal(bytes.subarray(0,4).toString(),'DESK');assert.equal(bytes[4],1);assert.equal(bytes[5],1);
    const png=Buffer.from(await (await fetch(base+'/api/frame.png')).arrayBuffer());assert.equal(png.readUInt32BE(16),400);assert.equal(png.readUInt32BE(20),300);
    board.ws.send(JSON.stringify({type:'voice.begin',streamId:7654321,sampleRate:24000}));
    await until(async()=>(await state()).chat.phase==='error');
    assert.match((await state()).chat.error,/尚未配置/);
    await until(()=>board.messages.some(m=>typeof m==='string'&&JSON.parse(m).type==='voice.cancelled'&&JSON.parse(m).streamId===7654321));
    // No new question, button press or playback acknowledgment follows a failed turn.
    // The error must expire on its own so the renderer returns to the music/lyrics view.
    await until(async()=>(await state()).chat.phase==='idle',7000);
    assert.equal((await state()).chat.error,null);
    assert.equal((await state()).music.trackId,'fixture-b');
    music.ws.close();await until(async()=>!(await state()).music.connected);
    const wifi=await connect(`ws://127.0.0.1:${port}/ws/device?token=${token}`);sockets.push(wifi.ws);
    wifi.ws.send(JSON.stringify({type:'heartbeat',temperature:25,humidity:50,transport:'wifi',wifi:'connected'}));
    await until(async()=>(await state()).device.transport==='wifi');
    board.ws.close();await delay(200);
    assert.equal((await state()).device.connected,true,'closing USB must not clear an active Wi-Fi connection');
    wifi.ws.close();await until(async()=>!(await state()).device.connected);
    assert.equal((await fetch(base+'/api/cancel',{method:'POST',headers:{'X-Desk-Client':'preview'}})).status,200);
  } finally {
    for(const ws of sockets)ws.close();child.kill();
    // Retain the isolated fixture for diagnosis; it is ignored by source control.
  }
});
