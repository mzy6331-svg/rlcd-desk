const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm');
const fs=require('node:fs');
const path=require('node:path');
const tick=()=>new Promise(r=>setImmediate(r));
function page() {
  const nodes=new Map(),calls=[];
  let profile={name:'桌面助手',customRole:false,introduction:'已保留的介绍',memoryEnabled:true};
  let items=[{id:42,title:'<img src=x onerror=alert(1)>',category:'音乐偏好',text:'已有记忆',keywords:'粤语',manual:true,updatedAt:'2026-09-25T00:00:00Z'}],failure=false;
  class Node {
    constructor(){this.value='';this.checked=false;this.hidden=false;this.children=[];this.options=[];this.attributes={};this.textContent='';}
    set innerHTML(_){throw Error('Untrusted content must not be interpreted as HTML');}
    append(...children){this.children.push(...children);}
    replaceChildren(...children){this.children=children;}
    setAttribute(k,v){this.attributes[k]=v;}
    querySelectorAll(){return [...nodes.values()];}
    reset(){for(const [id,node] of nodes)if(id.startsWith('memory-'))node.value='';}
    focus(){this.focused=true;}
    showModal(){this.open=true;}
    close(){this.open=false;}
  }
  function $(id){if(!nodes.has(id))nodes.set(id,new Node());return nodes.get(id);}
  $('memory-category').options=['称呼','个人偏好','音乐偏好','持续话题'].map(value=>({value}));
  const context={document:{getElementById:$,createElement:()=>new Node()},confirm:()=>true,console,
    fetch:async(url,init)=>{
      const body=init?.body?JSON.parse(init.body):undefined;calls.push({url,body});
      if(failure&&body!==undefined)return {ok:false,json:async()=>({error:'保存失败，请重试。'})};
      let result;
      if(url==='/api/agent/profile'){if(body)profile=body;result=body?{profile,status:'已保存'}:profile;}
      if(url==='/api/memory')result=items;
      if(url==='/api/memory/save'){const saved={...items.find(x=>x.id===body.id),...body,id:body.id??43};items=items.filter(x=>x.id!==saved.id).concat(saved);result={id:saved.id};}
      if(url==='/api/memory/delete'){items=items.filter(x=>x.id!==body.id);result={};}
      return {ok:true,json:async()=>structuredClone(result)};
    }};
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../src/Desk.Bridge/wwwroot/profile.js'),'utf8'),context);
  return {$,calls,get items(){return items;},get profile(){return profile;},fail(){failure=true;}};
}
test('cancel discards role draft without erasing the saved introduction',async()=>{
  const p=page();await tick();await p.$('profile-open').onclick();
  p.$('role-name').value='未保存名称';p.$('role-introduction').value='未保存介绍';p.$('profile-cancel').onclick();
  assert.equal(p.$('role-name').value,'桌面助手');assert.equal(p.$('role-introduction').value,'已保留的介绍');
  assert.equal(p.calls.filter(x=>x.body).length,0);
});
test('failed profile save preserves all edits and permits retry',async()=>{
  const p=page();await tick();p.fail();p.$('role-name').value='星星';p.$('role-custom').checked=true;p.$('role-introduction').value='说话自然。';p.$('profile-memory').checked=false;
  await p.$('profile-form').onsubmit({preventDefault(){}});
  assert.equal(p.$('role-name').value,'星星');assert.equal(p.$('profile-memory').checked,false);assert.equal(p.$('profile-save').disabled,false);
  assert.match(p.$('profile-message').textContent,/保存失败/);assert.equal(p.profile.name,'桌面助手');
});
test('memory cards render plain text, preserve keywords on edit, and delete only the selected item',async()=>{
  const p=page();await tick();
  const row=p.$('memory-list').children.find(x=>x.className==='memory-item');
  assert.equal(row.children[0].textContent,'<img src=x onerror=alert(1)>');
  row.children.at(-1).children[0].onclick();assert.equal(p.$('memory-keywords').value,'粤语');
  p.$('memory-title').value='音乐喜好';p.$('memory-text').value='更新后的记忆';
  await p.$('memory-form').onsubmit({preventDefault(){}});
  assert.equal(p.items.length,1);assert.equal(p.items[0].id,42);assert.equal(p.items[0].keywords,'粤语');assert.equal(p.items[0].title,'音乐喜好');
  await p.$('memory-list').children.find(x=>x.className==='memory-item').children.at(-1).children[1].onclick();
  assert.equal(p.items.length,0);assert.equal(p.$('memory-count').textContent,'0 条');
});
test('saving memory switch preserves the role and keyboard tabs expose the chosen panel',async()=>{
  const p=page();await tick();p.$('profile-memory').checked=false;
  p.$('role-tab').onkeydown({key:'ArrowRight',preventDefault(){}});
  assert.equal(p.$('role-panel').hidden,true);assert.equal(p.$('memory-panel').hidden,false);
  await p.$('profile-form').onsubmit({preventDefault(){}});
  assert.equal(p.profile.memoryEnabled,false);assert.equal(p.profile.introduction,'已保留的介绍');assert.equal(p.items.length,1);
});
