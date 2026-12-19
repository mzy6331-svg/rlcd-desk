const $ = id => document.getElementById(id);
let dirty = false, audioUrl, catalog, savedProvider;
const commonVoices = ['vv','xiaohe','m191','taocheng','qingxinnvsheng','shuangkuaisisi','tianmeixiaoyuan','tianmeitaozi','linjianvhai','shaonianzixin','wenrouxiaoge','gaolengyujie'];
function option(value, label) {
  const node=document.createElement('option'); node.value=value; node.textContent=label; return node;
}
function modelHint() {
  const m=catalog?.models.find(m=>m.id===$('agent-plan-model').value);
  $('agent-model-hint').textContent=m?`${m.description} 模型：${m.id}`:'';
}
function voiceHint() {
  const v=catalog?.voices.find(v=>v.id===$('agent-plan-speaker').value);
  $('agent-voice-hint').textContent=v?`${v.gender} · ${v.language}${v.group==='外语音色'?'。适合对应语种的对话；中文助手建议选择中文音色。':''}`:'已保存的自定义音色，可继续使用或选择新音色。';
}
function renderVoices(selected=$('agent-plan-speaker').value) {
  const filter=$('agent-voice-filter').value, query=$('agent-voice-search').value.trim().toLowerCase();
  const voices=catalog.voices.filter(v=>{
    if(query && !`${v.name} ${v.id} ${v.group} ${v.language}`.toLowerCase().includes(query))return false;
    if(query && filter==='common')return true;
    if(filter==='common')return commonVoices.some(name=>v.id===`zh_${v.gender==='女声'?'female':'male'}_${name}_uranus_bigtts`);
    if(filter==='female'||filter==='male')return v.language.includes('中文') && v.gender===(filter==='female'?'女声':'男声');
    if(filter==='role')return v.group==='角色扮演';
    if(filter==='foreign')return v.group==='外语音色';
    return true;
  });
  const select=$('agent-plan-speaker'); select.replaceChildren();
  if(selected && !voices.some(v=>v.id===selected)) {
    const current=catalog.voices.find(v=>v.id===selected);
    select.append(option(selected,`${current?.name||selected}（当前选择）`));
  }
  const groups=new Map();
  for(const v of voices){
    if(!groups.has(v.group)){const group=document.createElement('optgroup');group.label=v.group;groups.set(v.group,group);select.append(group);}
    groups.get(v.group).append(option(v.id,`${v.name} · ${v.gender}`));
  }
  if(selected)select.value=selected;
  $('agent-voice-count').textContent=`找到 ${voices.length} 个 / 目录 ${catalog.voices.length} 个音色${voices.length?'':'；保留当前选择'}`;
  voiceHint();
}
$('agent-plan-model').onchange=modelHint;
$('agent-plan-speaker').onchange=voiceHint;
$('agent-voice-filter').onchange=()=>renderVoices();
$('agent-voice-search').oninput=()=>renderVoices();
function provider() {
  const plan=$('agent-provider').value==='agent-plan';
  $('agent-plan-fields').hidden=!plan; $('agent-realtime-fields').hidden=plan; $('agent-test-asr').hidden=!plan;
  $('agent-continuous-row').hidden=!plan;
}
$('agent-provider').onchange=provider;
async function request(url, body) {
  const r = await fetch(url, body === undefined ? {} : {method:'POST', headers:{'Content-Type':'application/json','X-Desk-Client':'preview'}, body:JSON.stringify(body)});
  if (!r.ok) { let e; try { e=await r.json(); } catch {} throw Error(e?.error || '操作失败，请重试'); }
  return r;
}
function apply(c) {
  $('agent-appid').value=c.appId; $('agent-token').value=''; $('agent-key').value='';
  $('agent-token-state').textContent=c.hasToken?'已保存':'未保存'; $('agent-key-state').textContent=c.hasApiKey?'已保存':'未保存';
  $('agent-text-model').value=c.textModel; $('agent-voice-model').value=c.voiceModel; $('agent-speaker').value=c.speaker;
  $('agent-wake').checked=c.wakeEnabled; $('agent-memory').checked=c.automaticMemory;
  $('agent-continuous').checked=!!c.continuousEnabled;
  $('agent-clear-token').checked=false; $('agent-clear-key').checked=false;
  savedProvider=c.provider; $('agent-provider').value=c.provider;
  const select=$('agent-plan-model'); select.replaceChildren();
  for(const group of ['极速','标准','进阶']){
    const node=document.createElement('optgroup');node.label=group;
    for(const m of catalog.models.filter(m=>m.group===group))node.append(option(m.id,m.name));
    select.append(node);
  }
  if(!catalog.models.some(m=>m.id===c.planModel))select.append(option(c.planModel,`${c.planModel}（历史配置，请选择可用模型）`));
  select.value=c.planModel;modelHint();renderVoices(c.planSpeaker);
  $('agent-plan-key').value=''; $('agent-clear-plan').checked=false; $('agent-plan-key-state').textContent=c.hasPlanKey?'已保存':'未保存'; provider();
  $('agent-state').textContent=c.voiceConfigured?'配置已保存':'待填写凭据'; dirty=false;
}
async function load() {
  $('agent-save').disabled=true;
  try {
    const [choices, config]=await Promise.all([request('/api/agent/catalog').then(r=>r.json()),request('/api/agent/config').then(r=>r.json())]);
    catalog=choices;apply(config);$('agent-save').disabled=false;$('agent-message').textContent='';
    $('agent-catalog-date').textContent=`清单核对：${catalog.updatedAt} · ${catalog.models.length} 个 Small 对话模型。已排除即将下线的型号。`;
  }catch(e){$('agent-message').textContent=`设置读取失败：${e.message}。请点击重新读取。`;}
}
$('agent-form').oninput=e=>{if(['agent-voice-search','agent-voice-filter'].includes(e.target.id))return;dirty=true; $('agent-state').textContent='有未保存修改';};
$('agent-form').onsubmit=async e=>{
  e.preventDefault(); $('agent-save').disabled=true;
  try {
    const data={appId:$('agent-appid').value,token:$('agent-token').value,apiKey:$('agent-key').value,textModel:$('agent-text-model').value,voiceModel:$('agent-voice-model').value,speaker:$('agent-speaker').value,
      wakeEnabled:$('agent-wake').checked,continuousEnabled:$('agent-continuous').checked,automaticMemory:$('agent-memory').checked,clearToken:$('agent-clear-token').checked,clearApiKey:$('agent-clear-key').checked,
      provider:$('agent-provider').value,planKey:$('agent-plan-key').value,clearPlanKey:$('agent-clear-plan').checked,planModel:$('agent-plan-model').value,planSpeaker:$('agent-plan-speaker').value};
    const result=await (await request('/api/agent/config',data)).json(); apply(result.config); $('agent-message').textContent=result.status;
  }catch(e){$('agent-message').textContent=e.message;}finally{$('agent-save').disabled=false;}
};
$('agent-reload').onclick=load;
for(const kind of ['text','asr','voice']) $('agent-test-'+kind).onclick=async()=>{
  const plan=$('agent-provider').value==='agent-plan', selected=kind==='voice'?$('agent-plan-speaker').value:$('agent-plan-model').value;
  if(!catalog){$('agent-test-message').textContent='请先重新读取设置。';return;}
  if(dirty && (!plan || savedProvider!=='agent-plan' || kind==='asr' || $('agent-plan-key').value.trim() || $('agent-clear-plan').checked)){
    $('agent-test-message').textContent='请先保存密钥和连接方式；套餐内模型与音色可以直接试用。';return;
  }
  const label=plan?(kind==='voice'?catalog.voices.find(v=>v.id===selected)?.name:catalog.models.find(m=>m.id===selected)?.name):null;
  for(const k of ['text','asr','voice'])$('agent-test-'+k).disabled=true;
  if(kind==='voice'){$('agent-test-audio').pause();$('agent-test-audio').hidden=true;}
  $('agent-test-message').textContent=`正在测试${label||''}…`;
  try {
    const body=plan && kind==='text'?{model:selected}:plan && kind==='voice'?{speaker:selected}:{};
    const r=await request('/api/agent/test/'+kind,body);
    if(kind!=='voice')$('agent-test-message').textContent=`${label?label+'：':''}${(await r.json()).status}`;
    else {
      if(audioUrl)URL.revokeObjectURL(audioUrl);audioUrl=URL.createObjectURL(await r.blob());$('agent-test-audio').src=audioUrl;$('agent-test-audio').hidden=false;
      $('agent-test-message').textContent=`${label||'当前音色'}：收到语音。试听使用电脑扬声器；保存后开发板下次回答生效。`;
      try{await $('agent-test-audio').play();}catch{$('agent-test-message').textContent+= ' 点击下方播放键试听。';}
    }
  }catch(e){$('agent-test-message').textContent=e.message;}finally{for(const k of ['text','asr','voice'])$('agent-test-'+k).disabled=false;}
};
$('agent-activate').onclick=async()=>{
  if(dirty){$('agent-test-message').textContent='请先保存豆包配置。';return;}
  try {await request('/api/assistant/config',{chatMode:'doubao'});location.reload();}catch(e){$('agent-test-message').textContent=e.message;}
};
$('volume-form').onsubmit=async e=>{
  e.preventDefault();$('volume-save').disabled=true;
  try {const r=await(await request('/api/device/volume',{value:Number($('board-volume').value)})).json();$('volume-message').textContent=`开发板已保存音量 ${r.volume}%。`;}
  catch(e){$('volume-message').textContent=e.message;}finally{$('volume-save').disabled=false;}
};
request('/api/state').then(r=>r.json()).then(s=>{if(Number.isFinite(s.device?.volume))$('board-volume').value=s.device.volume;}).catch(()=>{});
$('computer-volume').oninput=()=>{$('computer-volume').dataset.dirty='true';};
$('computer-volume-form').onsubmit=async e=>{
  e.preventDefault();
  try {const result=await(await request('/api/computer/volume',{value:Number($('computer-volume').value)})).json();delete $('computer-volume').dataset.dirty;$('computer-volume-message').textContent=result.muted?'电脑已静音。':`电脑音量已设为 ${result.volume}%。`;}
  catch(e){$('computer-volume-message').textContent=e.message;}
};
$('computer-mute').onclick=async()=>{
  try {const result=await(await request('/api/computer/volume',{muted:$('computer-mute').dataset.muted!=='true'})).json();$('computer-volume-message').textContent=result.muted?'电脑已静音。':`已取消静音，电脑音量 ${result.volume}%。`;}
  catch(e){$('computer-volume-message').textContent=e.message;}
};
$('temperature-enable').onclick=async()=>{
  $('temperature-enable').disabled=true;$('temperature-message').textContent='请在 Windows 授权提示中允许温度采集…';
  try {$('temperature-message').textContent=(await(await request('/api/temperature/enable',{})).json()).status;}
  catch(e){$('temperature-message').textContent=e.message;}
  finally{$('temperature-enable').disabled=false;}
};
load();
