'use strict';
const $=id=>document.getElementById(id);
let strings={},locale='en-US',rows=[],selected=null,editable=false,loadId=0,detailId=0;
const statuses=['all','expired','due30','due60','due90','covered','unknown','future','stale'];
const decisions=['none','review','extend','replace','retired'];
const t=key=>strings[key]??`[${key}]`;
function node(tag,value,cls){const e=document.createElement(tag);e.textContent=value??t('web.unknown');if(cls)e.className=cls;return e;}
function day(value){return value?new Intl.DateTimeFormat(locale,{dateStyle:'medium',timeZone:'UTC'}).format(new Date(value.length===10?value+'T00:00:00Z':value)):t('web.unknown');}
async function get(url){const r=await fetch(url,{cache:'no-store'});if(r.status===401){location.assign('/login');throw Error('authentication_required');}if(!r.ok)throw Error(`http_${r.status}`);return r.json();}
function message(key,error=false){$('feedback').replaceChildren(node('p',t(key),error?'error-box':'review-notice'));}
async function post(path,payload){const {token}=await get('/auth/token');const r=await fetch('/api/admin/warranties/'+path,{method:'POST',headers:{'Content-Type':'application/json','X-DMT-CSRF':token},body:JSON.stringify(payload)});if(!r.ok)throw Error(`http_${r.status}`);}
function options(select,values,prefix){const old=select.value;select.replaceChildren(...values.map(v=>{const o=node('option',t(prefix+v));o.value=v;return o;}));if(values.includes(old))select.value=old;}
function translate(){document.documentElement.lang=locale;document.title='DMT · '+t('warranty.title');for(const e of document.querySelectorAll('[data-i18n]'))e.textContent=t(e.dataset.i18n);options($('filter'),statuses,'warranty.status.');options($('decision-filter'),['all',...decisions],'warranty.decision.');options($('decision'),decisions,'warranty.decision.');}
function render(){
 translate();
 $('summary').replaceChildren(...['expired','due30','due60','due90','unknown','stale'].map(status=>{const b=node('button','', 'metric'+(status!=='unknown'?' attention':''));b.type='button';b.append(node('span',t('warranty.status.'+status)),node('strong',rows.filter(r=>status==='stale'?r.stale:r.status===status).length));b.addEventListener('click',()=>{$('filter').value=status;render();});return b;}));
 const q=$('search').value.trim().toLocaleLowerCase(locale),status=$('filter').value,decision=$('decision-filter').value;
 const matches=rows.filter(r=>(!q||[r.hostname,r.serviceTag].some(v=>v.toLocaleLowerCase(locale).includes(q)))&&(status==='all'||(status==='stale'?r.stale:r.status===status))&&(decision==='all'||r.decision===decision));
 $('count').textContent=t('web.results')+': '+matches.length;
 const h=document.createElement('tr');for(const k of ['web.computer','warranty.tag','warranty.end','warranty.status','warranty.verified','warranty.decision','web.lastSeen'])h.append(node('th',t(k)));$('head').replaceChildren(h);
 $('rows').replaceChildren(...matches.map(r=>{const tr=document.createElement('tr');const cell=(value)=>{const td=document.createElement('td');td.append(value instanceof Node?value:node('span',value));tr.append(td);};const b=node('button',r.hostname,'link-button');b.type='button';b.addEventListener('click',()=>show(r));cell(b);cell(r.serviceTag);cell(day(r.endDate));const state=node('div','');state.append(node('span',t('warranty.status.'+r.status),'status '+(r.status==='expired'?'error':r.status==='covered'?'ok':'partial')));if(r.stale)state.append(node('p',t('warranty.status.stale'),'muted'));cell(state);cell(day(r.verifiedAt));cell(t('warranty.decision.'+r.decision));cell(day(r.lastSeen));return tr;}));
}
async function load(refreshDetails=true){const id=++loadId;try{const data=await get('/api/warranties');if(id!==loadId)return;rows=data;render();if(selected){selected=rows.find(r=>r.assetId===selected.assetId);if(selected&&refreshDetails)await show(selected);else if(!selected) $('details').hidden=true;}}catch(e){if(id===loadId)message('web.loadError',true);}}
function coverageInput(value){
 const wrap=document.createElement('fieldset');wrap.className='filters';
 for(const [key,type] of [['kind','select'],['name','text'],['startDate','date'],['endDate','date']]){
  const label=document.createElement('label');label.append(node('span',t('warranty.'+key)));const input=document.createElement(type==='select'?'select':'input');input.dataset.field=key;
  if(type==='select')options(input,['hardware','accidental','other'],'warranty.kind.');else{input.type=type;input.required=true;if(type==='text')input.maxLength=200;}
  if(value)input.value=value[key];label.append(input);wrap.append(label);
 }
 const remove=node('button',t('warranty.remove'),'button');remove.type='button';remove.addEventListener('click',()=>wrap.remove());wrap.append(remove);$('coverage-inputs').append(wrap);
}
async function show(r){
 const id=++detailId;selected=r;$('details').hidden=false;$('device-title').textContent=r.hostname+' · '+r.serviceTag;
 $('detail-status').textContent=t('warranty.status.'+r.status)+' · '+t('warranty.end')+': '+day(r.endDate);
 $('evidence').textContent=t('warranty.source')+': '+(r.source??t('web.unknown'))+' · '+t('warranty.verified')+': '+day(r.verifiedAt);
 $('coverages').replaceChildren(...r.coverages.map(c=>node('p',t('warranty.kind.'+c.kind)+' · '+c.name+' · '+day(c.startDate)+' → '+day(c.endDate))));
 $('dell-link').href='https://www.dell.com/support/home/product-support/servicetag/'+encodeURIComponent(r.serviceTag)+'/overview';$('dell-link').hidden=!r.serviceTag;
 $('decision').value=r.decision;$('decision-form').hidden=!editable;$('observation').hidden=!editable||!r.serviceTag;
 $('source').value='';$('verified').value=new Date().toISOString().slice(0,10);$('no-coverage').checked=false;$('coverage-inputs').replaceChildren();coverageInput();$('coverage-inputs').hidden=false;$('add-coverage').disabled=false;
 $('history').replaceChildren(node('p',t('web.loading')));
 try{const history=await get('/api/warranties/'+encodeURIComponent(r.assetId)+'/history');if(id!==detailId)return;$('history').replaceChildren(...history.map(h=>{const d=node('div','', 'history-item');d.append(node('p',day(h.verifiedAt)+' · '+h.source),node('p',t('warranty.recorded')+': '+day(h.recordedAt),'muted'));for(const c of h.coverages)d.append(node('p',t('warranty.kind.'+c.kind)+' · '+c.name+' · '+day(c.startDate)+' → '+day(c.endDate)));if(!h.coverages.length)d.append(node('p',t('warranty.noCoverage')));return d;}));}catch(e){if(id===detailId)$('history').replaceChildren(node('p',t('web.loadError'),'error-box'));}
}
$('search').addEventListener('input',render);$('filter').addEventListener('change',render);$('decision-filter').addEventListener('change',render);$('refresh').addEventListener('click',()=>load());
$('close').addEventListener('click',()=>{selected=null;detailId++;$('details').hidden=true;});
$('add-coverage').addEventListener('click',()=>coverageInput());
$('no-coverage').addEventListener('change',()=>{const disabled=$('no-coverage').checked;$('coverage-inputs').hidden=disabled;$('add-coverage').disabled=disabled;for(const e of $('coverage-inputs').querySelectorAll('input,select'))e.disabled=disabled;});
$('observation').addEventListener('submit',async e=>{e.preventDefault();if(!selected||!editable)return;const coverages=$('no-coverage').checked?[]:[...$('coverage-inputs').children].map(f=>Object.fromEntries([...f.querySelectorAll('[data-field]')].map(i=>[i.dataset.field,i.value])));if(!coverages.length&&!$('no-coverage').checked){message('warranty.invalid',true);return;}try{await post('observations',[{serviceTag:selected.serviceTag,source:$('source').value,verifiedAt:$('verified').value+'T00:00:00Z',coverages}]);await load();message('warranty.saved');}catch(e){message('warranty.invalid',true);}});
$('decision-form').addEventListener('submit',async e=>{e.preventDefault();if(!selected||!editable)return;try{await post('decision',{assetId:selected.assetId,decision:$('decision').value});await load();message('warranty.saved');}catch(e){message('warranty.invalid',true);}});
$('import').addEventListener('click',async()=>{const file=$('import-file').files[0];if(!file||file.size>1024*1024){message('warranty.invalid',true);return;}try{const data=JSON.parse(await file.text());await post('observations',data);await load();message('warranty.saved');}catch(e){message('warranty.invalid',true);}});
async function language(code){const pack=await get('/api/languages/'+encodeURIComponent(code));strings=pack.strings;locale=code;try{localStorage.setItem('dmt.language',code);}catch{}render();if(selected)await show(selected);}
$('language').addEventListener('change',()=>language($('language').value));
(async()=>{try{const languages=await get('/api/languages');for(const p of languages){const o=node('option',p.nativeName??p.name??p.code);o.value=p.code;$('language').append(o);}let preferred=navigator.language;try{preferred=localStorage.getItem('dmt.language')||preferred;}catch{}const code=languages.find(p=>p.code===preferred)?.code||languages.find(p=>p.code.split('-')[0]===preferred.split('-')[0])?.code||'en-US';$('language').value=code;await language(code);const session=await fetch('/auth/session',{cache:'no-store'});if(session.ok)editable=(await session.json()).admin===true;$('import-panel').hidden=!editable;$('read-only').hidden=editable;await load();}catch(e){$('feedback').textContent=String(e);}})();

setInterval(()=>{if(!document.hidden)load(false);},60000);
