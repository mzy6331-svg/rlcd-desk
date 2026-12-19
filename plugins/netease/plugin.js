/* RLCD Desk connector. Native event/store discovery follows AMLL WS Connector.
 * See THIRD_PARTY.md for upstream references. Distributed under AGPL-3.0-only.
 * No account cookies, tokens, play history or music audio are sent to the bridge.
 */
(function () {
  'use strict';
  function trackFromStore(store) {
    const p = store && store.playing;
    if (!p || !p.resourceTrackId) return null;
    return { trackId:String(p.resourceTrackId), title:String(p.resourceName || '未知歌曲'),
      artist:(p.resourceArtists || []).map(a=>a.name || '').filter(Boolean).join(' / ') };
  }
  function findStore(root) {
    const direct=root && root._reactRootContainer && root._reactRootContainer._internalRoot;
    const queue=direct ? [direct.current] : [];
    if (root) for(const key of Object.keys(root)) if(key.startsWith('__reactContainer$')||key.startsWith('__reactFiber$'))queue.push(root[key]);
    const seen=new Set();
    while(queue.length && seen.size<250){
      const fiber=queue.shift(); if(!fiber || seen.has(fiber))continue;seen.add(fiber);
      const props=fiber.memoizedProps || {};
      if(props.store && typeof props.store.getState==='function' && typeof props.store.subscribe==='function')return props.store;
      queue.push(fiber.child, fiber.sibling);
    }
    return null;
  }
  const musicName=value=>String(value||'').normalize('NFKC').toLowerCase().replace(/[\s\p{P}\p{S}]/gu,'');
  function selectSong(songs,query,artist) {
    const title=musicName(query), singer=musicName(artist);
    const matches=(songs||[]).map((song,index)=>{
      if(!song?.id||!song.name)return null;
      const artists=song.ar||song.artists||[];
      if(singer&&!artists.some(a=>[a.name,...(a.alias||[]),...(a.alia||[])].some(name=>musicName(name)===singer)))return null;
      const names=[song.name,...(song.alia||[]),...(song.tns||[])];
      let rank=!title?0:names.some(name=>musicName(name)===title)?100:
        musicName(song.name.replace(/[（(][^()（）]*[)）]/g,''))===title?80:-1;
      if(rank<0)return null;
      if(song.originCoverType===1)rank+=2;
      return {song,index,rank};
    }).filter(Boolean).sort((a,b)=>b.rank-a.rank||a.index-b.index);
    if(!matches.length)throw Error('没有找到匹配的歌曲，请说完整歌名和歌手，或换一首试试');
    const playable=matches.find(({song})=>song.privilege?.pl>0&&song.privilege.st>=0);
    if(!playable)throw Error('找到了歌曲，但当前网易云账号没有可完整播放的版本，请在客户端查看版权或会员提示');
    return playable.song;
  }
  function createNativeSearch(getStore) {
    let api;
    async function ready() {
      if(api)return api;
      if(!window.webpackJsonp)throw Error('当前网易云版本的点歌接口尚未适配');
      const id='__rlcd_music_api';
      const r=await new Promise((resolve,reject)=>{
        const timer=setTimeout(()=>reject(Error('网易云搜索接口未就绪，请重启网易云')),2000);
        window.webpackJsonp.push([[id],{[id]:(_module,_exports,require)=>{clearTimeout(timer);resolve(require);}},[[id]]]);
      });
      // Verified with NetEase 3.1.39. Fail closed if its internal module layout changes.
      if(!String(r.m?.[14]).includes('/api/cloudsearch/pc')||!String(r.m?.[21]).includes('maxPlayBr')||
        typeof r(13).a!=='function'||typeof r(21).x!=='function')throw Error('网易云版本已变化，点歌接口需要重新适配');
      api={request:r(13).a('/api/cloudsearch/pc'),format:r(21).x};return api;
    }
    return {
      async search(text,signal) {
        const a=await ready();
        if(signal.aborted)throw Error('点歌已取消');
        let data;try{data=await a.request({s:text,type:1,limit:30,offset:0},{timeout:6000,signal});}
        catch{throw Error('网易云搜索暂时失败，请检查客户端登录和网络后再试');}
        if(data?.code!==200||!data.result)throw Error('网易云没有返回有效搜索结果，请稍后重试');
        return data.result.songs||[];
      },
      async format(song) {const a=await ready();const [track]=await a.format(song,{uid:getStore()?.getState()?.host?.uid||''});return track;}
    };
  }
  function createControls(getStore,searchApi,getPlayback=()=>null) {
    let restoreVolume=null, appliedVolume=null;
    const state=()=>getStore()?.getState()?.playing;
    const volume=()=>{const v=state()?.playingVolume;if(typeof v!=='number'||v<0||v>1)throw Error('当前网易云版本未提供可用音量');return v;};
    const dispatch=(type,payload)=>{const s=getStore();if(!s||typeof s.dispatch!=='function')throw Error('网易云控制接口未就绪');s.dispatch({type,payload});};
    async function wait(check) {for(let i=0;i<40;i++){if(check())return;await new Promise(resolve=>setTimeout(resolve,100));}throw Error('未确认网易云已执行指令，请查看客户端');}
    async function setVolume(value) {dispatch('playing/setVolume',{volume:value});await wait(()=>Math.abs(volume()-value)<.015);}
    async function command(action,args={},signal) {
      if(action==='duck') {
        if(restoreVolume===null){const before=volume();await setVolume(before*.2);restoreVolume=before;appliedVolume=before*.2;}
        return {message:'对话期间已降低音乐音量'};
      }
      if(action==='unduck') {
        if(restoreVolume!==null){const current=volume(), target=restoreVolume;restoreVolume=null;if(Math.abs(current-appliedVolume)<.015)await setVolume(target);appliedVolume=null;}
        return {message:'已恢复音乐音量'};
      }
      if(action==='volume'||action==='volumeStep') {
        if(typeof args.value!=='number'||!Number.isFinite(args.value))throw Error('音量数值无效');
        const v=volume(), base=restoreVolume!==null&&Math.abs(v-appliedVolume)<.015?restoreVolume:v;
        const target=Math.max(0,Math.min(1,action==='volumeStep'?base+args.value/100:args.value/100));
        if(restoreVolume!==null){await setVolume(target*.2);restoreVolume=target;appliedVolume=target*.2;}else await setVolume(target);
        return {message:`音乐音量已设为 ${Math.round(target*100)}%`,volume:Math.round(target*100)};
      }
      if(action==='play'||action==='pause') {
        if(!state()?.resourceTrackId)throw Error('请先在网易云选择一首歌曲');
        dispatch(action==='play'?'playing/resume':'playing/pause',{triggerScene:'desktopLyric'});
        await wait(()=>action==='play'?state()?.playingState===2:state()?.playingState!==2);
        return {message:action==='play'?'已继续播放网易云':'已暂停网易云'};
      }
      if(action==='next'||action==='previous') {
        const before=state()?.resourceTrackId;if(!before)throw Error('网易云当前没有播放队列');
        dispatch('playingList/jump2Track',{flag:action==='next'?1:-1,type:'call',triggerScene:'hotKey'});
        await wait(()=>state()?.resourceTrackId&&state().resourceTrackId!==before);
        return {message:'已切换到 '+(state()?.resourceName||'另一首歌曲')};
      }
      if(action==='searchPlay') {
        const query=typeof args.query==='string'?args.query.trim():'', artist=typeof args.artist==='string'?args.artist.trim():'';
        if((!musicName(query)&&!musicName(artist))||query.length>200||artist.length>100||/[\u0000-\u001f]/.test(query+artist))throw Error('请告诉我想听的歌名或歌手');
        if(!searchApi)throw Error('网易云搜索接口未就绪');
        const abort=new AbortController();
        const cancel=()=>abort.abort();
        if(signal?.aborted)cancel();else signal?.addEventListener('abort',cancel,{once:true});
        const timer=setTimeout(cancel,10000);
        const active=()=>{if(abort.signal.aborted)throw Error('点歌已取消或等待超时，请重试');};
        let rejectAbort;
        const cancelled=new Promise((_resolve,reject)=>{rejectAbort=()=>reject(Error('点歌已取消或等待超时，请重试'));abort.signal.addEventListener('abort',rejectAbort,{once:true});});
        try {
          active();
          return await Promise.race([cancelled,(async()=>{
            const songs=await searchApi.search([artist,query].filter(Boolean).join(' '),abort.signal);active();
            const song=selectSong(songs,query,artist), track=await searchApi.format(song);active();
            const list=getStore()?.getState()?.playingList?.curPlayingList;
            if(!Array.isArray(list)||!track?.id)throw Error('网易云播放队列未就绪');
            const offset=list.findIndex(item=>String(item.trackId)===String(state()?.resourceTrackId));
            dispatch('playingList/addItemToCurPlayingList',{
              trackList:[track],trackFrom:{resourceType:'track',scene:'search',text:'语音点歌',fromInfo:{originalScene:'search',sourceData:{name:'语音点歌'}}},
              triggerScene:'search',triggerTip:false,options:{clear:false,play:true,playId:track.id,offset}
            });
            // Store state alone can change before audio opens. Require advancing native progress as well.
            let previous=null;
            while(true) {
              active();const p=getPlayback();
              if(String(state()?.resourceTrackId)===String(track.id)&&p?.playing&&p.trackId===String(track.id)) {
                if(previous!==null&&p.positionMs>previous+100)return {message:`已播放${(song.ar||song.artists||[]).map(a=>a.name).join('、')}的《${song.name}》`,trackId:String(track.id)};
                if(previous===null)previous=p.positionMs;
              }else previous=null;
              await new Promise(resolve=>setTimeout(resolve,100));
            }
          })()]);
        } finally {clearTimeout(timer);abort.signal.removeEventListener('abort',rejectAbort);signal?.removeEventListener('abort',cancel);}
      }
      throw Error('不支持的音乐指令');
    }
    return {command};
  }
  if(typeof module==='object' && module.exports){module.exports={trackFromStore,findStore,createControls,selectSong};return;}
  if(window.__rlcdDeskLoaded)return;window.__rlcdDeskLoaded=true;
  function start(){
    const config=window.RLCD_DESK_CONFIG;
    if(!config || !/^ws:\/\/127\.0\.0\.1:\d+\/ws\/music\?token=[0-9A-Fa-f]+$/.test(config.url)){console.warn('[RLCD] Missing local pairing configuration');return;}
    let ws, stopped=false, store, unsubscribe, track=null, durationMs=0, positionMs=0, playing=false;
    let lyric='', lyricStatus='loading', lyricAbort, lastTick=performance.now(), lastSent=0, registered=false;
    let diagnostic='插件已加载，正在查找网易云播放接口';
    const controls=createControls(()=>store,createNativeSearch(()=>store),()=>({trackId:track?.trackId,positionMs,playing})), replies=new Map(), activeCommands=new Map();let commandQueue=Promise.resolve();
    const send=(type,fields={})=>{if(ws && ws.readyState===WebSocket.OPEN)ws.send(JSON.stringify({v:1,type,...fields}));};
    function playback(){if(track)send('playback',{trackId:track.trackId,positionMs:Math.round(positionMs),playing});}
    function snapshot(){send('hello',{status:diagnostic});if(track){send('track',{...track,durationMs});playback();send('lyrics',{trackId:track.trackId,lrc:lyric,status:lyricStatus});}}
    async function loadLyrics(id){
      if(lyricAbort)lyricAbort.abort();const abort=new AbortController();lyricAbort=abort;
      lyric='';lyricStatus='loading';send('lyrics',{trackId:id,lrc:'',status:'loading'});
      try{
        const origin=(window.APP_CONF && window.APP_CONF.domain)||'https://music.163.com';
        const response=await fetch(origin+'/api/song/lyric/v1?tv=0&lv=0&rv=0&kv=0&yv=0&ytv=0&yrv=0&cp=false&id='+encodeURIComponent(id),{signal:abort.signal});
        if(!response.ok)throw Error('lyrics unavailable');const data=await response.json();
        if(!track || track.trackId!==id || abort.signal.aborted)return;
        lyric=(data.lrc && data.lrc.lyric)||'';lyricStatus=lyric?'ready':'none';
        send('lyrics',{trackId:id,lrc:lyric,status:lyricStatus});
      }catch(error){if(abort.signal.aborted || !track || track.trackId!==id)return;lyricStatus='error';send('lyrics',{trackId:id,lrc:'',status:'error'});}
    }
    function onStore(){
      const next=trackFromStore(store.getState());if(!next)return;
      if(!track || next.trackId!==track.trackId){
        track=next;positionMs=0;durationMs=0;playing=false;
        send('track',{...track,durationMs});loadLyrics(track.trackId);
      }else if(next.title!==track.title || next.artist!==track.artist){track=next;send('track',{...track,durationMs});}
    }
    function register(){
      if(registered)return;
      const channel=window.channel;
      if(!channel || typeof channel.registerCall!=='function')return;
      channel.registerCall('audioplayer.onLoad',(_audioId, info)=>{
        if(info && Number.isFinite(Number(info.duration))){durationMs=Math.max(0,Math.round(Number(info.duration)*1000));if(track)send('track',{...track,durationMs});}
      });
      channel.registerCall('audioplayer.onPlayProgress',(_audioId, progress)=>{
        if(!Number.isFinite(Number(progress)))return;
        positionMs=Math.max(0,Number(progress)*1000);lastTick=performance.now();
        if(lastTick-lastSent>=100){lastSent=lastTick;playback();}
      });
      channel.registerCall('audioplayer.onPlayState',(_audioId, stateId)=>{
        const value=String(stateId).split('|')[1];
        if(value==='pause')playing=false;else if(value==='resume')playing=true;else return;
        lastTick=performance.now();playback();
      });
      channel.registerCall('audioplayer.onEnd',()=>{playing=false;playback();});
      registered=true;
    }
    function probe(){
      try{
        if(!store){store=findStore(document.getElementById('root'));if(store){unsubscribe=store.subscribe(onStore);onStore();}}
        register();
        diagnostic=store && registered?'网易云播放接口已连接':!store?'插件已连接，但当前客户端的播放数据结构尚未适配':'歌曲接口已连接，等待原生进度接口';
        send('diagnostic',{status:diagnostic});
      }catch(error){diagnostic='网易云接口适配失败，请查看项目调试说明';send('diagnostic',{status:diagnostic});}
    }
    function connect(){
      if(stopped)return;ws=new WebSocket(config.url);
      ws.onopen=()=>{probe();snapshot();};
      ws.onmessage=event=>{
        let data;try{data=JSON.parse(event.data);}catch{return;}
        // Server-driven heartbeat is not throttled with minimized window timers.
        if(data?.v===1&&data.type==='heartbeat.request'){probe();send('heartbeat');playback();return;}
        if(data?.v!==1||typeof data.requestId!=='string'||!/^[a-f0-9]{32}$/.test(data.requestId))return;
        if(data.type==='command.cancel'){activeCommands.get(data.requestId)?.abort();return;}
        if(data.type!=='command')return;
        const connection=ws;
        const abort=activeCommands.get(data.requestId)||new AbortController();activeCommands.set(data.requestId,abort);
        commandQueue=commandQueue.then(async()=>{
          if(connection!==ws||connection.readyState!==WebSocket.OPEN||abort.signal.aborted){activeCommands.delete(data.requestId);return;}
          let result=replies.get(data.requestId);
          if(!result){try{result={ok:true,...await controls.command(data.action,data.args,abort.signal)};}catch(error){result={ok:false,error:error.message};}replies.set(data.requestId,result);if(replies.size>64)replies.delete(replies.keys().next().value);}
          activeCommands.delete(data.requestId);
          if(connection===ws)send('command.result',{requestId:data.requestId,...result});
        }).catch(()=>{});
      };
      ws.onclose=()=>{for(const abort of activeCommands.values())abort.abort();commandQueue=commandQueue.then(()=>controls.command('unduck')).catch(()=>{});if(!stopped)setTimeout(connect,2000);};
      ws.onerror=()=>{};
    }
    const timer=setInterval(()=>{probe();send('heartbeat');playback();},1000);
    window.addEventListener('beforeunload',()=>{stopped=true;clearInterval(timer);if(unsubscribe)unsubscribe();if(lyricAbort)lyricAbort.abort();if(ws)ws.close();});
    connect();
  }
  if(typeof plugin!=='undefined' && typeof plugin.onLoad==='function')plugin.onLoad(start);else start();
})();

