// Shared by Contactos and the sender; storage keys remain telefono / telefono2.
const whatsappKinds={
 'internal-invoice':'Facturas internas','internal-return':'Devoluciones internas',
 'cxc-receipt':'Recibos CXC','cxp-payment':'Pagos CXP','cash-out':'Control de salidas',
 'purchase':'Compras','purchase-return':'Devoluciones de compras',
 'note-client-credit':'Notas de crédito · Clientes','note-client-debit':'Notas de débito · Clientes',
 'note-supplier-credit':'Notas de crédito · Proveedores','note-supplier-debit':'Notas de débito · Proveedores'
};
function whatsappMobiles(value){
 const parts=String(value||'').split(/[;,.\r\n]+/).map(v=>v.trim()).filter(Boolean),phones=[],display=[],invalid=[];
 for(const part of parts){
  const compact=part.replace(/[\s()-]/g,'');let phone='';
  if(/^\d{8}$/.test(compact))phone='+506'+compact;
  else if(/^\+506\d{8}$/.test(compact)||/^506\d{8}$/.test(compact))phone='+'+compact.replace(/^\+/,'');
  else if(/^\+[1-9]\d{8,14}$/.test(compact)&&!compact.startsWith('+506'))phone=compact;
  if(!phone){invalid.push(part);display.push(part);continue;}
  if(!phones.includes(phone)){phones.push(phone);display.push(phone.startsWith('+506')?phone.slice(4):phone);}
 }
 if(parts.length>10)invalid.push('Máximo diez celulares');
 return {phones,display:display.join('; '),invalid};
}
