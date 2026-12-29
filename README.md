<p align="center"><img src="branding/png/matphoto-full.png" alt="MatPhoto" width="420"></p>

# MatPhoto

**Fotos verwalten und entwickeln – für Windows, macOS und Linux.** Eine Alternative zu Adobe Lightroom ohne Katalog, den nur ein Computer
lesen kann: Deine Fotos liegen in lesbaren Album-Ordnern (`2024/2024.07.14 Sommer am See`), Bewertungen, Markierungen, Stichwörter
und Entwicklungen stehen in XMP-Dateien neben den Fotos. Eine Bibliothek kann ein Ordner auf diesem Computer sein, eine Freigabe auf
der **NAS** – dann sehen **mehrere Computer zugleich dieselbe Bibliothek** – oder eine Bibliothek in **MatPhoto**.

![Alle Fotos](docs/images/main-photos-light.png)

## Was MatPhoto kann

- **Bibliotheken** auf diesem Computer, auf einer SMB-Freigabe (NAS) oder in MatPhoto; mehrere Bibliotheken, eine ist geöffnet
  (Wechsel in der Titelleiste). **In MatPhoto öffnen** zeigt eine MatPhoto-Bibliothek im Browser (ihre Alben in MatPhoto) – in der
  Liste der Bibliotheken, im Formular neben „Im Browser anmelden“ und in der Fotoansicht für das Foto (MatPhotos Betrachter).
- **Seitenleiste** wie in Fotos und MatPhoto: Alle Fotos, Favoriten, Bearbeitet, Entdecken, die **Alben als Baum** ihrer Ordner (Jahre, darin die
  Alben), die **Sammlungen**, darunter Bibliotheken und Einstellungen – Fotos aus dem Raster auf ein Album oder eine Sammlung ziehen verschiebt bzw.
  fügt hinzu, auf „Alben“ oder „+“ gezogen kommen sie in ein neues Album. **Importieren** ist ein Knopf von Alle Fotos, **Abgelehnt** und **Papierkorb** stehen dort unter „…“; Personen gehören zu Entdecken,
  die Vorgaben zu den Einstellungen. Jede dieser Seiten führt oben zurück („‹ Alle Fotos“, „‹ Entdecken“).
- **Fotos in Alben:** alle gewählten Fotos auf einmal ziehen oder **Verschieben nach …** (zuerst die zuletzt verwendeten Alben, dann die von denselben Tagen);
  **Neues Album aus Auswahl** schlägt Datum und Ort vor. Danach steht **Rückgängig** bereit (auch Strg/⌘+Z), ein langes Verschieben zeigt den Fortschritt und lässt
  sich abbrechen. Rechtsklick auf ein Album oder „…“ neben seinem Titel: Umbenennen, Verschieben nach …, Zusammenführen mit …, In den Papierkorb.
- **Raster** mit Suche (Name, Album, Ort – München wie Munich –, Stichwort, Kamera), Filtern (Sterne, Favorit/abgelehnt, Farbe, Person), Sortierung und frei
  wählbarer Größe; virtualisiert, auch für 100.000 Fotos.
- **Markieren wie in Lightroom**: 0–5 Sterne, Favorit (P), abgelehnt (X), Farben (6–9), Stichwörter mit Hierarchie
  (`Familie|Julius`), Titel und Beschreibung – für ein Foto oder alle gewählten.
- **Abgelehnt = Wegwerf-Foto** (X, wie in Lightroom): abgelehnte Fotos gehören nicht zu den Erinnerungen – Alle Fotos, Favoriten, Entdecken,
  die Personen, die Titelbilder und die Suche lassen sie aus; im Album stehen sie blass („Abgelehnte ausblenden“), unter **Abgelehnt** (Alle Fotos › „…“) alle
  zusammen mit **Alle in den Papierkorb**. Auf Wunsch kommen sie nach 7, 30 oder 90 Tagen von selbst in den Papierkorb (Bibliothek bearbeiten;
  der Zeitpunkt steht als `thixphoto:RejectedAt` in der XMP-Datei, so zählt jeder Computer gleich).
- **Fotoansicht** – Betrachter und Editor in einem: das Foto so groß wie möglich, **Zoom** (Mausrad und Touchpad stufenlos,
  Doppelklick, Z, bis 400 %; 100 % ist ein Pixel des Fotos auf einem Pixel des Bildschirms, in voller Auflösung – beim Ändern bleibt
  das scharfe Bild stehen, bis die volle Auflösung neu gerechnet ist; ausgezoomt zeigt es die Änderung sofort) und Verschieben, **Vorher | Nachher** mit Trennlinie (Y; nur
  vorher, solange V gedrückt ist), Rückgängig und Wiederholen, Drehen (Strg+← →, im Raster genauso; der Zuschnitt dreht mit), Spiegeln und **Zuschneiden am Foto**
  (Rahmen ziehen und verschieben, Seitenverhältnis hoch oder quer, Ausrichten – gespeichert erst mit „Fertig“; wer die Ansicht,
  das Foto oder die Bibliothek wechselt, bricht ab; ein Wechsel der Bibliothek schließt die Fotoansicht) direkt in der Leiste; Filmstreifen und das Panel „Bearbeiten“ lassen sich
  ausblenden (E, F: nur das Foto – dann klappt auch das Menü ein). Was passiert (eine Kopie, ein Fehler, der Assistent), steht kurz
  über dem Foto, auch ohne Panel.
- **Verbessern** – der erste Reiter der Fotoansicht, für die meisten Fotos genug: **Verstärken**, Himmel, Goldene Stunde, Dunst, Laub und
  Grün, Belichtung und Vignette, darunter **Zurücksetzen**; unter dem Foto (dort, wo sonst der Filmstreifen steht) acht Vorschauen, ein
  Klick wendet den Look an. Es sind dieselben Werte wie unter „Bearbeiten“.
- **Bearbeiten** (nicht-destruktiv): alle Regler in Gruppen wie bei Luminar: **Wesentliches** (**Verstärken** – ein Regler für Licht, Farbe und
  Details nach dem, was das Foto braucht –, Belichtung, Kontrast, Lichter, Tiefen, Weiß, Schwarz), **Farbe**, **Landschaft** (**Himmel**,
  **Goldene Stunde**, **Laub und Grün**, Dunst), **Kreativ** (**Farbstimmung** der Tiefen und Lichter, **Leuchten**, **Filmkorn**, Vignette),
  **Details** (**Struktur**, Klarheit, Schärfen, **Rauschen entfernen**), Geometrie; Histogramm, Rückgängig (Strg+Z), Entwicklung
  kopieren und einfügen.
- **Looks**: 22 Looks in sechs Gruppen (Wesentlich, Landschaft, Stimmung, Film, Schwarzweiß, Porträt) und die eigenen Vorgaben – als
  Vorschau am eigenen Foto, mit **Stärke**-Regler; „**Für dieses Foto**“ schlägt die passenden vor (nach Stichwörtern, Titel und
  Beschreibung – auch denen der KI – und nach Licht und Himmel des Fotos). In der Schnellentwicklung für viele Fotos auf einmal.
- **KI-Assistent** beim Entwickeln: in eigenen Worten sagen, wie das Foto werden soll („wärmer und etwas dramatischer“, Enter fragt) –
  die lokale KI stellt die Regler, die sie ändern will; was du inzwischen änderst, bleibt.
- **Wo wird gespeichert?** Sofort und automatisch in der XMP-Datei neben dem Foto (in MatPhoto auf dem Server); die Anzeige
  „Gespeichert · Original unverändert“ oben und die Zeile über den Werkzeugen sagen es. Das **Original bleibt immer unverändert**;
  MatPhoto und MatPhoto auf den anderen Computern sehen die Entwicklung. Ein entwickeltes Bild machen **Exportieren** oder
  **Kopie speichern** (ein JPEG „… (bearbeitet).jpg“ neben dem Original im Album) – beide unten im Panel (die Kopie nicht unter „Verbessern“).
- **RAW** (DNG, CR2/CR3, NEF, ARW, RAF, ORF, RW2 …), HEIC, AVIF, TIFF, JPEG XL, Videos. Auf Macs mit Intel-Prozessor liest MatPhoto
  JPEG, PNG, WebP, GIF und BMP; RAW, HEIC und TIFF brauchen dort ImageMagick, das es für Intel-Macs nicht mehr gibt.
- **Importieren** von Speicherkarte oder Ordner wie in MatPhoto: MatPhoto schlägt die Alben vor – Fotos, die zeitlich und
  örtlich nah sind, zusammen, benannt nach dem Ort in der Sprache des Programms (München, nicht Munich; offline, Orte von GeoNames), ein benannter Ordner als ein Album, Bildschirmfotos
  je Monat – mit Vorschaubildern; jede Gruppe in ein neues oder ein vorhandenes Album, neue Alben auch in einem anderen Album. Alben
  und Fotos überspringen, Fotos verschieben (Menü, Ziehen, mehrere auf einmal), Alben zusammenführen, ein neues Album aus der Auswahl,
  ein Foto groß ansehen (Doppelklick, ← →).
  Was die Bibliothek schon hat, erkennt es am Inhalt, auch unter anderem Namen. Kopiert oder verschiebt (die Karte wird leer) mit
  XMP-Dateien und Dateizeit; die letzten Importe stehen auf der Seite.
- **Wartet auf dich** (die Zahl steht über Alle Fotos)**:** der Importordner `Imports` der Bibliothek (etwa die NAS-Sicherung des iPhones) – Einsortieren verschiebt die
  Dateien innerhalb der Bibliothek in Alben; Übersprungenes wartet weiter. In einer MatPhoto-Bibliothek sortiert MatPhoto selbst ein:
  dieselbe Prüfung hier, offene Prüfungen mit „Weiter prüfen“, „Für später speichern“ und „Import abbrechen“.
- **In MatPixel öffnen** (Rechtsklick im Raster, Fotoansicht): malen, retuschieren, freistellen in MatPixel – was dort gespeichert wird, liegt als „… (bearbeitet)“ neben dem Original im Album.
- **Exportieren** als JPEG, PNG oder WebP mit Größe, Qualität, Dateinamen aus Platzhaltern und Wasserzeichen – Datum, Kamera und Ort
  gehen mit.
- **Alben** (anlegen, umbenennen, löschen), **Sammlungen** (von Hand oder intelligent nach Regeln), **Papierkorb** der Bibliothek (Alle Fotos › „…“).
- **Lokale KI** (wie der AutoTagger von IMatch): ein Modell auf deinem Computer – **Ollama** oder **LM Studio**, auf Wunsch jeder
  andere Dienst mit der OpenAI-API – schaut sich Fotos an und schreibt **Titel, Beschreibung und Stichwörter** in ihre XMP-Dateien
  (lesbar für Lightroom, IMatch und jedes andere Programm); was du selbst geschrieben hast, bleibt. Auf Wunsch gleich beim Import,
  im Hintergrund. Die **Suche nach Bedeutung** findet Fotos auch mit anderen Wörtern: „baden“ findet den Badesee und das Meer.
  Mit Ollama oder LM Studio verlassen die Fotos den Computer nicht.
- **Entdecken** (wie in MatPhoto): Alben, die MatPhoto selbst bildet – **Orte** (Städte und Länder aus den GPS-Positionen, offline, auf Deutsch in einem deutschen Programm),
  **Arten** (Videos, Bildschirmfotos, Selfies, Panoramen, Live Photos, Animationen, RAW-Fotos, ohne Datum, ohne Ort), **Jahre** und
  **Kameras**, jedes als Karte mit dem neuesten Foto und der Anzahl; oben die Personen mit den meisten Fotos („Alle anzeigen“ öffnet die Seite Personen). Eine Karte öffnet ihre
  Fotos im Raster. Für jede Bibliothek – Ordner, NAS und MatPhoto – aus dem Index auf diesem Computer. In einer MatPhoto-Bibliothek
  kennt MatPhoto Bildschirmfotos nur am Namen; „Animationen“ und „Ohne Datum“ fehlen dort, weil MatPhoto sie den Apps nicht sagt.
- **Personen** (wie MatPhoto, ohne Cloud): MatPhoto findet die Gesichter auf den Fotos – auf diesem Computer, im Hintergrund nach
  Import und Scan – und fasst sie zu Personen zusammen; ein neues Gesicht kommt zur Person des ähnlichsten Gesichts, so werden Kind und
  Erwachsener eine Person. Auf der Seite **Personen** (Entdecken › „Alle anzeigen“) benennen, „**Dieselbe Person wie …**“, Gesichter **verschieben**, „**Nicht diese
  Person**“, **vergessen**; im Raster nach einer Person filtern, im Infobereich die Gesichter eines Fotos benennen. Ein Name kommt als
  Gesichtsbereich (MWG) in die XMP-Datei: andere Computer, **MatPhoto**, **Lightroom** und **digiKam** sehen ihn. Aus, bis du sie unter
  Einstellungen › Personen einschaltest (dann lädt MatPhoto einmal zwei Modelle, etwa 37 MB).
- **Mehrere Computer, eine Bibliothek**: Jeder Computer schreibt sein eigenes Änderungsprotokoll in die Bibliothek; was am PC
  bewertet wird, steht Sekunden später auf dem Laptop – ohne Datenbank auf der NAS. Das Format ist offen:
  [docs/FORMAT.md](docs/FORMAT.md).
- **Vorgaben** für Entwicklung und Export unter Einstellungen › Vorgaben.
- **MatCloud**: Bibliotheken (ohne Passwörter) und Vorgaben sind auf allen deinen Computern gleich.
- **Schließen** beendet MatPhoto. Mit „Anwendung ins Tray minimieren“ (Einstellungen › Allgemein, Setup, MatLauncher; standardmäßig aus)
  läuft es stattdessen im Infobereich / in der Menüleiste weiter und hält die Bibliothek aktuell, auf dem Mac nur mit offenem Fenster im
  Dock. Startet auf Wunsch mit der Anmeldung (mit der Tray-Option still im Infobereich); **Updates** kommen von selbst (OTA), auf Wunsch
  vollautomatisch.

| Verbessern | Verbessern, dunkel |
|---|---|
| ![Verbessern](docs/images/main-develop-enhance-light.png) | ![Verbessern dunkel](docs/images/main-develop-enhance-dark.png) |
| **Bearbeiten** | **Looks** |
| ![Bearbeiten](docs/images/main-develop-light.png) | ![Looks](docs/images/main-develop-looks-light.png) |
| **Vorher \| Nachher** | **Zuschneiden am Foto** |
| ![Vergleichen](docs/images/main-develop-compare-light.png) | ![Zuschneiden](docs/images/main-develop-crop-light.png) |
| **Entdecken** | **Dunkel** |
| ![Entdecken](docs/images/main-explore-light.png) | ![Entdecken dunkel](docs/images/main-explore-dark.png) |
| **Personen** | **Eine Person** |
| ![Personen](docs/images/main-people-light.png) | ![Person](docs/images/main-person-light.png) |
| **Nur das Foto (F)** | **Alben** |
| ![Betrachter](docs/images/main-viewer-dark.png) | ![Alben](docs/images/main-albums-light.png) |
| **Bibliothek auf der NAS** | **Dunkel** |
| ![Bibliothek](docs/images/main-library-connection-light.png) | ![Dunkel](docs/images/main-photos-dark.png) |
| **Importieren: Alben nach Zeit und Ort** | **Wartet auf dich** |
| ![Import prüfen](docs/images/main-import-review-light.png) | ![Importieren](docs/images/main-import-light.png) |
| **Einsortieren: Fotos auswählen und verschieben** | **Ein Foto der Prüfung groß** |
| ![Einsortieren](docs/images/main-import-sort-light.png) | ![Foto groß](docs/images/main-import-viewer-light.png) |

## Installieren

Die neueste Version steht unter [Releases](https://github.com/Real-TTX/MatPhotoDesktop/releases):

- **Windows**: `MatPhotoSetup.exe` herunterladen und starten – installiert für dein Benutzerkonto, ohne Administratorrechte.
- **macOS**: `MatPhoto-macOS-arm64.dmg` (Apple Silicon) bzw. `-x64.dmg` (Intel) öffnen und MatPhoto in „Programme“ ziehen. Ohne
  Apple-Signatur fragt macOS beim ersten Start einmal nach (Rechtsklick › Öffnen).
- **Linux** (x64): `MatPhoto-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder. Videos spielt diese Fassung nicht ab.

Kanäle: **Release** (Branch `main`, Version `0.1.<build>-<datum>`) und **Nightly** (Branch `dev`, `nightly-<build>-<datum>`); lokale
Builds heißen `local-<datum>`. Die Version steht unten links im Menü – ein Klick öffnet „Über MatPhoto“.

## Erste Schritte

1. **Bibliothek anlegen**: Ordner wählen (z. B. `D:\Fotos`) oder die Freigabe der NAS (`\\nas\fotos`) mit Benutzer und Passwort –
   oder bei MatPhoto im Browser anmelden und die Bibliothek wählen.
2. MatPhoto liest die Ordner, die Vorschaubilder entstehen im Hintergrund.
3. **Importieren** (der Knopf über Alle Fotos, Strg+I) holt neue Fotos von der Karte in passende Alben.
4. Doppelklick oder Enter öffnet die **Fotoansicht**; Esc geht zurück.
5. **KI** (optional): [Ollama](https://ollama.com) installieren, `ollama pull gemma3` (sieht Bilder) und `ollama pull embeddinggemma`
   (für die Suche nach Bedeutung), dann Einstellungen › KI › „Verbindung prüfen“ und Speichern. Fotos wählen und „Mit KI beschreiben“;
   in der Suche „Nach Bedeutung“ einschalten. Ohne passende Grafikkarte rechnet Ollama auf dem Prozessor: gemma3 braucht dann etwa
   25 Sekunden je Foto (Ryzen mit Radeon 610M, 32 GB RAM), mit Grafikkarte nur wenige.

Tastenkürzel: Strg/⌘+1 Alle Fotos, +2 Favoriten, +3 Alben, +4 Sammlungen, +I Importieren, +, Einstellungen, +B Menü einklappen,
+Z letztes Verschieben rückgängig (Raster, Alben), F5 neu einlesen; im Raster und beim Entwickeln 0–5 Sterne, P / X / U Markierung, 6–9 Farbe, D Entwickeln, I Informationen,
Strg/⌘+Umschalt+C/V Entwicklung kopieren/einfügen, Strg/⌘+[ / ] drehen, Strg/⌘+E Exportieren, Entf Papierkorb. In der Fotoansicht:
← / → Fotos, Strg/⌘+← / → drehen, Strg/⌘+Z / Y rückgängig / wiederholen, V (oder ) gedrückt halten: vorher, Y vergleichen, Z und + / −
Zoom, R zuschneiden (Enter Fertig, Esc Abbrechen, X Hoch/Quer), E Panel, F nur das Foto. Kombinationen mit AltGr drehen nie.

## Für Administratoren

Richtlinien (Windows `HKLM\SOFTWARE\Policies\MatPhoto`, macOS Konfigurationsprofil `info.schmoldt.matphoto.desktop`):
`LockConfiguration`, `DisableCloud`, `DisableUpdates`, `DisableDelete`, `DisableMatPhoto`, `DisableAi` (keine Fotos an ein Modell, keine
Suche nach Bedeutung). Stille Installation:
`MatPhotoSetup.exe --quiet [--autostart=yes|no] [--desktop-shortcut=yes|no] [--automatic-updates=yes|no] [--minimize-to-tray=yes|no] [--start]`
(standardmäßig: Autostart und Tray aus, Verknüpfung und automatische Updates an),
Deinstallation `--uninstall --quiet`.

## Entwicklung

.NET 10, Avalonia 11.3 mit MatDesktop, SkiaSharp, Magick.NET (ImageMagick + LibRaw), MetadataExtractor, SQLite.

```powershell
dotnet build MatPhoto.slnx
```

```powershell
dotnet test MatPhoto.slnx
```

```powershell
dotnet run --project src/MatPhoto -- --snapshot docs/images
```

Aufbau, Regeln und Schnittstellen: [CLAUDE.md](CLAUDE.md). Die Schnittstelle, die MatPhoto für MatPhoto bereitstellt:
[docs/MATPHOTO-API.md](docs/MATPHOTO-API.md).

© Matthias Schmoldt
