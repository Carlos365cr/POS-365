import fs from 'node:fs';import vm from 'node:vm';import assert from 'node:assert/strict';
const source=fs.readFileSync('cloudflare/bridge.js','utf8');const part=source.slice(source.indexOf('async function fetchSaveResponse'),source.indexOf("window.addEventListener('message',event=>{",source.indexOf('async function fetchSaveResponse')));
let calls=0;const context={AbortController,setTimeout:(fn,ms)=>setTimeout(fn,Math.min(ms,3)),clearTimeout,storePrefix:'/api',fetch:async(url,options)=>{calls++;return new Promise((resolve,reject)=>options.signal.addEventListener('abort',()=>reject(Error('aborted'))));}};
vm.runInNewContext(part,context);await assert.rejects(context.sendSaveStep({id:'same-operation'}),/Verificá el último/);assert.equal(calls,3);
const bodies=[];context.fetch=async(url,options)=>{bodies.push(options.body);if(bodies.length===1)throw Error('offline');return {ok:true,json:async()=>({revision:'saved'})};};assert.equal((await context.sendSaveStep({id:'same-operation'})).revision,'saved');assert.equal(bodies[0],bodies[1]);
console.log('PASS: hung save fetch aborts, bounded retries preserve operation identity, confirmed retry returns success.');
// An uncertain F8 response can only be recovered by the exact committed operation.
let posts=0,reads=0;
const op={id:'f8-operation',finish:true,boxSizeOp:{key:'p',before:12,value:24}};
context.fetch=async url=>url.endsWith('/state')?(reads++,{ok:true,json:async()=>({revision:'save:another-operation'})}):(posts++,{ok:false,status:503,json:async()=>({})});
await assert.rejects(context.sendSaveStep(op),/HTTP 503/);assert.equal(posts,3);assert.equal(reads,1);
context.fetch=async url=>url.endsWith('/state')?{ok:true,json:async()=>({revision:'save:'+op.id})}:{ok:false,status:503,json:async()=>({})};
assert.equal((await context.sendSaveStep(op)).revision,'save:'+op.id);
reads=0;context.fetch=async url=>{if(url.endsWith('/state'))reads++;return {ok:false,status:409,json:async()=>({error:'La existencia cambió.'})};};
await assert.rejects(context.sendSaveStep(op),/existencia cambió/);assert.equal(reads,0);
console.log('PASS: F8 recovery requires exact committed revision; other saves and definitive conflicts never count as success.');
