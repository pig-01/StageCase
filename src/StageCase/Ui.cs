namespace StageCase;

public static class Ui
{
    public const string Html = """
<!DOCTYPE html>
<html lang="zh-Hant"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>StageCase — Playwright 測試案例管理系統</title>
<style>
*{box-sizing:border-box}body{margin:0;font-family:"Microsoft JhengHei","Noto Sans TC",system-ui,sans-serif;background:#f4f6f8;color:#1c2733}
header{background:#123c5e;color:#fff;padding:14px 22px;display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px}
header h1{font-size:19px;margin:0}.badge{font-size:12px;background:#ffffff2a;padding:4px 10px;border-radius:99px}
nav{display:flex;gap:6px;padding:12px 22px 0;flex-wrap:wrap}
nav button{border:1px solid #cbd6e2;background:#fff;padding:8px 16px;border-radius:8px 8px 0 0;cursor:pointer;font-size:15px}
nav button.on{background:#123c5e;color:#fff;border-color:#123c5e}
main{padding:18px 22px 40px;max-width:1180px;margin:auto}
.card{background:#fff;border:1px solid #dde5ee;border-radius:12px;padding:16px;margin-bottom:14px}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:12px}
.stat{font-size:34px;font-weight:700}.lbl{color:#5a6b7d;font-size:14px}
button.btn{background:#1668b4;color:#fff;border:0;padding:8px 16px;border-radius:8px;cursor:pointer;font-size:14px}
button.ghost{background:#fff;color:#1668b4;border:1px solid #1668b4;padding:7px 14px;border-radius:8px;cursor:pointer}
button.danger{background:#fff;color:#c0392b;border:1px solid #c0392b;padding:7px 14px;border-radius:8px;cursor:pointer}
input,select,textarea{width:100%;padding:8px 10px;border:1px solid #cbd6e2;border-radius:8px;font:inherit;margin:4px 0 12px}
textarea{font-family:Consolas,monospace;min-height:130px}
label{font-size:14px;color:#40536a;font-weight:600}
table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:9px 8px;border-bottom:1px solid #e7edf3;vertical-align:top;font-size:14px}
.row{display:flex;gap:10px;flex-wrap:wrap;align-items:end}.row>div{flex:1;min-width:160px}
.pill{display:inline-block;padding:2px 10px;border-radius:99px;font-size:12px;background:#e8f1f9}
.pass{color:#137333;font-weight:700}.fail{color:#c0392b;font-weight:700}
pre{background:#0f1c29;color:#d7e7f5;padding:14px;border-radius:10px;overflow:auto;white-space:pre-wrap;word-break:break-word;font-size:13px}
dialog{border:0;border-radius:14px;padding:22px;width:min(680px,94vw)}dialog::backdrop{background:#0007}
.toast{position:fixed;bottom:20px;right:20px;background:#123c5e;color:#fff;padding:12px 18px;border-radius:10px;display:none;z-index:9}
small{color:#66798c}.hidden{display:none}
</style></head><body>
<header><h1>🎭 StageCase — Playwright 測試案例管理系統</h1><span class="badge" id="healthBadge">檢查中…</span></header>
<nav>
<button data-tab="dash" class="on">儀表板</button><button data-tab="cases">測試案例</button>
<button data-tab="scripts">腳本</button><button data-tab="runs">執行歷史</button><button data-tab="settings">設定</button>
</nav>
<main>
<section id="tab-dash">
 <div class="grid" id="stats"></div>
 <div class="card"><h3>最近執行</h3><div id="recentRuns">載入中…</div></div>
 <div class="card"><h3>資料匯出 / 匯入</h3>
  <div class="row"><button class="btn" onclick="exportJson()">匯出 JSON（案例＋腳本）</button>
  <div><label>匯入 JSON 檔案</label><input type="file" id="importFile" accept=".json,application/json"></div>
  <button class="ghost" onclick="importJson()">匯入</button></div>
  <small>匯入會以新增方式加入，不會覆蓋既有資料；腳本與案例的關聯會自動對應到新編號。</small></div>
</section>

<section id="tab-cases" class="hidden">
 <div class="card"><div class="row">
  <div><label>搜尋（標題/說明/標籤）</label><input id="caseSearch" placeholder="輸入關鍵字"></div>
  <div><label>狀態</label><select id="caseStatus"><option value="">全部</option><option>啟用</option><option>停用</option><option>草稿</option></select></div>
  <div><label>優先級</label><select id="casePriority"><option value="">全部</option><option>高</option><option>中</option><option>低</option></select></div>
  <button class="btn" onclick="loadCases()">查詢</button><button class="btn" onclick="openCase()">＋ 新增案例</button>
 </div></div>
 <div class="card" id="caseList">載入中…</div>
</section>

<section id="tab-scripts" class="hidden">
 <div class="card"><div class="row">
  <div><label>搜尋腳本</label><input id="scriptSearch" placeholder="名稱關鍵字"></div>
  <button class="btn" onclick="loadScripts()">查詢</button><button class="btn" onclick="openScript()">＋ 新增腳本</button>
 </div>
 <small>腳本格式：類型「playwright-cli 指令序列」每行一條指令（可省略 playwright-cli 前綴，# 為註解）；類型「JavaScript run-code」內容會以 playwright-cli run-code 執行。可用 {{BASE_URL}} 帶入設定值。</small></div>
 <div class="card" id="scriptList">載入中…</div>
 <div class="card hidden" id="runResultCard"><h3>執行結果</h3><div id="runResult"></div></div>
</section>

<section id="tab-runs" class="hidden">
 <div class="card"><div class="row"><button class="btn" onclick="loadRuns()">重新整理</button></div><div id="runList">載入中…</div></div>
 <div class="card hidden" id="runDetailCard"><h3>執行詳情</h3><div id="runDetail"></div></div>
</section>

<section id="tab-settings" class="hidden">
 <div class="card"><h3>playwright-cli 與執行設定</h3>
  <label>playwright-cli 執行檔路徑 / 指令</label><input id="setCli" placeholder="playwright-cli">
  <small>預設為 playwright-cli（需在 PATH 中）。安裝：先裝 Node.js 20+，再執行 npm install -g @playwright/cli@latest。也可填完整路徑，例如 C:\Users\你\AppData\Roaming\npm\playwright-cli.cmd</small>
  <label>Base URL（腳本中以 {{BASE_URL}} 引用，也會傳入環境變數 BASE_URL）</label><input id="setBase" placeholder="https://example.com">
  <label>工作目錄（留空＝程式啟動目錄；截圖等產出會落在這裡）</label><input id="setWork">
  <label>每條指令逾時（秒）</label><input id="setTimeout" type="number" min="1" max="3600">
  <label>環境變數（每行 KEY=VALUE）</label><textarea id="setEnv" style="min-height:80px" placeholder="PLAYWRIGHT_CLI_SESSION=my-session"></textarea>
  <div class="row"><button class="btn" onclick="saveSettings()">儲存設定</button><button class="ghost" onclick="loadHealth(true)">重新偵測 playwright-cli</button></div>
  <p id="healthInfo"></p>
 </div>
</section>
</main>

<dialog id="caseDlg"><h3 id="caseDlgTitle">新增案例</h3>
 <input type="hidden" id="caseId">
 <label>標題 *</label><input id="caseTitle">
 <label>說明</label><textarea id="caseDesc" style="min-height:80px"></textarea>
 <div class="row"><div><label>優先級</label><select id="casePri"><option>高</option><option selected>中</option><option>低</option></select></div>
 <div><label>狀態</label><select id="caseSt"><option>啟用</option><option>停用</option><option>草稿</option></select></div>
 <div><label>標籤（逗號分隔）</label><input id="caseTags"></div></div>
 <div class="row"><button class="btn" onclick="saveCase()">儲存</button><button class="ghost" onclick="caseDlg.close()">取消</button></div>
</dialog>

<dialog id="scriptDlg"><h3 id="scriptDlgTitle">新增腳本</h3>
 <input type="hidden" id="scriptId">
 <label>名稱 *</label><input id="scriptName">
 <div class="row"><div><label>關聯測試案例</label><select id="scriptCase"></select></div>
 <div><label>類型</label><select id="scriptType"><option value="cli">playwright-cli 指令序列</option><option value="run-code">JavaScript run-code</option></select></div></div>
 <label>內容 *</label><textarea id="scriptContent" placeholder="# 每行一條指令&#10;open {{BASE_URL}}&#10;snapshot&#10;screenshot&#10;close"></textarea>
 <label>版本備註</label><input id="scriptNote" placeholder="例如 v2：加入登入步驟">
 <div class="row"><button class="btn" onclick="saveScript()">儲存</button><button class="ghost" onclick="scriptDlg.close()">取消</button></div>
</dialog>
<div class="toast" id="toast"></div>
<script>
const $=id=>document.getElementById(id);
const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
function toast(m){const t=$('toast');t.textContent=m;t.style.display='block';setTimeout(()=>t.style.display='none',3200)}
async function api(url,opt){const r=await fetch(url,opt);const txt=await r.text();let d=null;try{d=JSON.parse(txt)}catch{}if(!r.ok)throw new Error((d&&d.error)||txt||r.status);return d}
const jsonOpt=(m,b)=>({method:m,headers:{'Content-Type':'application/json'},body:JSON.stringify(b)});
document.querySelectorAll('nav button').forEach(b=>b.onclick=()=>{
 document.querySelectorAll('nav button').forEach(x=>x.classList.toggle('on',x===b));
 ['dash','cases','scripts','runs','settings'].forEach(t=>$('tab-'+t).classList.toggle('hidden',t!==b.dataset.tab));
 if(b.dataset.tab==='dash')loadDash(); if(b.dataset.tab==='cases')loadCases();
 if(b.dataset.tab==='scripts')loadScripts(); if(b.dataset.tab==='runs')loadRuns(); if(b.dataset.tab==='settings')loadSettings();
});
async function loadHealth(show){
 try{const h=await api('/api/health');
  $('healthBadge').textContent=h.playwrightCli.detected?'playwright-cli：已偵測到 ✓':'playwright-cli：未偵測到（請至設定頁）';
  $('healthInfo').innerHTML='資料庫路徑：<code>'+esc(h.dbPath)+'</code><br>playwright-cli 設定值：<code>'+esc(h.playwrightCli.configured)+'</code>，偵測結果：'+(h.playwrightCli.detected?'已找到 <code>'+esc(h.playwrightCli.resolvedPath||'')+'</code>':'<span class="fail">未找到</span>。請安裝 Node.js 20+ 後執行 <code>npm install -g @playwright/cli@latest</code>，或在上方指定完整路徑。');
  if(show)toast(h.playwrightCli.detected?'已偵測到 playwright-cli':'仍未偵測到 playwright-cli');
 }catch(e){$('healthBadge').textContent='健康檢查失敗：'+e.message}
}
const statusHtml=s=>s==='通過'?'<span class="pass">通過</span>':s==='失敗'?'<span class="fail">失敗</span>':esc(s);
function runsTable(runs){if(!runs.length)return '<p>尚無執行紀錄。</p>';
 return '<table><tr><th>#</th><th>腳本</th><th>結果</th><th>開始時間</th><th>耗時</th><th></th></tr>'+
 runs.map(r=>`<tr><td>${r.id}</td><td>${esc(r.scriptName)}</td><td>${statusHtml(r.status)}</td><td>${esc(r.startedAt)}</td><td>${r.durationMs} ms</td><td><button class="ghost" onclick="showRun(${r.id})">詳情</button></td></tr>`).join('')+'</table>'}
async function loadDash(){
 const d=await api('/api/dashboard');
 $('stats').innerHTML=[['測試案例',d.caseCount],['腳本',d.scriptCount],['執行總次數',d.runCount],['最近通過',d.passCount],['最近失敗',d.failCount]]
  .map(([l,v])=>`<div class="card"><div class="stat">${v}</div><div class="lbl">${l}</div></div>`).join('');
 $('recentRuns').innerHTML=runsTable(d.recentRuns);
}
async function loadCases(){
 const q=new URLSearchParams({search:$('caseSearch').value,status:$('caseStatus').value,priority:$('casePriority').value});
 const list=await api('/api/cases?'+q);
 window._cases=list;
 $('caseList').innerHTML=list.length?'<table><tr><th>標題</th><th>優先級</th><th>標籤</th><th>狀態</th><th>腳本數</th><th>更新時間</th><th>操作</th></tr>'+
  list.map(c=>`<tr><td><b>${esc(c.title)}</b><br><small>${esc(c.description)}</small></td><td><span class="pill">${esc(c.priority)}</span></td><td>${esc(c.tags)}</td><td>${esc(c.status)}</td><td>${c.scriptCount}</td><td>${esc(c.updatedAt)}</td>
  <td><button class="ghost" onclick="openCase(${c.id})">編輯</button> <button class="danger" onclick="delCase(${c.id})">刪除</button></td></tr>`).join('')+'</table>':'<p>沒有符合的案例。</p>';
}
function openCase(id){
 const c=id?(window._cases||[]).find(x=>x.id===id):null;
 $('caseDlgTitle').textContent=c?'編輯案例':'新增案例';$('caseId').value=c?c.id:'';
 $('caseTitle').value=c?c.title:'';$('caseDesc').value=c?c.description:'';
 $('casePri').value=c?c.priority:'中';$('caseSt').value=c?c.status:'啟用';$('caseTags').value=c?c.tags:'';
 $('caseDlg').showModal();
}
async function saveCase(){
 const body={title:$('caseTitle').value.trim(),description:$('caseDesc').value,priority:$('casePri').value,status:$('caseSt').value,tags:$('caseTags').value};
 if(!body.title)return toast('請填寫標題');
 try{const id=$('caseId').value;
  if(id)await api('/api/cases/'+id,jsonOpt('PUT',body));else await api('/api/cases',jsonOpt('POST',body));
  $('caseDlg').close();toast('案例已儲存');loadCases();loadDash();
 }catch(e){toast('儲存失敗：'+e.message)}
}
async function delCase(id){if(!confirm('確定刪除此案例？關聯腳本會保留但解除關聯。'))return;
 await api('/api/cases/'+id,{method:'DELETE'});toast('已刪除');loadCases()}
async function loadScripts(){
 const list=await api('/api/scripts?search='+encodeURIComponent($('scriptSearch').value));
 window._scripts=list;
 $('scriptList').innerHTML=list.length?'<table><tr><th>名稱</th><th>關聯案例</th><th>類型</th><th>版本備註</th><th>更新時間</th><th>操作</th></tr>'+
  list.map(s=>`<tr><td><b>${esc(s.name)}</b><br><small>${esc(s.content.split('\n')[0])}…</small></td><td>${esc(s.testCaseTitle||'（無）')}</td><td>${s.scriptType==='run-code'?'run-code':'指令序列'}</td><td>${esc(s.versionNote)}</td><td>${esc(s.updatedAt)}</td>
  <td><button class="btn" onclick="runScript(${s.id},this)">▶ 執行</button> <button class="ghost" onclick="openScript(${s.id})">編輯</button> <button class="danger" onclick="delScript(${s.id})">刪除</button></td></tr>`).join('')+'</table>':'<p>尚無腳本。</p>';
}
async function openScript(id){
 const cases=await api('/api/cases');
 $('scriptCase').innerHTML='<option value="">（不關聯）</option>'+cases.map(c=>`<option value="${c.id}">${esc(c.title)}</option>`).join('');
 const s=id?(window._scripts||[]).find(x=>x.id===id):null;
 $('scriptDlgTitle').textContent=s?'編輯腳本':'新增腳本';$('scriptId').value=s?s.id:'';
 $('scriptName').value=s?s.name:'';$('scriptCase').value=s&&s.testCaseId?s.testCaseId:'';
 $('scriptType').value=s?s.scriptType:'cli';$('scriptContent').value=s?s.content:'';$('scriptNote').value=s?s.versionNote:'';
 $('scriptDlg').showModal();
}
async function saveScript(){
 const body={name:$('scriptName').value.trim(),testCaseId:$('scriptCase').value?Number($('scriptCase').value):null,
  scriptType:$('scriptType').value,content:$('scriptContent').value,versionNote:$('scriptNote').value};
 if(!body.name||!body.content.trim())return toast('請填寫名稱與內容');
 try{const id=$('scriptId').value;
  if(id)await api('/api/scripts/'+id,jsonOpt('PUT',body));else await api('/api/scripts',jsonOpt('POST',body));
  $('scriptDlg').close();toast('腳本已儲存');loadScripts();
 }catch(e){toast('儲存失敗：'+e.message)}
}
async function delScript(id){if(!confirm('確定刪除此腳本？'))return;
 await api('/api/scripts/'+id,{method:'DELETE'});toast('已刪除');loadScripts()}
function runDetailHtml(r){
 let h=`<p>腳本：<b>${esc(r.scriptName)}</b>　結果：${statusHtml(r.status)}　開始：${esc(r.startedAt)}　耗時：${r.durationMs} ms</p>`;
 if(r.steps&&r.steps.length)h+='<table><tr><th>#</th><th>指令</th><th>Exit Code</th><th>結果</th><th>耗時</th></tr>'+
  r.steps.map(s=>`<tr><td>${s.stepOrder}</td><td><code>${esc(s.command)}</code></td><td>${s.exitCode??'—'}</td><td>${statusHtml(s.status)}</td><td>${s.durationMs} ms</td></tr>`).join('')+'</table>';
 h+='<h4>完整輸出（stdout / stderr）</h4><pre>'+esc(r.output||r.error||'（無輸出）')+'</pre>';
 return h;
}
async function runScript(id,btn){
 btn.disabled=true;btn.textContent='執行中…';
 $('runResultCard').classList.remove('hidden');$('runResult').innerHTML='執行中，請稍候（逐行執行 playwright-cli 指令）…';
 try{const r=await api('/api/scripts/'+id+'/run',jsonOpt('POST',{}));
  $('runResult').innerHTML=runDetailHtml(r);toast('執行完成：'+r.status);
 }catch(e){$('runResult').innerHTML='<p class="fail">執行失敗：'+esc(e.message)+'</p>'}
 btn.disabled=false;btn.textContent='▶ 執行';
}
async function loadRuns(){const list=await api('/api/runs');$('runList').innerHTML=runsTable(list)}
async function showRun(id){
 const r=await api('/api/runs/'+id);
 document.querySelector('[data-tab=runs]').click();
 $('runDetailCard').classList.remove('hidden');$('runDetail').innerHTML=runDetailHtml(r);
 $('runDetailCard').scrollIntoView({behavior:'smooth'});
}
async function loadSettings(){
 const s=await api('/api/settings');
 $('setCli').value=s.playwrightCliPath;$('setBase').value=s.baseUrl;$('setWork').value=s.workingDirectory;
 $('setTimeout').value=s.timeoutSeconds;$('setEnv').value=s.environmentVariables;loadHealth(false);
}
async function saveSettings(){
 const body={playwrightCliPath:$('setCli').value.trim(),baseUrl:$('setBase').value.trim(),workingDirectory:$('setWork').value.trim(),
  timeoutSeconds:Number($('setTimeout').value)||60,environmentVariables:$('setEnv').value};
 try{await api('/api/settings',jsonOpt('PUT',body));toast('設定已儲存');loadHealth(false)}
 catch(e){toast('儲存失敗：'+e.message)}
}
async function exportJson(){
 const d=await api('/api/export');
 const a=document.createElement('a');
 a.href=URL.createObjectURL(new Blob([JSON.stringify(d,null,2)],{type:'application/json'}));
 a.download='stagecase-export.json';a.click();URL.revokeObjectURL(a.href);toast('已匯出 JSON');
}
async function importJson(){
 const f=$('importFile').files[0];if(!f)return toast('請先選擇 JSON 檔案');
 try{const data=JSON.parse(await f.text());
  const r=await api('/api/import',jsonOpt('POST',data));
  toast(`匯入完成：案例 ${r.importedCases} 筆、腳本 ${r.importedScripts} 筆`);loadDash();
 }catch(e){toast('匯入失敗：'+e.message)}
}
loadHealth(false);loadDash();
</script></body></html>
""";
}
