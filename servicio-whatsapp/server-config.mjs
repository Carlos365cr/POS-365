import fs from 'node:fs';
import path from 'node:path';
import {createHash} from 'node:crypto';

// Deployment configuration only. Browsers never receive the stored WhatsApp session.
export function serverConfig(env = process.env, read = filename => fs.readFileSync(filename, 'utf8')) {
  const server = String(env.POS365_URL || '').trim();
  let url;
  try { url = new URL(server); } catch { throw Error('Falta configurar la dirección HTTPS de POS 365 en el servidor.'); }
  if (url.protocol !== 'https:' || url.username || url.password || url.search || url.hash || url.pathname !== '/') {
    throw Error('Configure la dirección HTTPS de POS 365 sin rutas ni credenciales.');
  }
  const secretFile = env.POS365_WHATSAPP_TOKEN_FILE;
  if (secretFile && !path.isAbsolute(secretFile)) throw Error('El archivo de conexión debe tener una ruta absoluta.');
  let token;
  try { token = String(secretFile ? read(secretFile) : env.POS365_WHATSAPP_TOKEN || '').trim(); }
  catch { throw Error('El servidor no puede leer su clave de conexión.'); }
  if (!/^[a-f0-9]{64}$/.test(token)) throw Error('Falta una clave de conexión válida para el servicio de WhatsApp.');
  const directory = env.POS365_WHATSAPP_DATA || '/data';
  const executablePath = env.PUPPETEER_EXECUTABLE_PATH || '/usr/bin/chromium';
  if (!path.isAbsolute(directory) || !path.isAbsolute(executablePath)) throw Error('Configure rutas absolutas para los datos y el navegador del servidor.');
  const storage = env.POS365_WHATSAPP_STORAGE || 'temporary';
  if (!['temporary', 'persistent'].includes(storage)) throw Error('El modo de almacenamiento del servicio no es válido.');
  // The restricted credential survives host restarts; the ephemeral filesystem does not.
  const digest = createHash('sha256').update('pos365-whatsapp-installation-v1:' + token).digest('hex');
  const installation = `${digest.slice(0,8)}-${digest.slice(8,12)}-4${digest.slice(13,16)}-a${digest.slice(17,20)}-${digest.slice(20,32)}`;
  return {server: url.origin, token, directory, executablePath, persistentJobs: storage === 'persistent', installation};
}
