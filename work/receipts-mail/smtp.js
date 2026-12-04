function documentMailBase64(value){const bytes=typeof value==='string'?new TextEncoder().encode(value):value;let raw='';for(let i=0;i<bytes.length;i+=8192)raw+=String.fromCharCode(...bytes.subarray(i,i+8192));return btoa(raw);}
function documentMailMime(message){
 const boundary='pos365_'+message.key;
 const wrap=value=>value.match(/.{1,76}/g)?.join('\r\n')||'';
 return ['From: '+message.from,'To: '+message.to.join(', '),'Subject: =?UTF-8?B?'+documentMailBase64(message.subject)+'?=','Date: '+new Date().toUTCString(),'Message-ID: <'+message.key+'@pos365.document>','MIME-Version: 1.0','Content-Type: multipart/mixed; boundary="'+boundary+'"','',
 '--'+boundary,'Content-Type: text/plain; charset=UTF-8','Content-Transfer-Encoding: base64','',wrap(documentMailBase64(message.text)),'',
 '--'+boundary,'Content-Type: application/pdf','Content-Disposition: attachment; filename="'+message.filename+'"','Content-Transfer-Encoding: base64','',wrap(documentMailBase64(message.pdf)),'','--'+boundary+'--',''].join('\r\n');
}
async function sendGmailDocument(login,message){
 const socket=connect({hostname:'smtp.gmail.com',port:465},{secureTransport:'on'});
 const reader=socket.readable.getReader(),writer=socket.writable.getWriter(),decoder=new TextDecoder(),encoder=new TextEncoder();
 let buffer='',submitted=false,accepted=false,closed=false;
 const failure=(text,uncertain=false)=>Object.assign(new Error(text),{uncertain});
 const close=()=>{if(closed)return;closed=true;try{socket.close();}catch{}};
 async function bounded(promise){let timer;try{return await Promise.race([promise,new Promise((_,reject)=>{timer=setTimeout(()=>{close();reject(failure('Gmail no respondió a tiempo.',submitted&&!accepted));},20000);})]);}finally{clearTimeout(timer);}}
 async function line(){for(;;){const end=buffer.indexOf('\r\n');if(end>=0){const value=buffer.slice(0,end);buffer=buffer.slice(end+2);return value;}const item=await bounded(reader.read());if(item.done)throw failure('Se interrumpió la conexión con Gmail.',submitted&&!accepted);buffer+=decoder.decode(item.value,{stream:true});if(buffer.length>65536)throw failure('Respuesta de Gmail no válida.',submitted&&!accepted);}}
 async function reply(expected){let first=null;for(let i=0;i<100;i++){const response=await line(),match=/^(\d{3})([ -])/.exec(response);if(!match||first&&first!==match[1])throw failure('Respuesta de Gmail no válida.',submitted&&!accepted);first=match[1];if(match[2]===' '){const code=Number(first);if(!expected.includes(code))throw failure(code===535?'Gmail rechazó la contraseña de aplicación. Revise la cuenta en Cargas XML.':code===550||code===553?'Gmail rechazó una dirección de destino. Revise el correo.':'Gmail rechazó el envío. Revise la cuenta y vuelva a intentar.',false);return code;}}throw failure('Respuesta de Gmail demasiado larga.',submitted&&!accepted);}
 const write=text=>bounded(writer.write(encoder.encode(text)));
 async function command(text,codes){await write(text+'\r\n');await reply(codes);}
 try{
  await bounded(socket.opened);await reply([220]);await command('EHLO pos365.document',[250]);
  await command('AUTH PLAIN '+documentMailBase64('\0'+login.email+'\0'+login.password),[235]);
  await command('MAIL FROM:<'+login.email+'>',[250]);
  for(const recipient of message.to)await command('RCPT TO:<'+recipient+'>',[250,251]);
  await command('DATA',[354]);
  const mime=documentMailMime({...message,from:login.email}).replace(/(^|\r\n)\./g,'$1..');
  // After the final DATA write a disconnect has an unknown delivery outcome. Never auto-resend it.
  submitted=true;await write(mime+'\r\n.\r\n');await reply([250]);accepted=true;
  return {accepted:true};
 }catch(error){if(error.uncertain===undefined)throw failure('No se pudo completar la conexión segura con Gmail.',submitted&&!accepted);throw error;}
 finally{close();try{reader.releaseLock();writer.releaseLock();}catch{}}
}
