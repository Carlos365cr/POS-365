
let sqlCashLoading=false;
async function sqlCashRequest(method='GET',body){
 const response=await fetch('/api/cash-outs',{method,cache:'no-store',...(body?{headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{})});
 const data=await response.json().catch(()=>({}));
 if(!response.ok)throw Error(data.error||'No se pudo acceder a salidas SQL (HTTP '+response.status+').');
 return data;
}
const controller=bindCashOutForm(panel,()=>cashOutContacts,false,()=>cashOutEntries,async(draft,operation,entryId)=>{
 const current=cashOutEntries.find(r=>r.id===entryId);
 const record=await sqlCashRequest('POST',{operation,id:entryId,revision:current?.revision??0,contactName:draft.contactName,identification:draft.identification,reference:draft.reference,rubro:draft.rubro,exitType:draft.exitType,comment:draft.comment,paymentDate:draft.paymentDate,amount:draft.amount});
 const index=cashOutEntries.findIndex(r=>r.id===record.id);
 if(index<0)cashOutEntries.push(record);else cashOutEntries[index]=record;
 const contact={id:record.contactId,name:record.contactName,cedula:record.identification};
 if(!cashOutContacts.some(c=>c.cedula&&c.cedula===contact.cedula||c.name===contact.name&&c.cedula===contact.cedula))cashOutContacts.push(contact);
 return record;
});
const cashNote=panel.querySelector('[data-cash-status]');
const retry=document.createElement('button');retry.type='button';retry.textContent='Actualizar salidas SQL';retry.onclick=()=>sqlCashLoad();panel.querySelector('.cash-heading').append(retry);
async function sqlCashLoad(){
 if(sqlCashLoading)return;
 sqlCashLoading=true;retry.disabled=true;
 const workspace=panel.querySelector('.cash-workspace');workspace.inert=true;
 cashNote.textContent='Consultando SQL Server…';
 try{
  const data=await sqlCashRequest();cashOutEntries=data.entries;cashOutContacts=data.contacts;
  panel.querySelector('[data-cash-clear]').click();controller.refresh();
  cashNote.textContent='Salidas actualizadas desde SQL Server.';cashNote.dataset.error='false';workspace.inert=false;
  if(!main.hidden)panel.querySelector('[data-cash-name]').focus();
 }catch(e){cashNote.textContent=e.message;cashNote.dataset.error='true';}
 finally{sqlCashLoading=false;retry.disabled=false;}
}
