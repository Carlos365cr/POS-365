// Dashboard POS · Resumen: the headline numbers of the business on one screen.
// Sales and purchases are added up in SQL (/api/dashboard/summary) for the chosen period and compared with
// the period of the same length just before it; the inventory numbers come from the catalog the Inventario
// tab already loaded (/api/dashboard/inventory), so opening Resumen costs one small request.
// Charts are plain HTML bars in the POS 365 green, one series each, with the value on hover.
function installDashboardSummary(main,tabs,inventoryPanel){
 const tab=document.createElement('button');tab.type='button';tab.id='dashboard-summary-tab';tab.setAttribute('role','tab');tab.setAttribute('aria-controls','dashboard-summary-panel');tab.textContent='Resumen';tabs.prepend(tab);
 const panel=document.createElement('section');panel.id='dashboard-summary-panel';panel.setAttribute('role','tabpanel');panel.setAttribute('aria-labelledby',tab.id);main.append(panel);
 panel.innerHTML=`<header class="ds-head"><div><h2>Resumen del negocio</h2><span data-ds-updated></span></div>
<div class="ds-period" role="group" aria-label="Período">
<button type="button" data-range="today">Hoy</button><button type="button" data-range="week">Esta semana</button><button type="button" data-range="month">Este mes</button><button type="button" data-range="lastmonth">Mes anterior</button><button type="button" data-range="year">Este año</button>
<label>Desde<input type="date" data-ds-from></label><label>Hasta<input type="date" data-ds-to></label><button type="button" class="ds-reload" data-ds-reload>Actualizar</button></div></header>
<p class="ds-status" data-ds-status role="status"></p>
<h3 class="ds-section">Ventas y compras del período</h3><div class="ds-kpis" data-ds-money></div>
<h3 class="ds-section">Inventario hoy</h3><div class="ds-kpis" data-ds-stock></div>
<div class="ds-grid">
<article class="ds-card ds-wide"><header><h3>Ventas POS por día</h3><small data-ds-note="salesDay"></small></header><div data-ds-chart="salesDay"></div></article>
<article class="ds-card"><header><h3>Productos más vendidos</h3><small>Por monto vendido</small></header><div data-ds-chart="top"></div></article>
<article class="ds-card"><header><h3>Ventas por hora</h3><small>Hora de Costa Rica</small></header><div data-ds-chart="hour"></div></article>
<article class="ds-card"><header><h3>Formas de pago</h3><small>Monto y facturas</small></header><div data-ds-chart="method"></div></article>
<article class="ds-card"><header><h3>Proveedores con más compras</h3><small>Compras del período, sin anuladas</small></header><div data-ds-chart="suppliers"></div></article>
<article class="ds-card ds-wide"><header><h3>Compras por día</h3><small data-ds-note="buyDay"></small></header><div data-ds-chart="buyDay"></div></article>
<article class="ds-card"><header><h3>Valor del inventario por Categoría 1</h3><small data-ds-note="cost"></small></header><div data-ds-chart="category"></div></article>
<article class="ds-card"><header><h3>Valor del inventario por bodega</h3><small>Existencia × costo</small></header><div data-ds-chart="warehouse"></div></article>
<article class="ds-card ds-wide"><header><h3>Alertas de inventario</h3><small>Toque un artículo para verlo en Inventario</small></header><div class="ds-alerts" data-ds-alerts></div></article>
</div>`;
 const style=document.createElement('style');style.textContent=`#dashboard-summary-panel{color:#173f33;padding-top:6px;flex:1 1 0;min-height:0;overflow-y:auto;overscroll-behavior:contain}#dashboard-summary-panel[hidden],#dashboard-summary-panel [hidden]{display:none!important}
.ds-head{display:flex;justify-content:space-between;align-items:flex-end;gap:14px;flex-wrap:wrap}.ds-head h2{margin:4px 0}.ds-head>div>span{font-size:12px;color:#5c7268}
.ds-period{display:flex;flex-wrap:wrap;gap:6px;align-items:flex-end}#dashboard-summary-panel .ds-period button{padding:7px 12px;border:1px solid #c9dbd0;border-radius:999px;background:#fff;color:#173f33;cursor:pointer}#dashboard-summary-panel .ds-period button[aria-pressed=true]{background:#217453;border-color:#217453;color:#fff}.ds-period label{display:flex;flex-direction:column;font-size:12px;gap:3px}.ds-period input{padding:6px 8px}#dashboard-summary-panel .ds-period .ds-reload{border-radius:8px;background:#eef5f0}
.ds-status{min-height:18px;margin:8px 0 0;font-size:13px;color:#5c7268}.ds-section{margin:16px 0 8px;font-size:13px;text-transform:uppercase;letter-spacing:.04em;color:#5c7268}
.ds-kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(190px,1fr));gap:12px}.ds-kpi{background:#fff;border:1px solid #d4e3d9;border-radius:12px;padding:14px 16px;display:flex;flex-direction:column;gap:6px;min-width:0}.ds-kpi>span{font-size:13px;color:#5c7268}.ds-kpi strong{font-size:26px;line-height:1.15;font-variant-numeric:tabular-nums;overflow-wrap:anywhere}.ds-kpi small{font-size:12px;color:#5c7268;line-height:1.4}.ds-kpi.ds-alert{border-color:#f0c8c3;background:#fdf4f3}.ds-kpi.ds-alert strong{color:#9b1c13}
.ds-up{color:#1b6b47;font-weight:600}.ds-down{color:#9b1c13;font-weight:600}
.ds-grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:14px;margin-top:18px}.ds-card{background:#fff;border:1px solid #d4e3d9;border-radius:12px;padding:14px 16px;min-width:0}.ds-card.ds-wide{grid-column:1/-1}.ds-card>header{display:flex;justify-content:space-between;align-items:baseline;gap:10px;flex-wrap:wrap;margin-bottom:10px}.ds-card h3{margin:0;font-size:15px}.ds-card small{color:#5c7268;font-size:12px}
.ds-empty{color:#5c7268;font-size:13px;padding:18px 0}
.ds-cols{position:relative;display:flex;align-items:flex-end;gap:2px;height:170px;padding-top:16px;border-bottom:1px solid #c9dbd0}.ds-cols::before{content:attr(data-max);position:absolute;top:0;left:0;font-size:11px;color:#5c7268}.ds-cols::after{content:"";position:absolute;left:0;right:0;top:16px;border-top:1px dashed #e1ebe4;pointer-events:none}
.ds-col{flex:1 1 0;min-width:0;height:100%;display:flex;align-items:flex-end;cursor:default}.ds-col i{display:block;width:100%;max-width:38px;margin:0 auto;background:#217453;border-radius:4px 4px 0 0;min-height:0}.ds-col:hover i{background:#15563c}.ds-col.ds-zero i{background:transparent}
.ds-xlabels{display:flex;gap:2px;font-size:11px;color:#5c7268;margin-top:4px}.ds-xlabels span{flex:1 1 0;min-width:0;text-align:center;white-space:nowrap;overflow:visible}
.ds-bars{display:flex;flex-direction:column;gap:9px}.ds-bar{display:grid;grid-template-columns:minmax(0,1.3fr) minmax(0,1fr) auto;gap:10px;align-items:center;font-size:13px}.ds-bar>span:first-child{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.ds-bar>div{height:12px;background:#eef3ef;border-radius:0 4px 4px 0;overflow:hidden}.ds-bar>div>i{display:block;height:100%;background:#217453;border-radius:0 4px 4px 0}.ds-bar.ds-neg>div>i{background:#b42318}.ds-bar>b{font-weight:600;font-variant-numeric:tabular-nums;text-align:right;white-space:nowrap}.ds-bar em{font-style:normal;font-weight:400;color:#5c7268;margin-left:6px}
.ds-alerts{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:16px}.ds-alerts section h4{margin:0 0 6px;font-size:13px}.ds-alerts ul{list-style:none;margin:0;padding:0}#dashboard-summary-panel .ds-alerts li button{display:flex;justify-content:space-between;gap:10px;width:100%;padding:6px 4px;border:0;border-bottom:1px solid #eef3ef;background:none;text-align:left;cursor:pointer;font:inherit;font-size:13px;color:#173f33}#dashboard-summary-panel .ds-alerts li button:hover{background:#f3f8f4}.ds-alerts li span{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.ds-alerts li b{font-variant-numeric:tabular-nums;white-space:nowrap}
@media(max-width:900px){.ds-grid,.ds-alerts{grid-template-columns:1fr}}`;
 document.head.append(style);
 const q=s=>panel.querySelector(s),from=q('[data-ds-from]'),to=q('[data-ds-to]'),status=q('[data-ds-status]');
 const crc=new Intl.NumberFormat('es-CR',{style:'currency',currency:'CRC',maximumFractionDigits:0}),num=new Intl.NumberFormat('es-CR',{maximumFractionDigits:2});
 const money=cents=>crc.format(Math.round(Number(cents||0)/100)),moneyColones=v=>crc.format(Math.round(v||0));
 const el=(tag,cls,text)=>{const n=document.createElement(tag);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n;};
 const iso=d=>d.getFullYear()+'-'+String(d.getMonth()+1).padStart(2,'0')+'-'+String(d.getDate()).padStart(2,'0');
 const parse=s=>{const [y,m,d]=s.split('-').map(Number);return new Date(y,m-1,d);};
 const today=()=>typeof costaRicaDay==='function'?costaRicaDay():iso(new Date());
 const short=s=>s.slice(8,10)+'/'+s.slice(5,7);
 const weekday=s=>['Dom','Lun','Mar','Mié','Jue','Vie','Sáb'][parse(s).getDay()];
 const monthName=s=>['Ene','Feb','Mar','Abr','May','Jun','Jul','Ago','Sep','Oct','Nov','Dic'][Number(s.slice(5,7))-1]+' '+s.slice(2,4);
 function setRange(kind){
  const t=parse(today());let a=new Date(t),b=new Date(t);
  if(kind==='week'){const back=(t.getDay()+6)%7;a.setDate(t.getDate()-back);}
  else if(kind==='month')a=new Date(t.getFullYear(),t.getMonth(),1);
  else if(kind==='lastmonth'){a=new Date(t.getFullYear(),t.getMonth()-1,1);b=new Date(t.getFullYear(),t.getMonth(),0);}
  else if(kind==='year')a=new Date(t.getFullYear(),0,1);
  from.value=iso(a);to.value=iso(b);mark(kind);
 }
 function mark(kind){for(const b of panel.querySelectorAll('[data-range]'))b.setAttribute('aria-pressed',String(b.dataset.range===kind));}
 // Change against the period before: "▲ 12 % vs. 01/11 al 30/11"; no previous amount says so.
 function change(cur,prev,label){const c=Number(cur||0),p=Number(prev||0),s=el('small');if(!p){s.textContent=c?'Sin datos en el período anterior':'Sin movimiento en el período anterior';return s;}const pct=(c-p)/Math.abs(p)*100,b=el('span',pct>=0?'ds-up':'ds-down',(pct>=0?'▲ ':'▼ ')+num.format(Math.abs(Math.round(pct*10)/10))+' %');s.append(b,document.createTextNode(' vs. '+label));return s;}
 function kpi(title,value,note,alert){const a=el('article','ds-kpi'+(alert?' ds-alert':''));a.append(el('span','',title),el('strong','',value));if(note)a.append(typeof note==='string'?el('small','',note):note);return a;}
 function empty(box,text){box.replaceChildren(el('p','ds-empty',text));}
 // Vertical bars over time or hours: one bar per slot, the value and the count on hover.
 function columns(box,rows,format,emptyText){
  if(!rows.some(r=>r.value)){empty(box,emptyText);return;}
  const max=Math.max(...rows.map(r=>Math.abs(r.value)),1),cols=el('div','ds-cols'),labels=el('div','ds-xlabels'),every=Math.max(1,Math.ceil(rows.length/12));
  cols.dataset.max=format(max);
  rows.forEach((r,i)=>{const c=el('div','ds-col'+(r.value?'':' ds-zero')),bar=el('i');bar.style.height=(Math.abs(r.value)/max*100)+'%';c.title=r.tip;c.setAttribute('aria-label',r.tip);c.append(bar);cols.append(c);labels.append(el('span','',i%every===0?r.label:''));});
  box.replaceChildren(cols,labels);
 }
 // Horizontal bars for rankings: label, bar and amount (with an optional note such as the count).
 function bars(box,rows,emptyText){
  if(!rows.length){empty(box,emptyText);return;}
  const max=Math.max(...rows.map(r=>Math.abs(r.value)),1),list=el('div','ds-bars');
  for(const r of rows){const row=el('div','ds-bar'+(r.value<0?' ds-neg':'')),name=el('span','',r.label),track=el('div'),fill=el('i'),amount=el('b','',r.text);name.title=r.label;fill.style.width=Math.max(1,Math.abs(r.value)/max*100)+'%';track.append(fill);if(r.note)amount.append(el('em','',r.note));row.title=r.label+' · '+r.text+(r.note?' · '+r.note:'');row.append(name,track,amount);list.append(row);}
  box.replaceChildren(list);
 }
 function series(byDay,a,b,tipWord){
  const map=new Map(byDay.map(r=>[r[0],r])),days=Math.round((parse(b)-parse(a))/864e5)+1;
  if(days<=62){const out=[];for(let d=parse(a);d<=parse(b);d.setDate(d.getDate()+1)){const k=iso(d),r=map.get(k);out.push({label:short(k),value:r?Number(r[1]):0,tip:weekday(k)+' '+short(k)+' · '+money(r?r[1]:0)+' · '+(r?r[2]:0)+' '+tipWord});}return {rows:out,note:'Por día'};}
  const months=new Map();for(const r of byDay){const k=r[0].slice(0,7);const m=months.get(k)||[0,0];m[0]+=Number(r[1]);m[1]+=Number(r[2]);months.set(k,m);}
  const out=[];for(let d=new Date(parse(a).getFullYear(),parse(a).getMonth(),1);d<=parse(b);d.setMonth(d.getMonth()+1)){const k=iso(d).slice(0,7),m=months.get(k)||[0,0];out.push({label:monthName(k+'-01'),value:m[0],tip:monthName(k+'-01')+' · '+money(m[0])+' · '+m[1]+' '+tipWord});}
  return {rows:out,note:'Por mes (período largo)'};
 }
 let summary=null,summaryKey='',summaryAt=0,busy=false;
 async function loadSummary(force){
  if(!from.value||!to.value){status.textContent='Elija Desde y Hasta.';return;}
  if(from.value>to.value){status.textContent='Desde no puede ser mayor que Hasta.';return;}
  const key=from.value+'|'+to.value;if(!force&&summary&&key===summaryKey&&Date.now()-summaryAt<60000){paintMoney();return;}
  if(busy)return;busy=true;status.textContent='Consultando ventas y compras…';
  try{const r=await fetch('/api/dashboard/summary?from='+from.value+'&to='+to.value,{cache:'no-store'}),data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se pudo consultar el resumen (HTTP '+r.status+').');summary=data;summaryKey=key;summaryAt=Date.now();status.textContent='';paintMoney();}
  catch(e){status.textContent=e.message;}
  finally{busy=false;}
 }
 function paintMoney(){
  const s=summary;if(!s)return;const prev=short(s.previous.from)+' al '+short(s.previous.to),sales=s.sales,buy=s.purchases,box=q('[data-ds-money]');
  const avg=sales.count?Number(sales.cents)/sales.count:0;
  box.replaceChildren(
   kpi('Ventas POS',money(sales.cents),change(sales.cents,sales.prevCents,prev)),
   kpi('Facturas',num.format(sales.count),sales.count?'Ticket promedio '+money(avg):'Sin facturas en el período'),
   kpi('Ventas netas',money(Number(sales.cents)-Number(sales.returnsCents)),sales.returnsCount?'Devoluciones: '+money(sales.returnsCents)+' ('+sales.returnsCount+')':'Sin devoluciones'),
   kpi('Compras',money(buy.cents),change(buy.cents,buy.prevCents,prev)),
   kpi('Compras registradas',num.format(buy.count),buy.count?'Promedio '+money(Number(buy.cents)/buy.count)+' por compra':'Sin compras en el período'));
  const sd=series(sales.byDay,s.from,s.to,'facturas');q('[data-ds-note=salesDay]').textContent=sd.note;columns(q('[data-ds-chart=salesDay]'),sd.rows,v=>money(v),'Sin ventas POS en el período.');
  const bd=series(buy.byDay,s.from,s.to,'compras');q('[data-ds-note=buyDay]').textContent=bd.note;columns(q('[data-ds-chart=buyDay]'),bd.rows,v=>money(v),'Sin compras en el período.');
  const hours=new Map(sales.byHour.map(r=>[Number(r[0]),r]));const hr=[];for(let h=5;h<=23;h++){const r=hours.get(h);hr.push({label:String(h),value:r?Number(r[1]):0,tip:h+':00 a '+h+':59 · '+money(r?r[1]:0)+' · '+(r?r[2]:0)+' facturas'});}
  for(const [h,r] of hours)if(h<5)hr.unshift({label:String(h),value:Number(r[1]),tip:h+':00 · '+money(r[1])+' · '+r[2]+' facturas'});
  columns(q('[data-ds-chart=hour]'),hr,v=>money(v),'Sin ventas POS en el período.');
  bars(q('[data-ds-chart=top]'),sales.top.map(r=>({label:(r[1]||r[0]||'Sin nombre'),value:Number(r[3]),text:money(r[3]),note:num.format(r[2])+' u.'})),'Sin ventas POS en el período.');
  bars(q('[data-ds-chart=method]'),sales.byMethod.map(r=>({label:r[0]||'Sin forma de pago',value:Number(r[1]),text:money(r[1]),note:r[2]+' fact.'})),'Sin ventas POS en el período.');
  bars(q('[data-ds-chart=suppliers]'),buy.suppliers.map(r=>({label:r[0]||'Sin proveedor',value:Number(r[1]),text:money(r[1]),note:r[2]+(r[2]===1?' compra':' compras')})),'Sin compras en el período.');
  q('[data-ds-updated]').textContent='Actualizado '+new Date().toLocaleTimeString('es-CR',{hour:'2-digit',minute:'2-digit'})+' · '+short(s.from)+'/'+s.from.slice(0,4)+' al '+short(s.to)+'/'+s.to.slice(0,4);
 }
 // Inventory numbers from the loaded catalog: value at the cost chosen in Configuración, products with and
 // without stock, and the alerts (negative stock, price below cost, stock without cost).
 const field=(p,k)=>p.details?.general?.find(r=>r[0]===k)?.[1]??'';
 function liveMargin(p,cost){if(cost===null||cost<=0||typeof p.price!=='number'||p.price<=0||p.currency!=='Colón')return null;const tax=cabysCatalog?.get(p.cabys)?.[2];if(typeof tax!=='number'&&tax!=='Exento')return null;const net=p.price/(p.includesVAT!==false?1+(tax==='Exento'?0:tax):1);return (net/cost-1)*100;}
 function paintInventory(){
  const products=sqlDashboardProducts(),box=q('[data-ds-stock]');
  if(!products.length){box.replaceChildren(kpi('Inventario','Cargando…','Leyendo artículos desde SQL Server'));return;}
  const basis=typeof costBasis!=='undefined'?costBasis.value:'reposicion';let value=0,valued=0,withStock=0,units=0;const negative=[],below=[],noCost=[],byCat=new Map(),byWh=new Map();
  for(const p of products){
   const stock=inventoryStock(p,''),cost=getProductCurrentCost(p,basis);
   if(stock!==null&&stock>0){withStock++;units+=stock;}
   // Negative stock is checked per warehouse: a product can add up positive while one warehouse is below zero.
   const whName=w=>typeof warehouseDisplayName==='function'?warehouseDisplayName(w):w,low=Object.entries(p.stockByWarehouse||{}).map(([w,n])=>[w,Number(n)]).filter(([,n])=>Number.isFinite(n)&&n<0).sort((a,b)=>a[1]-b[1]);
   if(low.length)negative.push({p,n:low[0][1],text:num.format(low[0][1])+' · '+whName(low[0][0])+(low.length>1?' +'+(low.length-1):'')});else if(stock!==null&&stock<0)negative.push({p,n:stock,text:num.format(stock)});
   if(stock!==null&&stock>0&&(cost===null||cost<=0))noCost.push({p,n:stock,text:num.format(stock)+' u.'});
   const m=liveMargin(p,cost);if(m!==null&&m<0)below.push({p,n:m,text:num.format(Math.round(m*10)/10)+' %'});
   if(stock!==null&&cost!==null&&cost>0){const v=stock*cost;value+=v;valued++;const c=field(p,'categoria1')||'Sin asignar';byCat.set(c,(byCat.get(c)||0)+v);}
   if(cost!==null&&cost>0)for(const [w,qty] of Object.entries(p.stockByWarehouse||{})){const n=Number(qty);if(Number.isFinite(n)&&n)byWh.set(w,(byWh.get(w)||0)+n*cost);}
  }
  box.replaceChildren(
   kpi('Valor del inventario',moneyColones(value),'Costo '+basis+' · '+num.format(valued)+' artículos valorizados'),
   kpi('Artículos con existencia',num.format(withStock),'de '+num.format(products.length)+' en el catálogo · '+num.format(Math.round(units))+' unidades'),
   kpi('Existencia negativa',num.format(negative.length),negative.length?'Artículos con alguna bodega bajo cero':'Ningún artículo en negativo',negative.length>0),
   kpi('Precio por debajo del costo',num.format(below.length),below.length?'Precio 1 sin IVA menor que el costo (sin contar precio 0)':'Todos los precios cubren el costo',below.length>0),
   kpi('Con existencia y sin costo',num.format(noCost.length),noCost.length?'No suman al valor del inventario':'Todos tienen costo',noCost.length>0));
  q('[data-ds-note=cost]').textContent='Costo '+basis;
  const cats=[...byCat].filter(c=>Math.round(c[1])!==0).sort((a,b)=>b[1]-a[1]),topCats=cats.slice(0,8),rest=cats.slice(8).reduce((s,c)=>s+c[1],0);if(rest)topCats.push(['Otras ('+(cats.length-8)+')',rest]);
  bars(q('[data-ds-chart=category]'),topCats.map(([c,v])=>({label:c,value:v,text:moneyColones(v)})),'Sin existencias valorizadas.');
  bars(q('[data-ds-chart=warehouse]'),[...byWh].sort((a,b)=>b[1]-a[1]).map(([w,v])=>({label:typeof warehouseDisplayName==='function'?warehouseDisplayName(w):w,value:v,text:moneyColones(v)})),'Sin existencias por bodega.');
  const alerts=q('[data-ds-alerts]');alerts.replaceChildren();
  for(const [title,list,sort,none] of [['Existencia negativa',negative,(a,b)=>a.n-b.n,'Ninguno'],['Precio por debajo del costo',below,(a,b)=>a.n-b.n,'Ninguno'],['Con existencia y sin costo',noCost,(a,b)=>b.n-a.n,'Ninguno']]){
   const sec=el('section'),ul=el('ul');sec.append(el('h4','',title+(list.length?' · '+list.length:'')));
   for(const it of [...list].sort(sort).slice(0,8)){const li=el('li'),b=el('button');b.type='button';b.title='Ver '+it.p.name+' en Inventario';b.append(el('span','',it.p.name),el('b','',it.text));b.onclick=()=>openInInventory(it.p.name);li.append(b);ul.append(li);}
   if(!list.length)ul.append(el('li','ds-empty',none));sec.append(ul);alerts.append(sec);
  }
 }
 function openInInventory(name){const input=main.querySelector('[data-inv-query]');if(input){input.value=name;input.dispatchEvent(new Event('input',{bubbles:true}));}tabs.querySelector('#powerbi-inventory-tab')?.click();}
 // One switch for every tab of the dashboard: the chosen panel shows and the others hide (the original tabs
 // only knew about one or two of their neighbours); each tab's own click still loads its data.
 tabs.addEventListener('click',e=>{const b=e.target.closest('[role=tab]');if(!b)return;for(const x of tabs.querySelectorAll('[role=tab]')){const on=x===b;x.setAttribute('aria-selected',String(on));x.classList.toggle('active',on);}for(const s of main.querySelectorAll(':scope>[role=tabpanel]'))s.hidden=s.id!==b.getAttribute('aria-controls');},true);
 tab.onclick=()=>{main.querySelector('header h2').textContent='Dashboard POS';paintInventory();loadSummary(false);};
 for(const b of panel.querySelectorAll('[data-range]'))b.onclick=()=>{setRange(b.dataset.range);loadSummary(false);};
 for(const input of [from,to])input.onchange=()=>{mark('');loadSummary(false);};
 q('[data-ds-reload]').onclick=async()=>{status.textContent='Actualizando…';try{await sqlDashboardLoad(true);paintInventory();refreshInventoryDashboard();}catch(e){status.textContent=e.message;}loadSummary(true);};
 setRange('month');
 // Resumen opens first; the inventory refresh that runs when the dashboard opens (and when its data arrives)
 // also repaints Resumen while it is the visible tab.
 for(const x of tabs.querySelectorAll('[role=tab]')){const on=x===tab;x.setAttribute('aria-selected',String(on));x.classList.toggle('active',on);}inventoryPanel.hidden=true;main.querySelector('header h2').textContent='Dashboard POS';
 // Phone (up to 700 px wide): the dashboard tabs go in one row that slides, and every table of the five tabs
 // turns into cards, one per row, each value under the name of its column (taken from the table header).
 const phone=document.createElement('style');phone.textContent=`@media(max-width:700px){
#articulos-cedi main.inventory-view{padding:12px 10px}
#articulos-cedi main.inventory-view>nav.tabs{display:flex;flex-wrap:nowrap;overflow-x:auto;gap:6px;padding-bottom:4px;scrollbar-width:none;-webkit-overflow-scrolling:touch}
#articulos-cedi main.inventory-view>nav.tabs::-webkit-scrollbar{display:none}
#articulos-cedi main.inventory-view>nav.tabs button{flex:0 0 auto;white-space:nowrap}
#articulos-cedi main.inventory-view>#powerbi-inventory-panel:not([hidden]){display:block!important;overflow-y:auto!important;-webkit-overflow-scrolling:touch}
#articulos-cedi main.inventory-view>#powerbi-inventory-panel>*{flex:none!important}
#articulos-cedi main.inventory-view .inventory-table,#articulos-cedi main.inventory-view .sa-table,#articulos-cedi main.inventory-view [class*=table]:has(>table.ds-cardable){max-height:none!important;overflow:visible!important}
#articulos-cedi main.inventory-view table.ds-cardable{display:block;min-width:0!important;width:100%!important;border:0}
#articulos-cedi main.inventory-view table.ds-cardable thead{display:none}
#articulos-cedi main.inventory-view table.ds-cardable tbody,#articulos-cedi main.inventory-view table.ds-cardable tfoot{display:block}
#articulos-cedi main.inventory-view table.ds-cardable tr{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:6px 12px;padding:10px 12px;margin:0 0 8px;border:1px solid #d4e3d9;border-radius:10px;background:#fff!important}
#articulos-cedi main.inventory-view table.ds-cardable tfoot tr{background:#eef5f0!important;font-weight:600}
#articulos-cedi main.inventory-view table.ds-cardable td,#articulos-cedi main.inventory-view table.ds-cardable th{display:flex;flex-direction:column;gap:1px;padding:0!important;border:0!important;text-align:left!important;min-width:0;font-size:13px;position:static!important;background:none!important;overflow-wrap:anywhere}
#articulos-cedi main.inventory-view table.ds-cardable td[data-label]::before,#articulos-cedi main.inventory-view table.ds-cardable th[data-label]::before{content:attr(data-label);font-size:11px;font-weight:400;color:#5c7268}
#articulos-cedi main.inventory-view table.ds-cardable .ds-cell-main{grid-column:1/-1;order:-1;font-size:14px;font-weight:600}
#articulos-cedi main.inventory-view table.ds-cardable .ds-cell-main::before{display:none}
#articulos-cedi main.inventory-view table.ds-cardable .ds-cell-empty{display:none}
#articulos-cedi main.inventory-view table.ds-cardable tr.ds-row-message td{grid-column:1/-1}
#articulos-cedi main.inventory-view table.ds-cardable tr.ds-row-message td::before{display:none}
#articulos-cedi main.inventory-view .inventory-summary{grid-template-columns:1fr!important;height:auto!important}
#articulos-cedi main.inventory-view .sa-filters{grid-template-columns:repeat(2,minmax(0,1fr))!important}
#dashboard-summary-panel .ds-period{gap:6px}
#dashboard-summary-panel .ds-period button{padding:6px 10px;font-size:13px}
#dashboard-summary-panel .ds-period label{flex:1 1 40%}
#dashboard-summary-panel .ds-period input{width:100%;box-sizing:border-box}
#dashboard-summary-panel .ds-period .ds-reload{flex:1 1 100%}
#dashboard-summary-panel .ds-kpis{grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}
#dashboard-summary-panel .ds-kpi{padding:10px 12px;gap:4px}
#dashboard-summary-panel .ds-kpi strong{font-size:20px}
#dashboard-summary-panel .ds-kpi small{font-size:11px}
#dashboard-summary-panel .ds-grid{grid-template-columns:1fr;gap:10px}
#dashboard-summary-panel .ds-card{padding:12px}
#dashboard-summary-panel .ds-cols{height:130px}
#dashboard-summary-panel .ds-bar{grid-template-columns:minmax(0,1fr) 70px auto;gap:8px;font-size:12px}
#dashboard-summary-panel .ds-alerts{grid-template-columns:1fr}
}
#dashboard-summary-panel .ds-alerts section,#dashboard-summary-panel .ds-alerts ul,#dashboard-summary-panel .ds-alerts li{min-width:0}`;
 document.head.append(phone);
 // Labels for the cards: each cell gets its column name; the product/name column is the card title, a
 // message row ("No hay ventas…") spans the card, and empty cells hide. Re-run whenever a tab redraws.
 let labelling=0;
 function labelTables(){
  labelling=0;
  for(const table of main.querySelectorAll('table')){
   const head=[...(table.tHead?.rows||[])].pop();if(!head)continue;
   const names=[];for(const th of head.cells){const n=th.textContent.replace(/\s+/g,' ').trim();for(let k=0;k<(th.colSpan||1);k++)names.push(n);}
   table.classList.add('ds-cardable');
   const mainIndex=names.findIndex(n=>/^(Producto|Nombre)$/i.test(n));
   for(const section of [...table.tBodies,table.tFoot].filter(Boolean))for(const tr of section.rows){
    tr.classList.toggle('ds-row-message',tr.cells.length===1&&(tr.cells[0].colSpan||1)>1);
    let i=0;for(const td of tr.cells){const label=names[i]||'';if(td.dataset.label!==label){if(label)td.dataset.label=label;else delete td.dataset.label;}td.classList.toggle('ds-cell-main',i===mainIndex);td.classList.toggle('ds-cell-empty',!td.textContent.trim()&&i!==mainIndex);i+=td.colSpan||1;}
   }
  }
 }
 new MutationObserver(()=>{if(!labelling)labelling=requestAnimationFrame(labelTables);}).observe(main,{childList:true,subtree:true});
 labelTables();
 const base=refreshInventoryDashboard;refreshInventoryDashboard=()=>{base();if(!panel.hidden&&!main.hidden){paintInventory();loadSummary(false);}};
}
