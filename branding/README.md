# ThixPhoto – Logo

Eine **Blende** (sechs Lamellen) auf einer Kachel im Verlauf von warmem Abendorange zur Orchidee des Akzents **#B81F8A** – der Farbe,
die auch MatPhoto trägt. Wortmarke: „Thix“ in der Textfarbe, „Photo“ im Akzent.

| Datei | Wofür | Detail |
|---|---|---|
| `logo-full.svg` | README, Über-Seite, Setup | Kachel + Wortmarke |
| `logo-icon.svg` | App-Symbol ab 48 px (Windows, macOS-Dock, Startmenü) | Kachel mit Verlauf, feine Lamellen |
| `logo-small.svg` | Favicon / kleine Symbole 16–32 px | volle Kachel im Akzent, größere Blende, breitere Schnitte |
| `logo-tray.svg` | Infobereich / Menüleiste | einfarbige Blende (macOS-Vorlage: schwarz auf transparent) |
| `logo-cloud.svg` | Eintrag in ThixCloud / ThixLauncher | Kachel ohne Rand für runde Masken |

Erzeugt von `tools/logo.js`; `tools/render-icons.js` rendert alle Größen nach `png/` (macOS-Varianten mit Apples Rand) und die
Programmsymbole nach `src/ThixPhoto/Assets` (`thixphoto.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`, `tray-macos.png`).

```powershell
cd tools; npm install; node logo.js; node render-icons.js
```
