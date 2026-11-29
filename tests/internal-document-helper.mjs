import {gzipSync,gunzipSync} from 'node:zlib';
export function storedSnapshot(sql){const head=sql.prepare('SELECT * FROM cedi_head WHERE id=1').get();const parts=sql.prepare('SELECT payload FROM cedi_parts WHERE revision=? ORDER BY part').all(head.revision);return JSON.parse(gunzipSync(Buffer.from(parts.map(r=>r.payload).join(''),'base64')).toString());}
export function invoiceSaveClient(sql,call){
 const accepted=new Map();
 return async(bill,options={})=>{
  const retry=accepted.get(bill.draft);if(retry&&!options.fresh)return call('/api/save',{...retry,internalBillOp:bill});
  const base=sql.prepare('SELECT revision FROM cedi_head WHERE id=1').get().revision,snapshot=storedSnapshot(sql),id=crypto.randomUUID();
  for(const line of bill.lines||[]){const p=[...(snapshot.xmlPendingArticles||[]),...(snapshot.products||[])].find(p=>(p.xmlOriginId||p.id||p.barcode||p.code)===line.productKey);if(!p)continue;const warehouse=bill.header?.bodega;if(!warehouse)continue;p.stockByWarehouse={...p.stockByWarehouse,[warehouse]:Math.round(((p.stockByWarehouse?.[warehouse]||0)-line.units)*1e6)/1e6};p.availableStock=Math.round(Object.values(p.stockByWarehouse).reduce((a,b)=>a+b,0)*1e6)/1e6;p.details={...p.details,general:[...(p.details?.general||[]).filter(f=>f[0]!=='disponible'),['disponible',String(p.availableStock),null]]};}
  options.mutate?.(snapshot);
  const encoded=gzipSync(JSON.stringify(snapshot)).toString('base64'),parts=encoded.match(/.{1,60000}/g),count=parts.length;
  for(let start=0;start<count;start+=4){const response=await call('/api/save',{base,id,count,changes:parts.slice(start,start+4).map((payload,i)=>({part:start+i,payload}))});if(response.status!==200)return response;}
  const body={base,id,count,changes:count,finish:true,internalBillOp:bill};const response=await call('/api/save',body);if(response.status===200)accepted.set(bill.draft,body);return response;
 };
}
