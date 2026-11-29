// Validates modules and configuration without connecting or sending anything.
import {serverConfig} from './server-config.mjs';
try {
  serverConfig();
  const [library, qr] = await Promise.all([import('baileys'), import('qrcode')]);
  if (typeof library.default !== 'function' || typeof qr.default.toDataURL !== 'function') throw Error('Invalid connector');
  console.log('Conector y configuración verificados. No se estableció una sesión ni se enviaron mensajes.');
} catch {
  console.error('No se pudo validar el conector o la configuración del servidor.');
  process.exitCode = 1;
}
