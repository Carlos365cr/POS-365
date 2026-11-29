// Apache-2.0 whatsapp-web.js adapter. No external messaging subscription is used.
import whatsapp from 'whatsapp-web.js';
import QRCode from 'qrcode';
import path from 'node:path';
const {Client,LocalAuth,MessageMedia}=whatsapp;
export class WhatsAppTransport {
 constructor(directory,onAck=()=>{},browser={}){this.directory=directory;this.browser=browser;this.onAck=onAck;this.state='connecting';this.qr=null;this.qrExpires=0;this.stopped=false;this.retries=0;this.generation=0;}
 createClient(){
  const generation=++this.generation,client=new Client({authStrategy:new LocalAuth({clientId:'pos365',dataPath:this.directory}),webVersionCache:{type:'local',path:path.join(this.directory,'web-cache')},deviceName:'POS 365 · Envío de documentos',puppeteer:{headless:true,...this.browser},qrMaxRetries:0});this.client=client;
  client.on('qr',async qr=>{if(this.generation!==generation||this.stopped)return;this.state='qr';this.qr=null;this.qrExpires=Date.now()+40000;try{const image=await QRCode.toDataURL(qr,{width:300,margin:2});if(this.generation===generation&&this.state==='qr')this.qr=image;}catch{if(this.generation===generation)this.qr=null;}});
  client.on('ready',()=>{if(this.generation!==generation)return;this.state='ready';this.qr=null;this.retries=0;});
  client.on('auth_failure',()=>{if(this.generation!==generation)return;this.state='auth-failed';this.qr=null;this.reconnect();});
  client.on('disconnected',()=>{if(this.generation!==generation)return;this.state='disconnected';this.qr=null;this.reconnect();});
  client.on('message_ack',(message,ack)=>{if(!this.stopped&&this.generation===generation)this.onAck(message.id._serialized,ack);});return client;
 }
 reconnect(){if(this.stopped||this.timer)return;this.timer=setTimeout(async()=>{this.timer=null;if(this.stopped)return;try{await this.client?.destroy();}catch{}try{await this.start();}catch{this.state='disconnected';this.reconnect();}},Math.min(60000,5000*2**Math.min(this.retries++,4)));}
 connection(){return {state:this.state,qr:this.state==='qr'&&this.qrExpires>Date.now()?this.qr:null,qrTtl:Math.max(0,this.qrExpires-Date.now())};}
 async start(){if(this.stopped)return;this.state='connecting';try{await this.createClient().initialize();}catch(error){this.state='disconnected';this.reconnect();throw error;}}
 async resolve(phone){const id=await this.client.getNumberId(phone.replace(/^\+/,''));return id?._serialized||null;}
 async send(recipient,job){const message=job.kind==='test'?await this.client.sendMessage(recipient,job.text,{sendSeen:false}):await this.client.sendMessage(recipient,new MessageMedia('application/pdf',job.pdf,job.filename),{sendMediaAsDocument:true,caption:job.text,sendSeen:false});return {id:message.id._serialized,ack:message.ack};}
 async check(id){const message=await this.client.getMessageById(id);return message?{ack:message.ack}:null;}
 async stop(){this.stopped=true;this.generation++;clearTimeout(this.timer);await this.client?.destroy();}
}
