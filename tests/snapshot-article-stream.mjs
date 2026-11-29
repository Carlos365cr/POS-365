import fs from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';
import {gzipSync} from 'node:zlib';
const source=fs.readFileSync('cloudflare/_worker.js','utf8');
const start=source.indexOf('async function projectBoxArticle('),end=source.indexOf('async function decodeBoxChunks(',start);
const context={ReadableStream,TextDecoderStream,DecompressionStream,Uint8Array,atob,boxArticleKey:p=>String(p.xmlOriginId||p.id||p.barcode||p.code||'')};
vm.createContext(context);vm.runInContext(source.slice(start,end),context);
const encode=new TextEncoder();
async function project(text,size=23){
 const bytes=encode.encode(text);let offset=0;
 const stream=new ReadableStream({pull(c){if(offset===bytes.length){c.close();return;}const end=Math.min(bytes.length,offset+size);c.enqueue(bytes.slice(offset,end));offset=end;}});
 return JSON.parse(JSON.stringify(await context.projectBoxArticle(stream,'target')));
}
const target={id:'target',code:'00084',photo:'large irrelevant image',availableStock:0,stockByWarehouse:{'Belén':0,'Bodega "Nueva"':0},details:{general:[['caja','48',null],['nombre','Café \\ "Prueba" ☕',null]],prices:[['irrelevant',500]]}};
const expected={products:[{id:target.id,code:target.code,availableStock:0,stockByWarehouse:target.stockByWarehouse,details:{general:target.details.general}}],xmlPendingArticles:[]};
const snapshot={xmlInboxState:{files:[{xml:'quote " slash \\ CR\r LF\n brackets {}[], '+String.fromCodePoint(0x1f60a)}]},products:[{id:'other'},target,{id:'last'}],xmlPendingArticles:[],irrelevant:[true,false,null,1.3,-5e-3,{},[]]};
for(const size of [1,2,3,7,23,65536])assert.deepEqual(await project(JSON.stringify(snapshot),size),expected);
assert.deepEqual(await project('{"products":[],"products":'+JSON.stringify([target])+'}'),{products:expected.products});
assert.deepEqual(await project(JSON.stringify({products:[{id:'target',details:null}],xmlPendingArticles:null})),{products:[{id:'target',details:null}],xmlPendingArticles:null});
for(const text of ['','{}{}','{"products":[],}','{"products":[,]}','{"products":[{}', '{"a":"\\x"}', '{"a":"\\uXX00"}', '{"a":"line\nfeed"}', '{"a":01}', '{"a":truefalse}', '{"a":{"b" 2}}', '{"a":[1,]}', '{"products":{}}'])await assert.rejects(project(text));
// All keys/escapes are parsed; discarded archive strings are never accumulated.
const large={...snapshot,xmlInboxState:{xml:'<xml>abc\\"{}\t</xml>'.repeat(200000)},products:[{id:'other',photo:'X'.repeat(10000000)},target]};
for(let i=0;i<80;i++){
 const value={...snapshot,archive:{array:Array.from({length:i},(_,j)=>({key:j%2?'"é\\'+j:'[]{}:'+j,value:j%3===0?null:j%3===1?[true,-j,1.25e8]:{nested:'\b\f\n\r\t'}}))}};
 assert.deepEqual(await project(JSON.stringify(value),13+i),expected);
}
assert.deepEqual(await project(JSON.stringify(large),32768),expected);
// Persisted chunks may split base64 quartets. Read live/staged data with bounded pages.
const encoded=gzipSync(JSON.stringify(snapshot)).toString('base64');
for(const size of [1,7,512,64000]){
 const parts=encoded.match(new RegExp('.{1,'+size+'}','g'));let reads=0;
 const db={prepare(){return {bind(...args){this.args=args;return this;},async all(){reads++;return {results:parts.slice(this.args[1],this.args[2]).map((payload,i)=>({part:this.args[1]+i,payload}))};}};}};
 for(const stage of [undefined,'stage']){
  const result=await context.projectBoxArticle(context.boxSnapshotStream(db,'revision',parts.length,stage),'target');
  assert.deepEqual(JSON.parse(JSON.stringify(result)),expected);
 }
 assert.equal(reads,Math.ceil(parts.length/128)*2);
}
console.log('PASS: streaming article projection, UTF-8/escapes across chunks, discarded archives/photos, malformed JSON rejection, bounded live/staged reads.');
// Optional local backup regression, run in a separate process with a 128 MiB heap.
if(process.argv[2]){
 const encoded=fs.readFileSync(process.argv[2]).toString('base64'),parts=encoded.match(/.{1,64000}/g);
 const db={prepare(){return {bind(...args){this.args=args;return this;},async all(){return {results:parts.slice(this.args[1],this.args[2]).map((payload,i)=>({part:this.args[1]+i,payload}))};}};}};
 const before=await context.projectBoxArticle(context.boxSnapshotStream(db,'revision',parts.length),'target');
 const after=await context.projectBoxArticle(context.boxSnapshotStream(db,'revision',parts.length,'stage'),'target');
 assert.deepEqual(JSON.parse(JSON.stringify(before)),JSON.parse(JSON.stringify(after)));
 console.log('PASS: backup-sized live + staged validation; heap MiB:',Math.round(process.memoryUsage().heapUsed/1048576));
}
