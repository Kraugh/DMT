'use strict';
const $=id=>document.getElementById(id);
let strings={}, language='en-US', settingsLoaded=false, busy=false, queuedRequest=null;
const t=k=>strings[k]??`[MISSING: ${k}]`;
async function read(url){const r=await fetch(url,{cache:'no-store'});if(r.status===401){location.assign('/login');throw Error('unauthorized');}if(!r.ok)throw Error(`http_${r.status}`);return r.json();}
async function post(url,body={}){const token=await read('/auth/token');const r=await fetch(url,{method:'POST',headers:{'Content-Type':'application/json','X-DMT-CSRF':token.token},body:JSON.stringify(body)});if(!r.ok)throw Error(`http_${r.status}`);const content=await r.text();return content?JSON.parse(content):null;}
function notice(key,error=false){$('notice').textContent=t(key);$('notice').className=error?'error':'muted';}
async function choose(code){const pack=await read('/api/languages/'+encodeURIComponent(code));language=pack.code;strings=pack.strings;document.documentElement.lang=language;for(const n of document.querySelectorAll('[data-i18n]'))n.textContent=t(n.dataset.i18n);try{localStorage.setItem('dmt.language',language);}catch{}}
function job(state){
  const latest=state.latest;
  $('job-status').textContent=state.queued>0?t('admin.queued'):latest?t('admin.state.'+latest.state):t('admin.noRun');
  $('job-phase').textContent=latest?`${t('manage.phase.'+latest.phase)} · ${latest.processed} · ${Math.max(0,Math.floor(((latest.state==='running'?Date.now():Date.parse(latest.updatedAt))-Date.parse(latest.startedAt))/1000))} s · ${t('admin.heartbeat')}: ${new Date(latest.updatedAt).toLocaleString(language)}`:'';
  $('job-identity').textContent=state.worker?.identity?`${t('admin.workerIdentity')}: ${state.worker.identity}${state.worker.error?' · '+state.worker.error:''}`:t('admin.workerUnavailable');
  $('acquire').disabled=busy||state.acquisitionService!=='running'||state.queued>0||!!state.worker?.activeRequest;
  const summary=state.summary;
  $('job-result').textContent=latest?.error??(summary?`${t('admin.imported')}: ${summary.import.imported} · ${t('admin.duplicates')}: ${summary.import.duplicates} · ${t('admin.rejected')}: ${summary.import.rejected}\n${t('admin.archived')}: ${summary.archive?.moved??0} · ${t('admin.blocked')}: ${summary.archive?.blocked??0}\n${summary.issues.join('\n')}`:'');
  $('services').textContent=`DMT: ${t('admin.service.'+state.inventoryService)} · DMT.Acquisition: ${t('admin.service.'+state.acquisitionService)} · DMT.Control: ${t('admin.service.'+state.controlService)}`;
  $('server-timezone').textContent=`${t('admin.serverTime')}: ${state.timeZone??''}`;
  if(!settingsLoaded){const s=state.settings;$('source').value=s.source;$('database').value=s.database;$('schedule-enabled').checked=s.scheduleEnabled;$('daily-time').value=s.dailyTime;$('update-channel').value=s.updateChannel;$('auto-update').checked=s.automaticUpdateCheck;settingsLoaded=true;}
}
async function refresh(){try{job(await read('/api/admin/status'));if(queuedRequest){const result=await read('/api/admin/requests/'+encodeURIComponent(queuedRequest));if(['completed','partial','failed','interrupted'].includes(result.state)){notice('admin.state.'+result.state,result.state==='failed');if(result.error)$('notice').textContent+=' · '+result.error;queuedRequest=null;}}}catch(e){notice('admin.loadError',true);console.error(e);}}
async function action(work){if(busy)return;busy=true;notice('manage.wait');for(const b of document.querySelectorAll('button'))b.disabled=true;try{await work();}catch(e){notice('admin.actionError',true);console.error(e);}finally{busy=false;for(const b of document.querySelectorAll('button'))b.disabled=false;await refresh();}}
$('settings').addEventListener('submit',e=>{e.preventDefault();action(async()=>{await post('/api/admin/settings',{source:$('source').value,scheduleEnabled:$('schedule-enabled').checked,dailyTime:$('daily-time').value,updateChannel:$('update-channel').value,automaticUpdateCheck:$('auto-update').checked});notice('admin.saved');});});
$('acquire').addEventListener('click',()=>action(async()=>{const result=await post('/api/admin/acquire');queuedRequest=result.id;notice('admin.queued');}));
for(const name of ['start','restart','stop'])$(name).addEventListener('click',()=>action(async()=>{await post('/api/admin/service',{action:name});notice('admin.saved');}));
function update(result){$('update-status').textContent=result.offer?`${t('admin.updateAvailable')}: ${result.offer.version}`:t('admin.noUpdate');$('release-link').hidden=!result.offer;if(result.offer)$('release-link').href=result.offer.releaseUrl;}
$('check-update').addEventListener('click',()=>action(async()=>update(await post('/api/admin/updates/check'))));
$('password').addEventListener('submit',e=>{e.preventDefault();if($('new-password').value!==$('confirm-password').value){notice('manage.passwordMismatch',true);return;}action(async()=>{await post('/api/admin/password',{currentPassword:$('current-password').value,newPassword:$('new-password').value});$('password').reset();location.assign('/login');});});
$('language').addEventListener('change',()=>choose($('language').value).then(refresh));
(async()=>{try{const packs=await read('/api/languages');for(const p of packs)$('language').add(new Option(p.name,p.code));let code=navigator.language;try{code=localStorage.getItem('dmt.language')||code;}catch{}code=packs.find(p=>p.code.toLowerCase()===code.toLowerCase())?.code||packs.find(p=>p.code.split('-')[0]===code.split('-')[0])?.code||'en-US';$('language').value=code;await choose(code);await refresh();try{update(await read('/api/admin/updates'));}catch{}setInterval(refresh,3000);}catch(e){notice('admin.loadError',true);console.error(e);}})();
