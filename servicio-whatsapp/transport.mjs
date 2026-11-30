import {openAuthStore} from './auth-store.mjs';

const quietLogger = {level: 'silent', child() { return this; }, trace() {}, debug() {}, info() {}, warn() {}, error() {}};
async function loadDependencies() {
  const [library, qr] = await Promise.all([import('baileys'), import('qrcode')]);
  return {...library, makeSocket: library.default, renderQR: value => qr.default.toDataURL(value, {width: 320, margin: 2, errorCorrectionLevel: 'L'})};
}
const messageAck = status => Number.isInteger(status) && status >= 2 ? Math.min(status - 1, 3) : 0;

// Direct encrypted WebSocket. No browser, external provider, or chat archive.
export class WhatsAppTransport {
  constructor(directory, onAck = () => {}, {load = loadDependencies, now = Date.now, retryMs = 5000} = {}) {
    Object.assign(this, {directory, onAck, load, now, retryMs});
    this.state = 'connecting'; this.qr = null; this.qrExpires = 0;
    this.stopped = false; this.generation = 0; this.qrVersion = 0; this.retries = 0;
    this.acks = new Map(); this.timer = null; this.starting = null; this.socket = null;
  }
  clearQR() { this.qrVersion++; this.qr = null; this.qrExpires = 0; }
  connection() {
    const qrTtl = Math.max(0, this.qrExpires - this.now());
    return {state: this.state, qr: this.state === 'qr' && qrTtl > 0 ? this.qr : null, qrTtl};
  }
  recordAck(id, ack) {
    if (!id || !Number.isInteger(ack) || ack < 1 || this.stopped) return;
    const previous = this.acks.get(id) || 0;
    if (ack <= previous) return;
    this.acks.delete(id); this.acks.set(id, ack);
    while (this.acks.size > 10000) this.acks.delete(this.acks.keys().next().value);
    this.onAck(id, ack);
  }
  reconnect(immediate = false) {
    if (this.stopped || this.timer) return;
    const delay = immediate ? 0 : Math.min(60000, this.retryMs * 2 ** Math.min(this.retries++, 4));
    this.timer = setTimeout(() => {
      this.timer = null;
      this.start().catch(() => {});
    }, delay);
    this.timer.unref?.();
  }
  start() {
    if (this.stopped) return Promise.resolve();
    if (this.starting) return this.starting;
    if (this.socket) return Promise.resolve();
    this.starting = this.connect().finally(() => { this.starting = null; });
    return this.starting;
  }
  async connect() {
    this.state = 'connecting'; this.clearQR();
    try {
      this.library ||= await this.load();
      if (this.stopped) return;
      this.auth ||= openAuthStore(this.directory, this.library);
      // WhatsApp refuses to link a device that reports an outdated web version.
      this.version ||= await this.latestVersion();
      if (this.stopped) return;
      const generation = ++this.generation;
      const isCurrent = () => !this.stopped && this.generation === generation;
      const socket = this.library.makeSocket({
        auth: this.auth.state, logger: quietLogger, ...(this.version ? {version: this.version} : {}),
        browser: this.library.Browsers.ubuntu('Chrome'), countryCode: 'CR',
        connectTimeoutMs: 20000, defaultQueryTimeoutMs: 20000, qrTimeout: 40000,
        markOnlineOnConnect: false, syncFullHistory: false, shouldSyncHistoryMessage: () => false,
        enableRecentMessageCache: false, enableAutoSessionRecreation: false, maxMsgRetryCount: 0,
        getMessage: async () => undefined,
        appStateMacVerification: {patch: true, snapshot: true}
      });
      this.socket = socket;
      const release = () => {
        if (this.socket !== socket) return;
        this.socket = null; this.generation++; this.clearQR();
        for (const [event, handler] of handlers) socket.ev.off(event, handler);
        socket.end(undefined);
      };
      const credentials = update => {
        if (!isCurrent()) return;
        try { this.auth.save(update); }
        catch { this.state = 'auth-failed'; release(); }
      };
      const connection = update => {
        if (!isCurrent()) return;
        if (update.qr) {
          this.state = 'qr'; this.clearQR();
          const version = this.qrVersion;
          this.qrExpires = this.now() + 40000;
          Promise.resolve().then(() => this.library.renderQR(update.qr)).then(image => {
            if (isCurrent() && version === this.qrVersion && this.state === 'qr') this.qr = image;
          }).catch(() => {});
        }
        if (update.connection === 'open') {
          this.state = 'ready'; this.clearQR(); this.retries = 0;
        }
        if (update.connection === 'close') {
          const code = update.lastDisconnect?.error?.output?.statusCode;
          release(); this.state = 'disconnected';
          if (code === this.library.DisconnectReason.loggedOut) {
            // Owner unlinked this device: reconnect with a fresh QR.
            try { this.auth.reset(); this.reconnect(); }
            catch { this.state = 'auth-failed'; }
          } else if ([this.library.DisconnectReason.connectionReplaced, this.library.DisconnectReason.badSession, this.library.DisconnectReason.forbidden].filter(Number.isInteger).includes(code)) {
            this.state = 'auth-failed';
          } else this.reconnect(code === this.library.DisconnectReason.restartRequired);
        }
      };
      const updates = changes => {
        if (!isCurrent()) return;
        for (const {key, update} of changes) if (key?.fromMe) this.recordAck(key.id, messageAck(update?.status));
      };
      const receipts = changes => {
        if (!isCurrent()) return;
        for (const {key, receipt} of changes) {
          if (key?.fromMe) this.recordAck(key.id, receipt?.readTimestamp || receipt?.playedTimestamp ? 3 : receipt?.receiptTimestamp ? 2 : 0);
        }
      };
      const handlers = [['creds.update', credentials], ['connection.update', connection], ['messages.update', updates], ['message-receipt.update', receipts]];
      for (const [event, handler] of handlers) socket.ev.on(event, handler);
      this.release = release;
    } catch (error) {
      if (!this.stopped) { this.state = 'disconnected'; this.reconnect(); }
      throw error;
    }
  }
  async latestVersion() {
    try {
      const latest = await this.library.fetchLatestWaWebVersion?.({signal: AbortSignal.timeout(10000)});
      const version = latest?.version;
      return Array.isArray(version) && version.length === 3 && version.every(Number.isInteger) ? version : null;
    } catch { return null; }
  }
  async resolve(phone) {
    if (this.state !== 'ready' || !this.socket || this.stopped) throw Error('WhatsApp no está conectado.');
    const number = String(phone).replace(/^\+/, '');
    if (!/^[1-9]\d{7,14}$/.test(number)) return null;
    const result = await this.socket.onWhatsApp(number);
    const recipient = result?.find(item => item.exists && /^\d+@(s\.whatsapp\.net|lid)$/.test(item.jid || ''));
    return recipient?.jid || null;
  }
  async send(recipient, job) {
    if (this.state !== 'ready' || !this.socket || this.stopped) throw Error('WhatsApp no está conectado.');
    if (!/^\d+@(s\.whatsapp\.net|lid)$/.test(recipient)) throw Error('Destinatario inválido.');
    const content = job.kind === 'test' ? {text: job.text} : {
      document: Buffer.from(job.pdf, 'base64'), mimetype: 'application/pdf', fileName: job.filename, caption: job.text
    };
    // No retry here: DocumentSender owns confirmed/uncertain state in POS 365.
    const message = await this.socket.sendMessage(recipient, content);
    if (!message?.key?.id) throw Error('WhatsApp no confirmó el identificador del envío.');
    const id = message.key.id;
    return {id, ack: Math.max(this.acks.get(id) || 0, messageAck(message.status))};
  }
  async check(id) { return this.acks.has(id) ? {ack: this.acks.get(id)} : null; }
  async stop() {
    if (this.stopped) return;
    this.stopped = true; clearTimeout(this.timer); this.timer = null;
    this.clearQR(); this.state = 'disconnected';
    await this.starting?.catch(() => {});
    this.release?.(); this.generation++;
    this.auth?.close(); this.acks.clear();
  }
}
