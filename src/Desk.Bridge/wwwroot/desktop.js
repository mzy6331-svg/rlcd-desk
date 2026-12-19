const $ = id => document.getElementById(id);
const apps = {wechat:'微信',netease:'网易云音乐',edge:'Edge 浏览器',chatgpt:'ChatGPT'};
const zone = 'Asia/Shanghai';
const clockFormat = new Intl.DateTimeFormat('zh-CN',{timeZone:zone,hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'});
const dayFormat = new Intl.DateTimeFormat('zh-CN',{timeZone:zone,year:'numeric',month:'long',day:'numeric',weekday:'long'});
let clockBase, clockReceived, dateLabel, receivedDay, refreshing=false, opening=false;

async function json(url, options) {
  const response=await fetch(url,options);
  const data=await response.json();
  if(!response.ok)throw Error(data.error||'暂时无法连接电脑助手，请稍后重试。');
  return data;
}
function tick() {
  if(!Number.isFinite(clockBase))return;
  const now=new Date(clockBase+performance.now()-clockReceived);
  $('desktop-clock').textContent=clockFormat.format(now);
  const day=dayFormat.format(now);
  $('desktop-date').textContent=day===receivedDay&&dateLabel?dateLabel:day;
}
function duration(ms) {
  const seconds=Math.max(0,Math.floor((ms||0)/1000));
  return `${Math.floor(seconds/60).toString().padStart(2,'0')}:${(seconds%60).toString().padStart(2,'0')}`;
}
async function context() {
  try {
    const data=await json('/api/desktop/context');
    const timestamp=Date.parse(data.time);
    if(Number.isFinite(timestamp)) {
      clockBase=timestamp;clockReceived=performance.now();dateLabel=data.dateLabel;
      receivedDay=dayFormat.format(new Date(timestamp));tick();
    }
    const weather=data.weather;
    const temperature=Number.isFinite(weather?.temperature)?`${Math.round(weather.temperature)}°C`:'温度暂未获取';
    const humidity=Number.isFinite(weather?.humidity)?`湿度 ${Math.round(weather.humidity)}%`:'湿度暂未获取';
    $('desktop-weather').textContent=weather?`${weather.city||'当地'} · ${weather.condition||'等待天气'} · ${temperature} · ${humidity}`:'天气暂未获取';
    const updated=Date.parse(weather?.updatedAt);
    $('desktop-weather-status').textContent=weather?.stale?'天气数据已过期，正在等待更新。':Number.isFinite(updated)?`更新于 ${clockFormat.format(new Date(updated))}`:'正在等待天气更新。';
    const music=data.music;
    $('desktop-song').textContent=music?.connected?(music.title||'已连接，等待播放歌曲'):'等待网易云连接';
    $('desktop-artist').textContent=music?.connected?music.artist||'':'';
    $('desktop-playback').textContent=music?.connected?`${music.playing?'正在播放':'已暂停'} · ${duration(music.positionMs)} / ${duration(music.durationMs)}`:'打开网易云音乐后，歌曲与歌词会自动同步。';
    $('desktop-status').textContent='实时信息每 5 秒更新；小豆包回答时会读取最新状态。';
  } catch(error) {
    $('desktop-status').textContent=`信息更新失败：${error.message} 已显示的信息可能已过期。`;
  }
}
async function applications() {
  try {
    const found=await json('/api/applications');
    const details=[];
    for(const [id,name] of Object.entries(apps)) {
      const app=found.find(item=>item.id===id);
      const button=$(`desktop-open-${id}`);
      button.dataset.available=String(!!app?.available);
      button.disabled=opening||!app?.available;
      button.title=app?.detail||'未找到该应用';
      details.push(`${name}：${app?.detail||(app?.available?'可打开':'未找到，请先安装')}`);
    }
    $('desktop-app-details').textContent=details.join('；');
  } catch(error) {
    for(const id of Object.keys(apps)) {
      $(`desktop-open-${id}`).dataset.available='false';$(`desktop-open-${id}`).disabled=true;
    }
    $('desktop-app-details').textContent=`应用状态读取失败：${error.message}`;
  }
}
async function openApplication(id) {
  if(opening)return;
  opening=true;
  for(const appId of Object.keys(apps))$(`desktop-open-${appId}`).disabled=true;
  $('desktop-open-message').textContent=`正在打开${apps[id]}…`;
  try {
    const data=await json(`/api/applications/${id}/open`,{method:'POST',headers:{'X-Desk-Client':'preview'}});
    $('desktop-open-message').textContent=data.status||`已发送打开${apps[id]}的请求。`;
  } catch(error) {
    $('desktop-open-message').textContent=error.message;
  } finally {
    opening=false;
    for(const appId of Object.keys(apps))$(`desktop-open-${appId}`).disabled=$(`desktop-open-${appId}`).dataset.available!=='true';
  }
}
for(const id of Object.keys(apps))$(`desktop-open-${id}`).onclick=()=>openApplication(id);
$('desktop-refresh').onclick=async()=>{
  if(refreshing)return;
  refreshing=true;$('desktop-refresh').disabled=true;
  try {await Promise.all([context(),applications()]);}
  finally {refreshing=false;$('desktop-refresh').disabled=false;}
};
async function poll() {await context();setTimeout(poll,5000);}
applications();poll();setInterval(tick,1000);
