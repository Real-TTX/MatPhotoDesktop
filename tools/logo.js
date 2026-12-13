// Writes the SVGs of the MatPhoto logo (branding/*.svg) – the one mark of the photo family: MatPhoto, MatPhoto (its docs/logo, a port of
// this file in its scripts/logo.js) and the MatPhoto iOS app (MatPhotoMobile's AppIcon.png is branding/png/matphoto-ios-1024.png). The geometry is
// computed, so every detail level shows the same aperture.
//
//   cd tools && npm install && node logo.js && node render-icons.js
//
// The mark: the iris of a lens – six curved blades round a hexagonal opening, each shaded from the blade above it, the cuts and the opening
// dark like the look into a lens, a glint on the glass, a fine ring – on a tile that runs from a warm evening orange to the orchid of the
// accent (#B81F8A, the colour MatPhoto wears as well). The small sizes and the tray take a flat iris in one colour.
'use strict';

const fs = require('fs');
const path = require('path');

const branding = path.resolve(__dirname, '..', 'branding');
const accent = '#B81F8A';
const warm = '#FF9A4D';
const deep = '#7A1460';
const ink = '#111827';

const n = (value) => Math.round(value * 10) / 10;
const pt = (p) => `${n(p[0])} ${n(p[1])}`;
const rad = (deg) => deg * Math.PI / 180;

// Six blades round a hexagonal opening of radius r in a disk of radius R. Corner k of the hexagon starts cut k, which leaves along the edge
// that ends in that corner and bends by `bend` degrees on its way to the rim. Blade k lies between cut k and cut k + 1.
function iris(cx, cy, R, r, bend) {
  const corners = [];
  for (let k = 0; k < 6; k++) {
    const a = rad(-90 + 60 * k);
    corners.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]);
  }

  const cuts = corners.map((c, k) => {
    const p = corners[(k + 5) % 6];
    let dx = c[0] - p[0];
    let dy = c[1] - p[1];
    const length = Math.hypot(dx, dy);
    dx /= length;
    dy /= length;
    // c + t·d on the rim: |c - centre + t·d| = R
    const ox = c[0] - cx;
    const oy = c[1] - cy;
    const b = ox * dx + oy * dy;
    const t = -b + Math.sqrt(b * b - (ox * ox + oy * oy - R * R));
    const hit = Math.atan2(c[1] + t * dy - cy, c[0] + t * dx - cx) + rad(bend);
    const end = [cx + R * Math.cos(hit), cy + R * Math.sin(hit)];
    const ctrl = [c[0] + dx * t * 0.5, c[1] + dy * t * 0.5];
    return { start: c, ctrl, end, mid: [(c[0] + 2 * ctrl[0] + end[0]) / 4, (c[1] + 2 * ctrl[1] + end[1]) / 4] };
  });
  const cutPath = cuts.map((cut) => `M${pt(cut.start)}Q${pt(cut.ctrl)} ${pt(cut.end)}`).join('');
  const blades = corners.map((c, k) => {
    const next = cuts[(k + 1) % 6];
    const own = cuts[k];
    return `M${pt(c)}L${pt(corners[(k + 1) % 6])}Q${pt(next.ctrl)} ${pt(next.end)}A${R} ${R} 0 0 0 ${pt(own.end)}Q${pt(own.ctrl)} ${pt(c)}Z`;
  });
  return { cuts, cutPath, blades, hexagon: corners.map(pt).join(' ') };
}

// The full mark (48 px and larger) on the 256 grid, centred at 128/128: the ring, a disk darkening towards the middle under the blades (the cuts
// read as lines into the lens, the opening as its glass), the shaded blades with a soft shadow, the glint. `id` keeps the ids of a file apart.
function mark(id) {
  const g = iris(128, 128, 82, 27, 14);
  const r = 27;
  const gradients = g.blades.map((_, k) => {
    const from = g.cuts[k].mid;
    const to = g.cuts[(k + 1) % 6].mid;
    return `<linearGradient id="${id}b${k}" gradientUnits="userSpaceOnUse" x1="${n(from[0])}" y1="${n(from[1])}" x2="${n(to[0])}" y2="${n(to[1])}">` +
      `<stop offset="0" stop-color="#F4CFE6"/><stop offset="0.65" stop-color="#FFFFFF"/></linearGradient>`;
  }).join('');
  const blades = g.blades.map((d, k) => `<path d="${d}" fill="url(#${id}b${k})"/>`).join('');
  const gx = n(128 - r * 0.32);
  const gy = n(128 - r * 0.34);
  return {
    defs: gradients +
      `<mask id="${id}cuts" maskUnits="userSpaceOnUse" x="0" y="0" width="256" height="256"><rect x="0" y="0" width="256" height="256" fill="#FFFFFF"/>` +
      `<path d="${g.cutPath}" fill="none" stroke="#000000" stroke-width="5" stroke-linecap="butt"/></mask>` +
      `<filter id="${id}shadow" x="-25%" y="-25%" width="150%" height="150%"><feDropShadow dx="0" dy="6" stdDeviation="7" flood-color="${deep}" flood-opacity="0.4"/></filter>` +
      `<radialGradient id="${id}depth" cx="0.5" cy="0.5" r="0.5"><stop offset="0" stop-color="#2A0E30"/><stop offset="0.4" stop-color="#4A1450"/><stop offset="1" stop-color="#9A1A74"/></radialGradient>`,
    body: `<circle cx="128" cy="128" r="95" fill="none" stroke="#FFFFFF" stroke-opacity="0.3" stroke-width="5"/>` +
      `<g filter="url(#${id}shadow)"><circle cx="128" cy="128" r="82" fill="url(#${id}depth)"/><g mask="url(#${id}cuts)">${blades}</g></g>` +
      `<ellipse cx="${gx}" cy="${gy}" rx="${n(r * 0.3)}" ry="${n(r * 0.17)}" transform="rotate(-35 ${gx} ${gy})" fill="#FFFFFF" fill-opacity="0.85"/>`,
  };
}

// The iris in one colour (16-32 px, the tray): a disk with the opening and the cuts taken out.
function flatIris(id, R, r, cutWidth, colour) {
  const g = iris(128, 128, R, r, 14);
  return {
    defs: `<mask id="${id}" maskUnits="userSpaceOnUse" x="0" y="0" width="256" height="256">` +
      `<circle cx="128" cy="128" r="${R}" fill="#FFFFFF"/><polygon points="${g.hexagon}" fill="#000000"/>` +
      `<path d="${g.cutPath}" fill="none" stroke="#000000" stroke-width="${cutWidth}" stroke-linecap="butt"/></mask>`,
    body: `<circle cx="128" cy="128" r="${R}" fill="${colour}" mask="url(#${id})"/>`,
  };
}

const gradient = (id) =>
  `<linearGradient id="${id}" x1="0" y1="0" x2="0.55" y2="1"><stop offset="0" stop-color="${warm}"/><stop offset="1" stop-color="${accent}"/></linearGradient>`;

// The mark scaled by `scale` round the point it lands on (the cloud tile, the maskable icon).
const placed = (body, scale, cx = 128, cy = 128) => `<g transform="translate(${n(cx - 128 * scale)} ${n(cy - 128 * scale)}) scale(${scale})">${body}</g>`;

function write(name, text) {
  fs.writeFileSync(path.join(branding, name), text.trim() + '\n');
  console.log('wrote', path.join('branding', name));
}

fs.mkdirSync(branding, { recursive: true });

// Full detail, 48 px and larger: the tile with Apple's rounding and the mark.
{
  const m = mark('m');
  write('logo-icon.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- The app icon of the photo family (MatPhoto, MatPhoto, MatPhoto iOS), full detail (48 px and larger): the iris of a lens on a tile from evening orange to orchid. Generated by tools/logo.js. -->
  <defs>${gradient('tile')}${m.defs}</defs>
  <rect x="16" y="16" width="224" height="224" rx="52" fill="url(#tile)"/>
  ${m.body}
</svg>`);
}

// Reduced, 16 to 32 px: a full-bleed tile in one colour, a larger flat iris with wider cuts.
{
  const m = flatIris('iris', 100, 36, 14, '#FFFFFF');
  write('logo-small.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 256 256">
  <!-- The favicon / small icon of the photo family (16-32 px): full-bleed tile in the accent, the iris flat and larger with wider cuts. Generated by tools/logo.js. -->
  <defs>${m.defs}</defs>
  <rect x="0" y="0" width="256" height="256" rx="60" fill="${accent}"/>
  ${m.body}
</svg>`);
}

// The tray / menu bar glyph: one colour (black + alpha: macOS colours a template image), no tile.
{
  const m = flatIris('iris', 118, 42, 17, '#000000');
  write('logo-tray.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 256 256">
  <!-- The tray / menu bar glyph of the photo family: the iris alone in one colour (a template image on macOS). Generated by tools/logo.js. -->
  <defs>${m.defs}</defs>
  ${m.body}
</svg>`);
}

// Full bleed without corners: the iOS app icon (1024 px without alpha; the system rounds it).
{
  const m = mark('m');
  write('logo-ios.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- The app icon of the photo family full bleed, without corners: the iOS app (MatPhotoMobile's AppIcon.png, 1024 px without alpha). Generated by tools/logo.js. -->
  <defs>${gradient('tile')}${m.defs}</defs>
  <rect x="0" y="0" width="256" height="256" fill="url(#tile)"/>
  ${m.body}
</svg>`);
}

// Maskable (PWA, Android): full bleed, the mark inside the safe circle of 80 %.
{
  const m = mark('m');
  write('logo-maskable.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- The app icon of the photo family as a maskable icon: full bleed, the mark inside the safe circle of 80 % (MatPhoto's PWA). Generated by tools/logo.js. -->
  <defs>${gradient('tile')}${m.defs}</defs>
  <rect x="0" y="0" width="256" height="256" fill="url(#tile)"/>
  ${placed(m.body, 0.9)}
</svg>`);
}

// The cloud tile (home screens, MatCloud; maskable: the important part stays inside the centre circle of 80 %).
{
  const m = mark('m');
  write('logo-cloud.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- The cloud tile of MatPhoto: the iris with a cloud badge at the bottom right, full bleed (maskable). Generated by tools/logo.js. -->
  <defs>${gradient('tile')}${m.defs}</defs>
  <rect x="0" y="0" width="256" height="256" fill="url(#tile)"/>
  ${placed(m.body, 0.72, 122, 120)}
  <path d="M150 204h44a22 22 0 0 0 2-43.9 30 30 0 0 0-57.6 6.6A19 19 0 0 0 150 204z" fill="${deep}" stroke="#FFFFFF" stroke-width="8" stroke-linejoin="round"/>
</svg>`);
}

// The full logo: the icon and the word mark "Thix" (ink) "Photo" (accent), semibold (plain Segoe UI first: resvg draws a variable font only in its regular weight).
{
  const m = mark('m');
  write('logo-full.svg', `
<svg xmlns="http://www.w3.org/2000/svg" width="760" height="200" viewBox="0 0 760 200">
  <!-- MatPhoto full logo: the app icon and the word mark ("Thix" ink, "Photo" orchid). For the README, headers and the About page. Generated by tools/logo.js. -->
  <defs>${gradient('tile')}${m.defs}</defs>
  <g transform="scale(0.78125)">
    <rect x="16" y="16" width="224" height="224" rx="52" fill="url(#tile)"/>
    ${m.body}
  </g>
  <text x="228" y="134" font-family="'SF Pro Display', 'Segoe UI', 'Segoe UI Variable Display', Inter, 'Helvetica Neue', Arial, sans-serif" font-size="104" font-weight="600" letter-spacing="-2">
    <tspan fill="${ink}">Thix</tspan><tspan fill="${accent}">Photo</tspan>
  </text>
</svg>`);
}
