// Verify the actual installed native-startup bundle without a live music server.
// Run after Install-MusicPlugin.ps1; override RLCD_STARTUP_SCRIPT for another installation.
const test=require('node:test'), assert=require('node:assert/strict');
const fs=require('node:fs'), vm=require('node:vm');
const bundle=fs.readFileSync(process.env.RLCD_STARTUP_SCRIPT||'C:/betterncm/plugins_dev/rlcd-desk/startup_script.js','utf8');
const connector=fs.readFileSync(require.resolve('../plugins/netease/plugin.js'),'utf8');
function fixture(path='/pub/app.html'){
  const sockets=[],timers=[],callbacks=[],listeners={};
  class Socket {static OPEN=1;constructor(){this.readyState=0;this.sent=[];sockets.push(this);}send(s){this.sent.push(JSON.parse(s));}}
  const context=vm.createContext({location:{pathname:path},window:{addEventListener:(name,fn)=>listeners[name]=fn},
    document:{getElementById(){return null;}},performance:{now:()=>0},WebSocket:Socket,
    setInterval:f=>{timers.push(f);return timers.length;},setTimeout:f=>{callbacks.push(f);},
    console,AbortController,clearTimeout(){},clearInterval(){},
    plugin:{onLoad(){throw Error('JS loader is unavailable');}}});
  return {context,sockets,timers,callbacks,listeners};
}
test('native startup contains only ASCII so Windows code pages cannot corrupt it',()=>{
  assert.equal(/[^\x00-\x7f]/.test(bundle),false,'Regenerate the native startup bundle with Install-MusicPlugin.ps1');
});
test('native startup connects even when the BetterNCM JS loader failed',()=>{
  const f=fixture();vm.runInContext(bundle,f.context);assert.equal(f.sockets.length,1);
  const socket=f.sockets[0];socket.readyState=1;socket.onopen();
  assert.equal(socket.sent.find(m=>m.type==='hello')?.status,'插件已连接，但当前客户端的播放数据结构尚未适配');
  socket.onclose();assert.equal(f.callbacks.length,1);f.callbacks[0]();assert.equal(f.sockets.length,2);
});
test('normal plugin injection after native startup does not duplicate connections',()=>{
  const f=fixture();vm.runInContext(bundle,f.context);vm.runInContext(connector,f.context);vm.runInContext(bundle,f.context);
  assert.equal(f.sockets.length,1);assert.equal(f.timers.length,1);
});
test('server heartbeat works without running throttled window timers',()=>{
  const f=fixture();vm.runInContext(bundle,f.context);const socket=f.sockets[0];
  socket.readyState=1;socket.close=()=>{};socket.onopen();socket.sent=[];
  socket.onmessage({data:JSON.stringify({v:1,type:'heartbeat.request'})});
  assert.ok(socket.sent.some(m=>m.type==='heartbeat'));
  socket.sent=[];socket.onmessage({data:JSON.stringify({v:2,type:'heartbeat.request'})});
  assert.equal(socket.sent.length,0);
});
test('native startup ignores subwindows and developer tools',()=>{
  for(const path of ['/pub/subApp.html','/devtools/devtools_app.html']){
    const f=fixture(path);vm.runInContext(bundle,f.context);assert.equal(f.sockets.length,0);
  }
});
