// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// A text as a QR code (ISO/IEC 18004: byte mode, error correction level L, versions 1 to 25, 1273 bytes at most), for a phone
// to take over from the tractor's screen. qrModules returns the rows of dark (1) and light (0) squares without the light
// margin of four around them, or null when the text is too long.
const QR_MOST_BYTES = 1273;
const QR_CHECK = [7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26];   // check bytes of a block
const QR_BLOCKS = [1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12];
const QR_MASKS = [(r, c) => (r + c) % 2, r => r % 2, (r, c) => c % 3, (r, c) => (r + c) % 3, (r, c) => ((r >> 1) + Math.floor(c / 3)) % 2,
  (r, c) => r * c % 2 + r * c % 3, (r, c) => (r * c % 2 + r * c % 3) % 2, (r, c) => ((r + c) % 2 + r * c % 3) % 2];

// Where the alignment patterns' middles are, along one side.
function qrAlign(version) {
  if (version < 2) return [];
  const n = Math.floor(version / 7) + 2, size = 17 + 4 * version, step = Math.ceil((size - 13) / (2 * n - 2)) * 2, at = [6];
  for (let i = n - 2; i >= 0; i--) at.push(size - 7 - i * step);
  return at;
}
// The bytes that fit in a version, those that check them with them.
function qrRoom(version) {
  let bits = (16 * version + 128) * version + 64;
  if (version >= 2) { const n = Math.floor(version / 7) + 2; bits -= (25 * n - 10) * n - 55; }
  if (version >= 7) bits -= 36;
  return bits >> 3;
}
const qrTimes = (a, b) => { let p = 0; for (let i = 7; i >= 0; i--) { p = (p << 1) ^ ((p >> 7) * 0x11D); p ^= ((b >> i) & 1) * a; } return p; };
// The check bytes (Reed-Solomon over GF(256)) of one block.
function qrCheck(block, count) {
  let gen = [1], root = 1;
  for (let i = 0; i < count; i++) {
    gen = gen.concat(0).map((g, k) => g ^ (k ? qrTimes(gen[k - 1], root) : 0));
    root = qrTimes(root, 2);
  }
  const rest = new Array(count).fill(0);
  for (const byte of block) {
    const f = byte ^ rest.shift(); rest.push(0);
    for (let i = 0; i < count; i++) rest[i] ^= qrTimes(gen[i + 1], f);
  }
  return rest;
}
function qrBytes(data, version) {
  const blocks = QR_BLOCKS[version - 1], check = QR_CHECK[version - 1], all = qrRoom(version), room = all - blocks * check;
  let bits = '0100' + data.length.toString(2).padStart(version < 10 ? 8 : 16, '0');
  for (const b of data) bits += b.toString(2).padStart(8, '0');
  if (bits.length > room * 8) return null;
  bits += '0000'.slice(0, room * 8 - bits.length);
  bits += '0'.repeat((8 - bits.length % 8) % 8);
  const bytes = bits.match(/.{8}/g).map(b => parseInt(b, 2));
  for (let pad = 0xEC; bytes.length < room; pad ^= 0xEC ^ 0x11) bytes.push(pad);
  // The shorter blocks first; then the first byte of each block, the second of each, and so on.
  const long = all % blocks, size = Math.floor(all / blocks) - check, parts = [];
  for (let i = 0, at = 0; i < blocks; i++) { const n = size + (i < blocks - long ? 0 : 1); parts.push(bytes.slice(at, at + n)); at += n; }
  const out = [], checks = parts.map(p => qrCheck(p, check));
  for (let i = 0; i <= size; i++) for (const p of parts) if (i < p.length) out.push(p[i]);
  for (let i = 0; i < check; i++) for (const c of checks) out.push(c[i]);
  return out;
}
function qrModules(text, wantedMask) {
  const data = new TextEncoder().encode(text);
  let version = 1, bytes = null;
  for (; version <= 25 && !(bytes = qrBytes(data, version)); version++);
  if (!bytes) return null;
  const size = 17 + 4 * version, m = Array.from({ length: size }, () => new Array(size).fill(0)), fixed = m.map(r => r.slice());
  const put = (r, c, dark) => { if (r >= 0 && c >= 0 && r < size && c < size) { m[r][c] = dark ? 1 : 0; fixed[r][c] = 1; } };
  for (let i = 0; i < size; i++) { put(6, i, i % 2 === 0); put(i, 6, i % 2 === 0); }
  for (const [r0, c0] of [[3, 3], [3, size - 4], [size - 4, 3]])
    for (let r = -4; r <= 4; r++) for (let c = -4; c <= 4; c++) { const d = Math.max(Math.abs(r), Math.abs(c)); put(r0 + r, c0 + c, d !== 2 && d !== 4); }
  const align = qrAlign(version), last = align.length - 1;
  align.forEach((r0, i) => align.forEach((c0, k) => {
    if ((i === 0 && k === 0) || (i === 0 && k === last) || (i === last && k === 0)) return;   // the corners' own patterns
    for (let r = -2; r <= 2; r++) for (let c = -2; c <= 2; c++) put(r0 + r, c0 + c, Math.max(Math.abs(r), Math.abs(c)) !== 1);
  }));
  const format = mask => {
    const info = 1 << 3 | mask; let rest = info;   // 01: level L
    for (let i = 0; i < 10; i++) rest = (rest << 1) ^ ((rest >> 9) * 0x537);
    const bits = (info << 10 | rest) ^ 0x5412, bit = i => (bits >> i) & 1;
    for (let i = 0; i < 6; i++) put(i, 8, bit(i));
    put(7, 8, bit(6)); put(8, 8, bit(7)); put(8, 7, bit(8));
    for (let i = 9; i < 15; i++) put(8, 14 - i, bit(i));
    for (let i = 0; i < 8; i++) put(8, size - 1 - i, bit(i));
    for (let i = 8; i < 15; i++) put(size - 15 + i, 8, bit(i));
    put(size - 8, 8, 1);
  };
  format(0);
  if (version >= 7) {
    let rest = version;
    for (let i = 0; i < 12; i++) rest = (rest << 1) ^ ((rest >> 11) * 0x1F25);
    const bits = version << 12 | rest;
    for (let i = 0; i < 18; i++) { const a = size - 11 + i % 3, b = Math.floor(i / 3), dark = (bits >> i) & 1; put(b, a, dark); put(a, b, dark); }
  }
  // The bytes, two columns at a time from the right, up and down in turn.
  let at = 0;
  for (let right = size - 1, up = true; right >= 1; right -= 2, up = !up) {
    if (right === 6) right = 5;
    for (let i = 0; i < size; i++) for (const c of [right, right - 1]) {
      const r = up ? size - 1 - i : i;
      if (!fixed[r][c]) { m[r][c] = at < bytes.length * 8 ? (bytes[at >> 3] >> (7 - (at & 7))) & 1 : 0; at++; }
    }
  }
  const masked = mask => { format(mask); return m.map((row, r) => row.map((v, c) => fixed[r][c] ? v : v ^ (QR_MASKS[mask](r, c) === 0 ? 1 : 0))); };
  if (wantedMask !== undefined) return masked(wantedMask);
  let best = null, least = Infinity;
  for (let mask = 0; mask < 8; mask++) { const q = masked(mask), p = qrPenalty(q); if (p < least) { least = p; best = q; } }
  return best;
}
// How hard a pattern is to read, by the standard's four rules: long runs, squares of one colour, what looks like a corner, more dark than light.
function qrPenalty(q) {
  const size = q.length, turned = q.map((_, c) => q.map(row => row[c]));
  let sum = 0, dark = 0;
  for (const row of [...q, ...turned]) {
    const s = row.join('');
    for (const run of s.match(/0{5,}|1{5,}/g) || []) sum += run.length - 2;
    for (let i = 0; i + 11 <= size; i++) { const p = s.substr(i, 11); if (p === '10111010000' || p === '00001011101') sum += 40; }
  }
  for (let r = 0; r < size; r++) for (let c = 0; c < size; c++) {
    dark += q[r][c];
    if (r && c && q[r][c] === q[r - 1][c] && q[r][c] === q[r][c - 1] && q[r][c] === q[r - 1][c - 1]) sum += 3;
  }
  return sum + Math.floor(Math.abs(dark * 20 - size * size * 10) / (size * size)) * 10;
}
// The code on a canvas, black on white whatever the theme, its margin with it; false when the text is too long.
function drawQr(canvas, text) {
  const q = qrModules(text); if (!q) return false;
  const n = q.length + 8, px = Math.max(2, Math.floor(640 / n)), g = canvas.getContext('2d');
  canvas.width = canvas.height = n * px;
  g.fillStyle = '#fff'; g.fillRect(0, 0, canvas.width, canvas.height); g.fillStyle = '#000';
  q.forEach((row, r) => row.forEach((v, c) => { if (v) g.fillRect((c + 4) * px, (r + 4) * px, px, px); }));
  return true;
}
