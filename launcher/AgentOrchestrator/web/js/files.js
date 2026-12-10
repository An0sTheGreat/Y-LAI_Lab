// The explorer: the PC's files in Details, List and Thumbnails (the /api/files/* routes, behind Full access and the web app lock).
// The pure helpers below are Node-tested; the explorer's DOM part is still to come (it loads only in a page).

/* ---------- pure ---------- */
// Folders first, then by `key` ('name', 'date', 'type' or 'size'), `dir` 1 up or -1 down; names compare numerically (file2 < file10).
export function sortItems(items, key = 'name', dir = 1) {
  const byName = (a, b) => a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' });
  const cmp = key === 'size' ? (a, b) => (a.size || 0) - (b.size || 0)
    : key === 'date' ? (a, b) => (a.mtime || 0) - (b.mtime || 0)
    : key === 'type' ? (a, b) => String(a.type || '').localeCompare(String(b.type || ''))
    : byName;
  return [...items].sort((a, b) => !!a.dir !== !!b.dir ? (a.dir ? -1 : 1) : cmp(a, b) * dir || byName(a, b));
}

// Keep both: "a.txt" -> the first free "a (n).txt" from n = 2 among `existingNames` (Windows names: case doesn't count).
export function keepBothName(existingNames, name) {
  const taken = new Set(existingNames.map(n => n.toLowerCase()));
  const dot = name.lastIndexOf('.'), base = dot > 0 ? name.slice(0, dot) : name, ext = dot > 0 ? name.slice(dot) : '';
  for (let i = 2; ; i++) { const n = `${base} (${i})${ext}`; if (!taken.has(n.toLowerCase())) return n; }
}

// An upload's chunks: [{offset, length}] of at most `size` bytes each (the PC takes 8 MB a request); an empty file is one empty chunk.
export function chunks(total, size = 8 << 20) {
  const out = [];
  for (let offset = 0; offset < total; offset += size) out.push({ offset, length: Math.min(size, total - offset) });
  return out.length ? out : [{ offset: 0, length: 0 }];
}

// A path's breadcrumbs: the drive, then each folder ("C:\Users\x" -> ["C:", "Users", "x"]).
export const crumbs = path => String(path || '').split(/[\\/]+/).filter(Boolean);
