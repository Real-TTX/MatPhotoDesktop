#!/usr/bin/env node
// Writes the places of MatPhoto Desktop (src/MatPhoto.Core/Resources/Geo) from the dumps of GeoNames (https://download.geonames.org/export/dump/, CC BY 4.0),
// byte for byte what MatPhoto's scripts/geonames-de.js + scripts/geonames.js write (both apps name an import's albums after the same towns – change both together):
//   cities15000.txt (cities15000.zip unpacked), admin1CodesASCII.txt, countryInfo.txt, alternateNamesV2.txt (alternateNamesV2.zip unpacked, ~800 MB: read
//   line by line) in one folder or in folders right below it.
//   node tools/geonames.js <folder with the dumps>
// cities.tsv.gz: name, latitude, longitude, country code, region, German name, German region (one town per line); countries.tsv: code, name, German name. A
// German name is empty where it is the name itself, the name with a word in brackets that only tells it apart ("Naples (Florida)"), or GeoNames knows none.
// The parts of a town (PPLX, e.g. "Mitte" of Berlin) are left out: a photo in Berlin is in Berlin; so is a record GeoNames marked as the twin of another.
// The German names are those of alternateNamesV2 with the language "de": never a colloquial or historic one or one that ended; the preferred name first, a
// preferred short name ("Deutschland") before a long one ("Bundesrepublik Deutschland"), a short name that is not preferred ("USA") last.
const fs = require('fs');
const path = require('path');
const readline = require('readline');
const zlib = require('zlib');

const source = process.argv[2];
if (!source) {
  console.error('usage: node tools/geonames.js <folder with cities15000.txt, admin1CodesASCII.txt, countryInfo.txt, alternateNamesV2.txt>');
  process.exit(64);
}

const target = path.join(__dirname, '..', 'src', 'MatPhoto.Core', 'Resources', 'Geo');
const find = file => {
  const candidates = [path.join(source, file), ...fs.readdirSync(source, { withFileTypes: true }).filter(e => e.isDirectory()).map(e => path.join(source, e.name, file))];
  const found = candidates.find(f => fs.existsSync(f));
  if (!found) { console.error(`${file} is not in ${source}`); process.exit(66); }
  return found;
};
const lines = file => fs.readFileSync(find(file), 'utf8').split('\n').map(l => l.replace(/\r$/, '')).filter(l => l.length > 0);
const clean = text => (text || '').replace(/[\t\r\n]/g, ' ').trim();

// what each geonameid is, so only the German names that are needed are kept (an id is one kind: town, region, country – the last one wins, as MatPhoto's)
const kind = new Map();
const cities = lines('cities15000.txt').map(l => l.split('\t'));
const admin1 = lines('admin1CodesASCII.txt').map(l => l.split('\t'));
const countryInfo = lines('countryInfo.txt').filter(l => !l.startsWith('#')).map(l => l.split('\t'));
for (const p of cities) if (p[0]) kind.set(p[0].trim(), 'town');
for (const p of admin1) if (p[3]) kind.set(p[3].trim(), 'region');
for (const p of countryInfo) if (p[16]) kind.set(p[16].trim(), 'country');

const best = new Map(); // geonameid -> { name, score }
const names = readline.createInterface({ input: fs.createReadStream(find('alternateNamesV2.txt'), 'utf8'), crlfDelay: Infinity });
names.on('line', line => {
  // alternateNameId, geonameid, isolanguage, alternate name, isPreferredName, isShortName, isColloquial, isHistoric, from, to
  const p = line.split('\t');
  if (p[2] !== 'de' || !kind.has(p[1])) return;
  const [preferred, short, colloquial, historic, to] = [p[4], p[5], p[6], p[7], p[9]];
  if (colloquial === '1' || historic === '1' || (to && to.trim())) return;
  const name = clean(p[3]);
  if (!name) return;
  const score = (preferred === '1' ? 2 : 0) + (short === '1' ? (preferred === '1' ? 1 : -1) : 0);
  const now = best.get(p[1]);
  if (!now || score > now.score) best.set(p[1], { name, score });
});
names.on('close', () => {
  const germanOf = (of, id, name) => {
    const found = best.get((id || '').trim());
    const de = found && kind.get((id || '').trim()) === of ? found.name : '';
    return de === name || (de.startsWith(name + ' (') && de.endsWith(')')) ? '' : de;
  };

  const regions = {};
  for (const p of admin1) {
    const name = clean(p[1]);
    regions[p[0]] = { name, de: germanOf('region', p[3], name) };
  }

  const countries = countryInfo.map(p => { const name = clean(p[4]); return [p[0], name, germanOf('country', p[16], name)].join('\t'); }).sort();
  const towns = [];
  let townsDe = 0;
  for (const p of cities) {
    if (p[7] === 'PPLX') continue;
    const name = clean(p[1]);
    if (/DUPLICATE OF|:\/\//i.test(name)) continue; // "Redford DUPLICATE OF https://…"
    const region = regions[p[8] + '.' + p[10]] || { name: '', de: '' };
    const de = germanOf('town', p[0], name);
    if (de) townsDe++;
    towns.push([name, (+p[4]).toFixed(4), (+p[5]).toFixed(4), p[8], region.name, de, region.de].join('\t'));
  }

  fs.mkdirSync(target, { recursive: true });
  fs.writeFileSync(path.join(target, 'cities.tsv.gz'), zlib.gzipSync(towns.join('\n') + '\n', { level: 9 }));
  fs.writeFileSync(path.join(target, 'countries.tsv'), countries.join('\n') + '\n');
  const countriesDe = countries.filter(c => c.split('\t')[2]).length;
  console.log(`${towns.length} towns (${townsDe} with a German name of their own), ${countries.length} countries (${countriesDe}) written to ${target}`);
});
