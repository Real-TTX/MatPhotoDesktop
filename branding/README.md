# MatPhoto – Logo

Das **eine Zeichen der Foto-Familie** – MatPhoto, MatPhoto (Web) und die MatPhoto-App für iOS: eine **Blende** aus sechs gebogenen
Lamellen, jede von der darüber schattiert, die Schnitte und die Öffnung dunkel wie der Blick in ein Objektiv, ein Glanzpunkt auf dem Glas,
ein feiner Ring – auf einer Kachel im Verlauf von warmem Abendorange zur Orchidee des Akzents **#B81F8A**. Klein (16–32 px) und im Tray
eine flache Blende in einer Farbe. Wortmarke: „Thix“ in der Textfarbe, „Photo“ im Akzent (Segoe UI Semibold).

MatPhoto zeichnet dieselbe Blende mit seinem `scripts/logo.js` (eine Portierung dieser Datei: beide zusammen ändern); MatPhoto für iPhone und iPad
(Repository MatPhotoMobile, `ios/`) nimmt `png/matphoto-ios-1024.png` als `AppIcon.png`.

| Datei | Wofür | Detail |
|---|---|---|
| `logo-full.svg` | README, Über-Seite, Setup | Kachel + Wortmarke |
| `logo-icon.svg` | App-Symbol ab 48 px (Windows, macOS-Dock, Startmenü) | Kachel mit Verlauf, feine Lamellen |
| `logo-small.svg` | Favicon / kleine Symbole 16–32 px | volle Kachel im Akzent, größere Blende, breitere Schnitte |
| `logo-tray.svg` | Infobereich / Menüleiste | einfarbige Blende (macOS-Vorlage: schwarz auf transparent) |
| `logo-cloud.svg` | Eintrag in MatCloud / MatLauncher | Kachel ohne Rand für runde Masken |
| `logo-ios.svg` | App-Symbol von MatPhoto für iPhone und iPad (MatPhotoMobile) | randlos, ohne Ecken, 1024 px ohne Alpha (`png/matphoto-ios-1024.png`) |
| `logo-maskable.svg` | maskierbares Symbol (PWA, Android) | randlos, das Zeichen im sicheren Kreis von 80 % (`png/matphoto-maskable-512.png`) |

Erzeugt von `tools/logo.js`; `tools/render-icons.js` rendert mit **resvg** (ohne Browser – kein Edge) alle Größen nach `png/`
(macOS-Varianten mit Apples Rand, iOS ohne Alpha) und die Programmsymbole nach `src/MatPhoto/Assets` (`matphoto.ico`, `logo-256.png`,
`logo-64.png`, `tray-windows.ico`, `tray-macos.png`).

```powershell
cd tools; npm install; node logo.js; node render-icons.js
```
