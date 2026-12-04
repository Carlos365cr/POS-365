import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {EventEmitter} from 'node:events';
import {WhatsAppTransport} from '../transport.mjs';
import {openAuthStore} from '../auth-store.mjs';
import {checkHostedConnector} from '../host-probe.mjs';

const codec = {
  BufferJSON: {
    replacer: (_, value) => value,
    reviver: (_, value) => value?.type === 'Buffer' ? Buffer.from(value.data) : value
  },
  initAuthCreds: () => ({registered: false, secret: Buffer.from('fixture-session')}),
  proto: {Message: {AppStateSyncKeyData: {fromObject: value => ({...value, restored: true})}}}
};
const settle = () => new Promise(resolve => setImmediate(resolve));
function fixture(overrides = {}) {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'wa-direct-test-'));
  const sockets = [], calls = [], acks = [];
  let currentTime = 1000;
  const library = {...codec,
    Browsers: {ubuntu: name => ['Ubuntu', name, '1']},
    DisconnectReason: {loggedOut: 401, connectionReplaced: 440, badSession: 500, forbidden: 403, restartRequired: 515},
    renderQR: async value => 'fixture-image:' + value,
    makeSocket(config) {
      const socket = {
        config, ev: new EventEmitter(), closed: 0,
        end() { this.closed++; },
        async onWhatsApp(number) { calls.push({lookup: number}); return [{exists: true, jid: number + '@s.whatsapp.net'}]; },
        async sendMessage(to, content) { calls.push({to, content}); return {key: {id: 'outgoing-one'}, status: 1}; }
      };
      sockets.push(socket); return socket;
    }, ...overrides
  };
  const transport = new WhatsAppTransport(directory, (...args) => acks.push(args), {load: async () => library, now: () => currentTime, retryMs: 10});
  return {directory, sockets, calls, acks, transport, library, set now(value) {currentTime = value;}, async close() { await transport.stop(); fs.rmSync(directory, {recursive: true, force: true}); }};
}

test('direct connection publishes only a current QR and ignores late rendering after ready', async () => {
  const renders = [];
  const f = fixture({renderQR: value => new Promise(resolve => renders.push({value, resolve}))});
  try {
    await f.transport.start(); const socket = f.sockets[0];
    socket.ev.emit('connection.update', {qr: 'first'}); await settle();
    socket.ev.emit('connection.update', {qr: 'second'}); await settle();
    renders[1].resolve('second-image'); await settle();
    renders[0].resolve('first-image'); await settle();
    assert.equal(f.transport.connection().qr, 'second-image');
    f.now = 41001; assert.equal(f.transport.connection().qr, null);
    socket.ev.emit('connection.update', {qr: 'third'}); await settle();
    socket.ev.emit('connection.update', {connection: 'open'});
    renders[2].resolve('late-image'); await settle();
    assert.deepEqual(f.transport.connection(), {state: 'ready', qr: null, qrTtl: 0});
    assert.equal(f.calls.length, 0);
  } finally { await f.close(); }
});

test('the direct transport passes the probe without calling lookup or send', async () => {
  const f = fixture();
  try {
    const result = checkHostedConnector(f.transport, {timeoutMs: 200, pollMs: 1});
    await settle(); f.sockets[0].ev.emit('connection.update', {qr: 'private-qr'});
    assert.deepEqual(await result, {ok: true, reason: 'qr_generated_without_login'});
    assert.equal(f.calls.length, 0); assert.equal(f.sockets[0].closed, 1);
  } finally { await f.close(); }
});

test('PDF filename, caption and bytes use the confirmed document; receipts never resend', async () => {
  const f = fixture();
  try {
    await f.transport.start(); const socket = f.sockets[0];
    socket.ev.emit('connection.update', {connection: 'open'});
    assert.equal(socket.config.syncFullHistory, false);
    assert.equal(socket.config.shouldSyncHistoryMessage({}), false);
    assert.equal(await socket.config.getMessage({}), undefined);
    const to = await f.transport.resolve('+50688888888');
    assert.equal(to, '50688888888@s.whatsapp.net');
    assert.equal(await f.transport.resolve('broken'), null);
    const job = {kind: 'purchase', text: 'Compra C-000001', filename: 'Compra-C-000001.pdf', pdf: Buffer.from('%PDF-fixture').toString('base64')};
    assert.deepEqual(await f.transport.send(to, job), {id: 'outgoing-one', ack: 0});
    const outgoing = f.calls[1];
    assert.equal(outgoing.content.document.toString(), '%PDF-fixture');
    assert.equal(outgoing.content.fileName, job.filename); assert.equal(outgoing.content.caption, job.text);
    assert.equal(outgoing.content.mimetype, 'application/pdf');
    socket.ev.emit('messages.update', [{key: {fromMe: true, id: 'outgoing-one'}, update: {status: 2}}]);
    socket.ev.emit('message-receipt.update', [{key: {fromMe: true, id: 'outgoing-one'}, receipt: {receiptTimestamp: 1234}}]);
    socket.ev.emit('messages.update', [{key: {fromMe: true, id: 'outgoing-one'}, update: {status: 2}}]);
    socket.ev.emit('messages.update', [{key: {fromMe: false, id: 'unrelated'}, update: {status: 4}}]);
    assert.deepEqual(await f.transport.check('outgoing-one'), {ack: 2});
    assert.equal(await f.transport.check('unknown'), null);
    assert.deepEqual(f.acks, [['outgoing-one', 1], ['outgoing-one', 2]]);
    assert.equal(f.calls.filter(call => call.content).length, 1);
    await assert.rejects(f.transport.send('123@g.us', job), /inválido/);
  } finally { await f.close(); }
});

test('an unknown send outcome is not retried by the transport', async () => {
  const f = fixture();
  try {
    await f.transport.start(); const socket = f.sockets[0];
    socket.ev.emit('connection.update', {connection: 'open'});
    let sends = 0;
    socket.sendMessage = async () => {sends++; throw Error('lost confirmation');};
    await assert.rejects(f.transport.send('50688888888@s.whatsapp.net', {kind: 'test', text: 'test'}));
    assert.equal(sends, 1); assert.equal(socket.config.maxMsgRetryCount, 0);
    assert.equal(socket.config.enableRecentMessageCache, false);
  } finally { await f.close(); }
});

test('required reconnect preserves auth and rejects old socket events', async () => {
  const f = fixture();
  try {
    await f.transport.start(); const old = f.sockets[0];
    old.ev.emit('creds.update', {registered: true});
    old.ev.emit('connection.update', {connection: 'close', lastDisconnect: {error: {output: {statusCode: 515}}}});
    await new Promise(resolve => setTimeout(resolve, 15));
    assert.equal(f.sockets.length, 2); assert.equal(old.closed, 1);
    assert.equal(f.sockets[1].config.auth.creds.registered, true);
    old.ev.emit('connection.update', {qr: 'obsolete'}); await settle();
    assert.equal(f.transport.connection().qr, null);
    f.sockets[1].ev.emit('connection.update', {qr: 'valid'}); await settle();
    assert.equal(f.transport.connection().qr, 'fixture-image:valid');
    await f.transport.stop(); await new Promise(resolve => setTimeout(resolve, 15));
    assert.equal(f.sockets.length, 2); assert.equal(f.sockets[1].closed, 1);
  } finally { await f.close(); }
});

test('logout clears only protocol credentials; replaced connections do not reconnect in a loop', async () => {
  const f = fixture();
  try {
    await f.transport.start(); f.sockets[0].ev.emit('creds.update', {registered: true});
    f.sockets[0].ev.emit('connection.update', {connection: 'close', lastDisconnect: {error: {output: {statusCode: 401}}}});
    await new Promise(resolve => setTimeout(resolve, 20));
    assert.equal(f.sockets[1].config.auth.creds.registered, false);
    f.sockets[1].ev.emit('connection.update', {connection: 'close', lastDisconnect: {error: {output: {statusCode: 440}}}});
    await new Promise(resolve => setTimeout(resolve, 20));
    assert.equal(f.sockets.length, 2); assert.equal(f.transport.connection().state, 'auth-failed');
  } finally { await f.close(); }
});

test('stopping during dependency load never opens a connection', async () => {
  let finish;
  const f = fixture();
  f.transport.load = () => new Promise(resolve => {finish = resolve;});
  try {
    const starting = f.transport.start(); const stopping = f.transport.stop();
    finish(f.library); await starting; await stopping;
    assert.equal(f.sockets.length, 0);
    assert.deepEqual(f.transport.connection(), {state: 'disconnected', qr: null, qrTtl: 0});
  } finally { await f.close(); }
});

test('session store persists binary keys, rolls back failed batches and does not archive documents', () => {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'wa-auth-test-'));
  let store;
  try {
    store = openAuthStore(directory, codec); store.save({registered: true});
    store.state.keys.set({'session': {one: Buffer.from('encrypted-key')}, 'app-state-sync-key': {two: {keyId: 2}}});
    const circular = {}; circular.self = circular;
    assert.throws(() => store.state.keys.set({session: {one: Buffer.from('replacement'), two: circular}}));
    store.close(); store = openAuthStore(directory, codec);
    assert.equal(store.state.creds.registered, true);
    assert.ok(Buffer.isBuffer(store.state.creds.secret));
    assert.equal(store.state.keys.get('session', ['one']).one.toString(), 'encrypted-key');
    assert.equal(store.state.keys.get('app-state-sync-key', ['two']).two.restored, true);
    store.state.keys.set({session: {one: null}});
    assert.deepEqual(store.state.keys.get('session', ['one']), {});
    assert.equal(fs.statSync(path.join(directory, 'session.sqlite')).mode & 0o777, 0o600);
    assert.deepEqual(fs.readdirSync(directory), ['session.sqlite']);
    store.reset(); assert.equal(store.state.creds.registered, false);
  } finally {store?.close(); fs.rmSync(directory, {recursive: true, force: true});}
});
