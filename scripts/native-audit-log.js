// Usuarios y permisos · Bitácora (schema 55): what /api/audit keeps — entering and leaving the system, wrong
// claves, locks, and every change of users, profiles, permissions and boxes, with who did it, from where, and what
// it was before and after. Filters by dates, user, module, action, result and text; a row opens to show what
// changed; Exportar a Excel saves what is on screen. Only administrators reach it (the server checks it too).
(()=>{
 let panel=null,form=null,table=null,status=null,rows=[],loaded=false,busy=false;
 const RESULT={ok:'Permitido',denied:'Rechazado',failed:'Falló'};
 const FIELDS={usuario:'Usuario de acceso',nombre:'Nombre',apellido:'Apellido',nombreVisible:'Nombre visible',correo:'Correo',telefono:'Teléfono',perfil:'Perfil',
  administrador:'Administrador',activo:'Activo',eliminado:'Eliminado',caja:'Caja',tieneClave:'Tiene clave',tienePin:'Tiene PIN',numero:'Número'};
 const style=document.createElement('style');
 style.textContent=`.audit-log{display:grid;gap:10px;min-width:0}.audit-log>p{margin:0;color:#41584e}
.audit-log form{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:8px 10px;align-items:end}
.audit-log form label{display:grid;gap:3px;font-size:13px;min-width:0}.audit-log form :is(input,select){width:100%;box-sizing:border-box;min-width:0}
.audit-log form .al-text{grid-column:span 2}.audit-log form .al-buttons{display:flex;gap:8px;flex-wrap:wrap}
.audit-log .al-status{font-size:13px;color:#41584e;min-height:1.2em}
.audit-log .al-scroll{overflow:auto;max-height:62vh;border:1px solid #d4e3d9;border-radius:8px}
.audit-log table{width:100%;border-collapse:collapse;font-size:13px}
.audit-log th{position:sticky;top:0;background:#eef4f0;text-align:left;padding:6px 8px;border-bottom:1px solid #c9dacf;white-space:nowrap;z-index:1}
.audit-log td{padding:5px 8px;border-bottom:1px solid #e3ece6;vertical-align:top}
.audit-log tbody tr.al-row{cursor:pointer}.audit-log tbody tr.al-row:hover{background:#f6faf7}
.audit-log tr.al-denied td{background:#fbebeb}.audit-log tr.al-failed td{background:#f9eeda}
.audit-log td.al-when,.audit-log td:nth-child(-n+5):not(.al-detail){white-space:nowrap}.audit-log td.al-detail{min-width:220px}
.audit-log tr.al-open td{background:#f6faf7;padding:8px 12px 12px}
.audit-log .al-changes{margin:0;padding-left:18px;display:grid;gap:3px}.audit-log .al-changes b{font-weight:600}
.audit-log .al-old{color:#a12a2a;text-decoration:line-through}.audit-log .al-new{color:#1f6b3f}
@media(max-width:760px){.audit-log form .al-text{grid-column:1/-1}.audit-log .al-scroll{max-height:none}}`;
 const today=()=>{const d=new Date(Date.now()-6*3600e3);return d.toISOString().slice(0,10);};
 const back=days=>{const d=new Date(Date.now()-6*3600e3-days*864e5);return d.toISOString().slice(0,10);};
 function field(label,control,cls){const l=document.createElement('label');if(cls)l.className=cls;l.append(label,control);return l;}
 function select(name,first){const s=document.createElement('select');s.name=name;s.add(new Option(first,''));return s;}
 function fill(select,values){const keep=select.value;select.length=1;for(const v of values)select.add(new Option(v,v));if(values.includes(keep))select.value=keep;}
 // The address of the device; the server itself shows as such.
 const place=ip=>!ip?'':ip==='::1'||ip==='127.0.0.1'?'Este servidor':ip.replace(/^::ffff:/,'');
 const show=v=>v===true?'Sí':v===false?'No':v==null||v===''?'(vacío)':typeof v==='object'?JSON.stringify(v):String(v);
 // What changed between before and after, field by field; permissions as the ones added and taken off.
 function changes(row){
  let before=null,after=null;try{before=row.before?JSON.parse(row.before):null;after=row.after?JSON.parse(row.after):null;}catch{}
  const list=[];if(!before&&!after)return list;
  const keys=[...new Set([...Object.keys(before||{}),...Object.keys(after||{})])].filter(k=>k!=='permisos');
  for(const k of keys){const a=before?.[k],b=after?.[k];if(JSON.stringify(a??null)===JSON.stringify(b??null))continue;list.push([FIELDS[k]||k,before?show(a):null,show(b)]);}
  const flat=p=>{const out=new Set();for(const m of p?.modules||[])out.add('Módulo '+m);for(const [m,names] of Object.entries(p?.permissions||{}))for(const n of names||[])out.add(m+' · '+n);return out;};
  const pa=flat(before?.permisos),pb=flat(after?.permisos);
  for(const n of pb)if(!pa.has(n))list.push(['Permiso agregado',null,n]);
  for(const n of pa)if(!pb.has(n))list.push(['Permiso quitado',n,null]);
  return list;
 }
 function render(){
  const body=table.tBodies[0];body.replaceChildren();
  for(const row of rows){
   const tr=body.insertRow();tr.className='al-row'+(row.result==='denied'?' al-denied':row.result==='failed'?' al-failed':'');
   const cells=[row.at,row.user||'—',row.profile||'—',row.module,row.action,row.document||'',row.detail||'',RESULT[row.result]||row.result,row.authorizedBy||'',place(row.ip)];
   cells.forEach((text,i)=>{const td=tr.insertCell();td.textContent=text;if(i===0)td.className='al-when';if(i===6)td.className='al-detail';});
   const list=changes(row);
   if(list.length){tr.title='Toque para ver qué cambió';tr.cells[4].append(' ▾');}
   tr.onclick=()=>{
    const next=tr.nextElementSibling;if(next?.classList.contains('al-open')){next.remove();return;}
    if(!list.length)return;
    const open=document.createElement('tr');open.className='al-open';const td=open.insertCell();td.colSpan=10;
    const ul=document.createElement('ul');ul.className='al-changes';
    for(const [name,a,b] of list){const li=document.createElement('li');const strong=document.createElement('b');strong.textContent=name+': ';li.append(strong);
     if(a!=null){const s=document.createElement('span');s.className='al-old';s.textContent=a;li.append(s);}
     if(a!=null&&b!=null)li.append(' → ');
     if(b!=null){const s=document.createElement('span');s.className='al-new';s.textContent=b;li.append(s);}
     ul.append(li);}
    td.append(ul);tr.after(open);
   };
  }
 }
 async function load(){
  if(busy||!form)return;busy=true;status.textContent='Consultando…';
  const q=new URLSearchParams();for(const [k,v] of new FormData(form))if(String(v).trim())q.set(k,String(v).trim());
  try{
   const r=await fetch('/api/audit?'+q,{cache:'no-store'});const d=await r.json().catch(()=>({}));
   if(!r.ok)throw Error(d.error||'No se pudo consultar la bitácora (HTTP '+r.status+').');
   rows=d.rows||[];fill(form.elements.user,d.users||[]);fill(form.elements.module,d.modules||[]);fill(form.elements.action,d.actions||[]);
   render();loaded=true;
   status.textContent=rows.length===0?'Sin movimientos con esos filtros.':rows.length+(rows.length===1?' movimiento':' movimientos')+(d.more?' (se muestran los 2000 más recientes; reduzca las fechas o use filtros).':'.');
  }catch(e){status.textContent=e.message;}
  finally{busy=false;}
 }
 async function exportExcel(){
  if(!rows.length){status.textContent='No hay movimientos para exportar.';return;}
  const head=['Fecha y hora','Usuario','Perfil','Módulo','Acción','Documento','Detalle','Resultado','Autorizó','Equipo','Cambios'];
  const data=rows.map(r=>[r.at,r.user||'',r.profile||'',r.module,r.action,r.document||'',r.detail||'',RESULT[r.result]||r.result,r.authorizedBy||'',place(r.ip),
   changes(r).map(([n,a,b])=>n+': '+(a??'')+(a!=null&&b!=null?' → ':'')+(b??'')).join(' | ')]);
  const name='Bitacora_POS365_'+form.elements.from.value+'_a_'+form.elements.to.value;
  try{
   if(typeof window.buildCediWorkbook!=='function')throw Error('sin Excel');
   const file=await window.buildCediWorkbook([{name:'Bitácora',data:[head,...data],money:-1,widths:[20,16,18,20,26,28,50,12,14,16,70]}]);
   const blob=file instanceof Blob?file:new Blob([file],{type:'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'});
   const a=document.createElement('a');a.href=URL.createObjectURL(blob);a.download=name+'.xlsx';document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(a.href),5000);
  }catch{
   const csv='﻿'+[head,...data].map(r=>r.map(v=>'"'+String(v).replace(/"/g,'""')+'"').join(';')).join('\r\n');
   const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([csv],{type:'text/csv;charset=utf-8'}));a.download=name+'.csv';document.body.append(a);a.click();a.remove();
  }
  status.textContent='Exportados '+rows.length+' movimientos.';
 }
 window.sqlAuditLogInstall=host=>{
  panel=host;panel.classList.add('audit-log');if(!style.isConnected)document.head.append(style);
  const intro=document.createElement('p');intro.textContent='Cada entrada al sistema, clave equivocada, bloqueo y cambio de usuarios, perfiles, permisos y cajas queda aquí con quién lo hizo y desde qué equipo. Nadie puede modificar ni borrar estos registros.';
  form=document.createElement('form');
  const from=document.createElement('input');from.type='date';from.name='from';from.value=back(7);
  const to=document.createElement('input');to.type='date';to.name='to';to.value=today();
  const result=select('result','Todos');result.add(new Option('Permitido','ok'));result.add(new Option('Rechazado','denied'));result.add(new Option('Falló','failed'));
  const text=document.createElement('input');text.type='search';text.name='q';text.placeholder='Documento, detalle o usuario';
  const go=document.createElement('button');go.type='submit';go.textContent='Consultar';go.className='primary';
  const excel=document.createElement('button');excel.type='button';excel.textContent='Exportar a Excel';excel.onclick=exportExcel;
  const buttons=document.createElement('div');buttons.className='al-buttons';buttons.append(go,excel);
  form.append(field('Desde',from),field('Hasta',to),field('Usuario',select('user','Todos')),field('Módulo',select('module','Todos')),field('Acción',select('action','Todas')),field('Resultado',result),field('Buscar',text,'al-text'),buttons);
  form.onsubmit=e=>{e.preventDefault();load();};
  status=document.createElement('p');status.className='al-status';status.setAttribute('role','status');
  const scroll=document.createElement('div');scroll.className='al-scroll';
  table=document.createElement('table');const hr=table.createTHead().insertRow();
  for(const h of ['Fecha y hora','Usuario','Perfil','Módulo','Acción','Documento','Detalle','Resultado','Autorizó','Equipo']){const th=document.createElement('th');th.textContent=h;hr.append(th);}
  table.createTBody();scroll.append(table);
  panel.append(intro,form,status,scroll);
 };
 window.sqlAuditLogRefresh=()=>{if(form&&!busy)load();};
})();
