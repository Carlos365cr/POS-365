// Article spreadsheet import uses the same catalog and confirmed snapshot as Articles.
const articleTemplateHeaders=['Código proveedor','Código de barras','Nombre','Código CABYS','Código contacto','Cantidad por caja','Precio 1','Volumen','Categoría 1','Categoría 2','Categoría 3','Categoría 4','% ESP'];
const articleTemplateKeys=['supplierCode','barcode','name','cabys','contactCode','box','price','volume','category1','category2','category3','category4','expected'];
function readArticleTemplateRows(rows){
 const normalize=v=>String(v||'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase().replace(/\*/g,'').trim();
 const first=rows[0]?.cells||[];
 const old=first.slice(8).every(c=>!String(c?.text||'').trim());if(!articleTemplateHeaders.slice(0,old?8:13).every((header,i)=>normalize(first[i]?.text)===normalize(header)))throw Error('Use las columnas de la plantilla descargable, en el mismo orden. También se acepta la plantilla anterior de ocho columnas.');
 const result=rows.slice(1).map(row=>{
  const values={},parseErrors=[];
  articleTemplateKeys.forEach((key,i)=>{try{values[key]=[0,1,3,4].includes(i)?purchaseExcelCode(row.cells[i]):String(row.cells[i]?.text??'').trim();}catch(error){values[key]=String(row.cells[i]?.text??'');parseErrors.push(articleTemplateHeaders[i]+': '+error.message);}});
  const percent=row.cells[12];if(percent?.numeric&&/%/.test(percent.format||''))values.expected=String(Number(percent.text)*100);else values.expected=String(values.expected||'').replace(/%$/, '').trim();return {number:row.number,values,parseErrors};
 });
 if(!result.length)throw Error('La hoja no tiene productos. Complete la plantilla y vuelva a cargarla.');
 return result;
}
function validateArticleTemplateRows(rows){
 const contacts=captureContactsState()?.records||[],byContact=new Map(),aliases=new Map(),barcodes=new Map(),providerCodes=new Map();
 const put=(map,key,value)=>{if(key){const list=map.get(key)||[];list.push(value);map.set(key,list);}};
 for(const c of contacts){put(byContact,String(c.code).trim(),c);for(const alias of new Set([c.id,c.code,c.name].filter(Boolean)))put(aliases,alias,c);}
 const pair=(id,code)=>JSON.stringify([id,code]),byId=new Map(contacts.map(c=>[c.id,c]));
 for(const product of allArticleRecords()){
  for(const code of new Set([product.barcode,...(product.codes||[]).filter(c=>c!==product.code)].filter(Boolean)))put(barcodes,code,product.name);
  const assigned=purchaseSupplierValue(product),matches=aliases.get(assigned)||[],supplier=byId.get(assigned)|| (matches.length===1?matches[0]:null);
  const vendorCode=String(product.details?.general?.find(f=>f[0]==='referencia')?.[1]||'').trim();
  if(supplier&&vendorCode)put(providerCodes,pair(supplier.id,vendorCode),product.name);
 }
 const pendingBarcodes=new Map(),pendingPairs=new Map(),categories=[1,2,3,4].map(n=>new Set(categoryNames('categoria'+n)));
 const checked=rows.map(row=>{
  const v=row.values,errors=[...(row.parseErrors||[])],result={...row,errors,duplicate:false,providerProblem:false};
  const required=articleTemplateKeys.slice(0,5);required.forEach((key,i)=>{if(!v[key])errors.push('Falta '+articleTemplateHeaders[i]+'.');});
  if(v.name.length>1000)errors.push('El nombre supera 1000 caracteres.');
  if(v.cabys&&(!/^\d{13}$/.test(v.cabys)||!cabysCatalog?.has(v.cabys)))errors.push('CABYS no válido; elija un código del catálogo.');
  if(!cabysCatalog)errors.push('El catálogo CABYS no está disponible. Vuelva a validar.');
  const matching=byContact.get(v.contactCode)||[],contact=matching.length===1?matching[0]:null;
  result.contact=contact;
  if(!contact||contact.status!=='saved'||!contact.active||!contact.supplier){result.providerProblem=true;errors.push(!matching.length?'Proveedor no existe. Créelo en Contactos con el código '+(v.contactCode||'indicado')+'.':matching.length>1?'Código contacto ambiguo. Revise Contactos.':'El contacto debe estar activo y marcado como Proveedor en Contactos.');}
  for(let level=1;level<=4;level++){const value=v['category'+level]||'';if(value&&value!=='Sin asignar'&&!categories[level-1].has(value))errors.push('Categoría '+level+' no existe: '+value+'. Seleccione un valor del catálogo.');}
  for(const key of ['box','price','volume','expected']){const n=purchaseExcelNumber({text:v[key]});result[key]=n;if(n!==null&&(!Number.isFinite(n)||n<0||!Number.isSafeInteger(Math.round(n*1000000))||(key==='box'&&(!Number.isSafeInteger(n)||n<1))))errors.push(key==='box'?'Cantidad por caja debe ser un entero mayor que cero.':(key==='price'?'Precio 1':key==='expected'?'% ESP':'Volumen')+' debe ser un número igual o mayor que cero.');}
  if(barcodes.has(v.barcode)){result.duplicate=true;errors.push('Producto repetido: código de barras ya registrado en '+barcodes.get(v.barcode)[0]+'.');}
  if(contact&&providerCodes.has(pair(contact.id,v.supplierCode))){result.duplicate=true;errors.push('Producto repetido: este proveedor ya utiliza el código '+v.supplierCode+'.');}
  put(pendingBarcodes,v.barcode,result);if(contact&&v.supplierCode)put(pendingPairs,pair(contact.id,v.supplierCode),result);
  return result;
 });
 for(const [map,label]of [[pendingBarcodes,'código de barras'],[pendingPairs,'proveedor y código proveedor']])for(const group of map.values())if(group.length>1)for(const row of group){row.duplicate=true;row.errors.push('Producto repetido en la plantilla por '+label+'; filas '+group.slice(0,8).map(r=>r.number).join(', ')+(group.length>8?'…':'')+'.');}
 return checked;
}
function articleTemplateFreshFields(target,overrides={}){
 const clone=target.cloneNode(true);clone.reset();
 for(const input of clone.elements){
  if(['text','number','search','date','textarea','datetime-local','hidden'].includes(input.type))input.value='';
  if(input.tagName==='SELECT'){const empty=[...input.options].find(o=>!o.value||o.textContent.toLowerCase().includes('sin asignar'));if(empty)input.value=empty.value;}
  if(input.type==='checkbox')input.checked=input.name==='incluyeIVA'||input.name==='tipo'&&input.value==='Producto'||input.name==='bodega'&&warehouseDirectory.some(w=>w.key===input.value&&w.active);
  if(input.type==='radio')input.checked=input.name==='articuloOperacion'&&input.value==='inclusion';
 }
 const fields=captureTrialForm(clone);
 for(const [name,value]of Object.entries(overrides)){const match=fields.find(f=>f[0]===name);if(match)match[1]=String(value);else fields.push([name,String(value),null]);}
 return fields;
}
function createArticleTemplateProducts(rows){
 const taken=new Set(allArticleRecords().flatMap(p=>[p.code,p.barcode,...(p.codes||[])]).concat(rows.map(r=>r.values.barcode))),now=new Date();
 let next=allArticleRecords().reduce((max,p)=>/^\d{1,12}$/.test(p.code)?Math.max(max,Number(p.code)):max,0)+1;
 const generalBase=articleTemplateFreshFields(form),costsBase=articleTemplateFreshFields(costsForm),pricesBase=articleTemplateFreshFields(priceForm,{lista0_moneda:'Colón'});
 const fields=(base,updates)=>{const copy=base.map(f=>[...f]);for(const [name,value]of Object.entries(updates)){const item=copy.find(f=>f[0]===name);if(item)item[1]=String(value);else copy.push([name,String(value),null]);}return copy;};
 return rows.map(row=>{
  const v=row.values;let code;do{code=String(next++).padStart(5,'0');}while(taken.has(code));taken.add(code);
  let product={restrictionKey:crypto.randomUUID(),code,barcode:v.barcode,name:v.name,cabys:v.cabys,codes:[code,v.barcode],price:null,currency:'Colón',includesVAT:true,stockByWarehouse:{},availableStock:0,createdAt:now.toISOString(),details:{
   general:fields(generalBase,{codigo:code,barras:v.barcode,nombre:v.name,cabys:v.cabys,cabysDescripcion:cabysCatalog.get(v.cabys)[1],referencia:v.supplierCode,proveedor:row.contact.id,fabricante:'',...Object.fromEntries([1,2,3,4].map(n=>['categoria'+n,v['category'+n]==='Sin asignar'?'':v['category'+n]||''])),caja:row.box??1,paquete:1,volumen:row.volume??'',unidadVolumen:'',disponible:0,apartados:0,total:0}),
   costs:costsBase.map(f=>[...f]),prices:fields(pricesBase,{lista0_especial:row.expected??''}),promotions:{scannerEnabled:false,scaleEnabled:false},pendingGainIndices:[]}};
  if(row.price!==null){const tax=cabysCatalog.get(v.cabys)[2];product=withPurchasePrice1(product,row.price,now,tax==='Exento'?0:tax);}
  return product;
 });
}
async function buildArticleTemplateWorkbook(){
 const categories=[1,2,3,4].map(n=>['Sin asignar',...new Set(categoryNames('categoria'+n).filter(v=>v&&v!=='Sin asignar'))]);
 const catalog=[['Categoría 1','Categoría 2','Categoría 3','Categoría 4'],...Array.from({length:Math.max(...categories.map(c=>c.length))},(_,i)=>categories.map(c=>c[i]||''))];
 return buildCediWorkbook([
  {name:'Artículos',widths:[22,24,42,22,22,22,18,18,24,24,24,24,18],textColumns:[0,1,2,3,4,8,9,10,11],data:[articleTemplateHeaders,Array(13).fill('')],validations:[...[1,2,3,4].map(n=>({range:String.fromCharCode(72+n)+'2:'+String.fromCharCode(72+n)+'15001',formula:'Categorias'+n})),{range:'M2:M15001',type:'decimal',formula:'0',error:'Use un porcentaje igual o mayor que cero, o deje la celda vacía.',prompt:'Porcentaje esperado de Precio 1. Escriba 20 para 20%.'}]},
  {name:'Instrucciones',widths:[27,95],data:[['Campo','Cómo completarlo'],
   ...articleTemplateHeaders.map((h,i)=>[h,i<5?'Obligatorio. '+['Código del producto utilizado por ese proveedor. Puede repetirse para otro proveedor.','Conservar ceros iniciales; no debe existir en el catálogo.','Nombre del producto.','Código de 13 dígitos del catálogo CABYS.','Código de un contacto existente, activo y marcado como Proveedor.'][i]:i<8?['Opcional; se usa 1 si se deja vacío. Entero mayor que cero.','Opcional; colones, IVA incluido. Se aplica el redondeo de Precio 1 configurado en el sistema. Si falta, queda sin precio.','Opcional; se guarda en Volumen del artículo. No asigna una unidad de volumen.'][i-5]:i<12?'Opcional. Seleccione una categoría del desplegable; vacío significa Sin asignar. El sistema revalida el catálogo al cargar y procesar.':'Opcional. Porcentaje esperado de Precio 1: escriba 20 para 20%. Se guarda en el mismo % ESP de Artículos, respetando la configuración de precios. Vacío queda sin asignar.']),
   ['Revisión','Cargue la hoja Artículos, revise las filas y quite las incorrectas o repetidas antes de Procesar. No se modifica ningún artículo existente.'],['Códigos','Las primeras cinco columnas tienen formato Texto. Pegue valores, sin fórmulas.'],['Categorías','Los desplegables incluyen el catálogo vigente al descargar. Si se modifica el catálogo, descargue una plantilla nueva. No se crean categorías desde Excel.'],['Inventario','La creación no registra compras ni entradas; los nuevos artículos empiezan con existencia cero.']]},
  {name:'Catálogos',hidden:true,widths:[30,30,30,30],data:catalog}
 ],{names:categories.map((list,i)=>({name:'Categorias'+(i+1),formula:"'Catálogos'!$"+String.fromCharCode(65+i)+'$2:$'+String.fromCharCode(65+i)+'$'+(list.length+1)}))});
}
function installArticleTemplateImport(){
 const panel=document.createElement('section');panel.className='article-template-panel';panel.setAttribute('aria-labelledby','article-template-title');
 panel.innerHTML='<div><h3 id="article-template-title">Crear artículo con plantilla</h3><small>Excel · Revise los productos antes de incluirlos.</small></div><div class="actions"><button type="button" data-template-download>Descargar plantilla</button><button type="button" data-template-upload>Cargar plantilla</button><button type="button" data-template-resume hidden>Revisar carga</button></div><p data-template-status role="status" hidden></p><input type="file" data-template-file hidden accept=".xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet">';
 const warehouseFieldset=form.querySelector('#art-bodegas').closest('fieldset');
 const locationGroup=document.createElement('div');locationGroup.className='article-template-location';
 warehouseFieldset.before(locationGroup);locationGroup.append(warehouseFieldset,panel);
 const style=document.createElement('style');style.textContent=`
 #articulos-cedi .article-template-location{min-width:0;display:flex;flex-direction:column;gap:8px;align-self:start}#articulos-cedi .article-template-location>fieldset{margin:0}
 #articulos-cedi .article-template-panel{border:1px solid var(--line);background:var(--soft);border-radius:8px;display:flex;align-items:center;gap:6px 10px;flex-wrap:wrap;padding:8px 10px;margin:0;color:var(--ink);min-width:0}
 #articulos-cedi .article-template-panel h3{font-size:14px;margin:0 0 3px}#articulos-cedi .article-template-panel .actions{margin-left:auto;flex-wrap:wrap}#articulos-cedi .article-template-panel p{flex-basis:100%;margin:0}
 #articulos-cedi .article-template-dialog{width:min(1360px,calc(100vw - 32px));max-height:92dvh;padding:16px;overflow:auto}#articulos-cedi .article-template-dialog header{margin-bottom:8px}
 #articulos-cedi .article-template-controls{display:flex;align-items:end;gap:10px;flex-wrap:wrap;margin-bottom:10px}#articulos-cedi .article-template-controls label{flex:1;min-width:150px;max-width:400px}#articulos-cedi .article-template-controls select{width:100%}
 #articulos-cedi .article-template-scroll{overflow:auto;max-height:55dvh;border:1px solid var(--line);border-radius:6px}#articulos-cedi .article-template-scroll table{table-layout:auto;min-width:1080px;margin:0;font-size:12px}#articulos-cedi .article-template-scroll th{position:sticky;top:0;background:var(--soft);z-index:1;white-space:nowrap}#articulos-cedi .article-template-scroll td{padding:6px;max-width:220px}#articulos-cedi .article-template-scroll td:nth-child(4){min-width:170px}#articulos-cedi .article-template-scroll td:last-child{min-width:200px}
 #articulos-cedi .article-template-scroll tr[data-invalid] td{background:light-dark(#fff8e6,#42351e)}#articulos-cedi .article-template-error{color:light-dark(#9c2424,#ffb9b9)}#articulos-cedi .article-template-dialog footer{display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-top:12px;padding-top:12px;border-top:1px solid var(--line)}#articulos-cedi .article-template-dialog [data-template-page]{margin-right:auto}
 @media(max-width:640px){#articulos-cedi .article-template-panel .actions{margin-left:0}#articulos-cedi .article-template-dialog{width:calc(100vw - 16px);padding:10px}#articulos-cedi .article-template-dialog button{min-height:36px}}
 `;panel.append(style);
 const dialog=document.createElement('dialog');dialog.className='cabys-dialog article-template-dialog';dialog.setAttribute('aria-labelledby','article-template-review-title');
 dialog.innerHTML='<header><h3 id="article-template-review-title">Revisar artículos de la plantilla</h3><button type="button" data-template-back>Regresar · Esc</button></header><div class="article-template-controls"><label>Hoja<select data-template-sheet></select></label><label>Mostrar<select data-template-filter><option value="all">Todas las filas</option><option value="error">Con errores</option><option value="valid">Listas para incluir</option></select></label><button type="button" data-template-validate>Volver a validar</button><button type="button" data-template-contacts>Ir a Contactos</button></div><p>Los primeros cinco campos son obligatorios. Cantidad por caja vacía = 1. Precio 1 en colones, IVA incluido; se aplica el redondeo configurado. Categorías y % ESP de Precio 1 son opcionales. Puede corregir las filas aquí o quitarlas. El inventario inicia en cero.</p><p data-template-summary role="status"></p><div class="article-template-scroll"><table><thead><tr><th>Fila</th><th>Código proveedor</th><th>Código de barras</th><th>Nombre</th><th>Código CABYS</th><th>Código contacto</th><th>Cant. x caja</th><th>Precio 1</th><th>Volumen</th><th>Categoría 1</th><th>Categoría 2</th><th>Categoría 3</th><th>Categoría 4</th><th>% ESP</th><th>Revisión / acción</th></tr></thead><tbody></tbody></table></div><footer><button type="button" data-template-prev>Anterior</button><span data-template-page></span><button type="button" data-template-next>Siguiente</button><button type="button" data-template-discard>Descartar carga</button><button type="button" data-template-process class="primary">Procesar artículos</button></footer>';root.append(dialog);
 const notice=document.createElement('dialog');notice.className='cabys-dialog';notice.setAttribute('aria-labelledby','article-template-notice-title');notice.innerHTML='<header><h3 id="article-template-notice-title"></h3></header><p></p><ul></ul><button type="button">Aceptar</button>';root.append(notice);notice.querySelector('button').onclick=()=>notice.close();
 const q=s=>dialog.querySelector(s),status=panel.querySelector('[data-template-status]'),fileInput=panel.querySelector('[data-template-file]');
 let workbook=null,rows=[],checked=[],page=0,busy=false,filename='',selectedSheet='',sheetDrafts=new Map();
 function showNotice(title,message,items=[]){notice.querySelector('h3').textContent=title;notice.querySelector('p').textContent=message;const list=notice.querySelector('ul');list.replaceChildren();for(const text of items.slice(0,30)){const li=document.createElement('li');li.textContent=text;list.append(li);}if(items.length>30){const li=document.createElement('li');li.textContent='Hay más avisos en la tabla de revisión.';list.append(li);}if(!notice.open)notice.showModal();}
 function validateVisible(){
  checked=validateArticleTemplateRows(rows);const errors=checked.filter(r=>r.errors.length);q('[data-template-summary]').textContent=filename+' · '+rows.length+' filas · '+(rows.length-errors.length)+' listas · '+errors.length+' por corregir.';
  for(const tr of q('tbody').rows){const row=checked.find(r=>String(r.number)===tr.dataset.templateRow);if(!row)continue;if(row.errors.length)tr.dataset.invalid='';else delete tr.dataset.invalid;const message=tr.lastElementChild.querySelector('div');message.textContent=row.errors.join(' ')||('Listo · '+row.contact.name);message.className=row.errors.length?'article-template-error':'';}
  q('[data-template-process]').disabled=busy||!rows.length||errors.length>0;
 }
 function render(){
  checked=validateArticleTemplateRows(rows);const errors=checked.filter(r=>r.errors.length),mode=q('[data-template-filter]').value,visible=checked.filter(r=>mode==='all'||(mode==='error'?r.errors.length:!r.errors.length));
  page=Math.max(0,Math.min(page,Math.ceil(visible.length/30)-1));q('[data-template-summary]').textContent=filename+' · '+rows.length+' filas · '+(rows.length-errors.length)+' listas · '+errors.length+' por corregir.';
  const body=q('tbody');body.replaceChildren();for(const row of visible.slice(page*30,page*30+30)){
   const tr=body.insertRow();tr.dataset.templateRow=String(row.number);if(row.errors.length)tr.dataset.invalid='';tr.insertCell().textContent=row.number;
   for(const [i,key]of articleTemplateKeys.entries()){const category=i>=8&&i<=11,input=document.createElement(category?'select':'input');if(category){input.append(new Option('Sin asignar',''));for(const value of categoryNames('categoria'+(i-7)))input.add(new Option(value,value));if(row.values[key]&&row.values[key]!=='Sin asignar'&&![...input.options].some(o=>o.value===row.values[key]))input.add(new Option(row.values[key]+' · No existe',row.values[key]));}else input.type='text';input.value=row.values[key]==='Sin asignar'?'':row.values[key];input.dataset.templateField=key;input.setAttribute('aria-label',articleTemplateHeaders[i]+' · fila '+row.number);if([5,6,7,12].includes(i))input.inputMode='decimal';tr.insertCell().append(input);input.oninput=()=>{const original=rows.find(r=>r.number===row.number);original.values[key]=input.value.trim();original.parseErrors=(original.parseErrors||[]).filter(e=>!e.startsWith(articleTemplateHeaders[i]+':'));validateVisible();};if(category)input.onchange=input.oninput;}
   const last=tr.insertCell(),message=document.createElement('div');message.textContent=row.errors.join(' ')||('Listo · '+row.contact.name);if(row.errors.length)message.className='article-template-error';const remove=document.createElement('button');remove.type='button';remove.textContent='Quitar fila';remove.setAttribute('aria-label','Quitar fila '+row.number);remove.onclick=()=>{rows=rows.filter(r=>r.number!==row.number);render();};last.append(message,remove);
  }
  q('[data-template-page]').textContent=visible.length?'Página '+(page+1)+' de '+Math.ceil(visible.length/30)+' · '+visible.length+' filas':'Sin filas';
  q('[data-template-prev]').disabled=busy||page===0;q('[data-template-next]').disabled=busy||(page+1)*30>=visible.length;q('[data-template-process]').disabled=busy||!rows.length||errors.length>0;
  panel.querySelector('[data-template-resume]').hidden=!workbook;
 }
 function announceProblems(){const repeated=checked.filter(r=>r.duplicate),invalid=checked.filter(r=>r.errors.length);if(repeated.length)showNotice('Producto repetido','Quite o corrija las filas señaladas antes de procesar.',repeated.map(r=>'Fila '+r.number+' · '+r.values.name+': '+r.errors.filter(e=>e.startsWith('Producto repetido')).join(' ')));else if(invalid.length)showNotice(invalid.some(r=>r.providerProblem)?'Revise los proveedores':'Revise la plantilla','Los artículos no se han guardado.',invalid.map(r=>'Fila '+r.number+' · '+r.values.name+': '+r.errors.join(' ')));}
 async function loadSheet(){const key=q('[data-template-sheet]').value;rows=sheetDrafts.has(key)?sheetDrafts.get(key):readArticleTemplateRows(await workbook.rows(workbook.sheets[Number(key)]));page=0;render();announceProblems();}
 async function openFile(file){
  if(busy||!file)return;if(!/\.xlsx$/i.test(file.name)||file.size>10000000){showNotice('No se pudo cargar','Seleccione un archivo Excel .xlsx de hasta 10 MB.');return;}
  busy=true;status.hidden=false;status.textContent='Leyendo plantilla…';panel.querySelector('[data-template-upload]').disabled=true;
  try{const book=await openPurchaseXlsx(new Uint8Array(await file.arrayBuffer()),{columns:13,maxRows:15000,raw:true,rejectFormulas:true});if(!cabysCatalog)await loadCabysCatalog();
   const first=Math.max(0,book.sheets.findIndex(s=>normalizeCabysText(s.name)==='articulos')),newRows=readArticleTemplateRows(await book.rows(book.sheets[first]));
   workbook=book;filename=file.name;sheetDrafts=new Map();rows=newRows;q('[data-template-sheet]').replaceChildren(...book.sheets.map((s,i)=>new Option(s.name,String(i))));q('[data-template-sheet]').value=String(first);selectedSheet=String(first);q('[data-template-filter]').value='all';page=0;busy=false;render();status.textContent='Carga en revisión: '+filename+'.';if(!dialog.open)dialog.showModal();announceProblems();
  }catch(error){status.textContent='No se cargó el archivo. '+error.message;showNotice('No se pudo cargar',error.message);}finally{busy=false;panel.querySelector('[data-template-upload]').disabled=false;fileInput.value='';}
 }
 panel.querySelector('[data-template-download]').onclick=async()=>{try{downloadCashOutExport('POS365-plantilla-articulos.xlsx','application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',await buildArticleTemplateWorkbook());}catch(error){showNotice('No se pudo descargar',error.message);}};
 panel.querySelector('[data-template-upload]').onclick=()=>fileInput.click();fileInput.onchange=()=>openFile(fileInput.files[0]);
 panel.querySelector('[data-template-resume]').onclick=()=>{render();if(!dialog.open)dialog.showModal();};
 q('[data-template-sheet]').onfocus=()=>{selectedSheet=q('[data-template-sheet]').value;};q('[data-template-sheet]').onchange=async()=>{if(busy)return;sheetDrafts.set(selectedSheet,rows);try{await loadSheet();selectedSheet=q('[data-template-sheet]').value;}catch(error){q('[data-template-sheet]').value=selectedSheet;showNotice('No se pudo leer la hoja',error.message);}};
 q('[data-template-filter]').onchange=()=>{page=0;render();};q('[data-template-prev]').onclick=()=>{page--;render();};q('[data-template-next]').onclick=()=>{page++;render();};
 q('[data-template-validate]').onclick=async()=>{if(!cabysCatalog)await loadCabysCatalog();render();announceProblems();};q('[data-template-back]').onclick=()=>{if(!busy)dialog.close();};dialog.addEventListener('cancel',e=>{if(busy)e.preventDefault();});
 q('[data-template-contacts]').onclick=()=>{dialog.close();[...menu.children].find(item=>item.textContent.trim()==='Contactos')?.click();status.textContent='Cree o active el proveedor en Contactos y vuelva a Revisar carga.';};
 q('[data-template-discard]').onclick=()=>{rows=[];checked=[];workbook=null;sheetDrafts.clear();panel.querySelector('[data-template-resume]').hidden=true;status.textContent='Carga descartada. No se crearon artículos.';dialog.close();};
 q('[data-template-process]').onclick=async()=>{
  if(busy)return;render();if(!rows.length||checked.some(r=>r.errors.length)){announceProblems();return;}
  const products=createArticleTemplateProducts(checked),catalogBefore=new Map(savedTrialProducts),pendingBefore=xmlPendingArticles.slice(),before=savedTrialSnapshot,previousLocal=localStorage.getItem(trialStorageKey),previousEdits=trialHasEdits;
  if(savedTrialProducts.size+products.length>50000){showNotice('No se procesó','El catálogo supera los 50 000 artículos admitidos por esta versión.');return;}
  const proposed={...before,products:[...savedTrialProducts.values(),...products]};if(new TextEncoder().encode(JSON.stringify(proposed)).byteLength>128*1024*1024){showNotice('No se procesó','El catálogo supera el tamaño admitido. Reduzca la carga.');return;}
  busy=true;dialog.inert=true;trialHasEdits=true;q('[data-template-summary]').textContent='Guardando '+products.length+' artículos…';
  try{
   products.forEach(p=>savedTrialProducts.set(p.barcode,p));await persistPurchaseConfirmed();
   refreshPosLookup();refreshPosSale();refreshDynamics();refreshPurchaseProducts();refreshArticleProperties();refreshPromotions();
   rows=[];checked=[];workbook=null;sheetDrafts.clear();panel.querySelector('[data-template-resume]').hidden=true;status.textContent=products.length+' artículos incluidos en el catálogo.';dialog.close();showNotice('Artículos incluidos',products.length+' artículos guardados. Ya están disponibles en los módulos que consultan el catálogo.');
  }catch(error){
   savedTrialProducts.clear();for(const [key,product]of catalogBefore)savedTrialProducts.set(key,product);xmlPendingArticles=pendingBefore;
   savedTrialSnapshot=before;trialHasEdits=previousEdits;try{if(previousLocal===null)localStorage.removeItem(trialStorageKey);else localStorage.setItem(trialStorageKey,previousLocal);}catch(_){}
   refreshPurchaseProducts();refreshArticleProperties();refreshDynamics();status.textContent='El guardado no se confirmó; la carga sigue en revisión.';showNotice('No se confirmó el guardado',error.message+' La revisión conserva las filas.');
  }finally{busy=false;dialog.inert=false;render();}
 };
}
