import {DatabaseSync} from 'node:sqlite';
import {randomUUID} from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
export class DocumentSender {
 constructor({directory,remote,transport,now=Date.now,persistentJobs=true,installation}){
  if(!persistentJobs&&!/^[a-f0-9-]{36}$/i.test(installation||''))throw Error('El servicio temporal necesita una identidad estable.');
  if(persistentJobs)fs.mkdirSync(directory,{recursive:true,mode:0o700});
  this.db=new DatabaseSync(persistentJobs?path.join(directory,'cola.sqlite'):':memory:');this.db.exec('PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY,attempt TEXT NOT NULL,payload TEXT NOT NULL,state TEXT NOT NULL,message_id TEXT,reported TEXT,updated INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL)');
  if(persistentJobs)try{fs.chmodSync(path.join(directory,'cola.sqlite'),0o600);}catch{}
  this.remote=remote;this.transport=transport;this.now=now;this.busy=false;this.persistentJobs=persistentJobs;this.recoverAt=0;this.recoverAfter='';
  this.db.prepare("INSERT OR IGNORE INTO settings VALUES('installation',?)").run(installation||randomUUID());this.installation=this.db.prepare("SELECT value FROM settings WHERE key='installation'").get().value;
  // A process interruption after submission has no reliable outcome; never silently send twice.
  this.db.prepare("UPDATE jobs SET state='uncertain',payload='{}',reported=NULL WHERE state='sending'").run();
  this.db.prepare("UPDATE jobs SET payload='{}' WHERE state<>'prepared'").run();
 }
 async call(body){return this.remote({...body,installation:this.installation});}
 update(id,state,messageId){
  const row=this.db.prepare('SELECT * FROM jobs WHERE id=?').get(id);if(!row)return;
  const rank={prepared:0,sending:1,uncertain:2,failed:2,accepted:3,sent:4,delivered:5};if(rank[row.state]>rank[state])return;
  this.db.prepare("UPDATE jobs SET state=?,payload='{}',message_id=COALESCE(?,message_id),reported=NULL,updated=? WHERE id=?").run(state,messageId||null,this.now(),id);
 }
 async recover(){
  if(this.persistentJobs||this.now()<this.recoverAt)return;
  const response=await this.call({action:'recover',after:this.recoverAfter});
  for(const job of response.jobs||[]){
   if(!job.id||!job.attempt||!job.messageId||!['accepted','sent','uncertain'].includes(job.state))continue;
   const row=this.db.prepare('SELECT attempt FROM jobs WHERE id=?').get(job.id);
   if(row?.attempt===job.attempt)continue;
   this.db.prepare("INSERT INTO jobs(id,attempt,payload,state,message_id,reported,updated) VALUES(?,?,'{}',?,?,?,?) ON CONFLICT(id) DO UPDATE SET attempt=excluded.attempt,payload='{}',state=excluded.state,message_id=excluded.message_id,reported=excluded.reported,updated=excluded.updated").run(job.id,job.attempt,job.state,job.messageId,job.state,this.now());
  }
  this.recoverAfter=typeof response.next==='string'?response.next:'';this.recoverAt=this.now()+60000;
 }
 ack(messageId,ack){const row=this.db.prepare('SELECT id FROM jobs WHERE message_id=?').get(messageId);if(row&&ack>=1)this.update(row.id,ack>=2?'delivered':'sent',messageId);}
 async flush(){
  const rows=this.db.prepare("SELECT * FROM jobs WHERE state IN ('accepted','sent','delivered','uncertain','failed') AND reported IS NOT state ORDER BY updated LIMIT 20").all();
  for(const row of rows){try{await this.call({action:'report',id:row.id,attempt:row.attempt,state:row.state,messageId:row.message_id});this.db.prepare('UPDATE jobs SET reported=? WHERE id=? AND state=?').run(row.state,row.id,row.state);}catch(error){if(error.status===409){this.db.prepare('UPDATE jobs SET reported=? WHERE id=? AND state=?').run(row.state,row.id,row.state);}else break;}}
 }
 async deliver(job){
  let row=this.db.prepare('SELECT * FROM jobs WHERE id=?').get(job.id);
  if(row&&row.attempt!==job.attempt){
   if(!['failed','cancelled','prepared'].includes(row.state))return; // no WhatsApp submission occurred for these states
   this.db.prepare("UPDATE jobs SET attempt=?,payload=?,state='prepared',message_id=NULL,reported=NULL,updated=? WHERE id=?").run(job.attempt,JSON.stringify(job),this.now(),job.id);
  }else if(!row)this.db.prepare("INSERT INTO jobs(id,attempt,payload,state,updated) VALUES(?,?,?,'prepared',?)").run(job.id,job.attempt,JSON.stringify(job),this.now());
  row=this.db.prepare('SELECT * FROM jobs WHERE id=?').get(job.id);if(row.state!=='prepared')return;
  // Confirm the lease immediately before handing the document to WhatsApp.
  await this.call({action:'begin',id:job.id,attempt:job.attempt});
  let submitted=false;
  try{
   if(!/^\+[1-9]\d{8,14}$/.test(job.to)||job.kind!=='test'&&(!job.pdf||!job.filename))throw Error('Documento o celular inválido');
   const recipient=await this.transport.resolve(job.to);if(!recipient)throw Error('El celular no está disponible en WhatsApp');
   // The durable mark precedes the side effect; lost acknowledgement becomes uncertain.
   this.update(job.id,'sending');submitted=true;
   const result=await this.transport.send(recipient,job);if(!result?.id)throw Error('Sin confirmación');
   this.update(job.id,result.ack>=2?'delivered':result.ack>=1?'sent':'accepted',result.id);
  }catch{this.update(job.id,submitted?'uncertain':'failed');}
 }
 async tick(){
  if(this.busy)return;this.busy=true;
  try{
   await this.call({action:'heartbeat',...this.transport.connection()});await this.flush();
   if(this.transport.connection().state!=='ready')return;
   await this.recover();
   for(const row of this.db.prepare("SELECT * FROM jobs WHERE message_id IS NOT NULL AND state IN ('accepted','sent','uncertain') LIMIT 20").all()){try{const result=await this.transport.check(row.message_id);if(result?.ack>=1)this.ack(row.message_id,result.ack);}catch{}}
   await this.flush();
   const prepared=this.db.prepare("SELECT * FROM jobs WHERE state='prepared' ORDER BY updated LIMIT 1").get();
   if(prepared){try{const status=await this.call({action:'status',id:prepared.id,attempt:prepared.attempt});if(['leased','sending'].includes(status.state))await this.deliver(JSON.parse(prepared.payload));else this.db.prepare("UPDATE jobs SET state='cancelled',payload='{}',updated=? WHERE id=?").run(this.now(),prepared.id);}catch(e){if(e.status===409)this.db.prepare("UPDATE jobs SET state='cancelled',payload='{}',updated=? WHERE id=?").run(this.now(),prepared.id);else throw e;}}
   else {const response=await this.call({action:'claim'});if(response.job)await this.deliver(response.job);}
   await this.flush();
  }finally{this.busy=false;}
 }
 close(){this.db.close();}
}
export function remoteClient(config){
 const url=new URL(config.server),sameComputer=url.protocol==='http:'&&['localhost','127.0.0.1','[::1]'].includes(url.hostname);if((url.protocol!=='https:'&&!sameComputer)||url.username||url.password||url.search||url.hash||!/^\/[\/]?$/.test(url.pathname))throw Error('Use la dirección HTTPS de POS 365, sin rutas adicionales.');
 if(!/^[a-f0-9]{64}$/.test(config.token||''))throw Error('La clave de conexión no es válida.');
 return async body=>{const response=await fetch(new URL('/api/whatsapp-device',url),{method:'POST',redirect:'error',signal:AbortSignal.timeout(20000),headers:{'Content-Type':'application/json',Authorization:'Bearer '+config.token},body:JSON.stringify(body)});if(!response.ok)throw Object.assign(Error('El servidor no confirmó la operación.'),{status:response.status});return response.json();};
}
