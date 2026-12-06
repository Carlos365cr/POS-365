// Facturación interna on a phone or handheld (scripts/native-internal-phone.css does the layout): the fields not
// needed to bill go behind "Más datos", the Código field of the empty line is ready for a scanner or the phone
// keyboard, and a bar at the bottom shows the Total with "Buscar artículo" (the same list as F2) and "Cobrar"
// (the Paga con tab). On a computer these pieces stay hidden.
(()=>{
 const KEEP=new Set(['bog','numero','bodega','lista','credito','clienteCodigo','clienteNombre','disponible']);
 function more(grid,label){
  const children=[...grid.children];
  for(const child of children){
   if(child.matches('.ii-number-pair,.ii-credit'))continue;
   const names=[...child.querySelectorAll('input,select,textarea')].map(e=>e.name);
   if(!names.some(n=>KEEP.has(n)))child.classList.add('ii-phone-more');
  }
  const hidden=grid.querySelectorAll(':scope>.ii-phone-more').length;if(!hidden)return;
  // form="…" with no such form keeps the button out of the invoice form's fields.
  const toggle=document.createElement('button');toggle.type='button';toggle.className='ii-phone-more-toggle';toggle.setAttribute('form','ii-phone-none');
  const paint=()=>{const open=grid.classList.contains('ii-phone-open');toggle.textContent=open?'Menos datos ▴':'Más datos '+label+' ('+hidden+') ▾';toggle.setAttribute('aria-expanded',String(open));};
  toggle.onclick=()=>{grid.classList.toggle('ii-phone-open');paint();};
  // A hidden field that the screen sends the cursor to opens the section.
  grid.addEventListener('focusin',e=>{if(e.target.closest('.ii-phone-more')&&!grid.classList.contains('ii-phone-open')){grid.classList.add('ii-phone-open');paint();}});
  grid.append(toggle);paint();
 }
 function setup(dialog){
  dialog.dataset.iiPhone='';
  const doc=dialog.querySelector('.ii-grid.ii-document'),client=dialog.querySelector('.ii-grid.ii-client');
  if(doc)more(doc,'del documento');if(client)more(client,'del cliente');
  const panel=dialog.querySelector('[data-ii-panel=invoice]'),body=dialog.querySelector('.ii-detail tbody'),total=dialog.querySelector('.ii-bottom strong output');
  if(!panel||!body)return;
  const bar=document.createElement('div');bar.className='ii-phone-bar';
  bar.innerHTML='<p data-ii-phone-msg hidden></p><div><span>Total</span><b data-ii-phone-total>₡0,00</b></div><button type="button" form="ii-phone-none" data-ii-phone-search>Buscar artículo</button><button type="button" form="ii-phone-none" data-ii-phone-pay>Cobrar</button>';
  panel.append(bar);
  const shown=bar.querySelector('[data-ii-phone-total]');
  const copy=()=>{shown.textContent=total?.textContent||'₡0,00';};
  if(total)new MutationObserver(copy).observe(total,{childList:true,characterData:true,subtree:true});copy();
  // The screen's messages ("Seleccione un cliente…") show in the bar, where the phone can see them.
  const status=panel.querySelector('.ii-status'),message=bar.querySelector('[data-ii-phone-msg]');
  const say=()=>{const text=status?.textContent.trim()||'';message.textContent=text;message.hidden=!text;};
  if(status)new MutationObserver(say).observe(status,{childList:true,characterData:true,subtree:true});say();
  // Buscar artículo: the F2 list of the empty line (it asks for the client first when there is none).
  bar.querySelector('[data-ii-phone-search]').onclick=()=>{
   const code=[...body.rows].find(r=>!r.dataset.productKey)?.querySelector('[name=linea0]')||body.querySelector('[name=linea0]');
   code?.dispatchEvent(new KeyboardEvent('keydown',{key:'F2',code:'F2',bubbles:true,cancelable:true}));
  };
  bar.querySelector('[data-ii-phone-pay]').onclick=()=>dialog.querySelector('[data-ii-tab=payment]')?.click();
  // The Código of the empty line: the phone keyboard shows "Ir" and nothing is autocorrected.
  body.addEventListener('focusin',e=>{const input=e.target;if(input?.name!=='linea0'||input.dataset.iiPhone)return;input.dataset.iiPhone='';input.setAttribute('enterkeyhint','go');input.setAttribute('autocomplete','off');input.setAttribute('autocapitalize','characters');input.setAttribute('spellcheck','false');input.placeholder='Código o código de barras';});
 }
 let queued=false;
 const look=()=>{queued=false;const dialog=document.querySelector('dialog.internal-invoice-window:not([data-ii-phone])');if(dialog)setup(dialog);};
 new MutationObserver(()=>{if(!queued){queued=true;requestAnimationFrame(look);}}).observe(document.documentElement,{childList:true,subtree:true});
 addEventListener('DOMContentLoaded',look);
})();
