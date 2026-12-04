import fs from 'node:fs';
import path from 'node:path';
import {DatabaseSync} from 'node:sqlite';

// Only connection credentials and protocol keys. No PDFs or chat history.
export function openAuthStore(directory, {BufferJSON, initAuthCreds, proto}) {
  fs.mkdirSync(directory, {recursive: true, mode: 0o700});
  const filename = path.join(directory, 'session.sqlite');
  const db = new DatabaseSync(filename);
  fs.chmodSync(filename, 0o600);
  db.exec('PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS auth(kind TEXT NOT NULL, id TEXT NOT NULL, value TEXT NOT NULL, PRIMARY KEY(kind,id));');
  const read = db.prepare('SELECT value FROM auth WHERE kind=? AND id=?');
  const write = db.prepare('INSERT INTO auth(kind,id,value) VALUES(?,?,?) ON CONFLICT(kind,id) DO UPDATE SET value=excluded.value');
  const remove = db.prepare('DELETE FROM auth WHERE kind=? AND id=?');
  const encode = value => JSON.stringify(value, BufferJSON.replacer);
  const decode = value => JSON.parse(value, BufferJSON.reviver);
  let closed = false;
  const stored = read.get('credentials', 'current');
  const state = {
    creds: stored ? decode(stored.value) : initAuthCreds(),
    keys: {
      get(type, ids) {
        const values = {};
        for (const id of ids) {
          const row = read.get(type, id);
          if (!row) continue;
          const value = decode(row.value);
          values[id] = type === 'app-state-sync-key' ? proto.Message.AppStateSyncKeyData.fromObject(value) : value;
        }
        return values;
      },
      set(data) {
        db.exec('BEGIN IMMEDIATE');
        try {
          for (const [type, entries] of Object.entries(data)) {
            for (const [id, value] of Object.entries(entries || {})) {
              if (value == null) remove.run(type, id);
              else write.run(type, id, encode(value));
            }
          }
          db.exec('COMMIT');
        } catch (error) { db.exec('ROLLBACK'); throw error; }
      }
    }
  };
  return {
    state,
    save(update = {}) {
      Object.assign(state.creds, update);
      write.run('credentials', 'current', encode(state.creds));
    },
    reset() {
      db.exec('DELETE FROM auth');
      state.creds = initAuthCreds();
    },
    close() { if (!closed) { closed = true; db.close(); } }
  };
}
