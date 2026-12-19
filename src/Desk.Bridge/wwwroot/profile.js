const $ = id => document.getElementById(id);
const element = (tag, text) => { const node = document.createElement(tag); if (text !== undefined) node.textContent = text; return node; };
let saved, busy = false, memoryBusy = false, memoryCount = 0, memoryLoaded = false;
async function request(url, body) {
  const response = await fetch(url, body === undefined ? {} : {method:'POST', headers:{'Content-Type':'application/json','X-Desk-Client':'preview'}, body:JSON.stringify(body)});
  if (!response.ok) { let error; try { error = await response.json(); } catch {} throw Error(error?.error || '操作失败，请重试。'); }
  return response;
}
function roleState() {
  $('role-introduction').disabled = !$('role-custom').checked;
  $('role-introduction').required = $('role-custom').checked;
  $('role-count').textContent = $('role-introduction').value.length;
}
function summary() {
  if (!saved) return;
  $('profile-name').textContent = saved.name;
  $('profile-heading').textContent = saved.name + ' · 配置';
  $('profile-summary').textContent = `${saved.customRole ? '自定义角色' : '默认中文助手'} · ${saved.memoryEnabled ? '长期记忆已开启' : '长期记忆已暂停'}${memoryLoaded ? ` · ${memoryCount} 条记忆` : ''}`;
}
function apply(profile) {
  saved = profile;
  $('role-name').value = profile.name;
  $('role-custom').checked = profile.customRole;
  $('role-introduction').value = profile.introduction;
  $('profile-memory').checked = profile.memoryEnabled;
  roleState(); summary();
}
function tab(name, focus = false) {
  for (const id of ['role', 'memory']) {
    const active = id === name;
    $(id + '-panel').hidden = !active;
    $(id + '-tab').setAttribute('aria-selected', String(active));
    $(id + '-tab').tabIndex = active ? 0 : -1;
  }
  if (focus) $(name + '-tab').focus();
}
for (const name of ['role', 'memory']) {
  $(name + '-tab').onclick = () => tab(name);
  $(name + '-tab').onkeydown = e => {
    if (!['ArrowLeft','ArrowRight','Home','End'].includes(e.key)) return;
    e.preventDefault(); tab(e.key === 'Home' ? 'role' : e.key === 'End' ? 'memory' : name === 'role' ? 'memory' : 'role', true);
  };
}
async function loadProfile() {
  $('profile-save').disabled = true;
  try { apply(await (await request('/api/agent/profile')).json()); $('profile-message').textContent = '保存后从下一次对话生效。'; $('profile-save').disabled = false; }
  catch (e) { $('profile-message').textContent = e.message; }
}
$('profile-open').onclick = async () => {
  $('profile-dialog').showModal(); tab('role');
  await Promise.all([loadProfile(), memories()]);
};
function close() { if (busy || memoryBusy) return; if (saved) apply(saved); resetMemory(); $('profile-dialog').close(); }
$('profile-close').onclick = close;
$('profile-cancel').onclick = close;
$('profile-dialog').oncancel = e => { e.preventDefault(); close(); };
$('profile-form').oninput = () => { roleState(); $('profile-message').textContent = '有未保存修改。'; };
$('profile-memory').onchange = () => { $('profile-message').textContent = '记忆开关尚未保存。'; };
$('profile-form').onsubmit = async e => {
  e.preventDefault(); if (busy || memoryBusy || !saved) return;
  busy = true; $('profile-save').disabled = true;
  // Keep the visible draft stable until saving completes.
  const fields = ['role-name','role-custom','role-introduction','profile-memory'];
  const profile = {name:$('role-name').value, customRole:$('role-custom').checked, introduction:$('role-introduction').value, memoryEnabled:$('profile-memory').checked};
  for (const id of fields) $(id).disabled = true;
  try { const result = await (await request('/api/agent/profile', profile)).json(); apply(result.profile); $('profile-message').textContent = result.status; }
  catch (error) { $('profile-message').textContent = error.message; }
  finally { busy = false; $('profile-save').disabled = false; for (const id of fields) $(id).disabled = false; roleState(); }
};
// A hidden invalid role input must be brought into view when saving from the memory tab.
for (const id of ['role-name','role-introduction']) $(id).oninvalid = () => tab('role');
function resetMemory() { $('memory-form').reset(); $('memory-id').value = ''; $('memory-form').hidden = true; }
function editMemory(item) {
  if (memoryBusy || busy) return;
  $('memory-form').hidden = false;
  $('memory-edit-heading').textContent = item ? '编辑记忆' : '新增记忆';
  $('memory-id').value = item?.id ?? '';
  $('memory-title').value = item?.title ?? '';
  const category = item?.category ?? '个人偏好';
  // Preserve custom categories from older versions instead of silently changing them.
  if (![...$('memory-category').options].some(o => o.value === category)) $('memory-category').append(element('option', category));
  $('memory-category').value = category;
  $('memory-text').value = item?.text ?? '';
  $('memory-keywords').value = item?.keywords ?? '';
  $('memory-title').focus();
}
async function memories() {
  try {
    const items = await (await request('/api/memory')).json();
    memoryCount = items.length; memoryLoaded = true; $('memory-count').textContent = `${items.length} 条`; summary();
    $('memory-list').replaceChildren();
    if (!items.length) { const empty = element('p', '还没有记忆。点击“新增记忆”，或者在对话中说“记住……”'); empty.className = 'memory-empty'; $('memory-list').append(empty); }
    for (const group of ['用户画像', '情境记忆']) {
      const rows = items.filter(item => (['称呼','个人偏好'].includes(item.category) ? '用户画像' : '情境记忆') === group);
      if (!rows.length) continue;
      $('memory-list').append(element('h3', group));
      for (const item of rows) {
        const row = element('article'); row.className = 'memory-item';
        row.append(element('h4', item.title || item.category), element('p', item.text), element('small', `${item.category} · ${item.manual ? '手动保存' : '自动整理'} · ${new Date(item.updatedAt).toLocaleString()}`));
        const actions = element('div'); actions.className = 'actions';
        const edit = element('button', '编辑'); edit.className = 'secondary'; edit.type = 'button'; edit.setAttribute('aria-label', `编辑记忆：${item.title || item.category}`); edit.onclick = () => editMemory(item);
        const remove = element('button', '删除'); remove.className = 'secondary'; remove.type = 'button'; remove.setAttribute('aria-label', `删除记忆：${item.title || item.category}`);
        remove.onclick = () => mutateMemory(async () => { await request('/api/memory/delete', {id:item.id}); if (String(item.id) === $('memory-id').value) resetMemory(); $('memory-message').textContent = '已删除这条记忆。'; });
        actions.append(edit, remove); row.append(actions); $('memory-list').append(row);
      }
    }
  } catch (e) { $('memory-message').textContent = e.message; }
}
async function mutateMemory(action) {
  if (memoryBusy || busy) return;
  memoryBusy = true; const controls = [...$('memory-panel').querySelectorAll('button,input,select,textarea')];
  for (const control of controls) control.disabled = true;
  try { await action(); await memories(); }
  catch (e) { $('memory-message').textContent = e.message; }
  finally { memoryBusy = false; for (const control of controls) control.disabled = false; $('profile-memory').disabled = busy; }
}
$('memory-new').onclick = () => editMemory();
$('memory-reset').onclick = resetMemory;
$('memory-refresh').onclick = memories;
$('memory-form').onsubmit = e => {
  e.preventDefault();
  const input = {id:$('memory-id').value ? Number($('memory-id').value) : null, title:$('memory-title').value, category:$('memory-category').value, text:$('memory-text').value, keywords:$('memory-keywords').value};
  return mutateMemory(async () => { await request('/api/memory/save', input); resetMemory(); $('memory-message').textContent = '记忆条目已保存，下次对话可使用。'; });
};
$('memory-clear').onclick = () => { if (confirm('清空全部长期记忆？聊天文字记录将保留。')) return mutateMemory(async () => { await request('/api/memory/delete', {all:true}); resetMemory(); $('memory-message').textContent = '已清空长期记忆。'; }); };
async function history() {
  try {
    const rows = await (await request('/api/history')).json(); $('history-list').replaceChildren();
    for (const row of rows) { const node = element('article'); node.className = 'memory-item'; node.append(element('small', new Date(row.createdAt).toLocaleString()), element('p', '你：' + row.question), element('p', '助手：' + row.answer)); $('history-list').append(node); }
    if (!rows.length) $('history-list').append(element('p', '暂无聊天记录。'));
  } catch (e) { $('memory-message').textContent = e.message; }
}
$('history-refresh').onclick = history;
$('history-clear').onclick = () => { if (confirm('清空聊天文字记录？已保存的长期记忆将保留。')) return mutateMemory(async () => { await request('/api/history/clear', {}); await history(); }); };
loadProfile(); memories();
