import test from 'node:test';
import assert from 'node:assert/strict';
import {checkHostedConnector} from '../host-probe.mjs';

test('hosting probe checks a QR without logging it or sending documents', async () => {
  let state = 'connecting', stopped = 0;
  const phases = [];
  const transport = {
    async start() { state = 'qr'; },
    connection() { return {state, qr: 'private-qr-image', qrTtl: 40000}; },
    async stop() { stopped++; },
    async send() { assert.fail('A hosting probe must not send'); },
    async resolve() { assert.fail('A hosting probe must not read recipients'); }
  };
  const result = await checkHostedConnector(transport, {pollMs: 1, onPhase: phase => phases.push(phase)});
  assert.deepEqual(result, {ok: true, reason: 'qr_generated_without_login'});
  assert.deepEqual(phases, ['starting', 'passed']);
  assert.equal(stopped, 1);
  assert.ok(!JSON.stringify({phases, result}).includes('private-qr-image'));
});

test('failed startup is reported without raw errors or secrets', async () => {
  let stopped = false;
  const result = await checkHostedConnector({
    start: async () => { throw Error('private-auth-and-connection-details'); },
    connection: () => ({state: 'connecting'}), stop: async () => { stopped = true; }
  }, {pollMs: 1});
  assert.deepEqual(result, {ok: false, reason: 'connector_start_failed'});
  assert.equal(stopped, true);
});

test('a missing browser sandbox is reported without leaking launch details', async () => {
  const result = await checkHostedConnector({
    start: async () => { throw Error('No usable sandbox! private-token-and-path'); },
    connection: () => ({state: 'connecting'}), stop: async () => {}
  }, {pollMs: 1});
  assert.deepEqual(result, {ok: false, reason: 'browser_sandbox_unavailable'});
});

test('host namespace restrictions remain a failed qualification with no sends', async () => {
  const result = await checkHostedConnector({
    start: async () => { throw Error('Failed to move to new namespace: Operation not permitted; private-data'); },
    connection: () => ({state: 'connecting'}), stop: async () => {},
    send: async () => assert.fail('A blocked browser must never send')
  }, {pollMs: 1});
  assert.deepEqual(result, {ok: false, reason: 'browser_sandbox_restricted'});
});

test('an expired QR and a timeout do not count as a successful test', async () => {
  const result = await checkHostedConnector({
    start: async () => {}, connection: () => ({state: 'qr', qr: 'expired', qrTtl: 0}), stop: async () => {}
  }, {timeoutMs: 5, pollMs: 1});
  assert.deepEqual(result, {ok: false, reason: 'qr_timeout'});
});

test('the probe refuses an authenticated session and requires browser cleanup', async () => {
  const transport = {start: async () => {}, connection: () => ({state: 'ready'}), stop: async () => {}};
  assert.deepEqual(await checkHostedConnector(transport), {ok: false, reason: 'unexpected_authenticated_session'});
  transport.stop = () => new Promise(() => {});
  assert.deepEqual(await checkHostedConnector(transport, {cleanupMs: 5}), {ok: false, reason: 'connector_did_not_close'});
});
