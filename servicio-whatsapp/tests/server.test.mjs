import test from 'node:test';
import assert from 'node:assert/strict';
import {serverConfig} from '../server-config.mjs';
import {startSenderLoop} from '../runtime.mjs';

test('hosted configuration reads a mounted secret and preserves an HTTPS origin', () => {
  const token = 'a'.repeat(64);
  const config = serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN_FILE: '/run/secrets/wa'}, filename => {
    assert.equal(filename, '/run/secrets/wa'); return token + '\n';
  });
  assert.deepEqual({...config, installation: undefined}, {server: 'https://pos.example', token, directory: '/data', executablePath: '/usr/bin/chromium', persistentJobs: false, installation: undefined});
  assert.match(config.installation, /^[a-f0-9-]{36}$/);
  assert.equal(serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN: token}).installation, config.installation);
  assert.notEqual(serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN: 'b'.repeat(64)}).installation, config.installation);
  assert.equal(serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN: token, POS365_WHATSAPP_STORAGE:'persistent'}).persistentJobs, true);
  assert.throws(() => serverConfig({POS365_URL:'https://pos.example', POS365_WHATSAPP_TOKEN:token, POS365_WHATSAPP_STORAGE:'unknown'}));
  assert.throws(() => serverConfig({POS365_URL: 'http://pos.example', POS365_WHATSAPP_TOKEN: token}), /HTTPS/);
  assert.throws(() => serverConfig({POS365_URL: 'https://pos.example/api', POS365_WHATSAPP_TOKEN: token}), /rutas/);
  assert.throws(() => serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN: token, POS365_WHATSAPP_DATA: 'relative'}), /absolutas/);
  const secret = 'do-not-expose-this';
  assert.throws(() => serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN: secret}), error => !error.message.includes(secret));
  assert.throws(() => serverConfig({POS365_URL: 'https://pos.example', POS365_WHATSAPP_TOKEN_FILE: '/secret'}, () => {throw Error('private-file');}), error => !error.message.includes('private-file'));
});

test('server shutdown waits for an active delivery and does not start another tick', async () => {
  const order = [];
  let finish, ticks = 0;
  const sender = {tick: () => {ticks++;return new Promise(resolve => {finish = () => {order.push('delivery settled');resolve();};});}, flush: async () => order.push('flush'), close: () => order.push('close')};
  const transport = {start: async () => {}, stop: async () => order.push('stop browser'), connection: () => ({state: 'ready'})};
  const loop = startSenderLoop({sender, transport, intervalMs: 60000, shutdownMs: 200});
  loop.pulse();assert.equal(ticks, 1);
  const stopped = loop.stop();assert.equal(loop.stop(), stopped);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(order, ['stop browser']);finish();
  assert.deepEqual(await stopped, {closed: true});
  assert.deepEqual(order, ['stop browser', 'delivery settled', 'flush', 'close']);
  loop.pulse();assert.equal(ticks, 1);
});

test('an unresponsive delivery is left in the durable journal instead of closing its database mid-write', async () => {
  let finish, closed = false;
  const sender = {tick: () => new Promise(resolve => {finish = resolve;}), flush: async () => {}, close: () => {closed = true;}};
  const transport = {start: async () => {}, stop: async () => {}, connection: () => ({state: 'ready'})};
  const loop = startSenderLoop({sender, transport, intervalMs: 60000, shutdownMs: 10});
  assert.deepEqual(await loop.stop(), {closed: false});assert.equal(closed, false);finish();
});

test('connection errors are reported without exposing credentials or raw responses', async () => {
  const states = [];
  const sender = {tick: async () => {throw Error('private-response');}, flush: async () => {}, close: () => {}};
  const transport = {start: async () => {}, stop: async () => {}, connection: () => ({state: 'ready'})};
  const loop = startSenderLoop({sender, transport, onStatus: state => states.push(state), intervalMs: 60000});
  await loop.pulse();await loop.stop();assert.deepEqual(states, ['offline']);
});
