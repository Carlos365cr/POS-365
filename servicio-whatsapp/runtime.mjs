// Separate lifecycle from the WhatsApp adapter so interruption can be tested without sending.
export function startSenderLoop({sender, transport, onStatus = () => {}, intervalMs = 5000, shutdownMs = 25000}) {
  let stopping = false, active = null, timer, last = '', stoppingTask;
  const status = value => { if (last !== value) { last = value; onStatus(value); } };
  const pulse = () => {
    if (stopping || active) return active;
    active = (async () => {
      try {
        await sender.tick();
        status(transport.connection().state === 'ready' ? 'connected' : transport.connection().state === 'qr' ? 'qr' : 'connecting');
      } catch { status('offline'); }
      finally { active = null; }
    })();
    return active;
  };
  const startup = Promise.resolve().then(() => transport.start()).catch(() => status('connecting'));
  timer = setInterval(pulse, intervalMs);
  pulse();
  const bounded = promise => new Promise(resolve => {
    const timeout = setTimeout(() => resolve(false), shutdownMs);
    Promise.resolve(promise).then(() => { clearTimeout(timeout); resolve(true); }, () => { clearTimeout(timeout); resolve(true); });
  });
  return {
    pulse,
    stop() {
      return stoppingTask ||= (async () => {
        stopping = true; clearInterval(timer);
        // Closing the connection leaves in-flight sends uncertain; never close SQLite mid-write.
        const connectionStopped = await bounded(transport.stop());
        const workStopped = await bounded(Promise.all([startup, active]));
        if (!connectionStopped || !workStopped) return {closed: false};
        const flushed = await bounded(sender.flush());
        if (!flushed) return {closed: false};
        sender.close();
        return {closed: true};
      })();
    }
  };
}
