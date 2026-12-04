const cashOutRubros=['Pagos de facturas contado','Pagos de facturas crédito','Pagos general'];
function installCashOutRubros(main){
 const group=document.createElement('div');group.className='cash-lookup';group.dataset.cashRubroLookup='';
 group.innerHTML='<label>Rubros<input data-cash-rubro autocomplete="off" role="combobox" aria-expanded="false" aria-autocomplete="list" aria-controls="cash-rubro-results" placeholder="Escribir o seleccionar rubro"></label><div id="cash-rubro-results" class="cash-matches" data-cash-rubro-results hidden><div role="listbox" aria-label="Rubros"></div><p data-cash-rubro-empty hidden>Sin coincidencias.</p></div>';
 main.querySelector('[data-lookup=id]').after(group);const input=group.querySelector('input'),panel=group.querySelector('[data-cash-rubro-results]'),list=panel.querySelector('[role=listbox]');
 let matches=[],index=0;const norm=v=>v.normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase();
 const close=()=>{panel.hidden=true;input.setAttribute('aria-expanded','false');input.removeAttribute('aria-activedescendant');};
 function choose(value){if(input.readOnly)return;input.value=value;close();input.dispatchEvent(new Event('change',{bubbles:true}));main.querySelector('[data-cash-type]').focus();}
 function render(){list.replaceChildren();for(const [i,value]of matches.entries()){const b=document.createElement('button');b.type='button';b.tabIndex=-1;b.id='cash-rubro-option-'+i;b.setAttribute('role','option');b.setAttribute('aria-selected',String(i===index));b.textContent=value;b.onmousedown=e=>{if(e.button===0)e.preventDefault();};b.onclick=()=>choose(value);list.append(b);}group.querySelector('[data-cash-rubro-empty]').hidden=matches.length>0;panel.hidden=false;positionCashOutMatches(panel,input);input.setAttribute('aria-expanded','true');if(matches[index])input.setAttribute('aria-activedescendant','cash-rubro-option-'+index);else input.removeAttribute('aria-activedescendant');}
 function search(){matches=cashOutRubros.filter(value=>norm(value).includes(cashOutRubros.includes(input.value)?'':norm(input.value)));index=0;render();}
 input.onfocus=()=>{if(!input.readOnly)search();};input.oninput=()=>{if(!input.readOnly)search();};
 input.onkeydown=e=>{if(e.key==='Escape'){e.preventDefault();close();return;}if(input.readOnly)return;if(['ArrowDown','ArrowUp'].includes(e.key)){e.preventDefault();if(panel.hidden)search();else{index=Math.max(0,Math.min(matches.length-1,index+(e.key==='ArrowDown'?1:-1)));render();}}if(e.key==='Enter'){e.preventDefault();e.stopPropagation();if(e.repeat)return;if(!panel.hidden&&matches[index])choose(matches[index]);else if(cashOutRubros.includes(input.value))main.querySelector('[data-cash-type]').focus();else search();}};
 group.addEventListener('focusout',()=>queueMicrotask(()=>{if(group.isConnected&&!group.contains(document.activeElement))close();}));
 return input;
}
