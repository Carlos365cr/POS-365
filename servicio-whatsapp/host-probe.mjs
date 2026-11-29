// Hosting qualification only: no POS credentials, recipients, PDFs, or sends.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import http from 'node:http';
import {pathToFileURL} from 'node:url';

function bounded(promise, milliseconds) {
  let timer;
  return Promise.race([
    Promise.resolve(promise).then(() => true, () => false),
    new Promise(resolve => { timer = setTimeout(() => resolve(false), milliseconds); })
  ]).finally(() => clearTimeout(timer));
}

function startupFailureReason(error) {
  const message = String(error?.message || '');
  // Return known categories only; browser errors may contain connection details.
  if (/no usable sandbox|suid sandbox helper binary/i.test(message)) return 'browser_sandbox_unavailable';
  if (/failed to move to new namespace|sandbox.*operation not permitted|operation not permitted.*sandbox/is.test(message)) return 'browser_sandbox_restricted';
  return 'connector_start_failed';
}

export async function checkHostedConnector(transport, {
  timeoutMs = 150000, pollMs = 250, cleanupMs = 10000,
  signal, onPhase = () => {}
} = {}) {
  const started = performance.now();
  let startupFailure = null, result;
  onPhase('starting');
  Promise.resolve().then(() => transport.start()).catch(error => { startupFailure = startupFailureReason(error); });
  try {
    while (!result) {
      const connection = transport.connection();
      if (signal?.aborted) result = {ok: false, reason: 'cancelled'};
      else if (connection.state === 'ready') result = {ok: false, reason: 'unexpected_authenticated_session'};
      else if (connection.state === 'qr' && connection.qr && connection.qrTtl > 0) {
        // A real QR event proves browser startup, library initialization, and connectivity.
        // Its image is deliberately never logged or exposed by this probe.
        result = {ok: true, reason: 'qr_generated_without_login'};
      } else if (startupFailure) result = {ok: false, reason: startupFailure};
      else if (performance.now() - started >= timeoutMs) result = {ok: false, reason: 'qr_timeout'};
      else await new Promise(resolve => setTimeout(resolve, pollMs));
    }
  } catch {
    result = {ok: false, reason: 'connector_check_failed'};
  } finally {
    const closed = await bounded(Promise.resolve().then(() => transport.stop()), cleanupMs);
    if (!closed) result = {ok: false, reason: 'browser_did_not_close'};
  }
  onPhase(result.ok ? 'passed' : 'failed');
  return result;
}

async function runProbe() {
  process.umask(0o077);
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'pos365-wa-prueba-'));
  const controller = new AbortController();
  let result = {ok: false, reason: 'starting'}, finished = false;
  const log = value => console.log(JSON.stringify({probe: 'pos365-whatsapp', ...value}));
  const server = http.createServer((request, response) => {
    if (request.url !== '/healthz') { response.writeHead(404); response.end(); return; }
    response.writeHead(200, {'Content-Type': 'application/json', 'Cache-Control': 'no-store'});
    response.end(JSON.stringify({mode: 'probe-no-sends', finished, ...result}));
  });
  const port = Number(process.env.PORT || 8000);
  if (!Number.isInteger(port) || port < 1024 || port > 65535) throw Error('Invalid probe port');
  server.listen(port, '0.0.0.0');
  server.on('error', () => { log({ok: false, reason: 'probe_listener_failed'}); process.exit(1); });
  const stop = () => {
    controller.abort();
    if (finished) server.close(() => process.exit(0));
    setTimeout(() => process.exit(1), 12000).unref();
  };
  process.once('SIGTERM', stop);
  process.once('SIGINT', stop);
  try {
    const {WhatsAppTransport} = await import('./transport.mjs');
    const transport = new WhatsAppTransport(directory, () => {}, {
      executablePath: process.env.PUPPETEER_EXECUTABLE_PATH || '/usr/bin/chromium'
    });
    result = await checkHostedConnector(transport, {signal: controller.signal, onPhase: phase => log({phase})});
  } catch {
    result = {ok: false, reason: 'dependencies_unavailable'};
  } finally {
    finished = true;
    // Only the fresh, unauthenticated probe directory is removed.
    if (result.reason !== 'browser_did_not_close') fs.rmSync(directory, {recursive: true, force: true});
  }
  log({...result, messagesSent: 0, documentsLoaded: 0, authenticated: false});
  if (controller.signal.aborted) server.close(() => process.exit(0));
  // Remain idle so the host does not repeat the probe in an automatic restart loop.
  // Stop the test worker once its result has been inspected.
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  runProbe().catch(() => { console.error('No se pudo iniciar la prueba de alojamiento.'); process.exitCode = 1; });
}
