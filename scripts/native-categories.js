// Mantenimiento de categorías (SQL). The list on the left is the same categoryDirectory that fills Categoría 1–4 in
// Artículos, Propiedad artículo and the rest of the system, with how many articles use each category. Choosing a
// row shows it in the form; Inclusión, Consulta, Modificación and Exclusión act on it through sqlCategorySave.
// A rename or level change is applied by the server to every article that uses the category; a category that
// articles still use cannot be excluded.
function installCatalog(main){
 const S='#articulos-cedi .categories-view ';
 main.innerHTML='<style>'+
  '#articulos-cedi .categories-view{padding:16px;overflow:auto;min-width:0;container-type:inline-size}'+
  S+'.cat-head{display:flex;flex-wrap:wrap;align-items:flex-end;justify-content:space-between;gap:10px 24px;margin-bottom:14px}'+
  S+'.cat-head h2{font-size:23px;margin:0}'+S+'.cat-head small{display:block;color:#5d6f63;margin-top:3px}'+
  S+'.cat-seg{display:inline-flex;flex-wrap:wrap;border:1px solid #bfcdc3;border-radius:7px;overflow:hidden;background:var(--paper,#fff)}'+
  S+'.cat-seg label{display:flex;cursor:pointer}'+S+'.cat-seg input{position:absolute;opacity:0;pointer-events:none}'+
  S+'.cat-seg span{padding:6px 14px;border-left:1px solid #d5ded7;white-space:nowrap}'+S+'.cat-seg label:first-child span{border-left:0}'+
  S+'.cat-seg input:checked+span{background:#235f43;color:#fff}'+S+'.cat-seg input:focus-visible+span{outline:2px solid #235f43;outline-offset:-3px}'+
  S+'.cat-layout{display:grid;grid-template-columns:minmax(0,1fr);gap:14px;align-items:start}'+
  '@container (min-width:640px){'+S+'.cat-layout{grid-template-columns:minmax(240px,.9fr) minmax(330px,1.1fr)}}'+
  S+'.cat-panel{background:var(--paper,#fff);border:1px solid #cdd9d0;border-radius:8px;padding:12px 14px;min-width:0}'+
  S+'.cat-panel h3{margin:0 0 10px;font-size:16px}'+
  S+'.cat-levels{display:flex;flex-wrap:wrap;gap:6px;margin-bottom:8px}'+
  S+'.cat-levels button{padding:5px 10px;border:1px solid #c5d3c9;border-radius:999px;background:transparent;color:inherit;font:inherit;cursor:pointer}'+
  S+'.cat-levels button[aria-selected="true"]{background:#dcebe0;border-color:#235f43;color:#173d2c;font-weight:600}'+
  S+'input:not([type=radio]):not([type=checkbox]):not([type=file]),'+S+'select{box-sizing:border-box;width:100%;padding:6px 8px;border:1px solid #bbcbbf;border-radius:5px;font:inherit;background:var(--paper,#fff);color:inherit}'+
  S+'input:disabled,'+S+'select:disabled{background:light-dark(#f3f5f3,#2a332d);color:inherit;opacity:1}'+
  S+'.cat-table{max-height:min(470px,56vh);overflow:auto;border:1px solid #dbe3dd;border-radius:6px;margin-top:8px}'+
  S+'.cat-table table{width:100%;border-collapse:collapse}'+
  S+'.cat-table th{position:sticky;top:0;z-index:1;background:light-dark(#f1f4f0,#26332b);text-align:left;font-weight:600;padding:6px 8px;box-shadow:inset 0 -1px #d5ddd6}'+
  S+'.cat-table td{padding:6px 8px;border-bottom:1px solid #e6ece7;overflow-wrap:anywhere}'+
  S+'.cat-table .num{text-align:right;white-space:nowrap}'+S+'.cat-table td.code{white-space:nowrap;color:#4b5d52}'+
  S+'.cat-table tbody tr{cursor:pointer}'+S+'.cat-table tbody tr:hover{background:light-dark(#f2f7f2,#2c3a31)}'+
  S+'.cat-table tbody tr[aria-selected="true"]{background:light-dark(#dcebe0,#34503f);box-shadow:inset 3px 0 #235f43}'+
  S+'.cat-table tbody tr:focus-visible{outline:2px solid #235f43;outline-offset:-2px}'+
  S+'.cat-list small{display:block;margin-top:6px;color:#5d6f63}'+
  S+'form.cat-form{display:block;max-width:none;margin:0}'+S+'.cat-ops{margin-bottom:12px}'+
  S+'.cat-fields{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px 12px}'+
  S+'.cat-fields label{display:grid;gap:4px;min-width:0}'+S+'.cat-fields .wide{grid-column:1/-1}'+
  S+'.cat-fields label.check{display:flex;align-items:center;gap:8px}'+S+'.cat-fields input[type=checkbox]{accent-color:#235f43;width:16px;height:16px}'+
  S+'.cat-photo{display:flex;align-items:center;gap:12px;margin-top:12px;flex-wrap:wrap}'+
  S+'.cat-photo .pic{width:96px;height:72px;display:grid;place-items:center;background:light-dark(#f0f4f0,#26332b);border:1px solid #d5dfd6;border-radius:6px;color:#6b7c70;font-size:.85em;overflow:hidden}'+
  S+'.cat-photo img{max-width:100%;max-height:100%}'+S+'.cat-photo div{display:flex;gap:6px;flex-wrap:wrap}'+
  S+'.cat-usage{margin:12px 0 0;padding:8px 10px;border-radius:6px;background:light-dark(#f2f6f2,#26332b);color:#304a3b}'+S+'.cat-usage:empty{display:none}'+
  S+'.cat-form footer{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-top:14px;padding-top:12px;border-top:1px solid #e1e8e3}'+
  S+'.cat-form footer small{margin-left:auto;color:#5d6f63}'+
  S+'button{padding:6px 14px;background:var(--paper,#fff);color:inherit;border:1px solid #becdc1;border-radius:5px;font:inherit;cursor:pointer}'+
  S+'button:disabled{opacity:.55;cursor:not-allowed}'+S+'button[type=submit]{background:#235f43;color:#fff;border-color:#235f43}'+
  S+'output{display:block;margin-top:10px;min-height:1.3em}'+S+'output.error{color:#a32222}'+
  S+'[hidden]{display:none!important}'+
  S+'dialog{position:fixed;inset:0;margin:auto;height:fit-content;width:min(460px,92vw);background:var(--paper,#fff);color:var(--ink,#203e32);border:1px solid #b9cabf;border-radius:8px;box-shadow:0 8px 32px #203e3238;padding:16px}'+
  S+'dialog h3{margin:0 0 8px}'+S+'dialog footer{display:flex;justify-content:flex-end;margin-top:12px}'+
  '</style>'+
  '<header class="cat-head"><div><h2>Mantenimiento de categorías</h2><small>Son las mismas categorías de Artículos, Propiedad artículo y el resto del sistema.</small></div>'+
  '<div class="cat-seg" role="radiogroup" aria-label="Área"><label><input type="radio" name="cat-area" value="Artículos" checked><span>Artículos</span></label><label><input type="radio" name="cat-area" value="Contabilidad"><span>Contabilidad</span></label></div></header>'+
  '<div class="cat-layout">'+
  '<section class="cat-panel cat-list" aria-labelledby="cat-list-title"><h3 id="cat-list-title">Categorías</h3>'+
  '<div class="cat-levels" role="tablist" aria-label="Tipo de categoría"></div>'+
  '<input type="search" data-cat-search placeholder="Buscar por código o nombre" aria-label="Buscar categoría por código o nombre" autocomplete="off">'+
  '<div class="cat-table"><table><thead><tr><th scope="col">Código</th><th scope="col">Nombre</th><th scope="col" class="num">Artículos</th></tr></thead><tbody></tbody></table></div>'+
  '<small data-cat-count aria-live="polite"></small></section>'+
  '<form class="cat-panel cat-form" novalidate><div class="cat-ops"><div class="cat-seg" role="radiogroup" aria-label="Operación">'+
  '<label><input type="radio" name="op" value="Inclusion" checked><span>Inclusión</span></label><label><input type="radio" name="op" value="Consulta"><span>Consulta</span></label>'+
  '<label><input type="radio" name="op" value="Modificacion"><span>Modificación</span></label><label><input type="radio" name="op" value="Exclusion"><span>Exclusión</span></label></div></div>'+
  '<h3 data-form-title>Nueva categoría</h3><div class="cat-fields">'+
  '<label>Código *<input name="codigo" required maxlength="50" autocomplete="off"></label>'+
  '<label>Tipo de categoría *<select name="nivel"><option value="1">Categoría 1</option><option value="2">Categoría 2</option><option value="3">Categoría 3</option><option value="4">Categoría 4</option></select></label>'+
  '<label class="wide">Nombre *<input name="nombre" required maxlength="200" autocomplete="off"></label>'+
  '<label class="wide">Descripción<input name="descripcion" maxlength="1000"></label>'+
  '<label>Tipo<input name="tipo" maxlength="200"></label>'+
  '<label>Número<input name="numero" type="number" step="any"></label>'+
  '<label>Descuento efectivo<input name="efectivo" type="number" min="0" step="any"></label>'+
  '<label>Descuento tarjeta<input name="tarjeta" type="number" min="0" step="any"></label>'+
  '<label class="check wide"><input name="menu" type="checkbox"> Mostrar en el menú</label></div>'+
  '<div class="cat-photo"><div class="pic"><span>Sin imagen</span><img alt="Imagen de la categoría" hidden></div><input name="archivo" type="file" hidden accept="image/png,image/jpeg,image/gif,image/webp">'+
  '<div><button type="button" data-load>Cargar imagen…</button><button type="button" data-clear>Quitar imagen</button></div></div>'+
  '<p class="cat-usage" data-usage></p>'+
  '<footer><button type="submit">Procesar</button><button type="button" data-cancel>No procesar</button><small>* Campos obligatorios</small></footer>'+
  '<output aria-live="polite"></output></form></div>'+
  '<dialog data-inuse aria-labelledby="cat365-inuse"><h3 id="cat365-inuse">No se puede excluir</h3><p data-reason></p><footer><button type="button" data-return>Entendido</button></footer></dialog>';
 const editor=main.querySelector('form'),f=editor.elements,notice=editor.querySelector('output');
 const levelsBar=main.querySelector('.cat-levels'),search=main.querySelector('[data-cat-search]'),body=main.querySelector('tbody');
 const countText=main.querySelector('[data-cat-count]'),usageText=editor.querySelector('[data-usage]'),title=editor.querySelector('[data-form-title]');
 const refusal=main.querySelector('[data-inuse]'),img=editor.querySelector('img'),upload=editor.querySelector('[data-load]'),clear=editor.querySelector('[data-clear]');
 const submit=editor.querySelector('[type=submit]');
 const fields={codigo:'code',nombre:'name',descripcion:'description',tipo:'type',efectivo:'cash',tarjeta:'card',numero:'number'};
 let selectedId=null,photo='',uploadVersion=0,level=1,busy=false;
 const area=()=>main.querySelector('[name=cat-area]:checked').value;
 const op=()=>f.op.value;
 const selected=()=>categoryDirectory.find(c=>c.id===selectedId&&c.area===area())||null;
 const uses=row=>row&&row.area==='Artículos'?Number(categoryUsage.get(row.level+'|'+row.name)||0):0;
 const count=n=>Number(n).toLocaleString('es-CR');
 const say=(text,error=false)=>{notice.textContent=text;notice.classList.toggle('error',error);};
 function picture(value){photo=value||'';img.hidden=!photo;img.previousElementSibling.hidden=!!photo;if(photo)img.src=photo;else img.removeAttribute('src');}
 function nextCode(){
  const codes=categoryDirectory.filter(c=>c.area===area()).map(c=>String(c.code||'').trim()).filter(c=>/^\d{1,9}$/.test(c)).map(Number);
  return String(codes.length?Math.max(...codes)+1:1);
 }
 function fill(row){
  ++uploadVersion;f.archivo.value='';selectedId=row?.id||null;
  for(const [name,prop] of Object.entries(fields))f[name].value=row?.[prop]??(['efectivo','tarjeta','numero'].includes(name)?'0':'');
  f.nivel.value=String(row?.level||level);f.menu.checked=!!row?.menu;picture(row?.photo);
  // Inclusión proposes the next free number as Código; it follows the list until the user types another.
  f.codigo.dataset.auto='';if(!row&&op()==='Inclusion')f.codigo.value=f.codigo.dataset.auto=nextCode();
 }
 function state(){
  const mode=op(),row=selected(),editable=mode==='Inclusion'||(mode==='Modificacion'&&row);
  for(const n of [...Object.keys(fields),'nivel','menu'])f[n].disabled=!editable;
  upload.disabled=clear.disabled=!editable;clear.hidden=!photo;
  submit.disabled=busy||mode==='Consulta'||(mode!=='Inclusion'&&!row);
  title.textContent=mode==='Inclusion'?'Nueva categoría':row?row.name:'Seleccione una categoría de la lista';
  const n=uses(row);
  usageText.textContent=!row||row.area!=='Artículos'?'':n?'La usan '+count(n)+(n===1?' artículo.':' artículos.')+(mode==='Exclusion'?' Para excluirla, primero cámbieles la categoría.':mode==='Modificacion'?' Al guardar, el cambio se aplica también a esos artículos.':''):'Ningún artículo la usa.';
 }
 function paintLevels(){
  levelsBar.replaceChildren();
  for(const l of [1,2,3,4]){
   const b=document.createElement('button');b.type='button';b.setAttribute('role','tab');b.setAttribute('aria-selected',String(l===level));
   b.textContent='Categoría '+l+' ('+count(categoryDirectory.filter(c=>c.area===area()&&c.level===l).length)+')';
   b.onclick=()=>{level=l;if(op()==='Inclusion'&&!selectedId)f.nivel.value=String(l);paintLevels();list();};
   levelsBar.append(b);
  }
 }
 function list(){
  body.replaceChildren();
  const q=normalizeCabysText(search.value.trim());
  const rows=categoryDirectory.filter(c=>c.area===area()&&c.level===level&&(!q||normalizeCabysText(c.code+' '+c.name).includes(q)))
   .sort((a,b)=>String(a.name).localeCompare(String(b.name),'es',{sensitivity:'base'}));
  for(const row of rows){
   const tr=body.insertRow();tr.tabIndex=0;tr.setAttribute('aria-selected',String(row.id===selectedId));
   const code=tr.insertCell();code.className='code';code.textContent=row.code;
   tr.insertCell().textContent=row.name;
   const n=tr.insertCell();n.className='num';n.textContent=row.area==='Artículos'?count(uses(row)):'—';
   tr.onclick=()=>choose(row);
   tr.onkeydown=e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();choose(row);}
    else if(e.key==='ArrowDown'){e.preventDefault();tr.nextElementSibling?.focus();}else if(e.key==='ArrowUp'){e.preventDefault();(tr.previousElementSibling||search).focus();}};
  }
  if(!rows.length){const c=body.insertRow().insertCell();c.colSpan=3;c.textContent=categoryLoadError?'No se pudieron cargar las categorías: '+categoryLoadError:q?'No hay categorías con ese código o nombre.':'Todavía no hay categorías de este tipo.';}
  const total=categoryDirectory.filter(c=>c.area===area()&&c.level===level).length;
  countText.textContent=q?count(rows.length)+' de '+count(total)+' categorías':count(total)+(total===1?' categoría':' categorías');
 }
 function choose(row){
  level=row.level;fill(row);
  if(op()==='Inclusion')f.op.value='Consulta';
  say('');paintLevels();list();state();
 }
 function refresh(){
  if(selectedId&&!selected())fill(null);
  else if(!selectedId&&op()==='Inclusion'&&f.codigo.value===f.codigo.dataset.auto)f.codigo.value=f.codigo.dataset.auto=nextCode();
  paintLevels();list();state();
 }
 categoryViewRefresh=refresh;
 for(const radio of editor.querySelectorAll('[name=op]'))radio.onchange=()=>{
  say('');
  if(radio.value==='Inclusion'){fill(null);f.codigo.focus();}
  else if(!selected())say('Seleccione en la lista la categoría que desea '+(radio.value==='Consulta'?'consultar':radio.value==='Modificacion'?'modificar':'excluir')+'.');
  list();state();
 };
 for(const radio of main.querySelectorAll('[name=cat-area]'))radio.onchange=()=>{fill(null);say('');refresh();};
 search.oninput=list;
 search.onkeydown=e=>{if(e.key==='ArrowDown'){e.preventDefault();body.querySelector('tr[tabindex]')?.focus();}else if(e.key==='Enter'){e.preventDefault();const rows=body.querySelectorAll('tr[tabindex]');if(rows.length===1)rows[0].click();else rows[0]?.focus();}};
 refusal.querySelector('[data-return]').onclick=()=>refusal.close();
 editor.querySelector('[data-cancel]').onclick=()=>{f.op.value='Inclusion';fill(null);say('');list();state();};
 upload.onclick=()=>f.archivo.click();
 clear.onclick=()=>{++uploadVersion;f.archivo.value='';picture('');state();};
 f.archivo.onchange=()=>{const file=f.archivo.files[0];if(!file)return;
  if(!['image/jpeg','image/png','image/webp','image/gif'].includes(file.type)){say('Seleccione una imagen PNG, JPG, GIF o WebP.',true);return;}
  if(file.size>2000000){say('La imagen debe pesar menos de 2 MB.',true);f.archivo.value='';return;}
  const version=++uploadVersion,reader=new FileReader();submit.disabled=true;
  reader.onload=()=>{if(version===uploadVersion){picture(reader.result);state();}};
  reader.onerror=()=>say('No se pudo leer la imagen.',true);
  reader.onloadend=()=>state();reader.readAsDataURL(file);
 };
 editor.onsubmit=async event=>{
  event.preventDefault();if(busy)return;
  const mode=op(),old=selected();
  if(mode==='Consulta')return;
  if(mode!=='Inclusion'&&!old){say('Seleccione una categoría de la lista.',true);return;}
  let next=null;
  if(mode==='Exclusion'){
   const n=uses(old);
   if(n){refusal.querySelector('[data-reason]').textContent='La categoría '+old.name+' la usan '+count(n)+(n===1?' artículo':' artículos')+'. Cámbieles la categoría (por ejemplo en Propiedad artículo) y vuelva a intentarlo.';refusal.showModal();return;}
   if(!await pos365Confirm('¿Excluir la categoría '+old.code+' · '+old.name+'? Ya no aparecerá en Artículos ni en el resto del sistema.',{title:'Excluir categoría',ok:'Excluir'}))return;
  }else{
   next={id:mode==='Inclusion'?crypto.randomUUID():old.id,area:area(),level:Number(f.nivel.value),menu:f.menu.checked,photo};
   for(const [name,prop] of Object.entries(fields))next[prop]=f[name].value.trim();
   for(const name of ['efectivo','tarjeta','numero'])if(next[fields[name]]==='')next[fields[name]]='0';
   const bad=!next.code?'codigo':!next.name||normalizeCabysText(next.name)===normalizeCabysText('Sin asignar')?'nombre':'';
   if(bad){say(bad==='codigo'?'Ingrese el código de la categoría.':'Ingrese un nombre de categoría válido (no puede ser "Sin asignar").',true);f[bad].focus();return;}
   const same=categoryDirectory.find(c=>c.id!==next.id&&c.area===next.area&&(normalizeCabysText(c.code)===normalizeCabysText(next.code)||(c.level===next.level&&normalizeCabysText(c.name)===normalizeCabysText(next.name))));
   if(same){const byCode=normalizeCabysText(same.code)===normalizeCabysText(next.code);say((byCode?'El código '+next.code+' ya lo usa la categoría '+same.name:'Ya existe la categoría '+same.name+' en Categoría '+same.level)+'.',true);f[byCode?'codigo':'nombre'].focus();return;}
   if(mode==='Modificacion'&&uses(old)&&(next.name!==old.name||next.level!==old.level)&&!await pos365Confirm('Esta categoría la usan '+count(uses(old))+' artículos. El cambio se aplicará también a todos ellos. ¿Continuar?',{title:'Modificar categoría',ok:'Guardar'}))return;
  }
  busy=true;editor.inert=true;state();say('Guardando en SQL Server…');
  try{
   const data=await sqlCategorySave(mode,mode==='Inclusion'?null:old,next);
   await sqlCategoryLoad();
   const saved=data.category?categoryDirectory.find(c=>c.id===data.category.id)||data.category:null;
   if(saved){level=saved.level;fill(saved);f.op.value='Consulta';}else{f.op.value='Inclusion';fill(null);}
   say(mode==='Exclusion'?'Categoría '+old.name+' excluida. Ya no aparece en el sistema.':
    (mode==='Inclusion'?'Categoría incluida.':'Categoría modificada.')+(data.products?' Se actualizaron '+count(data.products)+(data.products===1?' artículo':' artículos')+' que la usaban.':'')+' Ya aparece así en Artículos y en todo el sistema.');
  }catch(error){
   if(mode==='Exclusion'){refusal.querySelector('[data-reason]').textContent=error.message;refusal.showModal();say('');}
   else say(error.message,true);
  }finally{busy=false;editor.inert=false;paintLevels();list();state();}
 };
 fill(null);refresh();
}
