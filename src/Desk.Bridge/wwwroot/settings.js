const $ = id => document.getElementById(id);
let dirty = false, audioUrl, previousMode, localStatusVersion=0;
function sections() {
  const local = $('chat-mode').value === 'local';
  const doubao = $('chat-mode').value === 'doubao';
  const realtime = ['codex-realtime','doubao'].includes($('chat-mode').value);
  const managed = realtime || local;
  document.documentElement.classList.toggle('local-assistant-mode',local);
  $('local-settings').hidden = !local;
  $('local-cloud-note').hidden = !local;
  $('chat-model').disabled = $('chat-mode').value !== 'openai';
  $('chat-model').hidden = managed; $('chat-model-label').hidden = managed;
  $('chat-model').required = !$('chat-model').disabled;
  for (const role of ['shared', 'asr', 'tts']) {
    $(role + '-fields').hidden = managed;
    $(role + '-fields').disabled = managed;
  }
  $('mode-hint').textContent = local ? '聊天、语音识别和朗读在这台电脑上完成，不使用豆包凭据；继续使用小豆包的角色、记忆、唤醒和电脑控制。电脑需保持运行。'
    : doubao ? '使用下方豆包配置，连接语音识别、对话和语音合成；方舟模型负责控制和记忆。'
    : realtime
    ? '使用已保存的原生 ChatGPT 登录，语音识别和回答由实时语音服务完成，无需填写 API Key。录音发送至 OpenAI/ChatGPT，声音由 AI 合成。此模式为实验功能，每次按键开始一轮独立对话。'
    : 'API 模式使用你填写的密钥；Codex 模式使用电脑现有登录，识别和朗读仍需下方语音接口。';
  $('test-heading').textContent = local ? '本地服务分项测试' : realtime ? '实时语音连接测试' : '分项连接测试';
  $('test-hint').textContent = local ? '先保存再测试。以下测试仅使用电脑上的聊天模型、识别和离线朗读，不调用云服务。朗读在网页试听，开发板仍可按住 KEY 或喊“小豆包”。' : realtime ? '先保存，再测试语音连接。此按钮在网页试听；开发板请按住实体 KEY 说话，松开即发送，等待回答。' : '先保存再测试。测试会调用配置的服务，可能计费；仅支持文字的接口不能完成语音对话。';
  $('test-chat').hidden = realtime; $('test-asr').hidden = realtime;
  $('test-tts').textContent = realtime ? '测试 ChatGPT 语音连接' : '测试朗读';
  $('test-tts').hidden = doubao;
  if(doubao)$('test-hint').textContent='请使用下方“豆包连接与唤醒”中的测试按钮。';
  if(local && previousMode !== 'local')refreshLocalStatus();
  previousMode = $('chat-mode').value;
  for (const role of ['asr', 'tts']) {
    const shared = $(role + '-shared').checked;
    $(role + '-custom').hidden = shared;
    $(role + '-url').disabled = shared; $(role + '-url').required = !shared;
    $(role + '-key').disabled = shared; $(role + '-clear').disabled = shared;
  }
}
async function refreshLocalStatus() {
  const version=++localStatusVersion;
  $('local-refresh').disabled=true;
  $('local-status').textContent='正在检查本地模型、识别和离线朗读…';
  try {
    const response=await fetch('/api/local/status');
    if(!response.ok)throw Error();
    const status=await response.json();
    if(version!==localStatusVersion)return;
    const state=value=>value===true?'已就绪':'未就绪';
    $('local-status').textContent=`聊天模型：${status.model||'Qwen3.5 9B'} · ${state(status.modelReady)}\n语音识别：本地 SenseVoice · ${state(status.asrReady)}\n离线朗读：${status.voice||'Windows 中文音色'} · ${state(status.ttsReady)}`;
  } catch {
    if(version===localStatusVersion)$('local-status').textContent='本地服务状态读取失败，请确认电脑助手与本地服务正在运行后刷新。';
  } finally {if(version===localStatusVersion)$('local-refresh').disabled=false;}
}
$('local-refresh').onclick=refreshLocalStatus;
function apply(config) {
  $('chat-mode').value = config.chatMode;
  $('chat-model').value = config.chatModel;
  function connection(role, value) {
    $(role + '-url').value = value.baseUrl;
    $(role + '-key').value = '';
    $(role + '-key-state').textContent = value.hasApiKey ? '已保存，留空不变' : '未保存';
    $(role + '-clear').checked = false;
  }
  connection('shared', config.shared);
  for (const role of ['asr', 'tts']) {
    const audio = config[role]; $(role + '-shared').checked = audio.useShared;
    $(role + '-model').value = audio.model; connection(role, audio.connection);
  }
  $('tts-voice').value = config.tts.voice;
  $('config-state').textContent = config.configured ? '已保存 · 可测试' : '尚未配置';
  dirty = false; sections();
}
async function load() {
  try {
    const response = await fetch('/api/assistant/config'); if (!response.ok) throw Error('读取配置失败');
    apply(await response.json()); $('config-message').textContent = ''; $('test-message').textContent = '';
    $('test-audio').pause(); $('test-audio').hidden = true;
    if (audioUrl) { URL.revokeObjectURL(audioUrl); audioUrl = null; }
  } catch { $('config-message').textContent = '无法读取配置，请确认电脑助手正在运行。'; }
}
function input() {
  if($('chat-mode').value==='local')return {chatMode:'local'};
  const connection = role => ({baseUrl: $(role + '-url').value.trim(), apiKey: $(role + '-key').value.trim(), clearApiKey: $(role + '-clear').checked});
  const audio = role => ({useShared: $(role + '-shared').checked, model: $(role + '-model').value.trim(), connection: connection(role), voice: role === 'tts' ? $('tts-voice').value.trim() : 'alloy'});
  return {chatMode: $('chat-mode').value, chatModel: $('chat-model').value.trim(), shared: connection('shared'), asr: audio('asr'), tts: audio('tts')};
}
$('assistant-form').addEventListener('input', () => { dirty = true; $('config-state').textContent = '有未保存修改'; sections(); });
$('assistant-form').addEventListener('change', sections);
$('assistant-form').onsubmit = async event => {
  event.preventDefault(); $('save-config').disabled = true;
  try {
    const response = await fetch('/api/assistant/config', {method:'POST', headers:{'Content-Type':'application/json','X-Desk-Client':'preview'}, body:JSON.stringify(input())});
    const result = await response.json();
    if (!response.ok) { $('config-message').textContent = result.error ?? '保存失败'; return; }
    apply(result.config); $('config-message').textContent = result.status;
    $('test-message').textContent = '配置已更新，请重新测试。';
    $('test-audio').pause(); $('test-audio').hidden = true;
    if (audioUrl) { URL.revokeObjectURL(audioUrl); audioUrl = null; }
  } catch { $('config-message').textContent = '保存失败，请检查电脑助手连接。'; }
  finally { $('save-config').disabled = false; }
};
$('reload-config').onclick = load;
for (const kind of ['chat','asr','tts']) $("test-" + kind).onclick = async () => {
  if (dirty) { $('test-message').textContent = '请先保存修改，再测试当前配置。'; return; }
  for (const button of ['test-chat','test-asr','test-tts']) $(button).disabled = true;
  $('test-message').textContent = '正在测试，请稍候…';
  try {
    const response = await fetch('/api/assistant/test/' + kind, {method:'POST', headers:{'X-Desk-Client':'preview'}});
    if (!response.ok) { const result = await response.json(); $('test-message').textContent = result.error ?? '测试失败'; return; }
    if (kind === 'tts') {
      if (audioUrl) URL.revokeObjectURL(audioUrl);
      audioUrl = URL.createObjectURL(await response.blob());
      $('test-audio').src = audioUrl; $('test-audio').hidden = false;
      $('test-message').textContent = '朗读接口已返回音频；请试听声音是否正常。';
      try { await $('test-audio').play(); } catch { /* The player remains available if autoplay is blocked. */ }
    } else {
      const result = await response.json(); $('test-message').textContent = result.status + (result.answer ? ' ' + result.answer : '');
    }
  } catch { $('test-message').textContent = '测试请求失败，请检查电脑助手连接。'; }
  finally { for (const button of ['test-chat','test-asr','test-tts']) $(button).disabled = false; }
};
load();
