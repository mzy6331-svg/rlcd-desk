const panel=document.getElementById('voice-diagnostics');
const button=document.getElementById('voice-diagnostics-refresh');
const items=document.getElementById('voice-diagnostics-items');
const clock=new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'});
async function load() {
  button.disabled=true;
  try {
    const response=await fetch('/api/diagnostics/voice');
    if(!response.ok)throw Error();
    const rows=await response.json();
    items.textContent=rows.length?rows.map(row=>`${clock.format(new Date(row.time))} · ${row.stage}\n${row.message}\n模型：${row.model} · 音色：${row.speaker}`).join('\n\n'):'暂无错误记录。';
  } catch {items.textContent='错误记录读取失败，请稍后刷新。';}
  finally {button.disabled=false;}
}
panel.ontoggle=()=>{if(panel.open)load();};
button.onclick=load;
