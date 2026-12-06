// Compras · Seleccione un archivo (schema 54): several files per purchase or return (photos, PDF, Excel, Word,
// anything up to 25 MB, at most 20). They are shown side by side under the field, each with ✕ to take it off. At
// Procesar each new file is uploaded and saved with the document (its id, type and number); the purchase mail takes
// them along, WhatsApp keeps only the report PDF. Modificación shows the saved files and can take some off; Consulta
// lists them with Descargar.
(()=>{
 const MAX_FILES=20,MAX_BYTES=25_000_000;
 let main=null,list=null,items=[];
 const style=document.createElement('style');style.textContent=`.pa-list{list-style:none;margin:6px 0 0;padding:0;display:flex;flex-wrap:wrap;gap:6px;max-width:100%}.pa-list[hidden]{display:none}.pa-list li{display:inline-flex;align-items:center;gap:6px;max-width:260px;min-width:0;padding:3px 4px 3px 9px;border:1px solid #d4e3d9;border-radius:999px;background:#fff;font-size:12.5px;line-height:1.2}.pa-list li span{min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.pa-list li small{color:#5c7268;white-space:nowrap}.pa-list button{padding:2px 8px;min-height:0;border-radius:999px;font-size:12px}.pa-list button.pa-x{width:24px;height:24px;padding:0;display:inline-grid;place-items:center;font-size:14px;line-height:1;color:#a12a2a;border:1px solid #e5c7c7;background:#fff}.pa-list button.pa-x:hover{background:#fbeaea}.pa-list .pa-note{border-style:dashed;color:#5c7268;padding-right:9px}.purchase-bottom>.pa-list{grid-column:1/-1;flex-wrap:nowrap;overflow-x:auto;margin:0;padding:1px 0 3px}.purchase-bottom>.pa-list li{flex:none}`;
 const size=n=>n>=1048576?(n/1048576).toFixed(1).replace('.',',')+' MB':Math.max(1,Math.round(n/1024))+' KB';
 const icon=(type,name)=>/^image\//i.test(type||'')||/\.(jpe?g|png|gif|bmp|webp|heic|heif|tiff?)$/i.test(name||'')?'🖼':/sheet|excel|csv/i.test(type||'')||/\.(xlsx?|csv)$/i.test(name||'')?'📊':/pdf/i.test(type||'')||/\.pdf$/i.test(name||'')?'📕':'📄';
 const download=item=>{const a=document.createElement('a');a.href='/api/purchases/original/attachments/'+encodeURIComponent(item.id);a.download=item.name;document.body.append(a);a.click();a.remove();};
 function row(item,removable){
  const li=document.createElement('li');li.title=item.name+' · '+size(item.size);
  const name=document.createElement('span');name.textContent=icon(item.type,item.name)+' '+item.name;
  const info=document.createElement('small');info.textContent=size(item.size);li.append(name,info);
  if(item.id&&!item.staged){const b=document.createElement('button');b.type='button';b.textContent='Descargar';b.onclick=()=>download(item);li.append(b);}
  if(removable){const b=document.createElement('button');b.type='button';b.className='pa-x';b.textContent='✕';b.title='Eliminar '+item.name;b.setAttribute('aria-label','Eliminar '+item.name);b.onclick=()=>{items=items.filter(x=>x!==item);render();};li.append(b);}
  return li;
 }
 function render(){if(!list)return;list.replaceChildren(...items.map(item=>row(item,true)));list.hidden=!items.length;}
 // The list is one row across the bottom of the Compras screen, under the totals (Consulta is a disabled copy of it, so its field is skipped).
 function setup(){
  if(list?.isConnected)return true;
  const input=[...document.querySelectorAll('input[name="compraAdjunto"]')].find(node=>!node.disabled);if(!input)return false;
  main=input.closest('main');input.multiple=true;if(!style.isConnected)document.head.append(style);
  list=document.createElement('ul');list.className='pa-list';list.hidden=true;const label=input.closest('label');(input.closest('.purchase-bottom')||label?.parentElement||input.parentElement).append(list);
  render();return true;
 }
 document.addEventListener('change',event=>{
  const input=event.target;if(input?.name!=='compraAdjunto'||input.disabled||!setup())return;
  const problems=[];
  for(const file of input.files){
   if(items.length>=MAX_FILES){problems.push('Se permiten hasta '+MAX_FILES+' archivos.');break;}
   if(file.size>MAX_BYTES){problems.push(file.name+' supera 25 MB.');continue;}
   if(!file.size){problems.push(file.name+' está vacío.');continue;}
   items.push({file,name:file.name,type:file.type,size:file.size});
  }
  input.value='';render();
  const status=main?.querySelector('[data-purchase-status]');if(problems.length&&status)status.textContent=problems.join(' ');
 },true);
 // Procesar: uploads the new files and returns the ids of all of them, in order, for the purchase.
 window.sqlPurchaseAttachmentsCommit=async status=>{
  setup();
  for(const [index,item] of items.entries()){
   if(item.id)continue;
   if(status)status.textContent='Subiendo archivo '+(index+1)+' de '+items.length+': '+item.name+'…';
   const form=new FormData();form.append('file',item.file,item.name);
   const r=await fetch('/api/purchases/original/attachments',{method:'POST',body:form,cache:'no-store'});const d=await r.json().catch(()=>({}));
   if(!r.ok)throw Error(d.error||'No se pudo subir '+item.name+' (HTTP '+r.status+').');
   Object.assign(item,{id:d.id,size:d.size,type:d.type,file:null,staged:true});
  }
  render();
  return items.map(item=>item.id);
 };
 window.sqlPurchaseAttachmentsReset=()=>{setup();items=[];render();};
 window.sqlPurchaseAttachmentsLoad=record=>{setup();items=(record.attachments||[]).map(a=>({...a}));render();};
 // Consulta / Exclusión: the files of the document with Descargar (the screen is a read-only copy).
 window.sqlPurchaseAttachmentsView=(view,record)=>{
  const input=view.querySelector('input[name="compraAdjunto"]');if(!input)return;
  view.querySelector('.pa-list')?.remove();
  const box=document.createElement('ul');box.className='pa-list';const label=input.closest('label');(input.closest('.purchase-bottom')||label?.parentElement||input.parentElement).append(box);
  const files=record.attachments||[];
  for(const item of files)box.append(row(item,false));
  if(!files.length){const li=document.createElement('li');li.className='pa-note';li.textContent=record.attachmentName?'Archivo anotado antes de guardar archivos: '+record.attachmentName+' (no se guardó el archivo).':'Sin archivos adjuntos.';box.append(li);}
  const button=label?.nextElementSibling;if(button&&button.tagName==='BUTTON'){button.disabled=!files.length;button.onclick=()=>{if(files.length===1)download(files[0]);else box.scrollIntoView({block:'nearest'});};}
 };
})();
