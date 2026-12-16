// File System Access API wrapper (Chromium). Handles stay here; .NET only sees ids and relative paths.
const roots = new Map();
let nextId = 1;

export function isSupported() {
  return typeof window.showDirectoryPicker === 'function';
}

export async function pickFolder() {
  let handle;
  try {
    handle = await window.showDirectoryPicker({ mode: 'readwrite' });
  } catch (e) {
    if (e && e.name === 'AbortError') return null;
    throw e;
  }
  const id = 'fsa' + nextId++;
  roots.set(id, handle);
  return { id, name: handle.name };
}

async function dirOf(id, path, create) {
  const root = roots.get(id);
  if (!root) throw new Error('Unknown folder');
  const parts = path.split('/');
  const file = parts.pop();
  let dir = root;
  for (const p of parts) dir = await dir.getDirectoryHandle(p, { create });
  return { dir, file };
}

export async function list(id) {
  const out = [];
  async function walk(dir, prefix) {
    for await (const [name, h] of dir.entries()) {
      if (h.kind === 'directory') {
        if (name.startsWith('.') || name === 'node_modules' || name === 'vendor') continue;
        await walk(h, prefix + name + '/');
      } else if (name.endsWith('.json') || name.endsWith('.json.scriban')) {
        const f = await h.getFile();
        out.push({ path: prefix + name, size: f.size, lastModified: f.lastModified });
      }
    }
  }
  await walk(roots.get(id), '');
  return out;
}

export async function read(id, path) {
  const { dir, file } = await dirOf(id, path, false);
  const f = await (await dir.getFileHandle(file)).getFile();
  return new Uint8Array(await f.arrayBuffer());
}

export async function lastModified(id, path) {
  const { dir, file } = await dirOf(id, path, false);
  return (await (await dir.getFileHandle(file)).getFile()).lastModified;
}

// status values match WriteStatus: Ok, Conflict, Exists, NotFound, Failed
export async function write(id, path, bytes, expected) {
  try {
    const { dir, file } = await dirOf(id, path, false);
    let handle;
    try { handle = await dir.getFileHandle(file); } catch { return { status: 'NotFound', lastModified: 0 }; }
    const current = (await handle.getFile()).lastModified;
    if (expected != null && expected !== current) return { status: 'Conflict', lastModified: current, message: 'Changed on disk.' };
    const w = await handle.createWritable(); // writes to a swap file, replaced on close
    await w.write(bytes);
    await w.close();
    return { status: 'Ok', lastModified: (await handle.getFile()).lastModified };
  } catch (e) {
    return { status: 'Failed', lastModified: 0, message: String(e && e.message || e) };
  }
}

export async function create(id, path, bytes) {
  try {
    const { dir, file } = await dirOf(id, path, true);
    try { await dir.getFileHandle(file); return { status: 'Exists', lastModified: 0 }; } catch { /* not there: good */ }
    const handle = await dir.getFileHandle(file, { create: true });
    const w = await handle.createWritable();
    await w.write(bytes);
    await w.close();
    return { status: 'Ok', lastModified: (await handle.getFile()).lastModified };
  } catch (e) {
    return { status: 'Failed', lastModified: 0, message: String(e && e.message || e) };
  }
}

// The last browser folder: the handle is kept in IndexedDB; the browser may ask for permission again on a new visit.
function openDb() {
  return new Promise((resolve, reject) => {
    const r = indexedDB.open('msp-config-editor', 1);
    r.onupgradeneeded = () => r.result.createObjectStore('kv');
    r.onsuccess = () => resolve(r.result);
    r.onerror = () => reject(r.error);
  });
}
async function kv(mode, fn) {
  const db = await openDb();
  return new Promise((resolve, reject) => {
    const t = db.transaction('kv', mode);
    const req = fn(t.objectStore('kv'));
    t.oncomplete = () => resolve(req.result);
    t.onerror = () => reject(t.error);
  });
}

export async function rememberFolder(id) {
  const h = roots.get(id);
  if (h) await kv('readwrite', st => st.put(h, 'lastFolder'));
}

export async function forgetFolder() {
  await kv('readwrite', st => st.delete('lastFolder'));
}

// null when there is none; granted tells whether it can be used without a click
export async function recallFolder() {
  let h;
  try { h = await kv('readonly', st => st.get('lastFolder')); } catch { return null; }
  if (!h) return null;
  const granted = (await h.queryPermission({ mode: 'readwrite' })) === 'granted';
  const id = 'fsa' + nextId++;
  roots.set(id, h);
  return { id, name: h.name, granted };
}

// needs a user click
export async function grant(id) {
  const h = roots.get(id);
  return !!h && (await h.requestPermission({ mode: 'readwrite' })) === 'granted';
}
