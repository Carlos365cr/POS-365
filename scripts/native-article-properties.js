
const propStatus=main.querySelector('[data-prop-status]'),propCount=main.querySelector('[data-prop-count]');
const propSelected=new Set();let propRows=[],propFiltered=[],propPage=0,propBusy=false,propLoading=false,propLoadSequence=0;
const propField=(p,section,name)=>p[section]?.find(f=>f[0]===name)?.[1]??'';
const propGeneral=(p,name)=>propField(p,'general',name);
const propNormalize=s=>String(s??'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase().trim();
const propQuery=s=>main.querySelector(s);
async function propApi(path,opt){const r=await fetch('/api/catalog/'+path,{cache:'no-store',...opt});const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||'HTTP '+r.status);return d;}
function propMessage(msg){propStatus.textContent=msg;}
// Proveedor and Fabricante are contacts (Contactos): the article keeps the contact's id and every list,
// column, filter and batch change shows and uses the contact's name, the same as Artículos.
let propContacts=new Map();
const propNone=v=>!v||v==='Sin asignar';
const propPartyName=id=>propNone(id)?'':propContacts.get(id)?.name||Array.from(form.elements.proveedor?.options||[]).concat(Array.from(form.elements.fabricante?.options||[])).find(o=>o.value===id)?.textContent||id;
const propPartyLabel=id=>{const c=propContacts.get(id);return c?(c.code?c.code+' · ':'')+c.name:propPartyName(id);};
function propPartyOptions(name,first,assign){
 const flag=name==='proveedor'?'supplier':'manufacturer',ids=new Set();
 for(const [id,c] of propContacts)if(c[flag]&&(!assign||c.active))ids.add(id);
 if(!assign)for(const p of propRows){const v=propGeneral(p,name);if(!propNone(v))ids.add(v);}
 return [new Option(first,''),new Option('Sin asignar','__none__'),...[...ids].map(id=>[id,propPartyLabel(id)]).sort((a,b)=>a[1].localeCompare(b[1],'es',{sensitivity:'base'})).map(([id,label])=>new Option(label,id))];
}
function propOptions(){
 for(const el of main.querySelectorAll('select[data-prop-filter]')){
  const old=el.value,key=el.dataset.propFilter,name=key==='supplier'?'proveedor':key;
  if(name==='proveedor'||name==='fabricante'){el.replaceChildren(...propPartyOptions(name,'Todos',false));if([...el.options].some(o=>o.value===old))el.value=old;continue;}
  const values=new Set(propRows.map(p=>propGeneral(p,name)).filter(Boolean));
  for(const o of form.elements[name]?.options||[])if(o.value)values.add(o.value);
  el.replaceChildren(new Option('Todos',''),...[...values].sort().map(v=>new Option(v,v)));
  if(values.has(old))el.value=old;
 }
 propBatchOptions();
 // Proveedor, Fabricante and Nuevo valor also accept typed text that filters their list (as in Artículos).
 for(const el of [propQuery('[data-prop-filter=supplier]'),propQuery('[data-prop-filter=fabricante]'),propQuery('[data-prop-batch-value]')])window.sqlEnhanceCombo?.(el);
}
function propBatchOptions(){
 const name=propQuery('[data-prop-batch-field]').value,target=propQuery('[data-prop-batch-value]'),old=target.value;
 if(name==='proveedor'||name==='fabricante'){target.replaceChildren(...propPartyOptions(name,'Seleccione',true));if([...target.options].some(o=>o.value===old))target.value=old;return;}
 const values=new Set(propRows.map(p=>propGeneral(p,name)).filter(Boolean));
 for(const o of form.elements[name]?.options||[])if(o.value)values.add(o.value);
 target.replaceChildren(new Option('Seleccione',''),...[...values].sort().map(v=>new Option(v,v)));
 if(values.has(old))target.value=old;
}
const propPhotoBox=document.createElement('div');propPhotoBox.className='property-batch';
propPhotoBox.innerHTML='<button type="button" data-prop-images-delete>Eliminar imágenes</button><button type="button" data-prop-images-suspend>Suspender imágenes</button>';
propQuery('.property-batch').after(propPhotoBox);
const propPhotos=()=>propRows.filter(p=>propSelected.has(p.id)&&p.hasPhoto);
// Existencia: the chosen active warehouse (Bodega principal by default) or the total of every warehouse;
// an article that never moved stock shows 0, and a negative balance shows as negative.
const propWarehouseLabel=document.createElement('label');propWarehouseLabel.textContent='Bodega';
const propWarehouse=document.createElement('select');propWarehouse.dataset.propWarehouse='';propWarehouse.dataset.warehouse='';
{const main=sqlPrincipalWarehouseKey();propWarehouse.append(new Option('Todas las bodegas',''),...warehouseDirectory.map(w=>new Option(w.name,w.key,w.key===main,w.key===main)));}
propWarehouseLabel.append(propWarehouse);propQuery('.property-filters').append(propWarehouseLabel);
propWarehouse.addEventListener('change',()=>propRender());
function propStock(p){
 const stock=p.stock||{},key=propWarehouse.value;
 const n=key?Number(Object.entries(stock).find(([k])=>k.localeCompare(key,'es',{sensitivity:'accent'})===0)?.[1]??0):Object.values(stock).reduce((a,b)=>a+Number(b),0);
 return Number.isFinite(n)?n.toLocaleString('es-CR',{maximumFractionDigits:3}):'';
}
// Lista de Excel: column A of the first visible sheet holds codes (internal, barcode or any other code of the
// article). While a list is loaded only its articles show, each once even if several of its codes are listed.
let propCodeList=null,propCodeFile='',propCodeSkipped=0;
const propCodeBox=document.createElement('div');propCodeBox.className='property-code-list';
propCodeBox.innerHTML='<input type="file" accept=".xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" data-prop-code-file hidden><button type="button" data-prop-code-load>Cargar Excel de códigos</button><button type="button" data-prop-code-clear hidden>Limpiar lista</button><span data-prop-code-info role="status"></span>';
propQuery('.property-filters').after(propCodeBox);
// Compact header: the Excel list and the checks share one row, and "Acción masiva" with its controls and the
// image buttons share another, so the product table keeps most of the screen.
const propToolbar=document.createElement('div');propToolbar.className='property-toolbar';propCodeBox.before(propToolbar);propToolbar.append(propCodeBox,propQuery('.checks'));
const propActions=document.createElement('div');propActions.className='property-actions';const propActionsTitle=propQuery('h3');propActionsTitle.before(propActions);propActions.append(propActionsTitle,...main.querySelectorAll('.property-batch'));
const propCodeStyle=document.createElement('style');propCodeStyle.textContent='#articulos-cedi .property-code-list{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:0 0 10px}#articulos-cedi .property-code-list [data-prop-code-info]{font-size:13px;color:#5b6472}#articulos-cedi .property-code-list.active [data-prop-code-info]{color:inherit;font-weight:600}#articulos-cedi .property-toolbar{display:flex;flex-wrap:wrap;align-items:center;gap:6px 18px;margin:0 0 6px}#articulos-cedi .property-toolbar>.property-code-list{margin:0}#articulos-cedi .property-actions{display:flex;flex-wrap:wrap;align-items:flex-end;gap:6px 10px;margin:0 0 6px;padding:6px 8px;background:var(--soft)}#articulos-cedi .property-actions>h3{margin:0 4px 6px 0;font-size:14px;white-space:nowrap}#articulos-cedi .property-actions .property-batch{display:flex;flex-wrap:wrap;align-items:flex-end;margin:0;padding:0;gap:6px 10px;background:none}#articulos-cedi .property-actions .property-batch label:not(.check){display:grid;grid-template-columns:minmax(170px,1fr) auto;column-gap:4px;font-size:12px}#articulos-cedi .property-actions .property-batch label:not(.check)>select{grid-row:2;grid-column:1}#articulos-cedi .property-actions .property-batch label:not(.check)>button{grid-row:2;grid-column:2}#articulos-cedi .property-actions .property-batch label.check{align-self:flex-end;padding-bottom:5px;font-size:13px;white-space:nowrap}#articulos-cedi .property-actions>.property-batch{flex:0 1 auto}#articulos-cedi .property-actions .property-batch label:not(.check)>.sql-combo{grid-row:2;grid-column:1;min-width:260px}#articulos-cedi .article-properties-view .sql-combo>input{width:100%;box-sizing:border-box}@media(min-width:701px){#articulos-cedi>main.article-properties-view:not([hidden]){display:flex;flex-direction:column;height:100%;min-height:0;overflow:hidden;padding:10px 14px;box-sizing:border-box}#articulos-cedi>main.article-properties-view>*{flex:none}#articulos-cedi .article-properties-view>h2{margin:0 0 6px;font-size:17px}#articulos-cedi .article-properties-view .property-filters{grid-template-columns:minmax(240px,2.2fr) repeat(7,minmax(0,1fr));gap:4px 8px;margin:0 0 6px}#articulos-cedi .article-properties-view .property-filters>label{grid-column:auto!important;font-size:12px}#articulos-cedi .article-properties-view .property-filters input,#articulos-cedi .article-properties-view .property-filters select,#articulos-cedi .article-properties-view .sql-combo>input,#articulos-cedi .property-actions select{padding:4px 6px;font-size:13px;min-height:0}#articulos-cedi .article-properties-view button{padding:4px 10px}#articulos-cedi .article-properties-view [data-prop-count]{margin:0 0 4px}#articulos-cedi .article-properties-view>.property-scroll{flex:1 1 auto;max-height:none;min-height:200px;margin:0 0 4px}#articulos-cedi .article-properties-view>.actions{margin:0}#articulos-cedi .article-properties-view>[data-prop-status]{margin:2px 0 0}#articulos-cedi .article-properties-view>[data-prop-status]:empty{display:none}}@media(min-width:701px) and (max-width:1250px){#articulos-cedi .article-properties-view .property-filters{grid-template-columns:repeat(6,minmax(0,1fr))}#articulos-cedi .article-properties-view .property-filters>label:first-child{grid-column:span 2!important}}';main.append(propCodeStyle);
const propCodeKey=c=>{let s=String(c??'').trim().toUpperCase();if(/^\d+$/.test(s))s=s.replace(/^0+(?=\d)/,'');return s;};
const propCodeKeys=p=>[p.code,p.barcode,...(Array.isArray(p.codes)?p.codes:[])].filter(c=>c!=null&&String(c).trim()!=='').map(propCodeKey);
function propCodeStatus(){
 const info=propQuery('[data-prop-code-info]');propCodeBox.classList.toggle('active',!!propCodeList);propQuery('[data-prop-code-clear]').hidden=!propCodeList;
 if(!propCodeList){info.textContent='Cargue un Excel con los códigos en la columna A para ver solo esos artículos.';return;}
 const found=new Set();for(const p of propRows)for(const k of propCodeKeys(p))if(propCodeList.has(k))found.add(k);
 const missing=[...propCodeList].filter(([k])=>!found.has(k)).map(([,code])=>code);
 const shown=propRows.filter(p=>propCodeKeys(p).some(k=>propCodeList.has(k))).length;
 info.textContent='Lista «'+propCodeFile+'»: '+propCodeList.size+' códigos, '+shown+' artículos.'+(missing.length?' No se encontraron '+missing.length+(propLoading?' (aún cargando)':'')+': '+missing.slice(0,10).join(', ')+(missing.length>10?'…':'')+'.':'')+(propCodeSkipped?' '+propCodeSkipped+' celdas no se pudieron leer como código.':'');
}
propQuery('[data-prop-code-load]').onclick=()=>propQuery('[data-prop-code-file]').click();
propQuery('[data-prop-code-file]').onchange=async e=>{
 const file=e.target.files?.[0];e.target.value='';if(!file)return;
 const load=propQuery('[data-prop-code-load]');load.disabled=true;propMessage('Leyendo Excel…');
 try{
  if(!/\.xlsx$/i.test(file.name))throw Error('El archivo debe ser Excel .xlsx.');
  const book=await openPurchaseXlsx(new Uint8Array(await file.arrayBuffer()),{columns:1,maxRows:20000,raw:true});
  const rows=await book.rows(book.sheets[0]),list=new Map();let skipped=0;
  rows.forEach((row,i)=>{let code;try{code=purchaseExcelCode(row.cells[0]);}catch{skipped++;return;}
   if(!code)return;if(i===0&&/^c[oó]digo|^code/i.test(code.normalize('NFC')))return;
   const key=propCodeKey(code);if(key&&!list.has(key))list.set(key,code);});
  if(!list.size)throw Error('La columna A del Excel no tiene códigos.');
  propCodeList=list;propCodeFile=file.name;propCodeSkipped=skipped;propPage=0;propSelected.clear();propRender();propMessage('');
 }catch(err){propMessage('No se cargó la lista: '+err.message);}finally{load.disabled=false;}
};
propQuery('[data-prop-code-clear]').onclick=()=>{propCodeList=null;propCodeFile='';propCodeSkipped=0;propPage=0;propSelected.clear();propRender();propMessage('');};
function propControls(){
 const n=propSelected.size,b=propQuery('[data-prop-batch-process]');b.disabled=propBusy||propLoading||!n;b.textContent='Procesar seleccionados ('+n+')';
 const all=propQuery('[data-prop-select-filtered]'),matching=propFiltered.filter(p=>propSelected.has(p.id)).length;
 all.checked=!!propFiltered.length&&matching===propFiltered.length;all.indeterminate=matching>0&&matching<propFiltered.length;all.disabled=propLoading;
 const photos=propPhotos(),suspend=propQuery('[data-prop-images-suspend]');
 propQuery('[data-prop-images-delete]').disabled=propBusy||propLoading||!photos.length;suspend.disabled=propBusy||propLoading||!photos.length;
 suspend.textContent=photos.length&&photos.every(p=>p.photoSuspended)?'Reactivar imágenes':'Suspender imágenes';
}
function propCost(p){
 const legacy={code:p.code,barcode:p.barcode,name:p.name,cabys:p.cabys,price:p.price,currency:p.currency,details:{general:p.general,costs:p.costs,prices:p.prices}};
 try{return getProductCurrentCost(legacy,costBasis.value);}catch{return null;}
}
function propPricing(p,driver,value){
 const n=Number(String(value).replace(',','.'));if(String(value).trim()===''||!Number.isFinite(n))throw Error('Número inválido.');
 const cost=propCost(p),tax=p.tax;
 if(driver==='gain'&&(cost==null||cost<=0||tax==null))throw Error('Configure costo e IVA SQL antes de calcular ganancia.');
 const price=driver==='gain'?normalizePrimaryPrice(priceFromGain(cost,p.includesVAT?tax:0,n),p.currency):normalizePrimaryPrice(n,p.currency);
 if(!Number.isFinite(price)||price<0)throw Error('Precio inválido.');
 return {price,gain:cost!=null&&cost>0&&tax!=null?gainFromPrice(cost,p.includesVAT?tax:0,price):null};
}
const propCore=[
 ['Código interno',p=>p.code],['Nombre',p=>p.name],['Código proveedor',p=>propGeneral(p,'referencia')],['Código de barras',p=>p.barcode],['SKU',p=>propGeneral(p,'sku')],['Nombre adicional',p=>propGeneral(p,'nombre2')],['Proveedor',p=>propPartyName(propGeneral(p,'proveedor'))],['Fabricante',p=>propPartyName(propGeneral(p,'fabricante'))],['CABYS',p=>p.cabys],
 ...[1,2,3,4].map(i=>['Categoría '+i,p=>propGeneral(p,'categoria'+i)]),
 ['Existencia',propStock],['Cantidad por caja',p=>{try{return getProductUnitsPerBox({details:{general:p.general,costs:p.costs,prices:p.prices}});}catch{return '';}}],
 ['% Gan.',p=>{try{return p.price==null?null:propPricing(p,'price',p.price).gain;}catch{return null;}}],['Precio 1',p=>p.price],['Costo sin IVA',propCost],['Costo con IVA',p=>{const c=propCost(p);return c==null||p.tax==null?null:c*(1+p.tax/100);}],
 ['Imagen',p=>p.hasPhoto?(p.photoSuspended?'Sí · suspendida':'Sí'):'No'],['Estado XML',()=> 'No integrado']
];
function propExtra(){
 if(!propQuery('[data-prop-all]').checked)return [];
 const out=[],seen=new Set();
 for(const [section,target] of [['general',form],['costs',costsForm],['prices',priceForm]]){
  for(const input of Array.from(target.elements).filter(e=>e.name&&e.name!=='articuloOperacion')){
   const key=section+':'+input.name+(['checkbox','radio'].includes(input.type)?':'+input.value:'');if(seen.has(key))continue;seen.add(key);
   const label=input.closest('label')?.childNodes[0]?.textContent?.trim()||input.name;
   out.push([section+' · '+label,p=>{const f=p[section]?.find(v=>v[0]===input.name&&(!['checkbox','radio'].includes(input.type)||v[1]===input.value));return f?f[2]===null?f[1]:f[2]?'Sí':'No':'';}]);
  }
 }
 return out;
}
// Buscar artículo: every typed word must appear in the codes, the name or the supplier (accents and case ignored).
let propSearchCache=new WeakMap();
propApi('suppliers').then(d=>{propContacts=new Map((d.items||[]).map(s=>[s.id,s]));propSearchCache=new WeakMap();if(propRows.length){propOptions();propRender();}}).catch(()=>{});
{const batchField=propQuery('[data-prop-batch-field]');if(![...batchField.options].some(o=>o.value==='proveedor'))batchField.prepend(new Option('Asignar proveedor','proveedor'));batchField.value='proveedor';}
function propSearchText(p){
 let text=propSearchCache.get(p);
 if(text===undefined){
  text=propNormalize([p.code,p.barcode,...(Array.isArray(p.codes)?p.codes:[]),propGeneral(p,'sku'),propGeneral(p,'referencia'),p.name,propGeneral(p,'nombre2'),propPartyLabel(propGeneral(p,'proveedor')),propPartyLabel(propGeneral(p,'fabricante'))].join(' '));
  propSearchCache.set(p,text);
 }
 return text;
}
function propRender(){
 const filters=Object.fromEntries([...main.querySelectorAll('[data-prop-filter]')].map(i=>[i.dataset.propFilter,i.value]));
 const words=propNormalize(filters.q).split(/\s+/).filter(Boolean);
 propFiltered=propRows.filter(p=>(!propCodeList||propCodeKeys(p).some(k=>propCodeList.has(k)))&&(!propQuery('[data-prop-missing]').checked||!p.barcode)&&(!words.length||(text=>words.every(word=>text.includes(word)))(propSearchText(p)))&&[['supplier','proveedor'],['fabricante','fabricante']].every(([f,n])=>{const v=propGeneral(p,n);return !filters[f]||(filters[f]==='__none__'?propNone(v):v===filters[f]);})&&[1,2,3,4].every(i=>!filters['categoria'+i]||propGeneral(p,'categoria'+i)===filters['categoria'+i]));
 const cols=[...propCore,...propExtra()],head=propQuery('thead'),body=propQuery('tbody');head.replaceChildren();body.replaceChildren();
 const hr=document.createElement('tr');for(const label of ['Elegir',...cols.map(c=>c[0]),'Acción']){const th=document.createElement('th');th.textContent=label;hr.append(th);}head.append(hr);
 const pages=Math.ceil(propFiltered.length/50);propPage=Math.max(0,Math.min(propPage,pages-1));
 for(const p of propFiltered.slice(propPage*50,(propPage+1)*50)){
  const row=document.createElement('tr'),first=document.createElement('td'),check=document.createElement('input');check.type='checkbox';check.checked=propSelected.has(p.id);check.onchange=()=>{check.checked?propSelected.add(p.id):propSelected.delete(p.id);propControls();};first.append(check);row.append(first);
  const inputs={};let driver='price',edited=false;
  for(const [label,read] of cols){const td=document.createElement('td'),value=read(p);
   if(['Código de barras','% Gan.','Precio 1','Costo sin IVA','Costo con IVA'].includes(label)){
    const input=document.createElement('input');input.value=value==null?'':typeof value==='number'?value.toFixed(2):value;input.setAttribute('aria-label',label+' · '+p.name);input.readOnly=propLoading||label.startsWith('Costo')||(label!=='Código de barras'&&expectedEnabled);inputs[label]=input;td.append(input);
   }else td.textContent=value??'';row.append(td);
  }
  const price=inputs['Precio 1'],gain=inputs['% Gan.'],barcode=inputs['Código de barras'];
  for(const [el,d] of [[price,'price'],[gain,'gain']])el.oninput=()=>{driver=d;edited=true;try{const v=propPricing(p,d,el.value);if(d==='gain')price.value=v.price.toFixed(2);else gain.value=v.gain==null?'':v.gain.toFixed(2);propMessage('');}catch(e){propMessage(e.message);}};
  const td=document.createElement('td'),save=document.createElement('button');save.type='button';save.textContent='Guardar';save.disabled=propLoading;if(propLoading)save.title='Espere a que termine la carga.';td.append(save);row.append(td);body.append(row);
  save.onclick=async()=>{
   if(propBusy)return;propBusy=true;main.inert=true;
   try{
    const newBarcode=barcode.value.trim();if(!newBarcode)throw Error('El artículo debe conservar código de barras.');
    const native=await propApi('native/'+p.id);if(native.product.version!==p.version)throw Error('Otro usuario modificó el artículo. Recargue.');
    const product=native.product,originalBarcode=product.barcode;
    const general=native.general||[],costs=native.costs||[],prices=native.prices||[],other=native.other||{};
    const set=(fields,key,val)=>{const f=fields.find(a=>a[0]===key);if(f)f[1]=String(val);else fields.push([key,String(val),null]);};
    product.barcode=newBarcode;product.codes=[...new Set([product.code,newBarcode,...product.codes.filter(c=>c!==originalBarcode)])];set(general,'barras',newBarcode);
    if(edited){
     if(expectedEnabled)throw Error('El porcentaje esperado está activado.');
     const v=price.value.trim()===''&&driver==='price'?{price:null,gain:null}:propPricing(p,driver,driver==='gain'?gain.value:price.value);
     let primary=product.prices.find(a=>a.listNumber===0);
     if(!primary){primary={listNumber:0,amount:null,currency:p.currency||'Colón'};product.prices.push(primary);}
     set(prices,'precioAnterior',primary.amount??'');primary.amount=v.price;set(prices,'lista0_precio',v.price==null?'':v.price.toFixed(2));set(prices,'lista0_ganancia',v.gain==null?'':v.gain.toFixed(2));
    }
    await propApi('native/'+p.id,{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({product,general,costs,prices,other,taxRate:null})});
    await propLoad();propMessage('Artículo guardado: '+p.name);
   }catch(e){propMessage('No se guardó: '+e.message);}finally{propBusy=false;main.inert=false;propControls();}
  };
 }
 propCount.textContent=propFiltered.length+' artículos SQL'+(propLoading?' (cargando el resto…)':'');propQuery('[data-prop-page]').textContent=pages?'Página '+(propPage+1)+' de '+pages:'';
 propQuery('[data-prop-prev]').disabled=propPage===0;propQuery('[data-prop-next]').disabled=propPage+1>=pages;propControls();propCodeStatus();
}
// Loads the catalog 1000 articles at a time: the first part is shown at once and the rest arrives behind
// it. Until it finishes, filters cover the articles already loaded and saving or batch changes wait.
async function propLoad(){
 const sequence=++propLoadSequence,rows=[];propLoading=true;
 try{
  for(let n=1;;n++){
   if(n>100)throw Error('Catálogo supera límite de consulta de 100.000 artículos.');
   const result=await propApi('properties?page='+n+'&size=1000');
   if(sequence!==propLoadSequence)return false;
   rows.push(...result.items);
   if(!result.hasMore)break;
   if(n===1){propRows=rows.slice();propOptions();propRender();}
   propMessage('Cargando artículos de SQL… '+rows.length.toLocaleString('es-CR')+' listos. Los filtros incluirán todos al terminar.');
  }
 }finally{if(sequence===propLoadSequence)propLoading=false;}
 propRows=rows;const ids=new Set(rows.map(p=>p.id));for(const id of propSelected)if(!ids.has(id))propSelected.delete(id);
 propOptions();propRender();propMessage('');
 return true;
}
async function propBatch(field,value,rows){
 if(propBusy||!rows.length)return;if(rows.length>5000){propMessage('Seleccione máximo 5000 artículos por operación.');return;}
 const party={proveedor:'el proveedor',fabricante:'el fabricante'}[field],what=party?(party+' «'+(value==='__none__'?'Sin asignar':propPartyName(value))+'»'):/^categoria\d$/.test(field)?'la '+field.replace('categoria','categoría ')+' «'+value+'»':field==='deletePhoto'?'eliminar imagen':field==='suspendPhoto'?'suspender imagen':field==='reactivatePhoto'?'reactivar imagen':field;
 if(!await pos365Confirm('¿Aplicar '+what+' a '+rows.length+' artículos?',{ok:'Aplicar'}))return;
 propBusy=true;main.inert=true;
 try{const result=await propApi('properties/batch',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({field,value,items:rows.map(p=>({id:p.id,version:p.version}))})});propSelected.clear();await propLoad();propMessage(result.updated+' artículos actualizados en SQL.');}
 catch(e){propMessage('No se completó: '+e.message);}finally{propBusy=false;main.inert=false;propControls();}
}
propQuery('[data-prop-batch-field]').onchange=propBatchOptions;
propQuery('[data-prop-batch-process]').onclick=()=>{const v=propQuery('[data-prop-batch-value]').value;if(!v){propMessage('Seleccione el nuevo valor.');return;}propBatch(propQuery('[data-prop-batch-field]').value,v,propRows.filter(p=>propSelected.has(p.id)));};
propQuery('[data-prop-images-delete]').onclick=()=>propBatch('deletePhoto',null,propPhotos());
propQuery('[data-prop-images-suspend]').onclick=()=>{const rows=propPhotos();propBatch(rows.every(p=>p.photoSuspended)?'reactivatePhoto':'suspendPhoto',null,rows);};
propQuery('[data-prop-select-filtered]').onchange=e=>{for(const p of propFiltered)e.target.checked?propSelected.add(p.id):propSelected.delete(p.id);propRender();};
for(const el of main.querySelectorAll('[data-prop-filter],[data-prop-missing],[data-prop-all]'))el.addEventListener(el.type==='search'?'input':'change',()=>{propPage=0;propRender();});
propQuery('[data-prop-xml]').disabled=true;propQuery('[data-prop-xml]').title='Pendiente de registro de compras SQL';
propQuery('[data-prop-prev]').onclick=()=>{propPage--;propRender();};propQuery('[data-prop-next]').onclick=()=>{propPage++;propRender();};
refreshArticleProperties=()=>{if(!main.hidden&&!propBusy)propLoad().catch(e=>propMessage(e.message));};
for(const other of menu.querySelectorAll('.menu-item')){if(other===item)continue;const previous=other.onclick;other.onclick=function(...args){main.hidden=true;item.classList.remove('selected');return previous?.apply(this,args);};}
item.onclick=()=>{showConfiguration(false);for(const view of Array.from(root.children).filter(v=>v.tagName==='MAIN'))view.hidden=view!==main;menu.querySelectorAll('.menu-item').forEach(b=>b.classList.remove('selected'));main.hidden=false;item.classList.add('selected');propMessage('Consultando SQL…');propLoad().catch(e=>propMessage(e.message));};
