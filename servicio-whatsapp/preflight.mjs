// Runs inside the hosted container before activation. No WhatsApp login or messages.
import {createRequire} from 'node:module';
import {serverConfig} from './server-config.mjs';
const require = createRequire(import.meta.url);
let browser;
try {
  const config = serverConfig();
  const puppeteer = createRequire(require.resolve('whatsapp-web.js'))('puppeteer');
  browser = await puppeteer.launch({headless: true, executablePath: config.executablePath});
  const page = await browser.newPage();
  await page.setContent('<title>POS 365</title>');
  if (await page.title() !== 'POS 365') throw Error('Browser validation failed');
  console.log('Navegador del servidor y configuración verificados. No se enviaron mensajes.');
} catch {
  console.error('No se pudo validar el navegador o la configuración del servidor. El servicio anterior se conserva.');
  process.exitCode = 1;
} finally { await browser?.close(); }
