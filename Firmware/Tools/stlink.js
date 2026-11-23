(() => {
if (window.StLink) return;
const STLINK_IDS = [0x3748, 0x374a, 0x374b, 0x374d, 0x374e, 0x374f, 0x3752, 0x3753, 0x3754, 0x3755, 0x3757];
const LINK_MAGIC = 0x43444C42;
const FLASH_BASE = 0x08000000;

class StLink {
  constructor(dev) { this.dev = dev; this.q = Promise.resolve(); }

  static supported() { return !!(navigator.usb && window.isSecureContext); }

  static async request() {
    const dev = await navigator.usb.requestDevice({ filters: STLINK_IDS.map(p => ({ vendorId: 0x0483, productId: p })) });
    const s = new StLink(dev); await s.open(); return s;
  }

  static async known() {
    const list = (await navigator.usb.getDevices()).filter(d => d.vendorId === 0x0483 && STLINK_IDS.includes(d.productId));
    for (const d of list) { try { const s = new StLink(d); await s.open(); return s; } catch (e) { } }
    return null;
  }

  async open() {
    const d = this.dev;
    if (!d.opened) await d.open();
    if (!d.configuration) await d.selectConfiguration(1);
    const itf = d.configuration.interfaces.find(i => i.alternate.interfaceClass === 0xff) || d.configuration.interfaces[0];
    this.itf = itf.interfaceNumber;
    if (!itf.claimed) await d.claimInterface(this.itf);
    const eps = itf.alternate.endpoints;
    this.epOut = eps.find(e => e.direction === 'out').endpointNumber;
    this.epIn = eps.find(e => e.direction === 'in' && e.endpointNumber === 1)?.endpointNumber || eps.find(e => e.direction === 'in').endpointNumber;
    const v = await this.raw([0xf1], 6);
    const w = (v[0] << 8) | v[1];
    this.version = { stlink: w >> 12, jtag: (w >> 6) & 0x3f };
    if (this.version.stlink === 2 && this.version.jtag < 15) throw new Error('ST-Link yazilimi cok eski (J' + this.version.jtag + '); STM32CubeProgrammer ile guncelleyin');
    const mode = (await this.raw([0xf5], 2))[0];
    if (mode === 0x00) await this.raw([0xf3, 0x07]);
    if (mode === 0x02) await this.raw([0xf2, 0x21]);
    const r = await this.raw([0xf2, 0x30, 0xa3], 2);
    if (r[0] !== 0x80) throw new Error('SWD baglantisi kurulamadi (kart besleniyor mu, SWD kablosu takili mi?)');
    if (this.version.stlink === 2 && this.version.jtag >= 22) await this.raw([0xf2, 0x43, 0x00], 2);
  }

  async close() {
    try { await this.raw([0xf2, 0x21]); } catch (e) { }
    try { await this.dev.close(); } catch (e) { }
  }

  raw(cmd, inLen = 0, outData = null) {
    const run = async () => {
      const b = new Uint8Array(16); b.set(cmd);
      await this.dev.transferOut(this.epOut, b);
      if (outData) await this.dev.transferOut(this.epOut, outData);
      if (!inLen) return null;
      const out = new Uint8Array(inLen); let got = 0;
      while (got < inLen) {
        const r = await this.dev.transferIn(this.epIn, inLen - got);
        if (r.status !== 'ok' || !r.data.byteLength) throw new Error('USB okuma hatasi');
        out.set(new Uint8Array(r.data.buffer, r.data.byteOffset, r.data.byteLength), got); got += r.data.byteLength;
      }
      return out;
    };
    const p = this.q.then(run, run); this.q = p.catch(() => { }); return p;
  }

  async status() {
    const s = await this.raw([0xf2, 0x3e], 12);
    if (s[0] !== 0x80) throw new Error('SWD erisim hatasi (0x' + s[0].toString(16) + ')');
  }

  async read(addr, len) {
    const out = new Uint8Array(len); let off = 0;
    while (off < len) {
      const a = addr + off, n = Math.min(len - off, 1024 - (a & 1023));
      const c = [0xf2, 0x07, a & 255, (a >>> 8) & 255, (a >>> 16) & 255, (a >>> 24) & 255, n & 255, n >> 8];
      out.set(await this.raw(c, n), off); await this.status(); off += n;
    }
    return out;
  }

  async read32(addr, n) {
    const b = await this.read(addr, n * 4);
    return Array.from(new Uint32Array(b.buffer, 0, n));
  }

  async write32(addr, vals) {
    const d = new Uint8Array(new Uint32Array(vals.map(v => v >>> 0)).buffer);
    for (let off = 0; off < d.length;) {
      const a = addr + off, n = Math.min(d.length - off, 1024 - (a & 1023));
      await this.raw([0xf2, 0x08, a & 255, (a >>> 8) & 255, (a >>> 16) & 255, (a >>> 24) & 255, n & 255, n >> 8], 0, d.subarray(off, off + n));
      await this.status(); off += n;
    }
  }

  async linkDir() {
    const w = await this.read32(FLASH_BASE, 256);
    const i = w.findIndex((v, k) => v === LINK_MAGIC && k > 16);
    if (i < 0) throw new Error('kartta bu arayuzu destekleyen yazilim yok (once guncel firmware yuklenmeli)');
    const f = w.slice(i, i + 13);
    return { version: f[1], app: f[2], appSize: f[3], cmd: f[4], cmdSize: f[5], scope: f[6], scopeBuf: f[7], scopeN: f[8],
             gains: f[9], sim: f[10], ui: f[11], uiSize: f[12] };
  }

  async uiHtml(dir) {
    const gz = await this.read(dir.ui, (dir.uiSize + 3) & ~3);
    const s = new Blob([gz.subarray(0, dir.uiSize)]).stream().pipeThrough(new DecompressionStream('gzip'));
    return await new Response(s).text();
  }
}
const FLASH_MAX = 0x100000;
const sleep = ms => new Promise(r => setTimeout(r, ms));

function parseFirmware(f, name) {
  if (!f || !f.length) throw new Error('Dosya boş');
  const ext = ((name || '').match(/\.[^.]*$/) || [''])[0].toLowerCase();
  const segs = [];
  const dv = new DataView(f.buffer, f.byteOffset, f.byteLength);
  let kind;
  if (f.length >= 52 && f[0] === 0x7f && f[1] === 0x45 && f[2] === 0x4c && f[3] === 0x46) {
    kind = 'ELF';
    if (f[4] !== 1 || f[5] !== 1) throw new Error('ELF dosyası 32 bit little-endian değil');
    if (dv.getUint16(18, true) !== 40) throw new Error('ELF dosyası ARM için değil');
    const phoff = dv.getUint32(28, true), phsz = dv.getUint16(42, true), phn = dv.getUint16(44, true);
    for (let i = 0; i < phn; i++) {
      const o = phoff + i * phsz;
      if (o + 32 > f.length) throw new Error('ELF dosyası bozuk');
      const type = dv.getUint32(o, true), off = dv.getUint32(o + 4, true), pa = dv.getUint32(o + 12, true), fsz = dv.getUint32(o + 16, true);
      if (type !== 1 || !fsz) continue;
      if (off + fsz > f.length) throw new Error('ELF dosyası bozuk');
      segs.push([pa, f.subarray(off, off + fsz)]);
    }
  } else if (f[0] === 0x3a || ext === '.hex' || ext === '.ihex') {
    kind = 'HEX';
    let upper = 0, curA = 0, cur = [], n = 0;
    const flush = () => { if (cur.length) segs.push([curA, Uint8Array.from(cur)]); cur = []; };
    for (const raw of new TextDecoder().decode(f).split('\n')) {
      n++;
      const l = raw.trim();
      if (!l) continue;
      if (l[0] !== ':' || l.length < 11 || !(l.length & 1) || /[^0-9a-f]/i.test(l.slice(1))) throw new Error('HEX dosyası bozuk (satır ' + n + ')');
      const b = []; for (let i = 1; i < l.length; i += 2) b.push(parseInt(l.substr(i, 2), 16));
      if (b.length !== b[0] + 5) throw new Error('HEX dosyası bozuk (satır ' + n + ')');
      if (b.reduce((a, x) => a + x, 0) & 255) throw new Error('HEX dosyasında sağlama hatası (satır ' + n + ')');
      const t = b[3], a = (upper + ((b[1] << 8) | b[2])) >>> 0;
      if (t === 0) { if (cur.length && a !== curA + cur.length) flush(); if (!cur.length) curA = a; cur.push(...b.slice(4, 4 + b[0])); }
      else if (t === 1) break;
      else if (t === 2) upper = ((b[4] << 8) | b[5]) << 4;
      else if (t === 4) upper = (((b[4] << 8) | b[5]) << 16) >>> 0;
      else if (t !== 3 && t !== 5) throw new Error('HEX dosyasında bilinmeyen kayıt türü (satır ' + n + ')');
    }
    flush();
  } else if (ext === '.bin') { kind = 'BIN'; segs.push([FLASH_BASE, f]); }
  else throw new Error('Dosya türü tanınmadı: .elf, .hex ya da .bin seçin');
  if (!segs.length) throw new Error('Dosyada yüklenecek veri yok');
  let lo = Infinity, hi = 0;
  for (const [a, d] of segs) { lo = Math.min(lo, a); hi = Math.max(hi, a + d.length); }
  if (lo < FLASH_BASE || hi > FLASH_BASE + FLASH_MAX)
    throw new Error('Dosyada flash dışında bir adres var (0x' + lo.toString(16) + ' - 0x' + hi.toString(16) + ')');
  lo -= lo & 3; hi = (hi + 3) & ~3;
  const data = new Uint8Array(hi - lo).fill(0xff);
  for (const [a, d] of segs) data.set(d, a - lo);
  if (lo === FLASH_BASE) {
    if (data.length < 8) throw new Error('Dosya çok kısa');
    const w = new DataView(data.buffer), sp = w.getUint32(0, true), pc = w.getUint32(4, true), pa = pc & ~1;
    const spOk = (sp >= 0x20000000 && sp <= 0x20020000) || (sp >= 0x10000000 && sp <= 0x10010000);
    if (!spOk || !(pc & 1) || pa < FLASH_BASE || pa >= hi) throw new Error('Bu dosya geçerli bir STM32F4 programı gibi görünmüyor (vektör tablosu uymuyor)');
  }
  return { base: lo, data, kind };
}

const SECTOR = [0, 0x4000, 0x8000, 0xc000, 0x10000, 0x20000, 0x40000, 0x60000, 0x80000, 0xa0000, 0xc0000, 0xe0000, 0x100000];
const FL = 0x40023c00, KEYR = FL + 4, SR = FL + 0x0c, CR = FL + 0x10, OPTCR = FL + 0x14;
const DHCSR = 0xe000edf0, DEMCR = 0xe000edfc, AIRCR = 0xe000ed0c;

StLink.prototype.r32 = async function (a) { return (await this.read32(a, 1))[0] >>> 0; };

StLink.prototype.flashWait = async function (ms, what) {
  const until = performance.now() + ms;
  for (;;) {
    const sr = await this.r32(SR);
    if (sr & 0xf2) throw new Error(what + ': flash hatası (SR=0x' + sr.toString(16) + ')');
    if (!(sr & 0x10000)) return;
    if (performance.now() > until) throw new Error(what + ': zaman aşımı');
    await sleep(2);
  }
};

StLink.prototype.sysReset = async function () { try { await this.write32(AIRCR, [0x05fa0004]); } catch (e) { } await sleep(30); };

StLink.prototype.flashPrep = async function (report) {
  report(0, 'Kart tanınıyor...');
  const id = (await this.r32(0xe0042000)) & 0xfff;
  if (id !== 0x413) throw new Error('Bu kart desteklenmiyor (aygıt kimliği 0x' + id.toString(16) + '; STM32F405/407 bekleniyor)');
  let kb = (await this.r32(0x1fff7a20)) >>> 16;
  if (!kb || kb > 1024) kb = 1024;
  report(0, 'İşlemci durduruluyor...');
  await this.write32(DHCSR, [0xa05f0003]);
  await this.write32(DEMCR, [1]);
  await this.sysReset();
  let halted = false;
  for (let i = 0; i < 50 && !halted; i++) {
    try { halted = !!((await this.r32(DHCSR)) & 0x20000); } catch (e) { }
    if (!halted) await sleep(10);
  }
  if (!halted) throw new Error('İşlemci durdurulamadı');
  await this.write32(0xe0042008, [(await this.r32(0xe0042008)) | 0x1800]);
  const opt = await this.r32(OPTCR);
  if (((opt >>> 8) & 255) !== 0xaa) throw new Error('Kartta okuma koruması (RDP) açık; önce STM32CubeProgrammer ile kaldırılmalı');
  return { kb, opt };
};

StLink.prototype.flashUnlock = async function () {
  if ((await this.r32(CR)) & 0x80000000) { await this.write32(KEYR, [0x45670123]); await this.write32(KEYR, [0xcdef89ab]); }
  if ((await this.r32(CR)) & 0x80000000) throw new Error('Flash kilidi açılamadı');
};

StLink.prototype.runAfterReset = async function () {
  await this.write32(DEMCR, [0]);
  await this.write32(DHCSR, [0xa05f0001]);
  await this.sysReset();
  try { await this.write32(DHCSR, [0xa05f0000]); } catch (e) { }
};

StLink.prototype.erase = async function (report) {
  const { kb, opt } = await this.flashPrep(report);
  const n = kb >= 1024 ? 12 : kb >= 512 ? 8 : 6;
  for (let s = 0; s < n; s++) if (!(opt & (1 << (16 + s)))) throw new Error('Flash sektör ' + s + ' yazmaya karşı korumalı');
  await this.flashUnlock();
  try {
    await this.flashWait(2000, 'Hazırlık');
    await this.write32(SR, [0xf3]);
    report(5, 'Bütün flash siliniyor (' + kb + ' kB, yaklaşık 10 saniye)...');
    await this.write32(CR, [0x204]);
    await this.write32(CR, [0x10204]);
    const t0 = performance.now();
    for (;;) {
      const sr = await this.r32(SR);
      if (sr & 0xf2) throw new Error('Silme: flash hatası (SR=0x' + sr.toString(16) + ')');
      if (!(sr & 0x10000)) break;
      const el = performance.now() - t0;
      if (el > 40000) throw new Error('Silme: zaman aşımı');
      report(5 + Math.min(65, Math.floor(el / 200)), 'Bütün flash siliniyor (' + kb + ' kB)...');
      await sleep(100);
    }
  } finally {
    try { await this.write32(CR, [0]); await this.write32(CR, [0x80000000]); } catch (e) { }
  }
  const total = kb * 1024;
  for (let v = 0; v < total;) {
    const k = Math.min(total - v, 4096), got = await this.read(FLASH_BASE + v, k);
    const bad = got.findIndex(x => x !== 0xff);
    if (bad >= 0) throw new Error('Silme doğrulanamadı: 0x' + (FLASH_BASE + v + bad).toString(16) + ' adresi boş değil');
    v += k;
    report(70 + Math.floor(28 * v / total), 'Boş olduğu doğrulanıyor...');
  }
  await this.runAfterReset();
  report(100, 'Yazılım silindi: ' + kb + ' kB flash boş, doğrulandı');
};

StLink.prototype.flash = async function (img, report) {
  const { kb, opt } = await this.flashPrep(report);
  const end = img.base + img.data.length;
  if (end > FLASH_BASE + kb * 1024) throw new Error("Dosya bu kartın flash'ına sığmıyor (" + kb + ' kB)');
  let s0 = -1, s1 = -1;
  for (let s = 0; s < 12; s++) if (FLASH_BASE + SECTOR[s] < end && FLASH_BASE + SECTOR[s + 1] > img.base) { if (s0 < 0) s0 = s; s1 = s; }
  for (let s = s0; s <= s1; s++) if (!(opt & (1 << (16 + s)))) throw new Error('Flash sektör ' + s + ' yazmaya karşı korumalı');

  await this.flashUnlock();
  try {
    await this.flashWait(2000, 'Hazırlık');
    await this.write32(SR, [0xf3]);
    for (let s = s0; s <= s1; s++) {
      report(5 + Math.floor(35 * (s - s0) / (s1 - s0 + 1)), 'Siliniyor: sektör ' + s + ' (' + (s1 - s0 + 1) + ' sektör)');
      await this.write32(CR, [0x202 | (s << 3)]);
      await this.write32(CR, [0x10202 | (s << 3)]);
      await this.flashWait(8000, 'Sektör ' + s + ' silme');
    }
    await this.write32(CR, [0x201]);
    const d = img.data, total = d.length, words = new Uint32Array(d.buffer, d.byteOffset, total >> 2);
    for (let done = 0; done < total;) {
      const a = img.base + done, n = Math.min(total - done, 1024 - (a & 1023));
      if (d.subarray(done, done + n).some(x => x !== 0xff)) {
        await this.write32(a, Array.from(words.subarray(done >> 2, (done + n) >> 2)));
        await this.flashWait(1000, 'Yazma 0x' + a.toString(16));
      }
      done += n;
      report(40 + Math.floor(40 * done / total), 'Yazılıyor: ' + (done >> 10) + ' / ' + (total >> 10) + ' kB');
    }
  } finally {
    try { await this.write32(CR, [0]); await this.write32(CR, [0x80000000]); } catch (e) { }
  }
  for (let v = 0; v < img.data.length;) {
    const n = Math.min(img.data.length - v, 4096), got = await this.read(img.base + v, n);
    for (let k = 0; k < n; k++) if (got[k] !== img.data[v + k])
      throw new Error('Doğrulama hatası: 0x' + (img.base + v + k).toString(16) + ' adresinde yazılan veri tutmuyor');
    v += n;
    report(80 + Math.floor(18 * v / img.data.length), 'Doğrulanıyor...');
  }
  report(99, 'Kart yeniden başlatılıyor...');
  await this.runAfterReset();
  report(100, 'Yükleme tamam: ' + img.kind + ', ' + Math.ceil(img.data.length / 1024) + ' kB, doğrulandı');
};

window.StLink = StLink;
window.parseFirmware = parseFirmware;
})();
