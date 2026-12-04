 let designDraftTimer,sqlDesignVersion=0,sqlDesignLoaded=false,sqlDesignLoading=null,sqlDesignQueue=Promise.resolve();
 const sqlDesignNote=document.createElement('p');sqlDesignNote.setAttribute('role','status');sqlDesignNote.textContent='Diseños de impresión almacenados en SQL Server.';main.prepend(sqlDesignNote);
 async function sqlDesignRequest(method='GET',body){
  const response=await fetch('/api/designs',{method,cache:'no-store',...(body?{headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{})});
  const data=await response.json().catch(()=>({}));if(!response.ok)throw Error(data.error||'No se pudo consultar diseños SQL (HTTP '+response.status+').');return data;
 }
 async function sqlLoadDesigns(){
  if(sqlDesignLoaded)return;
  if(sqlDesignLoading)return sqlDesignLoading;
  sqlDesignLoading=(async()=>{
   const children=[...main.children].filter(x=>x!==sqlDesignNote);children.forEach(x=>x.inert=true);
   sqlDesignNote.textContent='Cargando diseños SQL…';
   try{const result=await sqlDesignRequest();if(result.state)restorePrintDesignState(result.state);sqlDesignVersion=result.version;sqlDesignLoaded=true;children.forEach(x=>x.inert=false);sqlDesignNote.textContent='Diseños SQL · los cambios se guardan automáticamente; Guardar publica el modelo.';}
   catch(error){sqlDesignNote.textContent=error.message+' · Salga y vuelva a abrir Diseños para reintentar.';}
   finally{sqlDesignLoading=null;}
  })();
  return sqlDesignLoading;
 }
 function sqlPersistDesigns(){
  if(!sqlDesignLoaded)return Promise.reject(Error('Abra Diseños y cargue las plantillas SQL antes de guardar.'));
  const state=capturePrintDesignState();cediValidatePrintDesigns(state);
  const operation=sqlDesignQueue.catch(()=>{}).then(async()=>{
   const result=await sqlDesignRequest('PUT',{version:sqlDesignVersion,state});sqlDesignVersion=result.version;
   sqlDesignNote.textContent='Cambios guardados en SQL Server.';
  });
  sqlDesignQueue=operation;
  return operation.catch(error=>{sqlDesignNote.textContent=error.message;throw error;});
 }
 // Consulta de precios F12 -> Vista previa is kept for everyone, as 1.97 kept it with the snapshot.
 function sqlSavePreview(enabled){fetch('/api/designs/preview',{method:'PUT',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify({enabled})}).then(async r=>{if(!r.ok){const d=await r.json().catch(()=>({}));console.warn('Vista previa no guardada:',d.error||r.status);}}).catch(()=>console.warn('Vista previa no guardada: sin conexión.'));}
 function scheduleDesignDraftSave(){
  if(!sqlDesignLoaded)return;
  clearTimeout(designDraftTimer);
  designDraftTimer=setTimeout(()=>{if(!saveInProgress)sqlPersistDesigns().catch(()=>{});},1500);
 }
 function persistDesignAndConfirm(){
  clearTimeout(designDraftTimer);
  return sqlPersistDesigns();
 }
