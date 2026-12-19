const {test}=require('node:test');
const assert=require('node:assert/strict');
const http=require('node:http');
const fs=require('node:fs');
const path=require('node:path');
const {chromium}=require('playwright');
const root=path.resolve(__dirname,'..');

test('local assistant UI preserves cloud configuration and tests only local services',{timeout:45000},async()=>{
  // Serve only the configuration module; all service calls are mocked.
  const assets=new Map([['/','index.html'],['/style.css','style.css'],['/agent.css','agent.css'],['/settings.js','settings.js']]);
  const server=http.createServer((request,response)=>{
    const name=assets.get(new URL(request.url,'http://127.0.0.1').pathname);
    response.setHeader('Content-Type',name?.endsWith('.css')?'text/css':name?.endsWith('.html')?'text/html':'text/javascript');
    response.end(name?fs.readFileSync(path.join(root,'src/Desk.Bridge/wwwroot',name)):'');
  });
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const base=`http://127.0.0.1:${server.address().port}`;
  let browser;
  try {
    browser=await chromium.launch({channel:'msedge',headless:true});
    const page=await browser.newPage({viewport:{width:1280,height:1100}}),errors=[],saved=[],tested=[];
    page.on('pageerror',error=>errors.push(error.message));
    await page.addInitScript(()=>{HTMLMediaElement.prototype.play=async()=>{};HTMLMediaElement.prototype.pause=()=>{};});
    const config={configured:true,chatMode:'doubao',chatModel:'original-model',shared:{baseUrl:'http://127.0.0.1:8317/v1',hasApiKey:true},
      asr:{useShared:true,model:'original-asr',voice:'alloy',connection:{baseUrl:'https://example.com/v1',hasApiKey:false}},
      tts:{useShared:true,model:'original-tts',voice:'original-voice',connection:{baseUrl:'https://example.com/v1',hasApiKey:false}}};
    let statusReads=0,statusFail=false,saveFail=false;
    const localStatus={modelReady:true,asrReady:false,ttsReady:true,model:'Qwen3.5 9B',voice:'Microsoft Huihui Desktop'};
    await page.route('**/api/**',async route=>{
      const request=route.request(),pathname=new URL(request.url()).pathname;
      if(pathname==='/api/frame.png')return route.fulfill({contentType:'image/png',body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aM14AAAAASUVORK5CYII=','base64')});
      if(pathname==='/api/assistant/config'&&request.method()==='GET')return route.fulfill({json:config});
      if(pathname==='/api/local/status') {
        assert.equal(request.method(),'GET');statusReads++;
        return route.fulfill(statusFail?{status:503,json:{error:'尚未运行'}}:{json:localStatus});
      }
      assert.equal(request.method(),'POST');assert.equal(request.headers()['x-desk-client'],'preview');
      if(pathname==='/api/assistant/config') {
        const body=request.postDataJSON();saved.push(body);
        assert.deepEqual(body,{chatMode:'local'},'Local mode must not transmit old API secrets, endpoints or models.');
        if(saveFail)return route.fulfill({status:503,json:{error:'暂时无法保存'}});
        config.chatMode='local';return route.fulfill({json:{status:'本地模式已保存。',config}});
      }
      const kind=pathname.split('/').pop();assert.ok(['chat','asr','tts'].includes(kind));
      assert.equal(pathname,'/api/assistant/test/'+kind);tested.push(kind);
      if(kind==='tts') {
        const wav=Buffer.alloc(48);wav.write('RIFF');wav.writeUInt32LE(40,4);wav.write('WAVEfmt ',8);wav.writeUInt32LE(16,16);wav.writeUInt16LE(1,20);wav.writeUInt16LE(1,22);wav.writeUInt32LE(24000,24);wav.writeUInt32LE(48000,28);wav.writeUInt16LE(2,32);wav.writeUInt16LE(16,34);wav.write('data',36);wav.writeUInt32LE(4,40);
        return route.fulfill({contentType:'audio/wav',body:wav});
      }
      return route.fulfill({json:{status:`本地${kind==='chat'?'聊天':'识别'}测试通过。`}});
    });
    await page.goto(base+'/#assistant-settings');
    await page.waitForFunction(()=>document.getElementById('config-state').textContent.includes('已保存'));
    assert.equal(statusReads,0,'Cloud modes should not probe local services.');
    await page.locator('#chat-mode').selectOption('openai');
    assert.equal(await page.locator('#shared-fields').isVisible(),true);
    await page.locator('#shared-key').fill('unsaved-old-key');
    await page.locator('#chat-mode').selectOption('local');
    await page.waitForFunction(()=>document.getElementById('local-status').textContent.includes('Microsoft Huihui Desktop'));
    assert.ok(statusReads>0);
    for(const id of ['chat-model','chat-model-label','shared-fields','asr-fields','tts-fields'])assert.equal(await page.locator('#'+id).isVisible(),false);
    assert.match(await page.locator('#local-status').innerText(),/SenseVoice · 未就绪/);
    assert.match(await page.locator('#mode-hint').innerText(),/不使用豆包凭据/);
    assert.match(await page.locator('#test-hint').innerText(),/不调用云服务/);
    assert.equal(await page.locator('#profile-open').isVisible(),true);
    // The cloud provider module may mark this row hidden for its realtime mode.
    // Local conversation keeps the switch available regardless of that cloud choice.
    await page.evaluate(()=>document.getElementById('agent-continuous-row').hidden=true);
    for(const id of ['agent-wake','agent-continuous','agent-memory'])assert.equal(await page.locator('#'+id).isVisible(),true);
    for(const id of ['agent-test-text','agent-test-asr','agent-test-voice','agent-activate'])assert.equal(await page.locator('#'+id).isVisible(),false);
    assert.equal(await page.locator('#local-cloud-note').isVisible(),true);
    for(const id of ['test-chat','test-asr','test-tts'])assert.equal(await page.locator('#'+id).isVisible(),true);
    await page.locator('#test-chat').click();assert.match(await page.locator('#test-message').innerText(),/先保存/);assert.deepEqual(tested,[]);
    saveFail=true;await page.locator('#save-config').click();await page.waitForFunction(()=>document.getElementById('config-message').textContent==='暂时无法保存');
    assert.equal(config.chatMode,'doubao');assert.equal(await page.locator('#chat-mode').inputValue(),'local');
    saveFail=false;await page.locator('#save-config').click();await page.waitForFunction(()=>document.getElementById('config-message').textContent==='本地模式已保存。');
    assert.equal(saved.length,2);assert.equal(config.shared.hasApiKey,true);assert.equal(config.shared.baseUrl,'http://127.0.0.1:8317/v1');
    for(const kind of ['chat','asr','tts']) {
      await page.locator('#test-'+kind).click();
      await page.waitForFunction(()=>!document.getElementById('test-chat').disabled);
    }
    assert.deepEqual(tested,['chat','asr','tts']);assert.equal(await page.locator('#test-audio').isVisible(),true);
    statusFail=true;await page.locator('#local-refresh').click();await page.waitForFunction(()=>document.getElementById('local-status').textContent.includes('读取失败'));
    assert.doesNotMatch(await page.locator('#local-status').innerText(),/已就绪/);
    statusFail=false;localStatus.asrReady=true;await page.locator('#local-refresh').click();await page.waitForFunction(()=>document.getElementById('local-status').textContent.includes('SenseVoice · 已就绪'));
    await page.locator('#assistant-settings').screenshot({path:path.join(root,'.local/local-assistant-desktop.png')});
    await page.locator('#chat-mode').selectOption('openai');assert.equal(await page.locator('#local-settings').isVisible(),false);assert.equal(await page.locator('#shared-fields').isVisible(),true);
    assert.equal(await page.locator('#shared-url').inputValue(),'http://127.0.0.1:8317/v1');assert.equal(await page.locator('#tts-voice').inputValue(),'original-voice');
    assert.equal(await page.locator('#agent-test-text').isVisible(),true);
    await page.locator('#chat-mode').selectOption('local');await page.locator('#reload-config').click();await page.waitForFunction(()=>document.getElementById('config-state').textContent==='已保存 · 可测试');
    await page.setViewportSize({width:390,height:844});await page.locator('#assistant-settings').scrollIntoViewIfNeeded();
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);
    await page.locator('#assistant-settings').screenshot({path:path.join(root,'.local/local-assistant-mobile.png')});
    assert.deepEqual(errors,[]);
  } finally {await browser?.close();server.closeAllConnections();await new Promise(resolve=>server.close(resolve));}
});
