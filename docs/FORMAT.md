# Das Format einer ThixPhoto-Bibliothek

Eine Bibliothek ist **ein Ordner mit Fotos, den Menschen und andere Programme lesen können** – auf diesem Computer, auf einer
Freigabe der NAS oder in MatPhoto. ThixPhoto hat keinen Katalog, den nur ein Computer versteht: **die Dateien sind die Wahrheit.**
Jeder Computer hält sich ein Verzeichnis (Index) als schnellen Zwischenspeicher, das er jederzeit aus den Dateien neu bauen kann.

Deshalb können **mehrere Computer zugleich** dieselbe Bibliothek auf der NAS öffnen: Keiner schreibt eine Datenbank auf die
Freigabe (SQLite über SMB verliert Daten), jeder schreibt nur seine eigenen Dateien und Fotos, und jeder liest, was die anderen
geschrieben haben.

```
Familienfotos/                              ← die Bibliothek (Ordner oder \\nas\fotos)
├── 2024/                                   ← Jahresordner (abschaltbar)
│   ├── 2024.07.14 Sommer am See/           ← ein Album: Datum + Titel
│   │   ├── IMG_2041.JPG                    ← das Original – ThixPhoto verändert es nie
│   │   ├── IMG_2041.JPG.xmp                ← Bewertung, Markierung, Stichwörter, Entwicklung
│   │   └── IMG_2052.JPG
│   └── 2024.12.24 Weihnachten/
├── 2025/
│   └── …
└── .thixphoto/                             ← Daten der Bibliothek (unter Windows versteckt)
    ├── library.json                        ← Kennung, Format, Name
    ├── collections/<id>.json               ← Sammlungen
    ├── journal/<gerät>.jsonl               ← was jeder Computer geändert hat
    ├── cache/<xx>/<schlüssel>.jpg          ← gemeinsame Vorschaubilder (abschaltbar)
    └── trash/<yyyy-MM-dd HHmmss>/<pfad>    ← Papierkorb
```

## Alben

Ein Album ist ein Ordner. Sein Name ist **Datum und Titel**: `2024.07.14 Sommer am See`. Das Datumsformat stellt man je
Bibliothek ein (`yyyy.MM.dd`, `yyyy-MM-dd`, `yyyyMMdd`, `dd.MM.yyyy`); ThixPhoto liest alle diese Formen und auch Ordner ohne
Datum (`Urlaub`). Mit **Jahresordnern** (Standard) liegen neue Alben in `<Jahr>/`. Unterordner sind erlaubt – die Seitenleiste
zeigt sie als Baum. Ordner, die Kameras, Telefone, Messenger oder NAS-Systeme anlegen (`@eaDir`, `#recycle`, `#snapshot`,
`.thumbnails`, `.Trashes` …), werden nicht gelesen; Ordner, deren Name mit einem Punkt beginnt, ebenso.

## Fotos und ihre XMP-Datei

Erkannt werden JPEG, PNG, WebP, AVIF, HEIC/HEIF, TIFF, JPEG XL, GIF, BMP, die RAW-Formate (DNG, CR2, CR3, CRW, NEF, NRW, ARW,
SR2, SRF, RAF, ORF, RW2, RWL, PEF, SRW, 3FR, IIQ, ERF, MRW, KDC, DCR, MEF, MOS, X3F, RAW) und Videos (MP4, M4V, MOV, WebM, MKV,
AVI, MTS, M2TS, 3GP, WMV). Das Original wird **nie** verändert.

Alles, was ThixPhoto über ein Foto weiß und was sich ändern lässt, steht in einer **XMP-Datei daneben**: `<Datei>.xmp`
(`IMG_2041.JPG.xmp`). Eine XMP-Datei, wie Lightroom sie anlegt (`IMG_2041.xmp`), wird ebenfalls gelesen. Was andere Programme in
die Datei geschrieben haben, bleibt erhalten; ThixPhoto ändert nur die Eigenschaften, die es selbst kennt. Geschrieben wird
atomar (temporäre Datei, dann umbenennen), damit ein anderer Computer nie eine halbe Datei liest.

| Eigenschaft | XMP | Bedeutung |
|---|---|---|
| Bewertung | `xmp:Rating` | 0–5 Sterne; **−1 = abgelehnt** (wie Lightroom) |
| Farbe | `xmp:Label` | `Red`, `Yellow`, `Green`, `Blue`, `Purple` |
| Favorit / abgelehnt | `thixphoto:Flag` | `pick` oder `reject` |
| Stichwörter | `dc:subject` + `lr:hierarchicalSubject` | `Familie|Julius` = Familie › Julius |
| Titel, Beschreibung | `dc:title`, `dc:description` | Alt-Liste, `x-default`; auch was die KI schreibt (es gibt kein eigenes Feld „von der KI“) |
| Urheber, Rechte | `dc:creator`, `dc:rights` | |
| Belichtung | `crs:Exposure2012` | −5 … +5 Blenden |
| Kontrast, Lichter, Tiefen, Weiß, Schwarz | `crs:Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`, `Blacks2012` | −100 … +100 |
| Temperatur, Tönung | `crs:IncrementalTemperature`, `crs:IncrementalTint` | −100 … +100 |
| Dynamik, Sättigung | `crs:Vibrance`, `crs:Saturation` | −100 … +100 |
| Klarheit, Dunst entfernen | `crs:Clarity2012`, `crs:Dehaze` | −100 … +100 |
| Schärfen | `crs:Sharpness` | 0 … 150 |
| Vignette | `crs:PostCropVignetteAmount` | −100 … +100 |
| Schwarzweiß | `crs:ConvertToGrayscale` | `True` |
| Struktur | `crs:Texture` | −100 … +100 |
| Filmkorn | `crs:GrainAmount` | 0 … 100 |
| Rauschen entfernen, Farbrauschen | `crs:LuminanceSmoothing`, `crs:ColorNoiseReduction` | 0 … 100 (Farbrauschen wirkt ab 25, Lightroms Grundwert für RAW-Dateien; der Wert bleibt, wie er ist) |
| Farbstimmung (Tonung) | `crs:SplitToningShadowHue`, `ShadowSaturation`, `HighlightHue`, `HighlightSaturation`, `Balance` | Farbton 0 … 360°, Stärke 0 … 100, Balance −100 … +100 |
| Verstärken, Himmel, Goldene Stunde, Laub und Grün, Leuchten | `thixphoto:Enhance`, `Sky`, `GoldenHour`, `Foliage`, `Glow` | 0 … 100 (ThixPhotos eigene Werkzeuge; Lightroom lässt sie stehen) |
| Drehen, Spiegeln | `thixphoto:Rotation`, `thixphoto:FlipHorizontal` | Vierteldrehungen im Uhrzeigersinn |
| Ausrichten | `thixphoto:Angle` | −45° … +45° |
| Zuschnitt | `thixphoto:CropLeft`, `CropTop`, `CropRight`, `CropBottom` | Anteile 0…1 des gedrehten Fotos |

Namensraum `thixphoto`: `https://thixphoto.de/ns/1.0/`. Die Entwicklung nutzt die Namen von Adobe Camera Raw, damit Lightroom die
Grundwerte versteht; die Bildberechnung ist ThixPhotos eigene (die Ergebnisse sehen ähnlich aus, nicht gleich).

## `.thixphoto/library.json`

```json
{
  "id": "5d0f…",
  "name": "Familienfotos",
  "formatVersion": 1,
  "createDate": "2026-12-02T10:00:00+01:00",
  "createdBy": "ThixPhoto 0.1.42-20261202"
}
```

Eine Bibliothek eines neueren Formats (`formatVersion` > 1) öffnet ein älteres ThixPhoto nur lesend.

## Sammlungen: `.thixphoto/collections/<id>.json`

```json
{
  "id": "8f3c…",
  "name": "Fotobuch 2025",
  "description": "Für Oma",
  "items": ["2025/2025.05.03 Wanderung im Harz/P1050140.JPG", "2024/2024.07.14 Sommer am See/IMG_2060.JPG"],
  "smartFilter": null,
  "createDate": "2026-12-02T10:00:00+01:00",
  "updateDate": "2026-12-02T10:05:00+01:00"
}
```

`items` sind Pfade relativ zur Bibliothek (immer mit `/`). Verschiebt ThixPhoto ein Foto, ändert es den Pfad in jeder Sammlung mit.
Eine **intelligente Sammlung** hat statt der Liste einen `smartFilter` (`search`, `minRating`, `flag`, `label`, `keyword`, `camera`,
`takenFrom`, `takenTo`) und zeigt jedes Foto, das ihm entspricht.

## Das Journal: `.thixphoto/journal/<gerät>.jsonl`

Jeder Computer schreibt **nur in seine eigene Datei** (Name = seine Geräte-ID) – eine Zeile pro Änderung, nie eine Zeile ändern,
nie eine fremde Datei schreiben. Die anderen Computer lesen alle paar Sekunden, was in den fremden Dateien neu ist, und sehen sich
genau diese Fotos noch einmal an. So erscheint eine Bewertung auf dem Laptop Sekunden, nachdem sie am PC gesetzt wurde – ohne die
ganze NAS zu durchsuchen.

```json
{"t":"2026-12-02T09:14:03Z","c":"Photo","p":"2024/2024.07.14 Sommer am See/IMG_2041.JPG","d":"ANNA-PC"}
{"t":"2026-12-02T09:15:40Z","c":"Moved","p":"2025/2025.05.03 Wanderung im Harz/IMG_2047.JPG","f":"2024/2024.07.14 Sommer am See/IMG_2047.JPG","d":"ANNA-PC"}
```

| `c` | Bedeutung |
|---|---|
| `Photo` | Markierungen oder Entwicklung geändert (die XMP-Datei) |
| `Added` | Foto hinzugekommen (Import) |
| `Moved` | verschoben oder umbenannt (`f` → `p`) |
| `Trashed` / `Restored` | in den Papierkorb / zurück |
| `Album` | Album angelegt, umbenannt oder gelöscht |
| `Collection` | Sammlung geändert (`p` = ihre ID) |

Unvollständige letzte Zeilen (ein Computer schreibt noch) werden erst beim nächsten Blick gelesen. Das Journal ist nur ein
Hinweis, wo man nachsehen soll: Fehlt es, findet der vollständige Durchlauf (beim Öffnen und alle 15 Minuten) jede Änderung –
auch die anderer Programme.

## Vorschaubilder: `.thixphoto/cache/`

Vorschaubilder (lange Kante 480 px, JPEG) liegen in der Bibliothek, damit nicht jeder Computer sie selbst rechnen muss. Der Name ist
ein Hash aus Pfad, Größe, Änderungszeit und Entwicklung; ein veraltetes Bild wird einfach nicht mehr benutzt. Abschaltbar unter
Einstellungen › Bibliothek. Die großen Vorschauen der Entwicklungsansicht bleiben auf jedem Computer (im Datenordner).

## Papierkorb: `.thixphoto/trash/`

Gelöschte Fotos wandern mit ihrer XMP-Datei nach `trash/<Zeitpunkt>/<ursprünglicher Pfad>` und lassen sich wiederherstellen, bis
jemand den Papierkorb leert.

## Auf jedem Computer (nicht in der Bibliothek)

Im Datenordner (`%LocalAppData%\ThixPhoto`, macOS `~/Library/Application Support/ThixPhoto`): die Liste der Bibliotheken und
Vorgaben (`thixphoto.db`), Passwörter und Anmeldungen (geschützt mit DPAPI bzw. Schlüsselbund), die Einstellungen und je
Bibliothek ihr Index (`libraries/<id>/index.db`) und die großen Vorschauen. Mit der ThixCloud sind Bibliotheken (ohne Passwörter)
und Vorgaben auf allen Computern gleich.

Die **Vektoren der Suche nach Bedeutung** (KI) stehen im Index (Tabelle `Embedding`: Foto, Modell, Prüfsumme des Textes, Vektor) – sie
sind ein Zwischenspeicher wie der Rest des Index: ThixPhoto macht sie aus Titel, Beschreibung, Stichwörtern und Album neu, sobald sich
der Text eines Fotos ändert oder ein anderes Textmodell gewählt ist. In die Bibliothek kommt nur, was die KI schreibt (XMP, s. o.).
