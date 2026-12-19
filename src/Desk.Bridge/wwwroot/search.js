const $ = id => document.getElementById(id);
const dateFormat = new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',year:'numeric',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'});
let busy=false, savingConfig=false, renderedAt=-Infinity;

async function json(url,options) {
  const response=await fetch(url,options);
  const data=await response.json();
  if(!response.ok)throw Error(data?.error||'暂时无法连接电脑助手，请稍后重试。');
  return data;
}
function safeUrl(value) {
  try {
    const url=new URL(value);
    return ['http:','https:'].includes(url.protocol)&&!url.username&&!url.password?url.href:null;
  } catch {return null;}
}
function dateLabel(value) {
  const time=Date.parse(value);
  return Number.isFinite(time)?dateFormat.format(new Date(time))+'（北京时间）':null;
}
function render(result,manual=false) {
  const time=Date.parse(result?.fetchedAt);
  if(!manual&&(!Number.isFinite(time)||time<renderedAt))return;
  renderedAt=Number.isFinite(time)?time:Infinity;
  $('search-result-query').textContent=result.query?`查询：${result.query}`:'最近查询';
  $('search-result-time').textContent=`查询时间：${dateLabel(result.fetchedAt)||'服务未提供时间'}`;
  $('search-result-answer').textContent=result.error?`查询失败：${result.error}`:result.answer||'服务尚未返回回答。';
  $('search-sources').replaceChildren();
  for(const source of Array.isArray(result.sources)?result.sources:[]) {
    const card=document.createElement('div');card.className='connection-tests';
    const url=safeUrl(source.url),title=document.createElement(url?'a':'p');
    title.textContent=source.title||'来源';
    if(url) {title.href=url;title.target='_blank';title.rel='noopener noreferrer';}
    card.append(title);
    if(source.snippet) {const snippet=document.createElement('p');snippet.textContent=source.snippet;card.append(snippet);}
    if(source.publishedAt) {const published=document.createElement('p');published.className='hint';published.textContent=`来源时间：${dateLabel(source.publishedAt)||source.publishedAt}`;card.append(published);}
    $('search-sources').append(card);
  }
}
async function search(browser=false) {
  if(busy)return;
  const query=$('search-query').value.trim();
  if(!query||query.length>200||/[\u0000-\u001f\u007f-\u009f]/.test(query)) {
    $('search-message').textContent='请输入 1 到 200 个字符的关键词，不可包含控制字符。';return;
  }
  busy=true;$('search-answer').disabled=true;$('search-browser').disabled=true;
  $('search-message').textContent=browser?'正在请求 Edge 搜索…':'正在联网查询，请稍候…';
  try {
    const result=await json(browser?'/api/browser/search':'/api/search',{method:'POST',headers:{'Content-Type':'application/json','X-Desk-Client':'preview'},body:JSON.stringify({query})});
    if(browser)$('search-message').textContent=result.status||'已发送浏览器搜索请求。';
    else {
      render(result,true);
      $('search-message').textContent=result.error?`查询失败：${result.error}`:'查询已返回，回答和来源显示在右侧或下方。';
    }
  } catch(error) {$('search-message').textContent=`${browser?'浏览器搜索':'查询'}失败：${error.message}`;}
  finally {busy=false;$('search-answer').disabled=false;$('search-browser').disabled=false;}
}
async function poll() {
  try {
    const result=await json('/api/search/latest');
    if(result&&!busy)render(result);
    $('search-latest-status').textContent='最近查询每 5 秒同步；回答反映查询时的信息。';
  } catch(error) {$('search-latest-status').textContent=`最近查询同步失败：${error.message}`;}
  setTimeout(poll,5000);
}
function configMessage(enabled) {
  return enabled?'普通网页搜索已启用；账号仍需开启 Harness 搜索抵扣。':'普通网页搜索已关闭；A 股股价查询和 Edge 搜索仍可使用。';
}
async function loadConfig() {
  try {
    const config=await json('/api/search/config');
    if(typeof config?.enabled!=='boolean')throw Error('服务未返回有效的搜索设置。');
    $('search-enabled').checked=config.enabled;
    $('search-enabled').disabled=false;$('search-config-save').disabled=false;
    $('search-config-message').textContent=configMessage(config.enabled);
  } catch(error) {$('search-config-message').textContent=`搜索设置读取失败：${error.message} 请刷新页面重试。`;}
}
async function saveConfig() {
  if(savingConfig)return;
  savingConfig=true;
  const enabled=$('search-enabled').checked;
  $('search-enabled').disabled=true;$('search-config-save').disabled=true;
  $('search-config-message').textContent='正在保存搜索设置…';
  try {
    const config=await json('/api/search/config',{method:'POST',headers:{'Content-Type':'application/json','X-Desk-Client':'preview'},body:JSON.stringify({enabled})});
    if(typeof config?.enabled!=='boolean')throw Error('服务未确认搜索设置。');
    $('search-enabled').checked=config.enabled;
    $('search-config-message').textContent=`搜索设置已保存。${configMessage(config.enabled)}`;
  } catch(error) {$('search-config-message').textContent=`搜索设置保存失败：${error.message} 请重试或刷新确认。`;}
  finally {savingConfig=false;$('search-enabled').disabled=false;$('search-config-save').disabled=false;}
}
$('search-form').onsubmit=event=>{event.preventDefault();search();};
$('search-browser').onclick=()=>search(true);
$('search-enabled').onchange=()=>{$('search-config-message').textContent='设置尚未保存；勾选启用后，需保存以授权火山普通网页搜索。';};
$('search-config-form').onsubmit=event=>{event.preventDefault();saveConfig();};
loadConfig();poll();
