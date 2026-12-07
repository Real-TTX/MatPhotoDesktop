// Renders the ThixPhoto logo (branding/*.svg) into every file the apps need, with resvg – no browser (a headless Edge with a fresh profile
// counts as a failed sign-in of the Windows account).
//
//   cd tools && npm install && node logo.js && node render-icons.js
//
// Detail levels (see branding/README.md):
//   16-32 px   logo-small.svg     (a flat iris on the accent)
//   48+ px     logo-icon.svg      (the shaded iris on the evening tile)
//   tray       logo-tray.svg      (one colour; macOS template image)
//   cloud      logo-cloud.svg     (full-bleed tile with a cloud badge: home screen icons, maskable)
//   ios        logo-ios.svg       (full bleed without corners: the iOS app, 1024 px without alpha)
//   maskable   logo-maskable.svg  (full bleed, the mark in the safe circle: MatPhoto's PWA)
// Output:
//   branding/png/*                         every size as PNG (the macOS packaging script builds the .icns from them; MatMobile takes
//                                          thixphoto-ios-1024.png as its AppIcon.png)
//   src/ThixPhoto/Assets/thixphoto.ico     Windows program and window icon (16-256)
//   src/ThixPhoto/Assets/*.png             window logo, tray icons
'use strict';

const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const { Resvg } = require('@resvg/resvg-js');

const root = path.resolve(__dirname, '..');
const branding = path.join(root, 'branding');
const pngDir = path.join(branding, 'png');
const appAssets = path.join(root, 'src', 'ThixPhoto', 'Assets');
const fonts = { loadSystemFonts: true, defaultFontFamily: 'Segoe UI' };

const svg = (name) => fs.readFileSync(path.join(branding, name), 'utf8');
const n3 = (value) => Math.round(value * 1000) / 1000;

// An SVG of the 256 grid drawn at a size, optionally scaled inside the canvas (macOS icons keep a margin around the tile).
function render(source, size, scale = 1) {
  const inner = source.replace(/^[\s\S]*?<svg[^>]*>/, '').replace(/<\/svg>\s*$/, '');
  const offset = n3(128 - 128 * scale);
  const wrapped = `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 256 256">` +
    `<g transform="translate(${offset} ${offset}) scale(${scale})">${inner}</g></svg>`;
  return new Resvg(wrapped, { fitTo: { mode: 'width', value: size }, font: fonts }).render();
}

const png = (source, size, scale = 1) => render(source, size, scale).asPng();

// A PNG without alpha (an iOS app icon must have none): the pixels of an opaque picture as RGB.
function opaquePng(image) {
  const { width, height } = image;
  const rgba = image.pixels;
  const raw = Buffer.alloc((width * 3 + 1) * height);
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      rgba.copy(raw, y * (width * 3 + 1) + 1 + x * 3, (y * width + x) * 4, (y * width + x) * 4 + 3);
    }
  }

  const chunk = (type, data) => {
    const length = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    const body = Buffer.concat([Buffer.from(type, 'ascii'), data]);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(zlib.crc32(body) >>> 0);
    return Buffer.concat([length, body, crc]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header.writeUInt8(8, 8);
  header.writeUInt8(2, 9);
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), chunk('IHDR', header),
    chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
}

// ICO with PNG entries (Windows Vista and later).
function ico(images) {
  const header = Buffer.alloc(6 + 16 * images.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(images.length, 4);
  let offset = header.length;
  images.forEach(({ size, bytes }, i) => {
    const at = 6 + 16 * i;
    header.writeUInt8(size >= 256 ? 0 : size, at);
    header.writeUInt8(size >= 256 ? 0 : size, at + 1);
    header.writeUInt8(0, at + 2);
    header.writeUInt8(0, at + 3);
    header.writeUInt16LE(1, at + 4);
    header.writeUInt16LE(32, at + 6);
    header.writeUInt32LE(bytes.length, at + 8);
    header.writeUInt32LE(offset, at + 12);
    offset += bytes.length;
  });
  return Buffer.concat([header, ...images.map((image) => image.bytes)]);
}

for (const dir of [pngDir, appAssets]) fs.mkdirSync(dir, { recursive: true });
const small = svg('logo-small.svg');
const icon = svg('logo-icon.svg');
const tray = svg('logo-tray.svg');
const forSize = (size) => (size <= 32 ? small : icon);

// App icon in every size.
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024];
const bySize = {};
for (const size of sizes) {
  bySize[size] = png(forSize(size), size);
  fs.writeFileSync(path.join(pngDir, `thixphoto-${size}.png`), bySize[size]);
}

// macOS app icon: the tile keeps Apple's margin (824 of 1024).
for (const size of [16, 32, 64, 128, 256, 512, 1024]) {
  fs.writeFileSync(path.join(pngDir, `thixphoto-mac-${size}.png`), png(forSize(size), size, 0.92));
}

// Windows program icon.
const icoSizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
fs.writeFileSync(path.join(appAssets, 'thixphoto.ico'), ico(icoSizes.map((size) => ({ size, bytes: bySize[size] }))));
fs.writeFileSync(path.join(appAssets, 'logo-256.png'), bySize[256]);
fs.writeFileSync(path.join(appAssets, 'logo-64.png'), bySize[64]);

// Tray: Windows uses the small colour icon (light and dark task bars), macOS the template glyph (22 pt menu bar).
fs.writeFileSync(path.join(appAssets, 'tray-windows.ico'), ico([16, 20, 24, 32].map((size) => ({ size, bytes: bySize[size] }))));
fs.writeFileSync(path.join(appAssets, 'tray-macos.png'), png(tray, 44, 0.82));
fs.writeFileSync(path.join(pngDir, 'thixphoto-tray-44.png'), png(tray, 44, 0.82));

// The full-bleed tile with the cloud (home screen icons, maskable).
for (const size of [180, 192, 512]) {
  fs.writeFileSync(path.join(pngDir, `thixphoto-cloud-${size}.png`), png(svg('logo-cloud.svg'), size));
}

// The iOS app icon (no alpha) and the maskable PWA icon of the family.
fs.writeFileSync(path.join(pngDir, 'thixphoto-ios-1024.png'), opaquePng(render(svg('logo-ios.svg'), 1024)));
fs.writeFileSync(path.join(pngDir, 'thixphoto-maskable-512.png'), png(svg('logo-maskable.svg'), 512));

// The full logo with the word mark.
fs.writeFileSync(path.join(pngDir, 'thixphoto-full.png'), new Resvg(svg('logo-full.svg'), { font: fonts }).render().asPng());

console.log('Icons written to', pngDir, appAssets);
