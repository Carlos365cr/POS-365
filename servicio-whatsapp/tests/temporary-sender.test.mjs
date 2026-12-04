import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {DocumentSender} from '../core.mjs';

function fixture() {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'wa-temporary-test-'));
  const installation = crypto.randomUUID();
  const job = {id:'one', attempt:crypto.randomUUID(), kind:'purchase', to:'+50688888888', pdf:'JVBERi0=', filename:'Compra-C-0001.pdf', text:'Compra C-0001'};
  let state='pending', messageId, count=0, ack=0, loseReport=false, rejectSend=false;
  const remote = async body => {
    assert.equal(body.installation, installation);
    if (body.action==='heartbeat') return {};
    if (body.action==='recover') return {jobs:messageId&&['accepted','sent','uncertain'].includes(state)?[{id:job.id, attempt:job.attempt, state, messageId}]:[]};
    if (body.action==='claim') {if(state!=='pending') return {job:null};state='leased';return {job};}
    if (body.action==='begin') {if(state!=='leased')throw Object.assign(Error('Not leased'),{status:409});state='sending';return {};}
    if (body.action==='report') {if(loseReport)throw Error('Connection lost');state=body.state;messageId=body.messageId;return {};}
    if (body.action==='status') return {state};
    throw Error('Unexpected action');
  };
  const transport={connection:()=>({state:'ready'}),resolve:async()=> '50688888888@c.us',send:async()=>{count++;if(rejectSend)throw Error('Unknown outcome');return {id:'message-one',ack};},check:async()=>({ack})};
  const create=()=>new DocumentSender({directory, remote, transport, persistentJobs:false, installation});
  let sender=create();
  return {get sender(){return sender;},get count(){return count;},get state(){return state;},set ack(value){ack=value;},set loseReport(value){loseReport=value;},set rejectSend(value){rejectSend=value;},directory,
    restart(){sender.close();sender=create();},close(){sender.close();fs.rmSync(directory,{recursive:true,force:true});}};
}

test('diskless sender does not archive PDFs and recovers delivery tracking after restart', async()=>{
  const f=fixture();try{
    await f.sender.tick();assert.equal(f.state,'accepted');assert.equal(f.count,1);
    assert.equal(f.sender.db.prepare('SELECT payload FROM jobs').get().payload,'{}');
    assert.deepEqual(fs.readdirSync(f.directory),[]);
    f.restart();f.ack=2;await f.sender.tick();assert.equal(f.state,'delivered');assert.equal(f.count,1);
    assert.deepEqual(fs.readdirSync(f.directory),[]);
  }finally{f.close();}
});

test('an unconfirmed send is not repeated when all temporary sender data is lost', async()=>{
  const f=fixture();try{
    f.loseReport=true;await f.sender.tick();assert.equal(f.state,'sending');assert.equal(f.count,1);
    f.restart();f.loseReport=false;await f.sender.tick();assert.equal(f.count,1);assert.equal(f.state,'sending');
    // POS 365 later marks the unconfirmed sending record uncertain; it is never re-claimed here.
  }finally{f.close();}
});

test('a confirmed uncertain result remains held after a diskless restart', async()=>{
  const f=fixture();try{
    f.rejectSend=true;await f.sender.tick();assert.equal(f.state,'uncertain');assert.equal(f.count,1);
    f.restart();await f.sender.tick();assert.equal(f.state,'uncertain');assert.equal(f.count,1);
  }finally{f.close();}
});

test('temporary mode requires stable identity before any connection can be made',()=>{
  assert.throws(()=>new DocumentSender({persistentJobs:false}),/identidad estable/);
});
