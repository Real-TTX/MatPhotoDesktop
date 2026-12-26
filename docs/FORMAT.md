# Das Format einer MatPhoto-Bibliothek

Eine Bibliothek ist **ein Ordner mit Fotos, den Menschen und andere Programme lesen können** – auf diesem Computer, auf einer
Freigabe der NAS oder in MatPhoto. MatPhoto hat keinen Katalog, den nur ein Computer versteht: **die Dateien sind die Wahrheit.**
Jeder Computer hält sich ein Verzeichnis (Index) als schnellen Zwischenspeicher, das er jederzeit aus den Dateien neu bauen kann.

Deshalb können **mehrere Computer zugleich** dieselbe Bibliothek auf der NAS öffnen: Keiner schreibt eine Datenbank auf die
Freigabe (SQLite über SMB verliert Daten), jeder schreibt nur seine eigenen Dateien und Fotos, und jeder liest, was die anderen
geschrieben haben.

```
Familienfotos/                              ← die Bibliothek (Ordner oder \\nas\fotos)
├── 2024/                                   ← Jahresordner (abschaltbar)
│   ├── 2024.07.14 Sommer am See/           ← ein Album: Datum + Titel
│   │   ├── IMG_2041.JPG                    ← das Original – MatPhoto verändert es nie
│   │   ├── IMG_2041.JPG.xmp                ← Bewertung, Markierung, Stichwörter, Entwicklung
│   │   └── IMG_2052.JPG
│   └── 2024.12.24 Weihnachten/
├── 2025/
│   └── …
├── Imports/                                ← Importordner: wartet aufs Einsortieren, kein Teil der Bibliothek
│   └── Backup Anna iPhone/2026/2026.12/    ← die NAS-Sicherung des iPhones
└── .thixphoto/                             ← Daten der Bibliothek (unter Windows versteckt)
    ├── library.json                        ← Kennung, Format, Name, Frist für Abgelehnte
    ├── inbox-rules.json                    ← Importregeln (fehlt: Bildschirmfotos vorschlagen)
    ├── collections/<id>.json               ← Sammlungen
    ├── journal/<gerät>.jsonl               ← was jeder Computer geändert hat
    ├── cache/<xx>/<schlüssel>.jpg          ← gemeinsame Vorschaubilder (abschaltbar)
    └── trash/<yyyy-MM-dd HHmmss>/<pfad>    ← Papierkorb
```

## Alben

Ein Album ist ein Ordner. Sein Name ist **Datum und Titel**: `2024.07.14 Sommer am See`. Das Datumsformat stellt man je
Bibliothek ein (`yyyy.MM.dd`, `yyyy-MM-dd`, `yyyyMMdd`, `dd.MM.yyyy`); MatPhoto liest alle diese Formen und auch Ordner ohne
Datum (`Urlaub`). Mit **Jahresordnern** (Standard) liegen neue Alben in `<Jahr>/`. Unterordner sind erlaubt – die Seitenleiste
zeigt sie als Baum. Ordner, die Kameras, Telefone, Messenger oder NAS-Systeme anlegen (`@eaDir`, `#recycle`, `#snapshot`,
`.thumbnails`, `.Trashes` …), werden nicht gelesen; Ordner, deren Name mit einem Punkt beginnt, ebenso.

**Alben können in Alben liegen** – als Ordner im Ordner:

```
2025/
└── 2025.05.03 Wanderung im Harz/
    ├── P1050101.JPG
    └── 2024.07.14 Sommer am See/            ← ein Album im Album
        ├── IMG_2041.JPG
        └── 2024.07.15 Bootsfahrt/           ← und eines darin
```

**Verschieben** bewegt den Ordner eines Albums mit allem, was darin liegt (Fotos, XMP-Dateien, die Alben darin), in ein anderes
Album oder einen anderen Ordner der Bibliothek – im Formular („Liegt in“), mit „Verschieben …“ in der Liste der Alben oder durch
Ziehen in der Seitenleiste. **„Oberste Ebene“** ist der Platz, den ein neues Album seines Datums bekäme: sein Jahresordner (bei
Jahresordnern), sonst die oberste Ebene der Bibliothek. Bei Jahresordnern ist die oberste Ebene der Bibliothek selbst ein eigener Platz
(**„Bibliothek (ganz oben)“**): Ein Album, das dort liegt – etwa aus einem übernommenen NAS-Ordner –, bleibt dort, auch mit neuem Namen
oder Datum, bis man es verschiebt. Ein neuer Name und ein neuer Platz sind **eine** Bewegung des Ordners; ein Album auf der „Obersten
Ebene“, das ein neues Datum bekommt, zieht in den Jahresordner dieses Datums, ein Album in einem anderen Album oder Ordner bleibt dort.
Nie in sich selbst oder in ein Album, das in ihm liegt, nie in einen Ordner, den es in der Bibliothek nicht mehr gibt (auch wenn ein anderer
Computer ihn eben erst in den Papierkorb gelegt hat – gefragt wird die Platte, in MatPhoto dessen Liste der Alben), nie auf einen Namen, den
es dort schon gibt (auch nicht in anderer Schreibweise auf einer Freigabe, die Groß- und Kleinschreibung unterscheidet: Ändert sich nur die
Schreibweise, geht das Album über einen Zwischennamen und behält seinen Namen, wenn der zweite Schritt scheitert), und ganz oben nie unter
dem Namen eines Jahres (`1999`) – der gehört den **Jahresordnern**, in jeder Bibliothek (auch ohne Jahresordner bringen NAS-Ordner sie mit).
In MatPhoto nie in einen Ordner, dessen Namen MatPhoto selbst nicht vergäbe (zwei Leerzeichen hintereinander, ein Punkt oder Leerzeichen am
Ende – sein Scan übernimmt solche NAS-Ordner; lang darf ein Name sein, ein Datum mit einem Titel von 110 Zeichen ergibt 121); ein Album mit einem
solchen Namen bleibt, wie und wo es ist. Ein Jahresordner ist kein Album, das man umbenennt oder verschiebt, auch wenn Fotos direkt in ihm
liegen: Er bleibt, wo er ist; verschoben werden die Alben darin. Ein Jahresordner, den ein Verschieben oder Löschen leer zurücklässt, wird bei
Jahresordnern entfernt – mit dem, was ein System von selbst hineinlegt (`.DS_Store` und `._…` des Finders, `Thumbs.db` und `desktop.ini`
von Windows, `@eaDir` von Synology); liegt etwas anderes darin, bleibt er. Scheitert ein Verschieben (ein Foto des Albums ist in einem
anderen Programm offen), bleibt auch der Jahresordner nicht zurück, den es dafür angelegt hat. Die Liste der Alben zeigt jeden Ordner mit
Fotos und jeden, der nur Alben oder noch nichts enthält – nur die Jahresordner ohne eigene Fotos, in denen Alben liegen, nicht. Ein leerer
Jahresordner (eine Datei eines anderen Programms hält ihn, seine eigenen Fotos sind fort) steht darin, damit man ihn löschen kann. Wer ein Album löscht, das
Alben enthält, sieht vorher, welche mit ihm in den Papierkorb kommen. Das Journal schreibt für das Album eine
Zeile `Album` mit `f` (woher) und `p` (wohin) und für den entfernten Jahresordner eine Zeile `Album` ohne `f`; die anderen Computer
bewegen damit ihr Verzeichnis, ohne die Bibliothek neu zu lesen. Dass ein Ordner fort ist, gilt dabei nur, solange die Bibliothek selbst
zu sehen ist – eine Freigabe, die kurz weg ist, ändert nichts am Verzeichnis; die Zeilen werden dann später noch einmal gelesen (und
wirken nur einmal). Ein angelegtes, gelöschtes oder geleertes Album (dieselbe Zeile `Album` ohne `f`), das es auf der Platte gibt, behält im
Verzeichnis nur, was wirklich darin liegt – ein gelöschtes und unter seinem Namen neu angelegtes Album bringt keine Fotos des Papierkorbs
mit. Liegt ein verschobener Ordner nicht dort, wohin die Zeile ihn legt (dieser Computer hat den Ordner darüber inzwischen selbst
verschoben), bleiben seine Fotos im Verzeichnis, und die Bibliothek wird gleich ganz neu gelesen. Sammlungen folgen den Fotos.

## Fotos und ihre XMP-Datei

Erkannt werden JPEG, PNG, WebP, AVIF, HEIC/HEIF, TIFF, JPEG XL, GIF, BMP, die RAW-Formate (DNG, CR2, CR3, CRW, NEF, NRW, ARW,
SR2, SRF, RAF, ORF, RW2, RWL, PEF, SRW, 3FR, IIQ, ERF, MRW, KDC, DCR, MEF, MOS, X3F, RAW) und Videos (MP4, M4V, MOV, WebM, MKV,
AVI, MTS, M2TS, 3GP, WMV). Das Original wird **nie** verändert.

Alles, was MatPhoto über ein Foto weiß und was sich ändern lässt, steht in einer **XMP-Datei daneben**: `<Datei>.xmp`
(`IMG_2041.JPG.xmp`). Eine XMP-Datei, wie Lightroom sie anlegt (`IMG_2041.xmp`), wird ebenfalls gelesen. Was andere Programme in
die Datei geschrieben haben, bleibt erhalten; MatPhoto ändert nur die Eigenschaften, die es selbst kennt. Geschrieben wird
atomar (temporäre Datei, dann umbenennen), damit ein anderer Computer nie eine halbe Datei liest.

| Eigenschaft | XMP | Bedeutung |
|---|---|---|
| Bewertung | `xmp:Rating` | 0–5 Sterne; **−1 = abgelehnt** (wie Lightroom) |
| Farbe | `xmp:Label` | `Red`, `Yellow`, `Green`, `Blue`, `Purple` |
| Favorit / abgelehnt | `thixphoto:Flag` | `pick` oder `reject` |
| Abgelehnt seit | `thixphoto:RejectedAt` | ISO 8601 in UTC, ganze Sekunden (`2026-12-09T10:15:00Z`); nur solange das Foto abgelehnt ist (siehe unten) |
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

Namensraum `thixphoto`: `https://thixphoto.de/ns/1.0/` – er bleibt beim alten Produktnamen (Matthix.Apps docs/NAMING.md), denn Sidecars
liest jedes MatPhoto, Desktop wie Server. MatPhoto 0.1.108 (und die Nightlies vom 11.12.2026) schrieb versehentlich
`https://matphoto.de/ns/1.0/`: Gelesen wird dieser Namensraum wie `thixphoto` (sein Wert gilt vor einem älteren gleichen Namens), geschrieben
wird er nie – das nächste Speichern stellt die Datei um. Die Entwicklung nutzt die Namen von Adobe Camera Raw, damit Lightroom die
Grundwerte versteht; die Bildberechnung ist ThixPhotos eigene (die Ergebnisse sehen ähnlich aus, nicht gleich).

### Abgelehnt: `thixphoto:RejectedAt`

„Abgelehnt“ (`thixphoto:Flag` `reject`, auch Lightroms `xmp:Rating` −1) ist die Markierung eines Wegwerf-Fotos (das Foto der Heizung, der
Kassenzettel): Es gehört nicht zu den Erinnerungen – „Alle Fotos“, Favoriten, Entdecken, die Personen, die Titelbilder und die Suche lassen
es aus –, bleibt aber in seinem Album (blass, „Abgelehnte ausblenden“) und steht unter „Abgelehnt“. MatPhoto und die iOS-App halten es ebenso
(MatPhoto: `docs/INBOX-RULES.md`).

`thixphoto:RejectedAt` ist der Zeitpunkt der Ablehnung, ISO 8601 in UTC (`2026-12-09T10:15:00Z`). Es wird **in demselben Schreiben**
gesetzt, das die Markierung auf `reject` stellt, bleibt, solange sie `reject` bleibt (ein Stern, ein Stichwort, eine Entwicklung ändern es
nicht), und verschwindet, sobald sie `reject` verlässt. Gelesen wird es nur zusammen mit `reject`: hat ein anderes Programm die Markierung
weggenommen und den Zeitpunkt stehen lassen, zählt er nicht; eine Zeit ohne Zeitzone oder sonst Unlesbares zählt als keiner. Eine Ablehnung
**ohne** Zeitpunkt (Lightroms −1, eine von früher) ist genauso abgelehnt, kommt aber **nie** durch die Frist in den Papierkorb
(`rejectedTrashDays` in `library.json`).

### Gesichter und Personen: `mwg-rs:Regions`

Wer auf einem Foto ist, steht als **Gesichtsbereich der Metadata Working Group** in der XMP-Datei – so, wie Lightroom und digiKam
ihn schreiben und lesen, und so, wie MatPhoto ihn schreibt und liest (dieselbe NAS-Bibliothek zeigt in beiden dieselben Personen):

```xml
<mwg-rs:Regions rdf:parseType="Resource">
 <mwg-rs:AppliedToDimensions stDim:w="6000" stDim:h="4000" stDim:unit="pixel"/>
 <mwg-rs:RegionList><rdf:Bag>
  <rdf:li><rdf:Description mwg-rs:Name="Lena" mwg-rs:Type="Face">
   <mwg-rs:Area stArea:x="0.26" stArea:y="0.38" stArea:w="0.12" stArea:h="0.16" stArea:unit="normalized"/>
  </rdf:Description></rdf:li>
  <rdf:li><rdf:Description mwg-rs:Type="Face">
   <mwg-rs:Area stArea:x="0.66" stArea:y="0.35" stArea:w="0.11" stArea:h="0.15" stArea:unit="normalized"/>
   <thixphoto:NotNames><rdf:Bag><rdf:li>Lena</rdf:li></rdf:Bag></thixphoto:NotNames>
  </rdf:Description></rdf:li>
 </rdf:Bag></mwg-rs:RegionList>
</mwg-rs:Regions>
```

- `stArea:x`/`y` sind die **Mitte** des Bereichs, `w`/`h` seine Breite und Höhe, alles als Anteil 0 … 1 des Fotos **aufrecht** (die
  EXIF-Ausrichtung angewendet) und **vor** jeder Entwicklung (Zuschnitt und Drehung ändern die Bereiche nicht). Namensräume:
  `mwg-rs` = `http://www.metadataworkinggroup.com/schemas/regions/`, `stArea` = `http://ns.adobe.com/xmp/sType/Area#`,
  `stDim` = `http://ns.adobe.com/xap/1.0/sType/Dimensions#`.
- In der Datei steht nur, was ein Mensch entschieden hat oder was zu einer Person mit Namen gehört: jedes Gesicht einer **benannten**
  Person (auch eines, das die Erkennung später einer benannten Person zuordnet – so sehen andere Computer und Programme den Namen) und
  jedes Gesicht, von dem jemand gesagt hat, dass es eine benannte Person **nicht** ist (`thixphoto:NotNames`, ThixPhotos eigene
  Erweiterung; kein Computer ordnet es dieser Person wieder zu). Gesichter ohne Namen und Personen ohne Namen bleiben im Index des Computers.
- Eine Person ist ihr **Name** (ohne Groß-/Kleinschreibung): zwei Gruppen mit demselben Namen sind auf jedem Computer eine Person.
- Nur Bereiche vom Typ `Face` gehören MatPhoto; andere (`Pet`, `Focus` …) und Eigenschaften anderer Programme bleiben stehen. Das
  Element wird nur neu geschrieben, wenn sich die Gesichter geändert haben – ein Stern lässt Lightroms Bereiche, wie sie sind.
- Ein Bereich und ein gefundenes Gesicht sind dasselbe Gesicht, wenn sie sich zu mindestens 30 % überlappen (Schnitt durch Vereinigung).

## Videos

Videos werden wie Fotos nie verändert. Was man an einem Video einstellt – Anfang und Ende, Drehen und Spiegeln, Ton aus, Titelbild –,
steht in der XMP-Datei daneben (`CLIP0001.3GP.xmp`); MatPhoto und MatPhoto lesen und schreiben sie gleich, ein Video zeigt in beiden
denselben Ausschnitt, dasselbe Titelbild und dieselbe Drehung.

| Eigenschaft | XMP | Bedeutung | fehlt |
|---|---|---|---|
| Anfang | `thixphoto:TrimStart` | Sekunden ab dem ersten Bild, das ein Player zeigt (bis 3 Nachkommastellen, Punkt) | 0 |
| Ende | `thixphoto:TrimEnd` | Sekunden; das Bild an dieser Stelle gehört nicht mehr dazu; größer als der Anfang | bis zum Schluss |
| Titelbild | `thixphoto:PosterTime` | Sekunden | automatisch |
| Ton entfernt | `thixphoto:Mute` | `True` | mit Ton |
| Drehen, Spiegeln | `thixphoto:Rotation`, `thixphoto:FlipHorizontal` | Vierteldrehungen im Uhrzeigersinn **zusätzlich** zur Drehung, die die Datei selbst mitbringt; gespiegelt wird nach dem Drehen | nicht gedreht |

- Sekunde 0 ist das erste Bild, das ein Player zeigt (die Startzeit des Containers zählt nicht mit, wie bei `ffmpeg -ss` und im Browser).
  Gezeigt wird ab dem ersten Bild, dessen Zeit mindestens der Wert minus eine Millisekunde ist; MatPhoto und MatPhoto schreiben immer
  die Zeit eines Bildes.
- Ein Ende hinter dem Schluss gilt als Schluss (der Wert bleibt stehen). Ist der Ausschnitt kürzer als 0,1 s, gelten Anfang und Ende nicht.
- Das Titelbild gilt nur innerhalb des Ausschnitts; sonst – und ohne Titelbild – ist es das Bild 1 s nach dem Anfang, bei einem
  Ausschnitt von höchstens 2 s das Bild am Anfang.
- Zahlen werden streng gelesen, in beiden Programmen nach derselben Regel: der Text ohne Leerraum davor und danach muss
  `^[0-9]{1,5}(\.[0-9]{1,9})?$` sein (`1.2`, `45`, `0.033`; führende Nullen zählen als Ziffern), gerundet wird auf die Millisekunde,
  ab der halben weg von null; alles andere – ein Vorzeichen, ein Exponent, ein Komma, `NaN`, mehr Ziffern – und mehr als 86.400.000 ms
  gelten als nicht da (ohne Fehler: ein unsinniger Wert macht die Datei nie unlesbar). Geschrieben werden höchstens drei
  Nachkommastellen ohne Nullen am Ende. Die vier Eigenschaften werden als Attribut und als Element jeder `rdf:Description` gelesen; wer sie
  schreibt oder entfernt, tut es in jeder Form.
- Fotos haben diese Eigenschaften nicht (ein Foto, das sie hat, übergeht sie). Andere Entwicklungswerte an einem Video bleiben in der
  Datei stehen, wirken aber noch nicht.
- Ein Video liest Adobes `CLIP0001.xmp` nur, wenn kein Foto desselben Namens daneben liegt (bei einem Live Photo gehört sie dem Foto).
- Ein Stern, ein Stichwort oder ein Name an einem Video lässt diese Eigenschaften, wie sie sind. Ältere Programme behalten sie und
  spielen das Video ungekürzt.
- Eine Änderung eines Videos ist eine Zeile `Photo` im Journal, wie die eines Fotos.
- Die Titelbilder liegen wie die Vorschaubilder der Fotos in `.thixphoto/cache/` (ihr Schlüssel: Datei, Größe, Zeit und
  `vp1|Drehung|Spiegeln|Anfang|Ende|Titelbild`, wie gespeichert – nie der Ton oder die Länge, so findet ein zweiter Computer sie, ohne das
  Video zu lesen).

## `.thixphoto/library.json`

```json
{
  "id": "5d0f…",
  "name": "Familienfotos",
  "formatVersion": 1,
  "createDate": "2026-12-02T10:00:00+01:00",
  "createdBy": "MatPhoto 0.1.42-20261202",
  "rejectedTrashDays": 30
}
```

Eine Bibliothek eines neueren Formats (`formatVersion` > 1) öffnet ein älteres MatPhoto nur lesend.

`rejectedTrashDays` – „Abgelehnte nach … Tagen in den Papierkorb“ (Bibliothek bearbeiten → Allgemein): `0` (aus, auch wenn es fehlt), `7`,
`30` oder `90`. Der Computer, der die Bibliothek geöffnet hat, legt jedes Foto, dessen `thixphoto:RejectedAt` länger her ist, in den
Papierkorb (wie jedes gelöschte Foto, mit seiner Zeile `Trashed` im Journal) – vorher liest er die XMP-Datei, so dass ein Foto, das ein anderer
Computer gerade wieder angenommen hat, bleibt. Jeder Computer liest die Zahl aus dieser Datei und tut dasselbe; ein älteres MatPhoto lässt sie
stehen. Eine Bibliothek in MatPhoto hat die Einstellung in MatPhoto (dort räumt der Server auf); MatPhoto zeigt sie nur.

## Der Importordner: `Imports/`

Der Ordner `Imports` ganz oben (Groß/Klein egal) ist der **Importordner** – wie in MatPhoto (`Storage.ImportPath`): Was dort liegt,
wartet aufs Einsortieren und gehört nicht zur Bibliothek. MatPhoto liest ihn nie (kein Foto, kein Album; ein älterer Index, der ihn noch
als Alben kennt, wird beim Öffnen sofort neu gelesen und verliert seine Zeilen – „Wartet auf dich“ sagt dann, dass die Fotos aus
„Imports“ jetzt dort warten), bietet ihn nie als Ziel oder Album an und legt dort kein Album an; Journalzeilen für Pfade darin
ändern nichts. Je Quelle ein Ordner darunter: die NAS-Sicherung des iPhones schreibt `Imports/Backup <Gerät>/<JJJJ>/<JJJJ.MM>/`.

**Wartet auf dich** (Importieren) zeigt jeden Ordner unter `Imports` mit Fotos oder Videos, mit Anzahl und Größe. **Einsortieren**
analysiert ihn innerhalb der Bibliothek: Alben nach Zeit und Ort (die Ordnernamen darunter ergeben keine Alben), die Dateien werden
immer **verschoben** (ein `File.Move` mit der XMP-Datei, nie kopiert und gelöscht) und das Journal bekommt je Datei eine Zeile `Moved`
mit `f` im Importordner – die anderen Computer nehmen das Foto damit auf (ist das Foto verschoben, gilt es als importiert; eine XMP-Datei,
die nicht mitkommt, bleibt im Importordner). **Übersprungene** Dateien bleiben liegen und warten weiter;
**verworfene** und solche, die die Bibliothek schon hat, kommen in den Papierkorb der Bibliothek (`trash/<Zeitpunkt>/Imports/…`,
wiederhergestellt warten sie wieder im Importordner). Leer gewordene Monatsordner verschwinden (auch mit dem `@eaDir` einer Synology darin),
der Ordner des Geräts bleibt.

## Importregeln: `.thixphoto/inbox-rules.json`

Was der Import von selbst vorschlägt, ablehnt oder verwirft (MatPhotos `docs/INBOX-RULES.md`, Stufe 3) – **dasselbe JSON** wie MatPhotos
`GET/PUT libraries/{id}/inbox-rules`, so entscheiden jeder Computer, MatPhoto und das iPhone gleich (Bibliothek bearbeiten → Import):

```json
{
  "version": 1,
  "rules": [
    { "name": "", "enabled": true, "when": { "kinds": ["screenshots"] }, "then": "suggest" },
    { "name": "Kassenzettel", "enabled": true, "when": { "sources": ["WhatsApp"], "aspects": ["tall"] }, "then": "discard" }
  ]
}
```

- `when`: jede genannte Bedingung muss passen, eine Liste schon mit einem Eintrag. `kinds` (MatPhotos Arten: `videos`, `screenshots`, `selfies`,
  `panoramas`, `live`, `animated`, `raw`, `nodate`, `noplace` – MatPhoto erkennt beim Import keine Selfies, Live Photos und Animationen, diese
  Einträge passen dort nie), `sources` (Wörter des Ordners, aus dem die Datei kommt, ohne Groß/Klein), `cameras` (Wörter des Kameramodells),
  `aspects` (`square` 0,9 … 1/0,9, `portrait`, `landscape`, `tall` 1:2 und höher, `wide` 2:1 und breiter – wie angezeigt), `from`/`to` (Tag der
  Aufnahme, `JJJJ-MM-TT`, einschließlich; nur die Zeit der Datei zählt nicht). Mindestens eine Bedingung.
- Step 4, the image model: `similar` (`loose`, `normal`, `strict`: alike the rejected photos) and `contents` (words of what the picture shows). They
  fit only where the image model works (MatPhoto: switched on on this computer; MatPhoto: switched on for the library) – else never.
- `then`: `suggest` (in „Aussortieren“ der Prüfung), `reject` (Aktion *Importieren und ablehnen*: importiert mit `reject` und `thixphoto:RejectedAt`),
  `discard` (*Verwerfen*: nicht importiert; beim Verschieben in den Papierkorb der Bibliothek, nie endgültig gelöscht). In einem übersprungenen
  Album wartet auch, was eine Regel ablehnt oder verwirft.
- Der Reihe nach, die erste eingeschaltete Regel, die passt, gewinnt. Höchstens 50 Regeln, 20 Einträge je Liste, 100 Zeichen je Text; unbekannte
  Eigenschaften bleiben stehen. Fehlt die Datei (oder ist sie gerade nicht lesbar), gilt der Standard `[{ "when": { "kinds": ["screenshots"] }, "then":
  "suggest" }]`; `"rules": []` heißt keine Regeln. Geschrieben wird atomar (eine Datei daneben, dann umbenannt).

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

`items` sind Pfade relativ zur Bibliothek (immer mit `/`). Verschiebt MatPhoto ein Foto, ändert es den Pfad in jeder Sammlung mit – für jedes Foto,
das wirklich umgezogen ist, auch wenn andere bleiben mussten.
Eine **intelligente Sammlung** hat statt der Liste einen `smartFilter` (`search`, `minRating`, `flag`, `label`, `keyword`, `camera`,
`takenFrom`, `takenTo`) und zeigt jedes Foto, das ihm entspricht.

## Ein Foto zieht um

Ein Foto geht ganz oder gar nicht: die Datei, seine XMP-Datei und bei einem **Live Photo** das Video dazu (gleicher Name im gleichen Ordner,
höchstens fünf Sekunden oder von unbekannter Länge – zum Foto gehört es, bei HEIC, JPEG und RAW eines Namens zum ersten, das kein RAW ist).
Foto und Video behalten einen Namen: Hat im Ziel schon ein Foto oder Video diesen Namen, egal mit welcher Endung, heißen beide
`IMG_0412 (2)` – beim Verschieben, beim Zurückholen aus dem Papierkorb und beim Import. Adobes `IMG_0412.xmp` geht mit; liest es noch ein
anderes Foto dieses Namens, bleibt es für dieses liegen und das umgezogene bekommt eine Kopie. Ein Foto, das gerade nicht umziehen kann (in
einem anderen Programm geöffnet, kein Zugriff), bleibt mit allem, was dazugehört, an seinem Ort; die übrigen gehen weiter, und das Journal
nennt jede Datei, die umgezogen ist. Fotos gehen nur in ein Album, das es gibt – in einen Jahresordner nur, wenn dort schon Fotos direkt liegen.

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
| `Moved` | verschoben oder umbenannt (`f` → `p`); mit `f` im Importordner: einsortiert (für die anderen Computer ein neues Foto) |
| `Trashed` / `Restored` | in den Papierkorb / zurück |
| `Album` | Album angelegt, umbenannt, verschoben (`f` → `p`, mit allem darin) oder gelöscht; ein leerer Jahresordner entfernt |
| `Collection` | Sammlung geändert (`p` = ihre ID) |

Unvollständige letzte Zeilen (ein Computer schreibt noch) werden erst beim nächsten Blick gelesen. Das Journal ist nur ein
Hinweis, wo man nachsehen soll: Fehlt es, findet der vollständige Durchlauf (beim Öffnen und alle 15 Minuten) jede Änderung –
auch die anderer Programme.

## Vorschaubilder: `.thixphoto/cache/`

Vorschaubilder (lange Kante 480 px, JPEG) liegen in der Bibliothek, damit nicht jeder Computer sie selbst rechnen muss. Der Name ist
ein Hash aus Pfad, Größe, Änderungszeit und Entwicklung; ein veraltetes Bild wird einfach nicht mehr benutzt. Abschaltbar unter
Einstellungen › Bibliothek. Die großen Vorschauen der Entwicklungsansicht bleiben auf jedem Computer (im Datenordner).

## Papierkorb: `.thixphoto/trash/`

Gelöschte Fotos wandern mit ihrer XMP-Datei (und ein Live Photo mit seinem Video) nach `trash/<Zeitpunkt>/<ursprünglicher Pfad>` und lassen sich wiederherstellen, bis
jemand den Papierkorb leert. Liegt unter einem Zeitpunkt schon etwas mit dem Pfad eines gelöschten Albums (Fotos daraus, in derselben
Sekunde gelöscht), kommt das Album nach `trash/<Zeitpunkt> (2)/…`. Was ein Import verwirft, liegt unter `trash/<Zeitpunkt>/Imports/<Quelle>/…`
(eine Datei des Importordners unter ihrem Pfad dort) und wartet nach dem Wiederherstellen im Importordner.

## Auf jedem Computer (nicht in der Bibliothek)

Im Datenordner (`%LocalAppData%\MatPhoto`, macOS `~/Library/Application Support/MatPhoto`): die Liste der Bibliotheken und
Vorgaben (`matphoto.db`), Passwörter und Anmeldungen (geschützt mit DPAPI bzw. Schlüsselbund), die Einstellungen und je
Bibliothek ihr Index (`libraries/<id>/index.db`) und die großen Vorschauen. Mit der MatCloud sind Bibliotheken (ohne Passwörter)
und Vorgaben auf allen Computern gleich.

Die **Vektoren der Suche nach Bedeutung** (KI) stehen im Index (Tabelle `Embedding`: Foto, Modell, Prüfsumme des Textes, Vektor) – sie
sind ein Zwischenspeicher wie der Rest des Index: MatPhoto macht sie aus Titel, Beschreibung, Stichwörtern und Album neu, sobald sich
der Text eines Fotos ändert oder ein anderes Textmodell gewählt ist. In die Bibliothek kommt nur, was die KI schreibt (XMP, s. o.).

Die **Aufträge an MatPixel** („In MatPixel öffnen“) liegen unter `matpixel/<zufälliger Name>/` im Datenordner, nie in der Bibliothek: `photo.jpg` oder
`photo.png` (das Foto entwickelt, in voller Größe, aufrecht, sRGB), `order.mpedit`, was MatPixel antwortet (`result.jpg` oder `result.png`, danach
`result.json` – MatPixels `docs/EDIT.md`, „On one computer: an order file“) und `matphoto.json`, MatPhotos eigene Notiz: Bibliothek, Foto und Album, was die
Kopie übernimmt, das zuletzt übernommene Ergebnis und die Kopie, die daraus wurde. Ein Auftrag geht nach 30 Tagen – einer, dessen Ergebnis noch auf seine
Bibliothek wartet, erst danach. Die **Kopie** in der Bibliothek ist ein Foto wie jedes andere, `IMG_2041 (bearbeitet).jpg` neben dem Original: im
EXIF dessen Aufnahmezeit, Kamera und Ort (Ausrichtung 1, ohne die kleine Vorschau), in ihrer XMP-Datei dessen `dc:title`, `dc:description`, Stichwörter,
`dc:creator` und `dc:rights` – nicht seine Sterne, Markierung, Farbe, Gesichter und Entwicklung. Das nächste Ergebnis desselben Auftrags ersetzt die Datei der Kopie
(ihre XMP-Datei bleibt; wird aus dem JPEG ein PNG, wechseln beide den Namen: Journal `Moved`), aber nie eine, die inzwischen jemand anders geschrieben hat: Dann
entsteht eine weitere Kopie mit Nummer.

Die **Gesichter** (Tabellen `Face`, `Person`, `FaceRejection`, `FaceLook`) stehen ebenfalls nur im Index: wo ein Gesicht ist, seine
**Merkmale** (128 Zahlen des Modells SFace – biometrische Daten, die den Computer nie verlassen), seine Person und wer es nicht ist. Die
Erkennung ist aus, bis jemand sie in den Einstellungen (Tab Personen) einschaltet; dann lädt MatPhoto einmal die beiden Modelle
(YuNet und SFace aus dem OpenCV Model Zoo, zusammen etwa 37 MB, mit SHA-256 geprüft) nach `models/` im Datenordner. Die Namen aus
den XMP-Dateien (s. o.) zeigt MatPhoto auch ohne Erkennung.
