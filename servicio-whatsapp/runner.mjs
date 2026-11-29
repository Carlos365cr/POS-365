import path from 'node:path';
import {DocumentSender, remoteClient} from './core.mjs';
import {WhatsAppTransport} from './transport.mjs';
import {serverConfig} from './server-config.mjs';
import {startSenderLoop} from './runtime.mjs';

process.umask(0o077);
let config;
try { config = serverConfig(); }
catch (error) { console.error(error.message); process.exit(1); }
let sender;
const transport = new WhatsAppTransport(path.join(config.directory, 'sesion'), (id, ack) => sender?.ack(id, ack), {executablePath: config.executablePath});
sender = new DocumentSender({directory: config.directory, remote: remoteClient(config), transport, persistentJobs: config.persistentJobs, installation: config.installation});
const messages = {
  connected: 'WhatsApp conectado. Servicio web de documentos activo.',
  qr: 'Vinculación pendiente desde Administración → Envío por WhatsApp en POS 365.',
  connecting: 'Esperando conexión de WhatsApp.',
  offline: 'Sin confirmación de POS 365. La cola se conserva.'
};
const loop = startSenderLoop({sender, transport, onStatus: state => console.log(messages[state])});
let stopping = false;
const stop = async () => {
  if (stopping) return;
  stopping = true;
  const result = await loop.stop();
  // The durable journal holds any unconfirmed send for reconciliation on restart.
  process.exit(result.closed ? 0 : 1);
};
process.on('SIGINT', stop);
process.on('SIGTERM', stop);
