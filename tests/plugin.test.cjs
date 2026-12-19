const test=require('node:test'), assert=require('node:assert/strict');
const {findStore,trackFromStore}=require('../plugins/netease/plugin.js');
const {createControls,selectSong}=require('../plugins/netease/plugin.js');
test('语音控制：确认状态、压低/恢复音量，并保留用户修改',async()=>{
  const playing={playingVolume:.8,resourceTrackId:1,resourceName:'第一首',playingState:2}; const calls=[];
  const controls=createControls(()=>({getState:()=>({playing}),dispatch:a=>{calls.push(a);if(a.type==='playing/setVolume')playing.playingVolume=a.payload.volume;if(a.type==='playing/pause')playing.playingState=1;if(a.type==='playing/resume')playing.playingState=2;if(a.type==='playingList/jump2Track'){playing.resourceTrackId++;playing.resourceName='第二首';}}}));
  await controls.command('duck');assert.ok(Math.abs(playing.playingVolume-.16)<.001);await controls.command('duck');assert.equal(calls.length,1);
  await controls.command('volumeStep',{value:10});await controls.command('unduck');assert.equal(playing.playingVolume,.9);
  await controls.command('duck');playing.playingVolume=.4;await controls.command('unduck');assert.equal(playing.playingVolume,.4);
  await controls.command('pause');assert.equal(playing.playingState,1);await controls.command('play');assert.equal(playing.playingState,2);
  assert.match((await controls.command('next')).message,/第二首/);
  await assert.rejects(()=>controls.command('shell'),/不支持/);
  await assert.rejects(()=>controls.command('searchPlay',{query:'歌'}),/搜索接口未就绪/);
});
test('空播放器状态不伪造曲目',()=>assert.equal(trackFromStore({playing:{}}),null));
test('从真实字段映射曲目，保留多歌手',()=>assert.deepEqual(trackFromStore({playing:{resourceTrackId:123,resourceName:'测试',resourceArtists:[{name:'甲'},{name:'乙'}]}}),{trackId:'123',title:'测试',artist:'甲 / 乙'}));
test('遍历 Fiber 时安全处理循环，找到可订阅 store',()=>{const store={getState(){},subscribe(){}},fiber={memoizedProps:{}};fiber.sibling=fiber;fiber.child={memoizedProps:{store}};assert.equal(findStore({_reactRootContainer:{_internalRoot:{current:fiber}}}),store);});
test('未适配的客户端结构返回空，不触发无限遍历',()=>{const fiber={};fiber.child=fiber;assert.equal(findStore({__reactContainer$abc:fiber}),null);});

const song=(id,name='渡口',artist='蔡琴',pl=128000)=>({id,name,ar:[{name:artist}],privilege:{pl,st:0}});
test('按歌名歌手匹配可播放版本，不选同名翻唱、不改写播放权限',()=>{
  const songs=[song(1,'渡口','其他歌手'),song(2,'渡口','蔡琴',0),song(3),song(4,'渡口 (Live)')];
  const original=JSON.stringify(songs);
  assert.equal(selectSong(songs,'渡口','蔡琴').id,3);
  assert.equal(JSON.stringify(songs),original);
  assert.equal(selectSong([song(4,'渡口 (Live)')],'渡口','蔡琴').id,4);
  assert.throws(()=>selectSong(songs,'渡口','不存在的歌手'),/没有找到/);
  assert.throws(()=>selectSong([song(2,'渡口','蔡琴',0)],'渡口','蔡琴'),/没有可完整播放/);
});
test('支持只点歌手、只点歌名和歌手别名；不把相似歌名当成同一首',()=>{
  const songs=[song(1,'相似歌名','其他'),song(2,'被遗忘的时光')];songs[1].ar[0].alias=['Tsai Chin'];
  assert.equal(selectSong(songs,'','蔡琴').id,2);
  assert.equal(selectSong(songs,'被遗忘的时光','').id,2);
  assert.equal(selectSong(songs,'','tsai chin').id,2);
  assert.throws(()=>selectSong(songs,'时光',''),/没有找到/);
  assert.throws(()=>selectSong([],'不存在的歌',''),/没有找到/);
});
function searchFixture(api) {
  const playing={resourceTrackId:'old',playingState:2}, list=[{trackId:'old'}], calls=[];
  const playback={trackId:'old',positionMs:5000,playing:true};
  const store={getState:()=>({playing,playingList:{curPlayingList:list}}),dispatch:a=>{
    calls.push(a);const track=a.payload.trackList[0];playing.resourceTrackId=String(track.id);
    playback.trackId=String(track.id);playback.positionMs=0;
  }};
  return {calls,playing,playback,controls:createControls(()=>store,api,()=>playback)};
}
test('点歌保留原队列，必须等原生播放进度推进后才确认成功',async()=>{
  let query,finished=false;
  const f=searchFixture({search:async text=>{query=text;return [song(3)];},format:async song=>({...song,id:String(song.id)})});
  const result=f.controls.command('searchPlay',{query:'渡口',artist:'蔡琴'}).then(r=>{finished=true;return r;});
  await new Promise(resolve=>setTimeout(resolve,150));assert.equal(finished,false);
  assert.equal(query,'蔡琴 渡口');assert.equal(f.calls[0].payload.options.clear,false);assert.equal(f.calls[0].payload.options.offset,0);
  f.playing.playingState=1; // Some native transitions report stale store state; audio is authoritative.
  f.playback.positionMs=400;assert.match((await result).message,/已播放蔡琴的《渡口》/);
});
test('只点歌手可进入搜索；取消后迟到的搜索结果不会触发播放',async()=>{
  let finishSearch,term;
  const f=searchFixture({search:text=>{term=text;return new Promise(resolve=>{finishSearch=resolve;});},format:async song=>song});
  const abort=new AbortController();
  const result=f.controls.command('searchPlay',{artist:'蔡琴'},abort.signal);
  const rejected=assert.rejects(result,/取消/);abort.abort();await rejected;
  finishSearch([song(3)]);await new Promise(resolve=>setTimeout(resolve,0));
  assert.equal(term,'蔡琴');assert.equal(f.calls.length,0);
});
test('格式转换期间取消、无权限及空输入均不会调起播放器',async()=>{
  let finishFormat;
  const f=searchFixture({search:async()=>[song(3)],format:()=>new Promise(resolve=>{finishFormat=resolve;})});
  const abort=new AbortController(), result=f.controls.command('searchPlay',{query:'渡口'},abort.signal);
  await new Promise(resolve=>setTimeout(resolve,0));const rejected=assert.rejects(result,/取消/);abort.abort();await rejected;
  finishFormat(song(3));await new Promise(resolve=>setTimeout(resolve,0));assert.equal(f.calls.length,0);
  await assert.rejects(()=>f.controls.command('searchPlay',{}),/歌名或歌手/);
  const unavailable=searchFixture({search:async()=>[song(3,'渡口','蔡琴',0)]});
  await assert.rejects(()=>unavailable.controls.command('searchPlay',{query:'渡口'}),/没有可完整播放/);assert.equal(unavailable.calls.length,0);
});

