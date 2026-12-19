const {test}=require('node:test');
const assert=require('node:assert/strict');
const http=require('node:http');
const fs=require('node:fs');
const path=require('node:path');
const {chromium}=require('playwright');
const root=path.resolve(__dirname,'..');

test('search UI keeps drafts, encodes JSON requests and shows safe, fresh sources',{timeout:60000},async()=>{
  // Every service call is intercepted. Other UI modules are empty in this fixture.
  const assets=new Map([['/','index.html'],['/style.css','style.css'],['/agent.css','agent.css'],['/search.js','search.js']]);
  const server=http.createServer((request,response)=>{
    const name=assets.get(new URL(request.url,'http://127.0.0.1').pathname);
    if(name) {
      response.setHeader('Content-Type',name.endsWith('.js')?'text/javascript':name.endsWith('.css')?'text/css':'text/html');
      response.end(fs.readFileSync(path.join(root,'src/Desk.Bridge/wwwroot',name)));
    } else {response.setHeader('Content-Type','text/javascript');response.end('');}
  });
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const base=`http://127.0.0.1:${server.address().port}`;
  let browser;
  try {
    browser=await chromium.launch({channel:'msedge',headless:true});
    const page=await browser.newPage({viewport:{width:1280,height:1000}}),errors=[],requests=[];
    page.on('pageerror',error=>errors.push(error.message));
    let latest=null,latestReads=0,failQuery=false,failBrowser=false,configEnabled=false,configReads=0,failConfig=false;
    const configWrites=[];
    const result={query:'C#  ESP32-S3 & 网易云',answer:'已找到两项相关资料。',fetchedAt:'2026-10-02T03:04:05Z',sources:[
      {title:'官方资料 <img src=x onerror="window.injected=1">',url:'https://example.com/docs?q=a&b=c',snippet:'<script>window.injected=1</script>这是普通文本。',publishedAt:'2026-10-01T02:00:00Z'},
      {title:'另一个来源',url:'http://example.org/article',snippet:'相关摘要'},
      {title:'不可执行来源',url:'javascript:window.injected=1',snippet:'地址不会生成链接'},
      {title:'包含凭据的地址',url:'https://user:password@example.com/private'},
      {title:'相对地址',url:'/local-path'}
    ]};
    await page.route('**/api/**',async route=>{
      const request=route.request(),pathname=new URL(request.url()).pathname;
      if(pathname==='/api/search/latest') {latestReads++;return route.fulfill({json:latest});}
      if(pathname==='/api/search/config'&&request.method()==='GET') {configReads++;return route.fulfill({json:{enabled:configEnabled}});}
      if(pathname==='/api/frame.png')return route.fulfill({contentType:'image/png',body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aM14AAAAASUVORK5CYII=','base64')});
      assert.ok(pathname==='/api/search'||pathname==='/api/browser/search'||pathname==='/api/search/config');
      assert.equal(request.method(),'POST');
      assert.equal(request.headers()['x-desk-client'],'preview');
      assert.equal(request.headers()['content-type'],'application/json');
      const body=request.postDataJSON();
      if(pathname==='/api/search/config') {
        assert.equal(typeof body.enabled,'boolean');configWrites.push(body);
        if(failConfig)return route.fulfill({status:503,json:{error:'暂时无法保存设置。'}});
        configEnabled=body.enabled;return route.fulfill({json:{enabled:configEnabled}});
      }
      requests.push({pathname,...body});
      if(pathname==='/api/search')return route.fulfill(failQuery?{status:403,json:{error:'尚未开启搜索抵扣，请到 Harness 设置开启。'}}:{json:{...result,query:body.query}});
      return route.fulfill(failBrowser?{status:502,json:{error:'无法打开 Edge，请检查安装。'}}:{json:{status:'已发送在 Edge 浏览器搜索的请求。'}});
    });
    await page.goto(base+'/#search-settings');
    await page.waitForFunction(()=>document.getElementById('search-latest-status').textContent.includes('每 5 秒'));
    await page.waitForFunction(()=>document.getElementById('search-config-message').textContent.includes('已关闭'));
    assert.equal(configReads,1);assert.deepEqual(configWrites,[],'Loading configuration must not write or enable service.');
    assert.equal(await page.locator('#search-enabled').isChecked(),false);
    assert.equal(await page.locator('#search-answer').isDisabled(),false,'Public stock lookup remains available while ordinary search is off.');
    failConfig=true;
    await page.locator('#search-enabled').check();await page.locator('#search-config-save').click();
    await page.waitForFunction(()=>document.getElementById('search-config-message').textContent.includes('保存失败'));
    assert.doesNotMatch(await page.locator('#search-config-message').innerText(),/已保存/);
    assert.equal(configEnabled,false);assert.equal(await page.locator('#search-config-save').isDisabled(),false);
    assert.equal(requests.length,0,'Saving consent must never start a search.');
    failConfig=false;await page.locator('#search-config-save').click();
    await page.waitForFunction(()=>document.getElementById('search-config-message').textContent.includes('搜索设置已保存'));
    assert.deepEqual(configWrites,[{enabled:true},{enabled:true}]);assert.equal(configEnabled,true);
    assert.equal(requests.length,0);assert.equal(await page.locator('#search-enabled').isChecked(),true);
    assert.match(await page.locator('#search-config-form').innerText(),/https:\/\/open\.feedcoopapi\.com\/search_api\/web_search/);
    assert.equal(await page.locator('#search-heading').innerText(),'搜索与查询');
    assert.equal(await page.locator('#search-result-query').innerText(),'尚未查询');
    assert.ok(latestReads>=1);
    assert.equal(await page.locator('#desktop-settings + #search-settings').count(),1,'Search follows desktop information.');
    await page.locator('#search-answer').click();
    assert.match(await page.locator('#search-message').innerText(),/请输入 1 到 200/);
    assert.equal(requests.length,0);
    await page.locator('#search-query').evaluate(input=>input.value='a'.repeat(201));
    await page.locator('#search-browser').click();assert.equal(requests.length,0);
    const draft='  C#  ESP32-S3 & 网易云  ';
    await page.locator('#search-query').fill(draft);
    await page.locator('#search-answer').click();
    await page.waitForFunction(()=>document.getElementById('search-result-answer').textContent==='已找到两项相关资料。');
    assert.deepEqual(requests,[{pathname:'/api/search',query:'C#  ESP32-S3 & 网易云'}]);
    assert.equal(await page.locator('#search-query').inputValue(),draft,'Successful lookup must keep the draft.');
    assert.equal(await page.locator('#search-result-query').innerText(),'查询：C#  ESP32-S3 & 网易云');
    assert.match(await page.locator('#search-result-time').innerText(),/2026\/10\/02 11:04:05.*北京时间/);
    assert.equal(await page.locator('#search-sources a').count(),2,'Only HTTP(S) links without credentials are clickable.');
    assert.equal(await page.locator('#search-sources img, #search-sources script').count(),0,'Source HTML must stay text.');
    assert.equal(await page.evaluate(()=>window.injected),undefined);
    assert.match(await page.locator('#search-sources').innerText(),/<script>window.injected=1<\/script>/);
    for(const link of await page.locator('#search-sources a').all()) {
      assert.equal(await link.getAttribute('target'),'_blank');
      assert.equal(await link.getAttribute('rel'),'noopener noreferrer');
    }
    latest={...result,query:'旧的语音问题',answer:'旧回答',fetchedAt:'2026-10-02T03:04:04Z'};
    const beforeReads=latestReads;
    await page.waitForFunction(()=>document.getElementById('search-latest-status').textContent.includes('每 5 秒'));
    await page.waitForTimeout(5200);assert.ok(latestReads>beforeReads);
    assert.equal(await page.locator('#search-result-answer').innerText(),'已找到两项相关资料。','Older polled results must not overwrite manual results.');
    latest={...result,query:'今天贵州茅台的股价',answer:'这是后续语音查询的回答。',fetchedAt:'2026-10-02T03:04:06Z',sources:[]};
    await page.waitForFunction(()=>document.getElementById('search-result-answer').textContent==='这是后续语音查询的回答。',null,{timeout:10000});
    assert.equal(await page.locator('#search-result-query').innerText(),'查询：今天贵州茅台的股价');
    assert.equal(await page.locator('#search-query').inputValue(),draft,'Voice query results must not change the typed draft.');
    failQuery=true;
    await page.locator('#search-answer').click();
    await page.waitForFunction(()=>document.getElementById('search-message').textContent.includes('尚未开启搜索抵扣'));
    assert.match(await page.locator('#search-message').innerText(),/^查询失败/);
    assert.equal(await page.locator('#search-query').inputValue(),draft);
    assert.equal(await page.locator('#search-answer').isDisabled(),false);assert.equal(await page.locator('#search-browser').isDisabled(),false);
    await page.locator('#search-browser').click();
    await page.waitForFunction(()=>document.getElementById('search-message').textContent==='已发送在 Edge 浏览器搜索的请求。');
    assert.deepEqual(requests.at(-1),{pathname:'/api/browser/search',query:'C#  ESP32-S3 & 网易云'});
    assert.equal(await page.locator('#search-query').inputValue(),draft);
    failBrowser=true;
    await page.locator('#search-browser').click();
    await page.waitForFunction(()=>document.getElementById('search-message').textContent.startsWith('浏览器搜索失败'));
    assert.match(await page.locator('#search-message').innerText(),/无法打开 Edge/);
    assert.equal(await page.locator('#search-query').inputValue(),draft);
    const control=page.locator('#search-settings a[href="https://ark.volcengine.com/region:cn-beijing/subscription/agent-plan"]');
    assert.equal(await control.count(),1);assert.equal(await control.getAttribute('rel'),'noopener noreferrer');
    await page.locator('#search-settings').screenshot({path:path.join(root,'.local/search-ui-desktop.png')});
    await page.setViewportSize({width:390,height:844});await page.locator('#search-settings').scrollIntoViewIfNeeded();
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true,'Search card must fit the mobile viewport.');
    await page.locator('#search-settings').screenshot({path:path.join(root,'.local/search-ui-mobile.png')});
    assert.deepEqual(errors,[]);
  } finally {await browser?.close();await new Promise(resolve=>server.close(resolve));}
});
