import fs from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';

async function scenario(failure=''){
 const writes=[];let stream,closed=false;
 const encoder=new TextEncoder();
 const socket={opened:Promise.resolve(),readable:new ReadableStream({start(c){stream=c;c.enqueue(encoder.encode('220 smtp.test ready\r\n'));}}),writable:new WritableStream({write(bytes){
  const text=new TextDecoder().decode(bytes);writes.push(text);
  let reply=text.startsWith('EHLO ')?'250-test\r\n250-AUTH PLAIN\r\n250 SIZE 30000000\r\n':text.startsWith('AUTH ')?(failure==='auth'?'535 credentials rejected\r\n':'235 accepted\r\n'):text.startsWith('MAIL FROM:')?'250 sender accepted\r\n':text.startsWith('RCPT TO:')?(failure==='recipient'?'550 address rejected\r\n':'250 recipient accepted\r\n'):text==='DATA\r\n'?'354 send data\r\n':failure==='rejected'?'554 message rejected\r\n':'250 message accepted\r\n';
  if(text.startsWith('From:')&&failure==='disconnect'){stream.close();closed=true;return;}
  // Fragment responses to exercise the multiline/stream decoder, not just whole replies.
  stream.enqueue(encoder.encode(reply.slice(0,7)));stream.enqueue(encoder.encode(reply.slice(7)));
 }}),close(){if(!closed){closed=true;stream.close();}}};
 const context=vm.createContext({TextEncoder,TextDecoder,btoa,Date,setTimeout,clearTimeout,connect(address,options){assert.deepEqual({...address},{hostname:'smtp.gmail.com',port:465});assert.equal(options.secureTransport,'on');return socket;}});
 vm.runInContext(fs.readFileSync('work/receipts-mail/smtp.js','utf8'),context);
 const message={key:'example-message',to:['recipient@example.test'],subject:'Devolución interna',text:'Documento de prueba',filename:'document.pdf',pdf:encoder.encode('%PDF-1.4\nexample')};
 let result,error;try{result=await context.sendGmailDocument({email:'sender@example.test',password:'test-only'},message);}catch(e){error=e;}
 assert.equal(closed,true);
 return {writes,result,error};
}
const good=await scenario();assert.equal(good.result.accepted,true);assert.equal(good.error,undefined);
assert.deepEqual(good.writes.slice(0,5).map(v=>v.split(' ')[0].trim()),['EHLO','AUTH','MAIL','RCPT','DATA']);
const data=good.writes.at(-1);assert.match(data,/Content-Type: application\/pdf/);assert.match(data,/Message-ID: <example-message@pos365.document>/);assert.ok(data.endsWith('\r\n.\r\n'));assert.ok(!data.includes('test-only'));
for(const type of ['auth','recipient']){const r=await scenario(type);assert.equal(r.error.uncertain,false);assert.ok(!r.writes.includes('DATA\r\n'));assert.ok(!r.error.message.includes('test-only'));}
assert.equal((await scenario('rejected')).error.uncertain,false);
assert.equal((await scenario('disconnect')).error.uncertain,true);
console.log('PASS SMTP TLS465: fragmented multiline replies, authentication, recipients, MIME/PDF, accepted delivery, rejected credentials/address/DATA, unknown outcome after DATA and socket cleanup. No network or real email.');
