# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatPhoto is

A **photo library and editor** for **Windows, macOS and Linux** (desktop app with a window; a tray / menu bar icon with "Anwendung ins Tray minimieren") – an alternative to
Adobe Lightroom without a catalog only one computer can read. A **library** is a folder of human-readable album folders
(`2024/2024.07.14 Sommer am See`) with an **XMP sidecar** beside each photo (rating, flag, colour label, keywords, title, caption,
non-destructive development) and `.thixphoto/` (manifest, collections, per-device journals, shared thumbnails, trash) –
[docs/FORMAT.md](docs/FORMAT.md). A library lives in a **folder** here, on an **SMB share** (several computers open the same NAS
library at once) or in **MatPhoto** (its app API: [docs/MATPHOTO-API.md](docs/MATPHOTO-API.md)). **MatCloud**
(sibling repository `../MatCloud`, app id `photo`, the general sync) keeps libraries (never passwords or tokens) and presets the same on
every device. **Local AI** (like IMatch's AutoTagger): a model in Ollama / LM Studio / any OpenAI-compatible service describes photos
(title, description, keywords into the XMP) and makes the search by meaning possible (text embeddings, cosine). UI in **German and English**
(MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Allgemein) overrides it at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`CloudSyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop 0.6.8** (the desktop toolkit of MatDesign, branch `matdesktop-0.6`: German and English of 0.6 – MatLanguage –, the ribbon line, the window placement, the macOS fixes of 0.5, MatLegacyInstall of 0.5.2 and the short socket path of MatSingleInstance of 0.5.3), SQLite
(Microsoft.Data.Sqlite), **SkiaSharp 2.88** (decode, develop, encode – use the 2.88 APIs), **Magick.NET-Q8** (HEIC, TIFF, RAW via
LibRaw, EXIF writing; optional at run time: `MagickSupport.IsAvailable` – Magick.NET 15 has no native library for Intel Macs, there
MatPhoto reads only what Skia reads, the sample photos have no EXIF and `[MagickFact]` tests are skipped), **MetadataExtractor** (EXIF, XMP, QuickTime),
**FFmpeg 9 (avcodec 63) through FFmpeg.AutoGen 9.0.1.1** and **OpenAL Soft** for videos (our own LGPL build, optional at run time:
`VideoSupport.IsAvailable` – without the libraries photos work and videos show their icon). The scaffolding (setup, updates, autostart, tray, self test,
snapshots, CI) comes from ThixSync; the app follows MatDesign's rules DESK, TRAY, SETUP.

Tray-Standard (entschieden 13.12.2026): "Anwendung ins Tray minimieren" off, autostart off (new installations; a settings.json without
the value reads it as off, an autostart already set up stays).

## Build / run / test

- `dotnet build MatPhoto.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`,
  elsewhere `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test MatPhoto.slnx`:
  - `tests/MatPhoto.Tests` (no UI): a file somebody reads replaced all the same (`FileSwapTests`), the format (`FormatTests`: album names, XMP round trip incl. foreign properties and Adobe-named
    sidecars, journals, media types), folder libraries (`LibraryTests`: read, search – a place by the name the index keeps, its German name and its country; a German name only the towns that have it: "Neapel" is not Naples, Florida –, marks into XMP + journal, **two computers on one
    share** via `TestData.UseComputer`, scan of foreign changes, albums, trash, collections, export, policies), another library opened
    while work runs (`LibrarySwitchTests`: two libraries of the same samples – the same ids –, the AI's answer and the background description
    after an import never landing in the library opened meanwhile, `LibraryService.RunInAsync` ending with it), the import (`ImportTests`:
    MatPhoto's content hash (a photo whole, a large video by its size and ends), towns offline (60 km; named in the language of the program – München,
    Bayern, Deutschland, Bussolengo without a German name; Munich, Bavaria, Germany in English – and found by both names; the towns of before kept – Saalfelden,
    Bludenz, Vitebsk – and the German name of today – "Kastilien-La Mancha", Sparta, Goleta, Liberec as they are –; no word of an administration – Rødovre,
    Iloilo, Macerata, Ibiza, East Brunswick, "Mexiko-Stadt" kept; the regions Wien, Lissabon, Berlin, Aichi, Antioquia, Thimphu, Machakos, "Nghệ An Province"
    as kept, "Karlsbader Region", "Oblast Kiew" beside "Stadt Kiew", "Oblast Moskau" –, no ancient name or other place – Akhisar, Aydın, Xincheng, Qingnian,
    Gubin, Siwa –, no other spelling of the kept name, a test per rule – punctuation (Saint-Louis, King's Lynn, Lee's Summit, Sharm el-Sheikh, Montecatini-Terme;
    Sankt Petersburg, St. Pölten, St. Gallen kept), more words (Sutton Coldfield, Uccle, Wil, Montreuil, Palma, Mestre, Kushiro, the region Hamburg; Biel,
    Vitoria kept), marks (Osaka, Kyoto, Cadiz, Lankaran, Ciriè, Chisinau; Brügge, Namür, Meißen kept), the countries German renames no towns of (Meerut, Hoi An,
    Kaneohe, Acapulco de Juárez, Kalgoorlie, Waikato Region; Neu-Delhi, Mexiko-Stadt, Ho-Chi-Minh-Stadt, Kalifornien, Schottland, Neufundland und Labrador of
    the fixes), the doubtful ones fixed (Oświęcim – "Auschwitz" finds no town –, Baltiysk, Zelenogradsk, Lüshun, Samarkand, Bengasi, the regions of Gomel,
    Nairobi and Zhetysu as kept, Zentraljava) –, the German names German really says (München … Gallipoli)), albums by time
    (8 h on another day) and distance (50 km after an hour) named after the town, a named folder as one album (a year: its first photo of that
    year, none: the name as it is), screenshots per month, files without a date apart (named in the language of the program – Bildschirmfotos/Screenshots,
    Ohne Datum/Undated – and put into the album of that month or day of either name, never another album of the day; an English program's screenshot into a
    German one's "Bildschirmfotos"), the album of the day the library has (also by the other name of its town: "Lisbon" of an import of before for "Lissabon"), a photo the
    library has found under another name and twice on a card once – only the library's photos of a card's sizes hashed, the hash kept in the
    index and forgotten by the scan when the file changed –, new albums inside an album, a group into an album, a place gone told at "Into",
    sidecar and file time carried, moving emptying the card (sidecars, Adobe's too, folders left with system leftovers) and keeping what
    was not imported, the history; the rules of the inbox (`InboxRulesTests`: MatPhoto's JSON both ways and its fields, the first rule that fits,
    the file of a folder library, the review's reasons and fates – rejected with its moment, discarded left on the card or into the library's trash under
    `Imports/` with its sidecar (brought back it waits there), a group discarded whole, a skipped album waiting with what a rule discards while a file the
    person discarded goes, into MatPhoto the system's trash only where there surely is one –, a MatPhoto library's rules through `FakeMatPhoto` and its marks, an older
    MatPhoto; step 4 with a stand-in model – the mean colour as the embedding –: a receipt rejected, the next one discarded by "ähnlich", a word, off on
    this computer nothing; with `MATPHOTO_IMAGE_MODEL` the real model); the import folder and the review's editing (`ImportSortingTests`: `Imports` (any case)
    never scanned, never an album or a target, an index of before losing its rows – scanned at once at the opening (`ImportService.ImportsLeftIndex`), the row of a
    sorted photo gone at once –; "Wartet auf dich" by the folders below it; a waiting folder sorted within
    the library – no folder albums, moved with its sidecar, a journal line `Moved` another computer takes, skipped files waiting, discarded and known files into
    the library's trash, month folders gone (also with Synology's `@eaDir` in them), the device's folder kept, a photo whose sidecar cannot follow imported all
    the same –; a folder around the library or in it refused, a neighbour of a longer name not; a run
    stopped halfway leaving no empty album and the rest imported once (`Remaining`); skip against a rule's fate; `MoveItems`/`NewGroup`/`Merge`, a file with
    only its file time naming no day); MatPhoto's import of a MatPhoto
    library (`MatPhotoImportTests` against `FakeMatPhoto.Import.cs`: the rows of this library, an open review reopened (also a row without its token), the
    review both ways (`MatPhotoImports`: albums, files, skip, "Aussortieren", duplicates, the albums of this library with their ids, only what changed sent, the
    nulls on the wire), a waiting folder sorted end to end – asked while it analyses, a rename and a skip sent with the decision before a move, a new album, a
    merge, the run with what still waits – its new photos waited for until MatPhoto's scan recorded them (`FakeMatPhoto.ScanRoundsAfterRun`), a scan that does not
    come given up after `ImportService.ServerArrivalPatience` –, the history (named after its folder and of this library only; an older MatPhoto: its storage's
    name, every library) –, a skipped album as MatPhoto runs it (a rule's discard holds, a photo the person imports comes in, a rule's rejection waits), an
    album of another library kept through every decision, MatPhoto's target folder kept, a refused decision saving nothing (an album without a name on every decide), "Für später speichern" and a cancel (twice), an
    upload still collecting, an older MatPhoto (told only by its missing `canSkip`; an unknown group id passed over) and one without the import API – the fake
    answers like MatPhoto's `AppLibrary.Import`: a route MatPhoto does not have is 401 without JSON, an import of an import folder is `inbox`, never
    `inPlace`); into MatPhoto the sidecar in the upload (an older MatPhoto: the marks put after it), `contentHash` saving
    every download and MatPhoto's own duplicate answer leaving the card as it is), albums inside
    albums (`AlbumNestingTests`: a move with photos, sidecars and the albums inside, back to "Oberste Ebene", what is refused (also hidden
    folders and the trash that are there on disk, a year's name at the top – in a library without year folders too –, a folder the index still
    knows but another computer put into the trash or Explorer removed: nothing made again), the form's one move of name + place, a name taken
    told at the field that changed, an album at the top of a library with year folders keeping its place, a library without year folders, one
    naming albums day first, a year folder with photos of its own neither renamed nor moved, what a delete takes along, a year folder a move or a delete left
    empty (going with a `.DS_Store`, `Thumbs.db`, `desktop.ini`, `@eaDir` in it; one a file of another program keeps, or its own photos moved or
    trashed left, staying in the list to be deleted – on every computer), a move into a new year folder that fails (a photo open in another program on
    Windows, the album gone meanwhile) leaving no year folder, a second computer and a MatPhoto library (`albums/rename`, the feed) ending with the same index, an album trashed and made again
    (and moved) keeping on another computer only what is in it now, a share away for a moment while lines are read changing nothing in the
    index and the lines read again taken once (a freed name taken again, a photo moved before an album – `FolderSource.JournalReadForTests`),
    an album moved elsewhere into a folder this computer moved meanwhile keeping its photos until the library is read again
    (`CatalogStore.ScanWanted`), a rename of only the case failing halfway leaving the album as it was (`FolderSource.CaseRenameForTests`), in
    MatPhoto an album another device put into the trash taking no album and not made again (`GET albums` before), leaving the index at the
    next poll – also an empty one, and one beside other news by `albumsChanged` –, a folder whose name MatPhoto would not give no place and not moved, one longer than a title (121 characters and more: MatPhoto takes any length) renamed, moved and a place), the moves (`SafeMoveTests`: a move and a trash with a file open in another program going on with the others, with the journal, the collections and
    another computer right and the photo that stayed named; a Live Photo moved, trashed and brought back with its video under one free name, whole when
    its video cannot move, its RAW with it whichever goes first, imported under one name with its RAW beside a stranger's photo of that name; no year folder and no album that is gone as a
    target; Adobe's sidecar shared by two photos), photos into albums and back (`AlbumStepTests`: "Rückgängig" giving photos of several
    albums back each to its own under the old name with the collections, never an album another computer removed, a photo that went on named; a new album of
    photos named by their day and town, gone again with undo or when no photo could go into it; an album renamed and moved going back with the year folder of the
    new name; a merge that loses no file – names there already, albums inside –, leaves what cannot move and a foreign file, and its undo; a move stopped halfway
    saying what moved (into MatPhoto between two blocks: `MatPhotoTests`); a rename stopped in its middle done whole; an undo while the library is away, or of an album that is held now, asked for again; the albums used last and of the same days first; the count of what waits),
    the develop engine (`DevelopTests`), MatPhoto against `FakeMatPhoto` (`MatPhotoTests`: the addresses of "In MatPhoto öffnen", also photos of one change feed that swap paths or take the
    path another one leaves; `Round4CoreTests`: `developRead` false and an unreachable MatPhoto copy nothing, the answer for one photo moves
    a moved photo and never brings back one moved or trashed while it was under way, an undeveloped stand-in picture is never kept; the fake
    speaks `developRead`, `X-MatPhoto-Picture: undeveloped`, `albums/rename` into another folder, `albums/trash`, MatPhoto's `CleanPath` of a path an
    app sends, an album trashed by another device or found by its scan, holds a single-photo GET and can be down), MatCloud against `FakeCloud` (`CloudSyncTests`),
    the AI against `FakeAi` (`AiTests`: OpenAI API with a chat that answers per album and concept vectors – the UI tests link it too;
    `RealAiTests` only with `MATPHOTO_REAL_AI=http://localhost:11434/v1`: a real model describes the samples, a report shows the
    similarities of nine searches – run it after changing the prompt, the embedding prefixes or the cut), MatPhoto's import against a real MatPhoto
    (`RealMatPhotoImportTests`, only with `MATPHOTO_REAL_SERVER`, `MATPHOTO_REAL_TOKEN`, `MATPHOTO_REAL_FOLDER`: below),
    setup/autostart/updates (`PlatformTests`), the faces (`FaceTests`: the port of MatPhoto's engine – the similarity onto the template, the grid of
    YuNet, the boxes that overlap, the RGB order of the pixels – and of its grouping, a child joining the grown-up through the most alike face; with
    `MATPHOTO_FACE_MODELS=<folder with the two .onnx>` the real models load and find nothing on a picture without a face), people (`PeopleTests`, faces
    from `FaceService.FindForTests`: grouped, a name into every sidecar as an MWG region with the centre and `stDim`, a journal line, another computer
    without the recognition reading the names, "Nicht diese Person" into the sidecar and respected after the file changed, a new photo of a named person
    named by itself, "Dieselbe Person wie" and a name another person has joining them, a face moved to a new name, forgetting; Lightroom's regions as
    elements read and a pet region kept, a star leaving the regions; `MatPhotoPeopleTests`: the names of MatPhoto's `marks.faces` as people, a star
    keeping them, naming refused), Entdecken (`ExploreTests`: the towns (Lissabon in German, Lisbon in English, the scope `place:PT/Lisbon` the same), countries, cameras and years of `SamplePhotos` with their numbers and the newest
    photo as the cover, every card's scope giving exactly its photos; the types from the files – a screenshot by its name, a GIF of two frames, files without a
    date, a panorama, a Live Photo, a RAW, a selfie of the front camera; an index of schema 7 getting its places at once and its types from one more read of
    the files without a camera; a MatPhoto library from its answers; MatPhoto's scope texts – the rejected sample photo P1050101 counts nowhere there),
    Abgelehnt (`RejectedTests`: `thixphoto:RejectedAt` written with the flag and gone with it, Lightroom's −1 without it, a moment without the flag or
    without its offset counting nothing, MatPhoto's `marks.rejectedAt` read the same; X from now on and kept by a star or X again, U taking it away – sidecar,
    journal, index; the exclusions per scope – Alle Fotos, the search unless the filter asks for "Abgelehnt", Entdecken's cards, numbers, covers and grids,
    a person's number, cover face and grid, the album and a collection with and without "Abgelehnte ausblenden", the album's cover –, the view Abgelehnt
    newest first; "Alle in den Papierkorb" and a library only read refusing it; the timer of a folder library – the manifest, not before its days, Lightroom's
    reject never, a second computer (`TestData.UseComputer`) trashing what it rejected and leaving a photo whose sidecar another program took out of
    "Abgelehnt", the first computer learning it from the journal, a photo brought back from the trash rejected from now on, off again; a folder library not open changed in its manifest, one not reachable showing
    nothing; a MatPhoto library: its `rejectedTrashDays` shown read only, the moment from its answers and the change feed, never sent, never trashed by
    MatPhoto, its trash for "Alle in den Papierkorb"; an older MatPhoto without both; an index of schema 8 reading only the sidecars of its rejected
    photos again), the video engine (`VideoTests`, `[VideoFact]`: skipped without the natives unless
    `MATPHOTO_REQUIRE_VIDEO=1`, which CI sets – the version/licence, the probe of every fixture (length, display size with SAR then the file's
    rotation, codecs, start time), exact seeks, VFR times, second 0 of a WMV and an MTS, bwdif, colours by matrix and range, the strip, the sound,
    broken and empty files, umlauts, a file moved and deleted while it is open, the GC and the callbacks, the watchdog over a read that hangs, the crash
    guard; the reading rules of `VideoEdit` without the engine), videos in a folder library (`VideoLibraryTests`: the poster tile and the facts with it,
    a phone's SAR, the turn of the sidecar, the poster key (turn, mirror, range, poster – never the sound or the length), Lightroom's values on a
    video not "bearbeitet", a poster of this computer's cache surviving the trimming and a second computer using the shared one without reading the
    video, a broken file and a voice memo, a video that crashed MatPhoto twice, thirty videos that hang never taking a photo's slot and giving their
    own back, an index set back to schema 5 by an older MatPhoto), the video format (`VideoFormatTests`: the strict number of the four video
    properties (one shared rule: five digits, nine decimals at most – the table MatPhoto has too, with the overflow and the long text), garbage in any value of a photo's or video's sidecar never making the read throw, the writing with at most three decimals, a round trip, marks and developments keeping them byte for
    byte, element forms and several descriptions, a photo ignoring them, Adobe's sidecar of a Live Photo staying the photo's, an edit into sidecar +
    journal + index and a second computer, only what the view changed going onto what the library has, a range under 0.1 s refused, a sidecar that
    cannot be read never written over, schema 6 → 7 reading the sidecars of videos again – a video that took the marks of its Live Photo's photo losing
    them), the lossless copy and the export of videos
    (`VideoExportTests`: a 3GP stays a 3GP from its keyframe, the sound removed, the turn in the header (also on a file's own turn), an AVI and an MTS
    (→ MKV, its only keyframe found by going back), WMV/mirror/a turned AVI refused, "Kopie speichern" keeping date, place and marks but the flag,
    "Standbild speichern" at the time of its frame and with the turn shown before it is saved, an export of originals and lossless copies – a folder
    library has no MatPhoto MP4 –, the end cut by decode time so the B-frames of the H.264 MOV keep their references, a read that fails midway leaving
    no copy and no `.part`), videos of a
    MatPhoto library (`MatPhotoVideoTests` against `FakeMatPhoto`'s videos: `video` of the answers in the index – the length, the edit, the turn
    and mirror, also after a star and through the change feed –, `PUT …/video` with only what changed and `null` clearing the end, a range under
    0.1 s refused here and MatPhoto's 400 with its field, a MatPhoto without the video API (or a PUT that is not there) locking the edit with
    "Zum Bearbeiten von Videos braucht MatPhoto ein Update.", a Viewer, an original downloaded once by three callers and the downloads kept under their
    limit, `play` and `render` through 202 and 422, `HttpRangeStream` keeping one response while reading on and failing as an IOException when the
    server stops sending or the sign-in is gone, ending with the input that reads it; a video MatPhoto has not read yet (every field `null`) and a
    sound alone; a video gone (MatPhoto's own 404) saying so without locking the edit, a bare 404 of a render of nothing; 503 and a queue that
    moves waited for, a preparation that stands still given up; `X-MatPhoto-Play` naming the file; a server that never answers holding nothing
    longer than the idle timeout; with `[VideoFact]` a large original read through ranges by the engine – a frame and a seek), the player (`PlayerTests`, `ManualClock` + `NullAudioOutput`, the clock moved only after the player's thread turned on its last time – `FfmpegVideoPlayer.Turns` –, so a busy runner makes them slower, never different; real time only in waits for a state, 10 s at most: frames in order by the
    sound's clock, the range and its end, the loop, frame steps also with VFR, a seek while playing and a keyframe seek while dragging, fifty openings and
    stops, a stop from its own event, a stop while a read hangs, no sound device, sound only, OpenAL through its `null` driver – `ALSOFT_DRIVERS=null`);
    the sound itself (`SoundTests`: what the player hands its output recorded and its tone measured – the 3GPs of phones with AMR-NB and AAC, mono at
    8 and 22 kHz, `h263-aac.3gp` and `mpeg4-amr.3gp` beside the others; a missing decoder or a resampler making silence or noise fails there);
    "In MatPixel öffnen" (`MatPixelTests`, MatPixel itself a fake that writes `result.jpg|png` and `result.json`: the order field by field, an untouched JPEG or PNG as its very
    file, a developed, a turned and a lossless one rendered, ten at most and no video, a library only read; the copy with the EXIF of the original – JPEG and PNG, read back
    by MatPhoto, the compressed picture byte for byte –, its words, never its stars; the next picture in its place with its marks, its thumbnail and its collections, also as a
    PNG; a restart in between, an index made anew, a deleted copy, one another program wrote, taken names, a moved and a trashed original, an undated one, a library closed, away
    or another one open, a file that is no picture and names that are paths, orders of 31 days; the program found from a folder and a bundle; `MatPixelServerTests` against
    `FakeMatPhoto`: `POST …/edited` with and without `copy`, a server down, a Viewer, an older MatPhoto – `WithoutEdited` – with the upload; the fake answers as MatPhoto's
    `EditedCopies`);
    `VideoSyncReport` only with `MATPHOTO_VIDEO_SYNC=<folder>` and alone (OpenAL's `wave` driver records what is played; the report compares the
    flash frames of `h263-amr.3gp` handed to the view with its beeps – run it after changing the player; `MATPHOTO_VIDEO_SAMPLE=<file>` plays one more; `MATPHOTO_VIDEO_DEVICE=<file>` plays a file through this computer's real sound device and
    writes `<file>.device-report.txt`). The **shared video fixtures** are in `tests/MatPhoto.Tests/Fixtures/Video` with
    `SHA256SUMS` (synthetic, made by its `make.sh` in a throwaway `linuxserver/ffmpeg` container on ve-docker-2 – never Docker Desktop here;
    MatPhoto copies the same bytes; never commit real videos). No internet, no accounts.
  - `tests/MatPhoto.UiTests`: the UI rendered headless (`WindowTests`: first start, grid keys writing XMP, panel (the place of a photo: "Ort Lissabon, Portugal"), menu tree, develop
    view writing sliders, album form, albums inside albums ("Liegt in" of the form – typing a name finds the place –, an album dragged in the
    menu – never into itself, also while a photo of it is open (the note over the photo saying so; beside Einstellungen and Über their message, every page a place for it, never the desktop), the album form beside the menu going on with it –, "Verschieben nach …" of the albums
    page – the moved album staying chosen there, also when dragged in the menu or moved by its form; a list keeping the row chosen on screen when a
    search goes –, an album at the top of the library
    keeping its place, the delete question naming the albums inside, the photos directly in the
    library folder as no album, a year folder with photos of its own neither edited, moved nor dragged, photos dropped on no year folder – a closed one opening under the drag, the
    album under the mouse marked, the message naming the photo that stayed –), smart collection, the import
    review (thumbnails loaded, places, "Neue Alben in", "Album" an album of the library, an album skipped, the history, the same card
    again with what the library has folded away), the KI tab with describing and the search by meaning, the photo view (a look and its
    strength, the crop frame, Esc out of cropping, before | after, zoom, E, the assistant, undo; the crop as a mode of its own – leaving it
    or switching the library writes nothing, never into another library –, the crop frame by pointer with and without a ratio, Enter in the
    crop bar and in the wish, the assistant's answer on the settings of now and dropped after leaving, undo per slider, turning with the
    crop, the full size kept while zoomed and never over the before view, wheel and zoom limits, the looks redrawn, a read-only library,
    "Nur das Foto" folding the menu, a photo whose size the index did not know; a star given while the next photo loads stays with its photo,
    a photo that cannot be read does not stop the develop of the next, zoomed out (or the full size failing) the change shows, back from a form
    opened while cropping, a library switch from the tray or the form takes the view away, a star, a keyword or a title of the grid of the library before never going into the one opened meanwhile, a crop started before the size is known, V while
    cropping, the before picture never beside another crop, turn or mirror, the zoom kept within the rounding of a preview, a change of the
    display scaling, an upright ratio on a panorama, Strg+← → turning in the grid; the saves one after the other – an undo while a save runs is
    written after it, a late save never lands on the next photo –, a full size that fails while newer settings wait, a saved narrow strip of a
    panorama taken again unchanged, the open library chosen again keeping the view, a paste right after a copy, a paste after a copy that could not
    read the development (nothing pasted, and it says so), turning with icons of its own; in a MatPhoto library (`FakeMatPhoto`, linked from the
    core tests) a copy of a development MatPhoto cannot read (nothing copied, the paste says so) and the photo view of one (a note, no preset
    until MatPhoto read it; the same while MatPhoto cannot be reached; "In MatPhoto öffnen" of the list, the form and the photo view)),
    every page light/dark); `PeopleWindowTests`: the people of the sidecars as cards (named first, the most photos first), a person renamed into
    the XMP files, a face ticked and "Nicht diese Person", the grid with the person filter and back to the person, a name another person has joining
    them; `ExploreWindowTests`: no item Personen in the menu, the people row with "Alle anzeigen" opening Personen on top of Entdecken (the menu on Entdecken, the link back; from elsewhere Esc leading to Entdecken), no people without them, the cards with their covers, a card opening the grid of its photos (Lisbon headed "Lissabon")
    and back, a library without photos; `InboxWindowTests`: the library form's tab "Import" (a rule added and filled, saved into `.thixphoto/inbox-rules.json`), the review with
  "Aussortieren" folded, "Aktion" per album, a photo rejected, "Alle verwerfen", one taken back out and the run; photos chosen with Ctrl/Shift and the bar,
  "Neues Album aus Auswahl" and its title, a photo dropped on another album, albums merged and skipped, "Dateien" kept and the result; an album of many photos
  making the tiles behind "+n" only when it is clicked, staying unfolded after an edit, Shift never choosing a photo behind it; "Wartet auf dich"
  sorting the import folder within the library (no "Dateien"), a review dropped when another library is opened, a sorted one only after a question ("Andere
  Quelle", another library, the end of MatPhoto); a MatPhoto library's "Wartet auf dich" with
  MatPhoto's review (a rename sent with the move, a new album, a merge, the viewer with MatPhoto's preview, the page left saving it and coming back to it, the
  run and its result, "Zuletzt importiert" from MatPhoto), an album of another library kept and "Neues Album" instead of a found one sent with the name shown,
  the review off while MatPhoto answers a move, another library opened from the window saving the review first and one opened while MatPhoto analyses stopping
  the asking without an error, a save refused as the page went keeping the edits with "Nicht in MatPhoto gespeichert", an upload under way said and left alone,
  an older MatPhoto said once and "Import abbrechen" asked; `RejectedWindowTests`: Abgelehnt from "…" of Alle Fotos (Alle Fotos the item of the menu, the link back) with the rejected photo not dimmed and "Alle in den
    Papierkorb" (asked first: cancelled nothing, confirmed both into the trash), X in the grid of all photos (the photo leaves it, the moment in the XMP
    file), the album with it dimmed and "Abgelehnte ausblenden" (remembered), U and X in the photo view, the library form changing the timer of a folder
    library in its manifest and showing MatPhoto's read only; the grids of all photos count 16 of the 17 samples (P1050101 is rejected);
    `SidebarLayoutTests`: the items of the menu and their order (Alle Fotos, Favoriten, Bearbeitet, Entdecken, Alben, Sammlungen, Bibliotheken,
    Einstellungen – nothing more), the menu without a library and without collections – Bibliotheken right below Sammlungen –, a long album tree scrolling with
    Bibliotheken and Einstellungen on screen (`MATPHOTO_SCREENSHOTS=<folder>` keeps the pictures);
    `NavigationWindowTests`: Importieren by the button of Alle Fotos and Ctrl/Cmd+I (Alle Fotos the item of the menu, the link back finding its search,
    Esc), Papierkorb and Abgelehnt from "…" and from elsewhere leading back to Alle Fotos, the presets as the tab Vorgaben of the settings (a preset saved
    back there with its message);
    `VideoWindowTests` (`FakeVideoPlayer` through `VideoService.PlayerFactory`, never a sound device): the tile's length, Enter opening the video
    view, the keys and the transport bar, stepping photo → video → photo in one list (the view replaced, going back to the grid), full screen and Esc,
    a library switch stopping the player, a video that cannot be played and no engine ("Mit dem Player des Systems öffnen"), no sound device and a
    turned file, the panel "Bearbeiten" (I/O/T, a turn with the mirror on as seen, Ton entfernen, undo, a time typed – all into the XMP file),
    in a MatPhoto library a video the engine cannot play opened from MatPhoto's rendition and the panel locked by an older MatPhoto, light/dark; with `[VideoFact]` the real engine: the poster in the grid and the real player with a `ManualClock` drawing into the view.
    `EnhanceWindowTests`: "Verbessern", the first tab of the photo view – its seven sliders, the same values in "Bearbeiten" and in the XMP file, a look clicked in the
    row below the photo, marked again after another photo, "Zurücksetzen" and undo, a double click on a name, the row in place of the filmstrip and turned with the
    photo, light/dark (`MATPHOTO_SCREENSHOTS=<folder>` keeps the pictures), a library only read;
    `MatPixelWindowTests`: "In MatPixel öffnen" in the menu of the grid (light/dark; no video, not in a library only read) and in the bar of the photo view (what a slider just
    changed goes along), the question without a MatPixel that takes orders – the download or MatLauncher –, the copy said, chosen in its album and in the filmstrip;
    `AlbumWindowTests`: a drag taking every chosen photo and saying how many, a click choosing one; the message of a move with "Rückgängig" and Ctrl/Cmd+Z;
    "Verschieben nach …" with its headings, the search and a new album named by what is typed; photos dropped on "Alben" opening the form with date and town;
    an album renamed, merged and trashed from "…" beside its title; the progress with "Abbrechen", nothing else moving meanwhile; "2 Fotos warten auf dich." above
    Alle Fotos.
  `MATPHOTO_LOOK_SHEET=<folder>` (`LookSheetTests`) draws every look and tool on four samples into PNG contact sheets – look at them after
  changing the engine or a look.
  Tests never touch real data, the Keychain, the registry, LaunchAgents or a MatPixel or MatLauncher of the person (`TestData`, which stands in for both: `MatPixel`, `Orders`; after a test the token store stays in memory and
  `AppPaths` points to a folder of the tests, never back to the real one, so work that ends late writes nothing real). `SamplePhotos` (Core) draws 17 photos in five
  albums with EXIF (dates, cameras, places) and marks/developments: tests, self test and snapshots use it; `withVideo: true` adds `CLIP0001.3GP`
  (the embedded `Resources/Video/sample.3gp`, the same bytes as the fixture `h263-amr.3gp`) to the hike (snapshots, video UI tests).
  **The end of a UI test** (Avalonia.Headless gives every test a dispatcher of its own and shuts it down after it): `TestApp` clears the
  thread's synchronization context before each test (Avalonia kept the one of a test whose end went wrong, and every await of the next test
  went to that dead dispatcher – the hours-long hangs on the macOS runner) and collects every error on the dispatcher instead of letting it
  out (thrown during the shutdown, it stopped it halfway). `TestData` closes the windows `WindowAsync` showed – also after a failed test –,
  waits (running the dispatcher, at most 30 s) until their saves and the previews being made have ended (`MainWindow.IsSavingForTests`,
  `ThumbnailService.FreeSlots` – the posters' slots too –, `VideoController.OpenForTests == 0`: every player stopped) before the library closes, fails the test with what the dispatcher collected, and fails the next test when work of
  the one before broke after it or a preview slot was lost (once: the tests after it count without that slot). `LibraryClosedException` is not an error there, as in the app. A test waits for the
  end of what it started (e.g. the library form: the grid back, not only `LibraryService.Current`) before it closes the window.
  **CI:** the test steps stop a test that hangs after 10 minutes (`--blame-hang-timeout`, a full dump) and the step after 30;
  `scripts/test-hang-stacks.sh` then prints the tests in the order they ran, the stacks of every thread, the awaits that wait (`dumpasync`)
  and Avalonia's dispatchers into the log.
- **MatPhoto's import against a real MatPhoto** (opt-in, never in CI; run it after changing `ImportService.Server.cs`, `MatPhotoImports`, the import of
  `MatPhotoSource`/`MatPhotoClient`, or when MatPhoto changed its import): `RealMatPhotoImportTests` (core) drives the desktop's own code end to end – "Wartet
  auf dich" of the folder's library, "Einsortieren", the review MatPhoto analysed (every file once, thumbnail and preview JPEG), an album without a name refused
  with nothing saved, a skip sent with the decision before a move, a new album of a selection named by MatPhoto and renamed here, a merge keeping the fates, a
  skipped album with a photo imported, one rejected and one discarded out of it, a rule's rejection waiting with its skipped album and one "Wie das Album", the
  save keeping what the review shows, the run whose counts are those of the review's foot (imported, rejected, discarded, still waiting), the new photos in
  the index, "Zuletzt importiert" named after the folder, an edit after the run refused without a field, what still waits sorted again and reopened (a row with
  and without its token), cancelled; `RealMatPhotoWindowTests` (UI) the same folder in the window – "Wartet auf dich", "Einsortieren", the cards with
  MatPhoto's thumbnails, the viewer's preview, a skip saved as the page goes and shown again – and cancels its review at the end. Both need
  `MATPHOTO_REAL_SERVER` (the address), `MATPHOTO_REAL_TOKEN` (a device token of an account that may change the library: never print it, never commit it) and
  `MATPHOTO_REAL_FOLDER` (a folder below the import folder, `Imports/<name>` or its name: two days of photos, one with at least four, the other with at least
  three). The core test sorts the folder for real: a fresh folder every run, a test MatPhoto only. On the throwaway test stack (`~/matmobile-test` on
  ve-docker-2, port 14830, library 1 "Beispiele" of admin@example.com) a folder is made by the web container's user and filled from the host with the photos
  of `~/matmobile-test/desktop-seed` (a copy of `Imports/Kamera`: two days of seven photos and two screenshots), each with a few bytes of its own appended
  (no duplicates of the library):
  ```
  ssh ve-docker-2 'set -e; N="Desktop Test 7"; D=~/matmobile-test/sample/Imports/"$N"
    docker exec matmobile-test-web-1 sh -c "mkdir \"/storage/sample/Imports/$N\" && chmod a+rwx \"/storage/sample/Imports/$N\""
    for f in ~/matmobile-test/desktop-seed/*; do cp "$f" "$D/"; printf "%s" "$(date +%s%N)" >> "$D/${f##*/}"; done; chmod a+rw "$D"/*'
  MATPHOTO_REAL_SERVER=http://10.10.238.204:14830 MATPHOTO_REAL_TOKEN=$(cat <token file>) MATPHOTO_REAL_FOLDER="Imports/Desktop Test 7" \
    dotnet test tests/MatPhoto.Tests --filter RealMatPhotoImportTests --logger "console;verbosity=detailed"
  ```
  The detailed logger shows the review after every step. The UI test the same with `tests/MatPhoto.UiTests --filter RealMatPhotoWindowTests`
  (`MATPHOTO_SCREENSHOTS=<folder>` keeps its pictures) – one project after the other, never both at once on one folder. Without the three variables both are
  skipped.
- **Snapshots:** `dotnet run --project src/MatPhoto -- --snapshot docs/images [--language en]` draws every window headless (light, dark) from the
  sample library "Familienfotos" (+ a NAS and a MatPhoto library that stay closed, two collections) with pinned clock 12.11.2026 14:32,
  version 1.0.0, computer ANNA-PC (the samples with drawn people named in their sidecars and the sample video: `SamplePhotos.Write(withPeople: true,
  withVideo: true)`): `setup-*`,
  `main-{photos,album,favorites,develop,albums,album-form,explore,people,person,collections,collection-form,import,
  import-review,import-sort,import-viewer,import-cleanup,libraries,library-form,library-connection,library-import,develop-enhance,develop-looks,develop-compare,develop-crop,viewer,video,preset-form,export-preset-form,trash,rejected,settings-<tab>,about,folded}` (the presets: `settings-presets`)
  (`main-video`: the sample video paused on its first frame, drawn by the engine without a sound device – skipped without the natives, so run the
  snapshots after `scripts/video-natives.sh`),
  `toast`, `tray-icon-*`. A new page: add it to `Snapshot.cs` (`ThemedPictures`). The snapshots show stock photos instead of the drawn scenes
  (`src/MatPhoto/SnapshotPhotos`, Unsplash License via picsum.photos, `SamplePhotos.StockIds`; faces Lena, Sonja, Maya, Mia: `StockPeopleOf`) –
  tests and the self test keep the drawn samples.
- `MatPhoto.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite, Skia, Magick, EXIF, XMP, develop,
  export, ONNX Runtime and a name of an MWG region becoming a person, token store, shortcuts, the video engine – FFmpeg 63 and LGPL, the licence
  texts, the embedded sample probed, a frame and its sound decoded, its poster, the video view with the real player, OpenAL's device or "kein
  Audiogerät" as a warning –, every window); CI runs it after every Windows publish, on the x64 app on the Intel macOS runner and on the arm64 app on
  an Apple-Silicon runner (job `macos-arm64`: every release, or `gh workflow run desktop.yml --ref <branch> -f arm64=true`). What a platform
  lacks (Magick/EXIF and ONNX Runtime on an Intel Mac, shortcuts and the setup off Windows) is said in the report, not failed. The macOS job also
  unpacks both apps and checks their natives (`check-video-natives.sh … --others-allowed`) and signatures. A run on any branch but `main`/`dev`
  is channel `local`: built and tested, never published.
- **The towns** (`src/MatPhoto.Core/Resources/Geo`: towns of 15,000 people or more of GeoNames, CC BY 4.0 – About names it, "auch die deutschen")
  are the data of MatPhoto's `src/MatPhoto/Resources/Geo` (made by its `scripts/geonames-de.js` + `scripts/geonames.js`), so both apps name albums after
  the same towns: never edit them by hand; copy both files again when MatPhoto renews them, or write them with `node tools/geonames.js <folder with the
  dumps>` – byte for byte what MatPhoto's scripts write from the same dumps (`cities15000.txt`, `admin1CodesASCII.txt`, `countryInfo.txt`,
  `alternateNamesV2.txt` of download.geonames.org, the last read line by line; `tools/geonames-de-fixes.tsv` is a copy of MatPhoto's
  `scripts/geonames-de-fixes.tsv`; change the tool and the fixes with MatPhoto's scripts and compare the two files after). `cities.tsv.gz`: name, latitude,
  longitude, country code, region, German name, German region; `countries.tsv`: code, name, German name. **What is kept does not change with a dump:** the
  tool keeps the towns (name, position, country code, region) and the names of the countries that are in `Resources/Geo` – those of 4.12.2026, 31,822
  towns: a town that fell under 15,000 people stays (Bludenz, Saalfelden), one GeoNames spells anew keeps its name (Vitebsk, now "Viciebsk") – and only
  writes the German columns (a town found in the dumps by country and name, else at its position); `--renew` takes the towns of the dumps instead (without
  the parts of a town, PPLX, and the records GeoNames marks as twins) – do it only with MatPhoto: it moves photos to other towns, and every index finds
  its towns again once (`GeoPlaces.DataStamp`, below). The German names: language `de`, never colloquial, historic or ended, of the best rank (a preferred
  one, a preferred short one above it – Deutschland –, a short one not preferred below – USA); of several of that rank none where the kept name is one of
  them ("Liberec", not "Reichenberg"), the kept name with the letters it lacks only where they are German ones ("Meißen" for "Meissen"; "Ukmerge" stays,
  not "Ukmergė"), none where one is the kept name in plain letters,
  with a word in brackets ("Naples (Florida)") or with the word of an administration before or after it, any case (`offices`: "Rødovre Kommune", "Iloilo
  City", "Provinz Macerata", "Ibiza-Stadt", "Municipio Tequila"; "Mexiko-Stadt" of Mexico City stays), else the latest that is not another one with a word in
  front ("Niedersachsen", not "Land Niedersachsen"); a region's is its plain name – the word before it or after a hyphen goes ("Wien", not "Bundesland
  Wien"; "Lissabon", "Thimphu" of "Thimphu-Distrikt", "Antioquia" of "Departamento de Antioquia"; one after a space only where the rest is the kept name
  without its own word, "Machakos" of "Machakos District", else it says which: "Karlsbader Region"), none where that is the kept one ("Präfektur Aichi",
  "Kanton Bern"), the kept one with the letters it lacks ("Nghệ An"), the word kept where another region of the country has that plain name ("Oblast Kiew"
  and "Stadt Kiew", "Oblast Moskau"); then none for a town or region where it only spells the kept name otherwise (the countries' are real ones): **1.** only
  punctuation or an abbreviation differs – apostrophes, a hyphen or a space, "St."/"St"/"Saint"/"Ste." ("Saint-Louis", not "St. Louis"; "Sankt" is German:
  "Sankt Petersburg" stays), **2.** it holds the kept name and more, whole words without case and marks ("Royal Sutton Coldfield", "Uccle/Ukkel", "Wil SG",
  "Palma de Mallorca"; a shorter one stays: "Biel", "Vitoria"), **3.** only the marks of its letters differ and it adds more than ä ö ü ß ("Ōsaka", "Cádiz",
  "Québec", "Lənkəran"; "Brügge", "Meißen", "Namür" stay), **4.** a town or region of US, GB, IN, VN, MX, CA, AU, NZ, IE (German renames none of their towns:
  "Merath" of Meerut, "Hội An", "Acapulco") but for a real German name of the fixes ("Neu-Delhi", "Mexiko-Stadt", "Ho-Chi-Minh-Stadt", "Kalifornien",
  "Schottland"); the tool prints how many each rule left out. The fixes come before every rule and correct the rest (kind, code, kept name, German name or
  empty, why: "Kirowsk", "Haltern in Westfalen", "Neuguitanien", "Distrito Federal", an ancient name – "Thyatira" of Akhisar, "Nisibis" –, another place –
  "Kuqa" of Xincheng, "Guben" of Gubin –, a name given up – "Allahabad", "Port Elizabeth" –, the name of a German camp or of a time before 1946 – never
  "Auschwitz" for Oświęcim, "Pillau" –, a spelling of another language or a romanization – "Qazax", "Samarqand", "Chainat" –, a region with an English word
  – "Gomel Oblast" – or in Indonesian – "Jawa Tengah": "Zentraljava" – …). Now 1,160 towns and 1,032 regions with a German name of their own, 152 countries. `GeoPlaces` is a port of MatPhoto's. **Kept vs shown:** what is kept stays GeoNames' name (the index's
  `City`, the scopes `place:DE/Munich` of Entdecken and MatPhoto, the search's matching); what is shown follows the language of the program when it is
  shown – `GeoPlaces.TownName` (München in a German program, Munich else; a town without a German name keeps its name; a name twice in a country with
  other German names keeps its name), `RegionName`, `CountryName` (GeoNames' German or English name, never RegionInfo), `PlaceName` ("München, Bayern,
  Deutschland": the info panel of the grid). The import names its albums in the language of the program (`ImportItem.Place/Country`: "2026.05.03 München"
  in a German program), a MatPhoto library's review as MatPhoto names them (asked with `Accept-Language`); the album of the day the library has is found by
  either name of its town (`ImportItem.City/CountryCode`, `GeoPlaces.TownNames`: "Lisbon" of an import of before or of an English program for
  "Lissabon"). The search finds a town by both names and a country by its English or German name (`GeoPlaces.TownsNamed` → the towns with their country,
  `CountryCode || '/' || City IN …` – "Neapel" finds Naples in Italy, not Naples in Florida –, `CountriesNamed` → `CountryCode IN …` in
  `CatalogStore.AddFilter`, words of two letters or more; case and accents ignored). **The index follows the data:** it keeps the
  `GeoPlaces.DataStamp` (the name, position and country of every town – not the German names) in State `geo-data` and, when the data's differs, finds the
  City and CountryCode of every photo with a position again at the opening (`CatalogStore.FindPlacesAgain`; an index without a stamp was made with the
  towns of 4.12.2026, `GeoDataBefore`).
- **Entdecken** follows MatPhoto's Explore (`LibraryService.ExploreAsync`, `MediaScope`, texts `Explore.*`): the same scopes (`place:DE/Hamburg`,
  `camera:…`, `year:2024`, the nine type kinds), rules (a selfie: "front" in the lens; a panorama: 2.5 : 1; a Live Photo: a video of at most 5 s of the
  same name; no date: neither metadata, name nor album; no place: a photo without a position that is no screenshot), limits (48 towns, 48 countries,
  24 cameras, 12 people) and order – change both apps together. The cover is the newest photo by its date (MatPhoto: the highest id), the same on every
  computer. Rejected photos are none of it (see Abgelehnt).
- **Abgelehnt** is the mark of a throwaway photo – step 1 of MatPhoto's concept `docs/INBOX-RULES.md` (approved 9.12.2026; MatPhoto, MatPhoto and the
  iOS app together): `thixphoto:RejectedAt` (FORMAT.md), the rejected photos out of the memories (`PhotoQuery.LeavesOutRejected` – one rule for every
  view; work on the whole index asks `PhotoScope.Everything`, never `All`), the view Abgelehnt, "Alle in den Papierkorb", `rejectedTrashDays` (folder
  library: the manifest and this computer's watch loop; MatPhoto: its server, shown only). Change it with MatPhoto. **Step 3** (10.12.2026): the
  rules of the inbox – `Files/InboxRules` (a port of MatPhoto's: the JSON both ways with MatPhoto's errors and fields, `Match`, `Reason`; change both
  together), `.thixphoto/inbox-rules.json` of a folder library, MatPhoto's `libraries/{id}/inbox-rules` (`IPhotoSource.ReadInboxRulesAsync`/
  `WriteInboxRulesAsync`; an older MatPhoto: the default, not changeable), `ImportService.RulesAsync`/`SaveRulesAsync`/`ApplyRules` (at the analysis:
  `ImportItem.RuleIndex/RuleReason/RuleAction`, the fate a rule gives), the fates of the review (`ImportGroup.Fate`, `ImportItem.Fate` + `FateChosen`, `RuleDismissed`;
  `ImportGroup.Imports/Discards/Skips`; `ImportFate.Skip`: in a skipped album only a fate the person chose holds): the run discards first (moving: never
  for good – a folder library's trash under `Imports/…` through `IPhotoSource.TrashImportFileAsync`, else `FileSystemActions.TryTrash` only where the
  system surely has a trash, else left; copying: left on the card) and rejects through `CatalogService.SetFlagAsync` after the copy (sidecar, journal, index; MatPhoto: its marks);
  `ImportResult.Rejected/Discarded`. UI: "Aktion" per album, a photo's menu (right click), the folded "Aussortieren" with "Alle verwerfen/ablehnen/
  behalten" (`ImportPage.SetFate`, `SetCleanupFates`), the library form's tab "Import" (`Controls/InboxRulesEditor`, the open library only). **Step 4** (10.12.2026): the image model –
  `Imaging/ImageModel` (a port of MatPhoto's `Services/Images/ImageModel`: Google's SigLIP 2 base patch16-224 – picture fp16, text q4f16, Gemma's
  SentencePiece through Microsoft.ML.Tokenizers, 768 numbers, "Inhalt" by its own sigmoid ≥ 0.1 –; Skia for the picture; change both together) and
  `ImageModels` (three files, 603 MB, pinned to MatPhoto's revision, SHA-256, downloaded into `<data>/models` at the first switch;
  `MATPHOTO_IMAGE_MODEL` names another folder), `ImageModelService` (AppSettings.ImageModelEnabled – the switch above the rules in the library form,
  tab Import –, `DisableAi`, embeddings kept per file and its time, `ContextFor`: the rejected photos of a folder library as examples, none of a
  MatPhoto library), `InboxRule.Similar/Contents` and `InboxContext` (MatPhoto's thresholds 0.78/0.82/0.86 and its sigmoid); the analysis embeds the photos of an import
  when a rule asks for it (`ImportItem.Embedding`).
- **Face models:** not in the repository and not in the installer – `FaceModels` downloads YuNet and SFace (SHA-256 checked) into
  `<data>/models` when the recognition is switched on. For the real-model test take MatPhoto's (`node ../MatPhoto/scripts/models.js`) and set
  `MATPHOTO_FACE_MODELS`.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Fotos", "{0} photos", n)` in `src/MatPhoto` (global static using of `MatDesktop.MatLanguage`; `MatLanguage.T` in a generic class with a type parameter `T`), the same in `src/MatPhoto.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`. Data stays as it is: album and year folders, journal lines, XMP values, the names of places the index keeps (GeoNames' – shown in the language of the program, and the import names its albums after a town in it: "The towns" above), the albums an import made (a new import names them in the language of the program – the town or country, `ImportService.ScreenshotsTitle` "Bildschirmfotos"/"Screenshots" and `UndatedTitle` "Ohne Datum"/"Undated" as MatPhoto names them – and finds an album of that month or day of the other language: `ImportService.TitlesOf`), the presets a person has (new installations name the defaults in the program's language), the AI prompts (their language is `AiSettings.Language`). Never change the German text of a pair without the tests (they read German: `GermanTexts` pins it in both test projects; `MATPHOTO_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push); `LanguageTests` opens every page and the photo view in English and fails for a German word (and shows the places by their English names: Lisbon, Germany, and the import's screenshots as "Screenshots"); `GermanTexts.English()` of the core tests switches to English until its end. Snapshots: `--language en` draws them in English (German without it); the self test runs in German.
- **The MatCloud contract** (`src/MatPhoto.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again
  with `node ../MatCloud/tools/contract-copy.js src/MatPhoto.Core`. Sync collection names must match `^[a-z0-9][a-z0-9._-]*$`
  (`libraries`, `develop-presets`, `export-presets`).
- **MatDesktop** (`src/MatPhoto/MatDesktop/`) is a COPY from MatDesign: never edit it here (the sidebar is our own
  `Controls/PhotoSidebar` built from `MatNavItem`s because `MatNav` has no tree). The menu of the program on macOS (`DisableDefaultApplicationMenuItems` in
  MatPhoto's own `MacOSPlatformOptions` – never `UseMatAppMenu`, Avalonia keeps only the last options of a type –, `MatAppMenu.Install` in `App.Initialize`):
  "Über MatPhoto" opens Über and "Einstellungen …" (⌘,) Einstellungen of the main window (`App.ShowMainWindow`: shown again when it was hidden),
  "MatPhoto beenden" (⌘Q) is `ExitApplication` like "Beenden" of the menu bar icon (the window only hides on closing).
- Icons: `cd tools && npm install && node logo.js && node render-icons.js` renders `branding/*.svg` into `branding/png` and
  `src/MatPhoto/Assets` with resvg (never a browser: a headless Edge with a fresh profile locks the Windows account). The aperture is the ONE
  mark of the photo family (accent `#B81F8A`): MatPhoto draws it with its `scripts/logo.js` (a port – change both together), MatPhoto for iOS
  (repository MatPhotoMobile, `ios/`) takes `branding/png/matphoto-ios-1024.png` (no alpha) as its `AppIcon.png`.
- **Video natives:** FFmpeg n9.1 (avcodec-63, avformat-63, avutil-61, avfilter-12 for bwdif, swscale-10, swresample-7) and OpenAL Soft 1.25.2 (+ static
  zlib) – seven libraries per RID (win-x64, osx-x64, osx-arm64) – come from OUR OWN LGPL build: `.github/workflows/video-natives.yml` runs
  `natives/build.sh` (a minimal configure, unmodified source tarballs) and publishes the GitHub release `video-natives-<ffmpeg>-<run>` with the zips,
  their `BUILD.txt`, the licences and the source tarballs. `natives/video-natives.json` pins the release (tag, `version` 9.1.0.<run>, SHA-256 per
  RID, `origin`, `built`). `scripts/video-natives.sh <rid>…` downloads and checks the zips and packs `natives/Thix.VideoNatives.csproj` into the
  local feed `natives/feed` (git-ignored: `download/`, `pkg/`, `feed/`); `Directory.Build.props` (`VideoNativesVersion` = the json's version)
  references the package only when `natives/feed/Thix.VideoNatives.<version>.nupkg` is there – without it everything builds, videos are only not
  available and `[VideoFact]` skips. Locally: `bash scripts/video-natives.sh win-x64` once, then build and test as usual
  (`MATPHOTO_REQUIRE_VIDEO=1 ALSOFT_DRIVERS=null dotnet test MatPhoto.slnx`); CI does the same before its restore.
  `scripts/check-video-natives.sh <rid> <folder> [--others-allowed]` checks a folder (a stage of the workflow, `MatPhoto.app/Contents/MacOS`):
  exactly the seven libraries, system imports only (Windows), one architecture, `@rpath`, minos 13.0, valid signatures (macOS).
  `VideoSupport` loads them lazily from `MATPHOTO_VIDEO_LIBS=<folder>`, then `<data>/video-libs/`, then the shipped ones (the single-file
  extraction folder, the program's folder, `runtimes/<rid>/native` beside it) – a person may replace them with a compatible build of their own
  (LGPL; Über says so). The licence texts (`natives/LICENSES`, FFmpeg.AutoGen's MIT in `Resources/Licenses`) are embedded in MatPhoto.Core and
  shown under Über with the link to the release (`VideoLicenses`). The build has the 3GP writer since video-natives-n9.1-3 (configure calls it `tgp`; n9.1-2 asked for
  `3gp` and lacked it): `VideoRemux` still falls back to the QuickTime writer when a build has none.
  **Rules:** never ship a third-party build (DevEnvy, Homebrew, pyav-ffmpeg, BtbN): a release requires `"origin": "own"` and `built` at most
  **90 days** old (the release guard of `desktop.yml`; other channels only warn) – rebuild for every FFmpeg point release of the pinned major
  and at least every 90 days. **Never delete a `video-natives-*` release** a shipped version links to (Über links its source there).
  **Rebuild:** `gh workflow run video-natives.yml --ref <branch>` (inputs: see the workflow), then put the new tag, version, SHA-256, `built`
  into `natives/video-natives.json` and `VideoNativesVersion` into `Directory.Build.props`. GitHub dispatches only workflows it knows from the
  default branch: a workflow file not on `main` yet is made known by a temporary `push:` trigger on its own branch (`branches: [<branch>]`,
  `paths: [.github/workflows/video-natives.yml]`), pushed once and removed again (as commits 153cfda / e8a2ff5 did).
- `MATPHOTO_DATA_DIR=<folder>` runs an own instance with its own data (and its own device id: a second "computer").
- `scripts/package-macos.sh` builds `MatPhoto.app`, the update zip and the dmg.
- **Linux** (x86-64): `scripts/package-linux.sh` builds `MatPhoto-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/MatPhoto`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on
  an empty desktop in the CI job `linux`. Videos show only their preview picture: the video libraries are built for Windows and
  macOS. The three scripts and `LinuxApp.cs`, `LinuxShares.cs`, `LinuxFiles.cs` (temporary files belong to one user; files and mails handed to other programs: one from the Snap Store sees neither /tmp nor a hidden folder) are COPIES from MatLauncher (`tools/linux`; package, places and
  limits: its docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs ../MatPhotoDesktop`.

## Map

```
src/MatPhoto.Core     (no UI) models, business layer (static classes), library format, imaging, sources, infrastructure, native code
  MatCloud/            COPY of MatCloud's contract (CloudApps.Photo, general sync, sign-in, CloudHandoff)
  Models/              Photo (PhotoRecord, PhotoMarks – RejectedAt, RejectionFrom: the moment of a rejection set, kept or dropped with the flag –, PhotoFlag, ColorLabel, AlbumRecord, PhotoMetadata), Video (VideoEdit – Range/PosterMs, the
                       reading rules of the video format, Stamp –, VideoFacts), Develop (DevelopSettings,
                       DevelopPreset, ExportPreset), Query (PhotoQuery – LeavesOutRejected: the rule which views leave rejected photos out, HideRejected –, PhotoScope – Explore with PhotoQuery.Explore, Rejected (the view Abgelehnt), Everything (the whole index, rejected too: thumbnails, the AI texts, tests) –, PhotoFilter, PhotoSort, PhotoCollection),
                       Explore (ExploreScope: MatPhoto's scope texts, Parse/ToString; ExploreCard, ExploreModel), PhotoTraits (what only the file tells:
                       Screenshot, Animated, Undated – PhotoRecord.Traits, PhotoMetadata.IsAnimated), Library,
                       MatPixel (MatPixelState, MatPixelCopy), Import, Trash (RejectedTrash: "Abgelehnte nach … Tagen in den Papierkorb" in Library.cs), People (FaceRegion – the MWG region of PhotoMarks.Faces –, PersonCard, PersonFace, PhotoPerson,
                       FaceStatus), AppSettings (with the main window's WindowX / WindowY / WindowWidth / WindowHeight / WindowMode –
                       MatDesktop's MatWindowPlacement, only SettingsService.Remember writes it), SyncState, InstallerConfig, BusinessException, LibraryClosedException (work on a
                       library closed or switched meanwhile ends with it: CatalogStore throws it once closed; App.OnUnhandledException
                       logs it without a message – the files were written before the index, the next scan brings the index up to date)
  Files/               the format: LibraryLayout (paths), LivePhotos (which photo and video are one Live Photo), AlbumNames, MediaFormats, ContentHash (MatPhoto's rule: SHA-256 of a photo, of a
                       large video its size and ends), XmpSidecar (read/update/write – `thixphoto:RejectedAt` with `reject` only, ParseMoment/FormatMoment –, keeps foreign
                       properties; of a video also the four video properties – ReadVideo with the strict ParseSeconds, FormatSeconds; Update/Write
                       with `video: null` leave them byte for byte, a value replaces them in every form; LibraryLayout.MayUseAdobeSidecar: Adobe's
                       `<stem>.xmp` is never a video's beside a photo of that name; Read tells "none" from "cannot be read now" (SidecarStatus): such a sidecar keeps what the index knows
                       (a new photo is indexed without it: PhotoRecord.SidecarUnread – so is a known one the scan after an update cannot read)
                       and is read at every scan until it can, a change reads it first, nothing is written over it), LibraryJournal (own file
                       per device, whole lines only),
                       LibraryFiles (manifest – with rejectedTrashDays –, collections JSON)
  Video/               the engine (FFmpeg through FFmpeg.AutoGen; every call on a thread of ours, never the UI thread): VideoSupport (loading,
                       the lookup above, avcodec 63 and LGPL checked, av_log into the log: VideoLog, rate-limited), VideoInput (a file through
                       a .NET FileStream with FileShare.ReadWrite|Delete – an open video never blocks a move – or any seekable stream, through
                       a custom AVIOContext whose callbacks live in fields; a deadline and a CancellationToken in every read and in FFmpeg's
                       interrupt callback), MediaReader (internal: demux, video decode – bwdif for interlaced frames when avfilter has it –,
                       sound to 48 kHz stereo s16; second 0 = the first frame shown: the format's start time is subtracted; frames by
                       best_effort_timestamp; a duration missing (MediaRecorder WebM) from the last packets; coded sizes over 8192 refused),
                       FrameScaler (BGRA with the frame's matrix and range), VideoProbe (VideoFacts: display size = SAR applied, then the
                       file's rotation), VideoFrames (Read: the first frame at t − 1 ms or later, the last one behind the end, upright;
                       Strip: 60 frames in a sheet of ten columns, exact up to 5 min), VideoWork (a decode on a thread of its own with a
                       watchdog: the deadline counts from the start, the opening included; after it the input is abandoned – also one opened only
                       later – and the caller goes on; a cancel waits a moment for the thread before the slot goes back; the thread frees its natives itself),
                       VideoCrashGuard (`<data>/video-guard.txt` rewritten from memory while a video is decoded, deleted at a clean end – Beenden,
                       ShutdownRequested, Exit; nothing written after it; a
                       file left over counts its videos once, two counts = crashed: not decoded by itself again),
                       Playback/ (IVideoPlayer – commands return at once, events come on the player's thread –; FfmpegVideoPlayer, the ffplay
                       model: ONE thread demuxes, decodes and presents, the sound's played time is the master clock (OpenAL's
                       AL_SOFT_source_latency taken off), the wall clock (IPlaybackClock: WallClock, ManualClock) stands in without sound, a frame
                       1.5 frames late is dropped, seeks while dragging go to keyframes and only the latest counts, frame steps (back: the last
                       frame before, from the keyframe before it), the range and the loop (its end comes when the clock reaches it, the sound cut
                       to it); at most 2 s of sound wait (a picture that ended early does not pull the rest of the sound into memory); a sound track
                       that ends before the picture hands over to the wall clock at once; the resampler is made again when the sound changes its
                       layout midway; anything that goes wrong on its thread – also a subscriber that throws – ends the player in Failed, never the
                       program; it makes and frees every native object on its thread –
                       StopAsync only asks and waits 2 s, a thread that hangs is given up and frees nothing under anyone; VideoFrame: a pool of
                       four BGRA frames the view gives back; IAudioOutput: OpenAlAudioOutput (OpenAL Soft by NativeLibrary from VideoSupport's
                       folder, ONE device for the app, four buffers of 100 ms, ALC_EXT_disconnect → the wall clock; every AL call under the device's
                       lock, an output of an earlier opening of the device (OpenAl.Generation) calls nothing) and NullAudioOutput (plays by
                       a clock: tests, no device); FakeVideoPlayer for the UI tests and the snapshots),
                       VideoRemux (the lossless copy: streams copied from the keyframe at or before the start – a file without an index is searched
                       back 5 s at a time –, the sound left out, the turn as the display matrix (MP4/MOV/3GP; av_display_rotation_set turns
                       clockwise), the metadata kept (a phone's com.apple keys as keys); MTS → MKV; WMV, a mirror or a turned AVI/MKV refused; the picture's
                       end cut by decode time as ffmpeg's stream copy does; written to `.part` and renamed only when whole – a read error or a stop throws)
  Faces/               FaceEngine (the port of MatPhoto's: YuNet 640 × 640 + five points, the face onto the ArcFace template 112 × 112, SFace
                       128 numbers of length 1; Skia pixels; IFaceAnalyzer; ONNX Runtime 1.32 has no osx-x64 library: IsAvailable false
                       there), FaceGrouping (MatPhoto's rule: the person of the most alike face ≥ 0.42, else 3 faces ≥ 0.47 make a person without
                       a name; "not this person" respected – change both apps together), FaceModels (download, SHA-256)
  Imaging/             ImageDecoder (Skia, else Magick; RAW: the camera's JPEG, else LibRaw – what is edited and exported (preview, full
                       size) comes from one picture per photo, the JPEG only when it is about the sensor's size; thumbnails may take a
                       smaller JPEG), MetadataReader, DevelopEngine (geometry →
                       noise reduction → [Verstärken: Analyze + Enhanced add to the sliders] → white balance/exposure → tone curve →
                       colour, foliage, sky (SkyMask), golden hour, split toning → vignette → texture → clarity → glow → sharpening →
                       grain; the radii follow the long edge, so a thumbnail looks like the export made small (noise
                       reduction: radii for 4000 px of the photo before the crop, small ones exact in ExactBlur, colour noise only above
                       25 – Lightroom's value for RAWs is the zero line, DevelopSettings.ColorNoiseAmount; grain: cells of 1/1600 of the
                       cropped picture, weaker below 1600 px);
                       Blur pads the photo with its own edge pixels; histogram), ImageEncoder, PhotoFacts (the EXIF of a photo for a copy another program made: read from the original – a list of tags and
                       every GPS one, the rest from the index –, put into the bytes of a JPEG (APP1) or PNG (`eXIf`) without encoding it again; whether a file is upright sRGB
                       already), ThumbnailCache (keyed by the stamp of a
                       development, DevelopSettings.Stamp: a change of the engine adds a revision to the stamps of the tools it changed and
                       raises CatalogStore's schema, which makes the stored stamps again). MatPhoto's
                       server has a port of this engine (../MatPhoto, Services/Library/DevelopEngine.cs): change both together
  Sources/             IPhotoSource (the contract of a library; ReadRejectedTrashAsync/WriteRejectedTrashDaysAsync – a folder library's manifest, MatPhoto's `rejectedTrashDays` of the opening, refused there –; WriteVideoEditAsync (VideoEditChange: only what the view changed onto what the
                       library has), CanEditVideos, MakesVideoPosters, OpenVideoAsync; ImportFileAsync carries the sidecar and the file time, answers
                       ImportedFile.AlreadyThere when MatPhoto had the file; a move, a trash and a restore answer SourceChange – what went, which photo
                       stayed and why –, never an exception for one photo; SaveEditedAsync: a picture of
                       MatPixel as a new photo or in the place of its copy), FolderSource (folder and SMB share: FolderSource.Moves.cs – a photo with its
                       sidecars and its Live video as one step that goes back when a part fails, the journal written whatever happens, lines a
                       share could not take waiting for the next –; scan with sidecar stamps,
                       journals – a poll first works out what its lines mean and asks the disk, then changes the index: a folder counts as
                       gone only while the library's journals can be seen, else an IOException before anything changed and the lines are read
                       again (taken once); it asks at its end where the folders made, moved or removed are, so an album made and moved, a year
                       folder emptied, an album trashed and made again under its name (it keeps only the photos on disk) leave no ghost; a moved
                       folder that is not where the lines put it (this computer moved one above it meanwhile) keeps its rows and asks for a
                       full scan (CatalogStore.WantScan/ScanWanted); the folder above a folder made, moved or removed only comes in, when it is
                       there –, albums (a move makes no missing folder but a year folder, and removes it again when the album then does not
                       move; a new case of a name goes through a name of its own and back when its second step fails; an emptied year folder
                       goes with what a system left in it: MediaFormats.IsSystemLeftover), trash (an album trashed in the second photos of it
                       were gets a batch of its own, `<stamp> (2)`), import, collections; FolderSource.Edited.cs: the file of a copy replaced – only while it is the one MatPhoto wrote, with a later time
                       so every thumbnail follows –, another ending moving it with its sidecar), MatPhotoClient + MatPhotoSource (the app API; MatPhoto's import of its import folders: IServerImports (MatPhotoSource:
                       import/waiting of this library, POST import, import/{token}, its thumb and preview, decide – the files whose fate changed since its
                       last answer –, move, merge, cancel, history; an older MatPhoto told only by its missing `canSkip` – a route it does not have
                       answers 401 like an expired sign-in) and MatPhotoImports (the review
                       both ways: a group's key its id, a file's key its id, include false = Skip, the name split into date and title, the album choices of
                       this library with their ids, an album of another library kept as ImportGroup.OtherLibraryAlbum, a discard always holding in a skipped
                       album as MatPhoto runs it); a development
                       change (DevelopEdit) goes onto the development MatPhoto has: only what changed plus what is not at its default;
                       when MatPhoto answers none, every setting as the view shows it (DevelopEdit.Shown) but Lightroom's colour noise
                       reduction; the server's pictures are kept per the version of its pictures, `pictureVersion` → PhotoRecord.PictureVersion,
                       which a mark leaves as it is – an undeveloped stand-in (`X-MatPhoto-Picture: undeveloped`, ServerPicture.IsUndeveloped)
                       is kept nowhere; RefreshAsync: `GET …/media/{id}` → PhotoAnswer (the development, `developRead`), put into the index only
                       onto the row still where it was asked (CatalogStore.PutAnswer: never brings back a photo that moved or left meanwhile; a
                       photo MatPhoto moved moves with its row); PollChangesAsync: CatalogStore.ApplyRemoteChanges moves rows by RemoteId in two
                       steps (swaps and chains keep every id, no second row); a feed that names an album the index does not know, deleted
                       photos or nothing at all brings `GET albums` again, so an album moved or trashed elsewhere leaves no empty album;
                       HasFolderAsync asks `GET albums` before an album goes into a folder; RefusedFolderName: MatPhoto's CleanPath; videos (docs/MATPHOTO-API.md
                       "Videos"): ONE mapping of every answer (MatPhotoSource.Map – a video's turn and mirror from its `video`, never a development),
                       WriteVideoEditAsync = `PUT …/video` with the changed fields (VideoBody), CanEditVideos false once a video came without `video` or the
                       PUT answered 404; originals downloaded once per file (DownloadOnceAsync: a lock per file, a `.part` of its own, the temporary folder
                       under DownloadLimit, 2 GB), above StreamAbove (64 MB) read through HttpRangeStream (HEAD, one open `bytes=N-` response, a new
                       one per seek back or far ahead, the idle timeout MatPhotoClient.IdleTimeout, every error an IOException); MatPhotoClient.DownloadAsync
                       streams `original`, `play`, `render` without an overall timeout (the headers and every read: IdleTimeout), waits through 202 and 503
                       (Retry-After; 2 min in which neither progress, phase, queue nor state changed: PreparationPatience), turns 422 into its message, names the
                       file after `X-MatPhoto-Play`; a 404 in MatPhoto's words (StorageException.IsAnswered) = the video is gone, a bare one = an older
                       MatPhoto; every field of `video` may be null (not known yet); GetPlayableAsync (`play`) for the system player and the player's fallback, RenderVideoAsync (`render`))
  Infrastructure/      AppStore (matphoto.db: libraries, presets, sync state, ImportRun – the import history of this computer, never
                       synced), CatalogStore (index.db per library: the index – a cache, rebuilt from the files; also the vectors of the
                       search by meaning and the content hashes: ContentHash, filled lazily by the import (WithSizes/SetContentHash) or
                       from MatPhoto's `contentHash`, forgotten by the upsert when size or time changed; CatalogStore.Faces: Photo.Faces = the
                       regions of the sidecar, Face (box, features, person, Confirmed, Ignored, Grouped, InFile), Person (a name or none),
                       FaceRejection (a person of this computer or a name of the sidecar), FaceLook (the file looked at, the regions applied);
                       ApplyRegions: a region on the face it overlaps by 30 %, else a face of its own; schema 5 reads every sidecar again; schema 7 the sidecars of videos (their
                       video properties: UpdateVideoEdits); schema 6:
                       VideoFacts (+ the size and time of the file read: facts of a changed file count as none), DurationMs, VideoEdit (the edit
                       with the turn and mirror its poster shows); every writer takes the stamp from StampOf – a video's is its edit's, never
                       the crs: values Lightroom left on it; the columns are added by pragma_table_info, so an index an older MatPhoto set back
                       to 5 opens again; schema 8: City + CountryCode – GeoPlaces.Nearest of the position, made by every write of a photo – and
                       Traits, filled by the upgrade from the positions and the names, the files of a folder library without a camera (and GIFs, WebPs)
                       marked to be read again (TraitsUnread → FileState.TraitsUnread, the scan wanted: the opening scans then at once);
                       ExploreGroups and the conditions of the scopes of Entdecken – a Live Photo through the SQL function `stem`; schema 9: RejectedAt (Unix ms), only the sidecars of the rejected photos of a folder library read again; State `geo-data`: the towns' GeoPlaces.DataStamp – City and CountryCode found again when the towns change (FindPlacesAgain); NotRejected leaves rejected photos out of Alle Fotos, Favoriten, Entdecken (groups, covers, grids), the search, the people (numbers, cover faces), the covers of albums, and of an album or collection with HideRejected – PhotoQuery.LeavesOutRejected; RejectedBefore for the timer),
                       GeoPlaces (towns offline; the names shown in the language of the program, TownsNamed – CC/City – and CountriesNamed for the search, TownNames for the import's album of the day, DataStamp), AppPaths, AppInfo, SettingsStore,
                       MatPixelOrders (`<data>/matpixel`: a folder per order – the photo, order.mpedit, MatPixel's result, our matphoto.json), TokenStore (DPAPI / Keychain), CloudClient, AiClient (OpenAI API: models, chat with a picture, embeddings), Log
  Platform/            NetworkShares (SMB connect on Windows, mount on macOS), StorageException, FileSystemActions, MatPixelProgram (MatPixel Desktop
                       on this computer: found, its version, started with an order; MatLauncher `--show-app matpixel`), Windows/, Mac/
  Business/            LibraryService (CRUD, open, scan, watch loop: journals every WatchIntervalSeconds, full scan every 15 min and
                       when the index wants one (CatalogStore.ScanWanted; PollAsync scans then at once), the timer of rejected photos at its first round and every RejectedTrashInterval (10 min, at once after its setting changed: LibrarySession.RejectedTrashDue), RejectedTrashOfAsync/SetRejectedTrashDaysAsync (the open library through its source, a folder library not open through its manifest, MatPhoto refused), PollAsync, MatPhoto sign-in, WebUrl/MatPhotoWebUrl ("In MatPhoto öffnen": MatPhoto's `/Albums?storage=<lib>`, docs/MATPHOTO-API.md "Web pages"; null outside MatPhoto and under DisableMatPhoto); the
                       first scan is decided at the opening (FirstScan); the status is set only while its library is the open one
                       (SetStatusWhileOpen, under the gate Close takes before it closes the index) – work that ends after a close or the
                       opening of another library (an opening, a scan, the watch loop) changes nothing; a scan reports its progress on its own
                       thread (ScanProgress, not Progress<T>: a posted report came after the scan's last status and said Scanning again);
                       two openings at once close the one that lost; work is bound to the library it started in – BindTo (AsyncLocal) in the
                       import, the AI (also its background queue, per batch), the copies, the regions of faces, the timer of rejected photos;
                       RunInAsync for the UI (PhotosPage: every change runs in the library its grid shows) –: two libraries have the same ids,
                       so inside bound work RequireSession/Session answer only that library and end with LibraryClosedException once another
                       opened; long-lived workers (the watching, faces, sync) Unbind), LibrarySession (the open library; ChangeOneByOneAsync serialises marks
                       changes; ScanGate: one scan after the other, per library; Stopping stays readable after the close),
                       CatalogService (query, marks – a change of marks stamps the rejection: PhotoMarks.RejectionFrom –, WebUrl of a photo: MatPhoto's viewer `/Photos#m<id>`) + TrashService (TrashRejectedAsync "Alle in den Papierkorb"; TrashOutdatedRejectedAsync the timer of a folder library: one after the other with the changes of marks, the sidecar asked first, a reject without its moment never, one photo after the other – a photo another computer took meanwhile is passed over; RestoreAsync: a rejected photo whose time was up brought back is rejected from now on), ExploreService (Entdecken:
                       Explore – the cards of the index –, People – the 12 with the most photos –, TitleOf/SubtitleOf for the grid), AlbumService (albums inside albums: MoveAsync, RenameAsync = name +
                       place in one folder move, MoveTargets/PlaceOf/FolderOf for the UI, "Oberste Ebene" = TopLevelOf(date of the name –
                       AlbumNames.Parse reads year first and day first), the top of a library with year folders a place of its own
                       (AlbumPlace.LibraryTopPath: an album there stays there); a year folder a move or a delete left empty goes:
                       IPhotoSource.RemoveEmptyFolderAsync – List leaves out only the year folders that hold albums, so an empty one that
                       stayed (a file of another program, its own photos gone) can be deleted; a year folder (LibraryLayout.IsYearFolder, in every library) is never renamed
                       or moved (CanChange) and no album gets a year's name at the top; AlbumService.Moves.cs:
                       MovePhotosAsync, CreateWithPhotosAsync, MergeAsync and UndoAsync – every change of albums is an AlbumStep of the session
                       (LibrarySession.LastStep, 20 kept, gone with it: paths only, nothing is written for it) –, a stop answers what moved, it never throws;
                       AlbumService.Choices.cs: ChoicesFor (used last – State `recent-albums` of the index –, same days, all), SuggestFor, MergeTargets;
                       a target must be there in the library, whatever the
                       index knows (IPhotoSource.HasFolderAsync: on disk, MatPhoto's `GET albums`); no path with a name the library does not
                       take (IPhotoSource.RefusedFolderName: MatPhoto's CleanPath) is offered or sent; ContentsOf for the delete question; CanTakePhotos: where photos may go), CollectionService, DevelopService, ThumbnailService,
                       PresetService, ImportService (MatPhoto's import: AnalyzeAsync reads time, place, screenshot, hash of every
                       file and marks duplicates of the library (hashing only its photos of those sizes) and twins; Suggest with
                       GapHours/DistanceKm; RunAsync into ImportPlan.Into or an existing album, AlbumService.OpenOrCreateForImportAsync;
                       moving takes the sidecars and the folders left empty; History; ThumbnailAsync for the review; the import folder
                       `Imports` (LibraryLayout.ImportsFolder/IsImportsPath – never scanned, never an album or a target): WaitingAsync
                       (IPhotoSource.ListWaitingAsync, source-independent rows WaitingImport; MatPhoto: its import/waiting; ReadWaitingAsync: null when it cannot
                       tell now; WaitingCount/WaitingChanged for the line above Alle Fotos: counted after the first scan, every minute, after an import), an analysis of a folder
                       in it is ImportPlan.InPlace (no folder albums; RunAsync always moves – FolderSource.ImportFileAsync: File.Move with the
                       sidecar and a journal line Moved –, the library's known files into its trash, the device's folder kept); a folder around
                       the library or in it outside Imports refused (LibraryLayout.IsSameOrInsideLocal); the review's editing as pure functions
                       MoveItems/NewGroup/Merge (a Live Photo is one item, its video ImportItem.Live; Describe again, ImportGroup.TitleEdited kept); RunAsync's `handled` + Remaining: a stopped
                       run imports nothing twice, an album it made and left empty goes; ImportService.Server.cs: MatPhoto's import of a MatPhoto library –
                       SortOnServerAsync (a new import or the open review), WaitForServerAsync (ServerPollInterval 2 s), Save/Move/Merge/Run/CancelOnServerAsync
                       (edits sent with decide start false before a move or merge; a run waits for its photos in the change feed: WaitForArrivalsAsync,
                       ServerImport.ImportedHere, ServerArrivalPatience 60 s), HistoryAsync, ThumbnailAsync(plan, …)/PreviewAsync (MatPhoto's pictures,
                       PreviewEdge for a file of this computer); ImportPlan.Token/CanSkip/ServerEdits/ServerAlbums), ExportService, SettingsService, AccessPolicy, CloudSyncService + CloudSyncItems,
                       MatPixelService ("In MatPixel öffnen": OpenAsync makes the orders – rendered by the export –, Start/Stop the watching of all of them, also of a run before; a result waits
                       until its library is the open one, Ready and writable; CopyTaken/CopyRefused for the window), UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, SamplePhotos, Database,
                       LookService (the 22 looks in six groups, Apply with a strength via DevelopSettings.Blend, ApplyAsync for many
                       photos, Recommend by words and ImageStatistics, RenderPreviewsAsync), ExportService.SaveCopyAsync ("Kopie
                       speichern": a developed JPEG beside the original), DevelopService.RenderFullAsync (100 % zoom), DevelopService.GetAsync (the
                       development the library has: the sidecar's while the index is outdated – ChangeAsync and the exports start from
                       it too; the sidecars read again then do not count as a change: CatalogStore.UpdateReadAgain; a MatPhoto library is asked
                       for the photo first, so "Entwicklung kopieren" and the photo view never start from a reading the server replaced;
                       GetToCopyAsync for the copy: a BusinessException while MatPhoto is offline or answers `developRead` false; ReadAsync for
                       the photo view: DevelopReading with a Doubt when the library cannot confirm it – the index stands in, no preset of it),
                       VideoService (ExportAsync per ExportPreset.VideoMode – Original, LosslessEdit, ServerMp4 (IPhotoSource.RenderVideoAsync);
                       SaveCopyAsync "Kopie speichern" (CLIP0001 (bearbeitet).3gp beside it, the real keyframe start back), SaveFrameAsync
                       "Standbild speichern" (a JPEG of the frame shown, turned, with the video's date + the time and place: Imaging/StillMetadata);
                       SaveEditAsync – one after the other per library, EnsureValid: a range of at least 0.1 s –, EditBlockedReason,
                       EditFooter; PosterAsync for the tiles; CreatePlayerAsync – the player reading where the library has the video, in the
                       crash guard while it opens – or MatPhoto's rendition (`play`) after the engine could not play the original: HasRendition –; StripAsync – the seek strip, kept in libraries/<id>/strips; SystemPlayerFileAsync; Retry;
                       PlayerFactory/AvailableForTests for the UI tests and the snapshots), ThumbnailService.TrimThumbnails (after a scan: this computer's thumbnail cache loses what no photo shows any more; the
                       library's own cache on a share is never trimmed; the poster of a video of a folder library (VideoService.PosterAsync: the
                       frame of the poster rule, the turn and mirror of the development, the facts into the index; a broken file – or anything the engine
                       throws – is kept as failed until it changes; a share away or a read that does not answer keeps nothing (no failure, no
                       poster) and is given up after two tries until the file changes or "Erneut versuchen"; a voice memo is not read again; one that crashed MatPhoto twice or the engine missing gives no poster) is made before the
                       photos' gate behind a slot of its own – one for the grid, one for the page's poster –, keyed by KeyOf: `vp1|turn|mirror|
                       TrimStart|TrimEnd|PosterTime` as stored, so a second computer finds it without reading the video; its slots for making thumbnails and previews (SlotCount, FreeSlots) are taken and given back
                       on the thread pool (MakeAsync in Task.Run), never through the caller's thread – a continuation posted to a UI dispatcher that ended never ran its
                       finally, and with every slot lost every preview waited forever), DevelopService.SaveAsync
                       (with `from`, the settings the view started from: only what the view changed goes on what the library has),
                       DevelopSettings.Turned/Mirrored (a turn or mirror as seen: the crop and the straightening go with it),
                       AiService (settings + API key in the token store, AdjustAsync = the assistant of the photo view (a wish → slider
                       values; ApplyAdjustment puts only what it changed on the settings of when the answer arrives), check/suggest models, DescribeAsync: developed preview ≤ 1024 px
                       → JSON {title, description, keywords} → marks as the settings say; DescribeInBackground after an import;
                       SearchAsync: filters of the view + cosine, cut 40 % from the median to the best match, plain matches first;
                       EmbeddingPrefixes: the task prefixes of embeddinggemma/nomic/mxbai; IndexAsync),
                       FaceService (the background, woken by every change of the library: regions of the sidecars onto the faces, always; while
                       switched on (AppSettings.FacesEnabled, off by default; DisableAi stops it) and only in a folder library: the photos not
                       looked at, upright and undeveloped at 2048 px, then the grouping, the faces that went to a named person named in their
                       sidecars), PeopleService (list, rename – a name another has joins –, MergeAsync "Dieselbe Person wie", AssignAsync/
                       AssignToAsync (moves; the person left is rejected), RejectAsync "Nicht diese Person", ForgetAsync, SetCover,
                       FacePictureAsync (192 px from the undeveloped photo, kept in libraries/<id>/faces), WantedRegions + WriteRegionsAsync:
                       every write is a change of marks (CatalogService.ChangeMarksOfEachAsync: sidecar, journal, index); a MatPhoto library is
                       named in MatPhoto – its `marks.faces` are read only here)
src/MatPhoto          the app (Avalonia): App (start, single instance, setup, tray), LegacyInstallation (MatPhoto was ThixPhoto until 0.1.105: CI writes thixphoto-update.json as a copy of matphoto-update.json, the old updater installs MatPhoto; at the start of the installed MatPhoto ThixPhoto.app is renamed on macOS, ThixPhoto ends, its data folder moves here once – thixphoto.db as matphoto.db –, its autostart, shortcuts, uninstall entry, program folder or bundle go; the first install keeps its autostart and desktop shortcut; TokenStore reads ThixPhoto's DPAPI entropy and Keychain service), TrayBehavior ("Anwendung ins Tray minimieren" =
                       AppSettings.MinimizeToTray, OFF by default; installer.json minimizeToTray, --minimize-to-tray=yes|no – MatLauncher asks it
                       and passes it –, the setup's switch "tray", Einstellungen › Allgemein: its words, the tray icon shown / hidden – the TrayIcon
                       stays for the notifications –, the Dock on macOS; Program sets ShowInDock from it), MainWindow (closing it: CloseToTrayOrExit –
                       on, it hides into the tray, out of the Dock on macOS; off, ExitRequested and App ends like "Beenden"; a start with --autostart /
                       --tray stays hidden only while the option is on; starts where it was: MatWindow.RestorePlacement –
                       off the screens connected now centred in its default size, maximised or full screen again on the screen where it was, else the
                       primary one, with normal bounds that fit; PlacementChanged → SettingsService.Remember; title bar with the library chooser,
                       PhotoSidebar, page host with history – ShowBelow: Importieren and Papierkorb on top of Alle Fotos when opened from it, Personen on top of Entdecken, else alone with the parent as the item of the menu; GoBack without a page below leads to that parent), Pages/ (PhotosPage + InfoPanel (Alle Fotos: "Importieren" and "…" – MoreMenu: Abgelehnt, Papierkorb – beside the title; the faces of a photo, named there; the person filter; ShowExplore: the grid of an automatic album; the view Abgelehnt with "Alle in den Papierkorb" (asked first; not in a library only read), "Abgelehnte ausblenden" of albums and collections – AppSettings.HideRejected, kept by SettingsService.Remember),
                       ExplorePage (Entdecken: the people row – "Alle anzeigen" opens PeoplePage on top of it, nothing without people –, then Orte, Länder (two or more), Arten, Jahre, Kameras as cards – the cover loaded after, the
                       icons of the sprite: the cameras wear "image" –; counted on the thread pool, again 350 ms after a change; a card → MainWindow.ShowExplore(scope),
                       back leads here), PeoplePages (PeoplePage: the cards;
                       PersonPage: the name, the faces to tick, Fotos zeigen, Dieselbe Person wie, Verschieben zu, Nicht diese Person, Als Bild der
                       Person, Vergessen), DevelopPage, AlbumPages ("Liegt in" of the form,
                       the albums' actions in MainWindow.Albums.cs – AlbumMenu for the sidebar and "…" beside the title, ChangeAlbumsAsync: one change at a time with its
                       progress and "Abbrechen", then a message with "Rückgängig" –; "In MatPixel öffnen" of the grid and the photo view and the message of a copy that came back in
                       MainWindow.MatPixel.cs), CollectionPages,
                       LibraryPages (the list: Öffnen, In MatPhoto öffnen, Neue Bibliothek, Bearbeiten, Neu einlesen, Entfernen; the form: "In MatPhoto öffnen" beside "Im Browser anmelden" once there is an address; "Abgelehnte Fotos" on Allgemein – the timer, shown when the library can tell it, MatPhoto's read only "In MatPhoto eingestellt", written by Speichern only when changed), PresetPages (PresetsPage: the tab Vorgaben of the settings – Entwicklung with a search, below it Export –, its messages on the settings: MessageTarget), ImportPage ("Wartet auf dich" + sources + "Zuletzt importiert"; the review in
                       ImportPage.Review.cs: a card per group keyed by its key and headed by its name – thumbnail strip, places, Datum, Titel, Album,
                       Aktion, a menu (Zusammenführen mit, Überspringen) –, a photo's menu (… Überspringen, Verschieben nach ›), Ctrl/Shift choice with a
                       bar, a drag onto another card (ImportFilesFormat), only the cards an edit changed built again; "Neue Alben in", "Dateien" (not for
                       an in-place import); "Aussortieren", duplicates and unreadable files folded; a stopped run back to what is left; a review of
                       another library dropped, a sorted one only after a question (MayDropReviewAsync; every end of MatPhoto goes through MainWindow.MayEndAsync: that question, then the move under way stops and writes its journal and collections – an automatic update waits while IsAtWork); ImportPage.Viewer.cs: a photo large over the review (double click, "Groß ansehen", ← →, Esc) with the
                       photo's actions; ImportPage.Server.cs: MatPhoto's import – asked while it works (not after the page went), its review with
                       "Für später speichern" and "Import abbrechen", a field changed only when its value changed, edits saved before a move or merge and
                       when the page goes (a save that fails keeps them: shown again on the way back), LeaveAsync before another library opens, nothing
                       else edited while MatPhoto answers a move (SetServerBusy), a refusal leaving the review, a 409 showing it as MatPhoto has it, an
                       upload still collecting only said; the library's albums read once per showing, the tiles behind "+n" made when it is clicked), TrashPage, SettingsPage, AboutPage), Controls/ (PhotoGrid (virtualised
                       rows; a video's tile: its poster, its length where "RAW" goes, the play icon while it has no poster), PhotoGrid.DimsRejected (a rejected photo dimmed, not in a view of rejected photos only), PhotoSidebar (Alle Fotos, Favoriten, Bearbeitet, Entdecken, the albums, the collections; Bibliotheken and Einstellungen right below them – Importieren, Papierkorb and Abgelehnt are pages of Alle Fotos, Personen of Entdecken, the presets a tab of the settings: MainWindow.ShowBelow –; MenuPanel: the scrolled part only as tall as it is, at most the room left, so a short menu has no empty stretch above Bibliotheken and its room goes above the state and the version; a drag marks the row it would go to, opens a closed folder it rests on and scrolls at the edges; albums dragged onto albums: AlbumPathFormat, CanMoveAlbum, CanDragAlbum, AlbumDropped), PageFrame (SetBack: the link back above the title of a page opened from another one – "‹ Alle Fotos" on Importieren, Papierkorb, Abgelehnt; "‹ Entdecken" on Personen and an automatic album), EntryList (ChosenKey: the row chosen on screen – one a search hid stays unchosen; an entry that left the list itself stays chosen until AlbumsPage.FollowAlbum/Choose names its new key after a move), DataTable (ColumnsPanel: the columns by their widths, never by what a cell holds), ListToolbar, Pager, ActionBar, SliderPanel (the sliders of a development
                       on its settings; SliderRow: one of them, the ones both panels show defined once) with EnhancePanel ("Verbessern": Verstärken | Himmel, Goldene Stunde,
                       Dunst entfernen, Laub und Grün | Belichtung, Vignette – never a setting of its own) and DevelopPanel ("Bearbeiten": every tool, in groups
                       that open and close), PhotoStage (fit/zoom/pan, before | after divider), CropOverlay (the crop frame on the
                       photo), LookGallery (the tab "Looks": all of them, the strength) and LookStrip (the row below the photo while "Verbessern" is open: Original and seven looks, always the
                       same; marked by the look put on, else by the tone of the settings) – both of LookTiles –, MarkEditors, PhotoImages, VideoView (the poster upright, then the player's frames turned by the file's
                       and the person's quarters, mirrored after the turn, in two WriteableBitmaps taking turns), InfoBar (a message, with a button that acts: InfoAction), DragBadge ("20 Fotos" beside the pointer), VideoController (the player of
                       the page: its events posted to the UI with only the newest frame and one change waiting, never invoked; Close stops it on
                       the thread pool), VideoTransport (Abspielen/Pause, the time, the Zeitleiste with a frame of the strip while hovering,
                       Einzelbild zurück/vor, Schleife, Lautstärke, Ton aus/an, Vollbild), VideoEditPanel ("Bearbeiten": Kürzen with the handles
                       "Anfang/Ende des Ausschnitts" – an arrow a frame, Shift+arrow a second –, the playhead and the fields m:ss,fff, Drehen und
                       spiegeln, Ton entfernen, Titelbild, the foot saying where it is kept), FilmstripTile (photos and videos with a play badge),
                       …). VideoPage is the video view (MainWindow.ShowItem routes by kind: a video there, a photo in the photo view; stepping
                       from one into the other replaces the view in the same list; the poster at once, the first frame of the range, keys Space/K,
                       J/L, , ., Home/End, M, ← →, F, F11 or a double click Vollbild – Esc ends it first –, the marks; no engine, a video it cannot
                       read or one that crashed MatPhoto: the message with "Mit dem Player des Systems öffnen" / "Erneut versuchen"; no sound
                       device: a note; a sound without a picture: "Nur Ton"; VideoPage.Edit: the edit shown at once – the player's range, the
                       view's turn, the sound –, saved 600 ms after the last change or when a handle is let go, one save after the other and never
                       onto the next video, undo/redo, another computer's change taken while nothing waits; Rückgängig, Wiederholen, turn, Spiegeln,
                       Als Titelbild (T), Standbild speichern, Kopie speichern (the note names the real keyframe start), the save chip and "Bearbeiten" (E) in its bar; I/O/T, Strg+← →, Strg+Z/Y). DevelopPage is the photo view: viewer and editor in one (tabs: Verbessern – the first
                       one: EnhancePanel, the LookStrip in place of the filmstrip, a foot with only Zurücksetzen and Exportieren –, Bearbeiten, Looks, Assistent; ShowSettings puts the settings into both
                       panels; "In MatPhoto öffnen" in its bar for a photo of a MatPhoto library; the shown photo is tied to
                       its library id and to a version that changes in the same step as the photo – develops, marks and answers of the assistant
                       compare it; its saves run one at a time, each from what was written last, and what one brings back counts only for its
                       photo; a switch of the library through the window takes the view away, choosing the open one changes nothing; cropping is modal and keeps frame and
                       straightening apart until "Fertig"; PhotoStage.Show takes a picture together with its size, so nothing is stretched – a
                       shape within the rounding of a preview to whole pixels counts as the same, and the before picture shows only in the
                       shape of the photo on the stage; a development the library could not confirm (DevelopReading.Doubt) shows a note and
                       leaves "Als Vorgabe speichern" off until a read after a change of the library or its status confirms it (ConfirmAsync:
                       taken when nothing waits to be saved and the view changed nothing, or it is what the view shows);
                       DevelopForTests/DevelopFullForTests: a develop that waits or fails in the UI tests;
                       PhotosPage.ReadDevelopForTests: the read of "Entwicklung kopieren", which a paste waits for);
                       Dialogs/ (ChooseDialog – headings, a new entry made of what is typed –, ExportDialog ("Videos": Original / verlustfrei / Als MP4 von MatPhoto, shown when videos are chosen), ConfirmDialog, FolderPicker), Tray/, Setup/, SelfTest, Snapshot
tests/                 MatPhoto.Tests, MatPhoto.UiTests
docs/                  FORMAT.md (the library format), MATPHOTO-API.md (what MatPhoto provides), images/ (snapshots)
```

## Rules

- **The contract with MatPixel** is MatPixel's `docs/EDIT.md`, "On one computer: an order file" (repository MatPixel; the other side is MatPixelDesktop): never change an
  order, a result or the way MatPixel is started on one side alone.
- **Video engine:** UI tests never open a sound device (`NullAudioOutput`, `FakeVideoPlayer`); every FFmpeg/OpenAL call runs on a thread MatPhoto owns (the player's thread, a VideoWork thread), never on the UI thread and
  never in a callback the UI waits for; whatever native an engine object allocates is freed by the thread that uses it (a thread given up on leaks,
  it never frees under another one). Change the video format and the poster rule together with MatPhoto, like `DevelopEngine`.
- **The files are the truth.** The index (`CatalogStore`) is a cache per computer; never put a database on the share. Every write to a
  library goes through `IPhotoSource` (sidecar atomically, through `FileSwap`: Windows refuses to replace a file somebody reads, so it is tried again for up
  to 3 s – never a bare `File.Move` over an existing file –, then a journal line of THIS device), then the index.
- The AI never writes anything of its own into a library: only the normal marks (`dc:title`, `dc:description`, `dc:subject`) through
  `CatalogService.ChangeMarksAsync`. The face recognition writes only names a person gave (`mwg-rs:Regions` of the faces of a named person, also
  the ones the grouping puts there, and `thixphoto:NotNames`); the features of faces and people without a name never leave the index. Photos go only to the service the person chose; `DisableAi` stops everything in the business layer.
- Business layer: **static classes** only; no SQL / DbContext / file I/O in models or UI; **every permission and policy check in the
  business layer** (`AccessPolicy`, `LibrarySession.EnsureWritable`), the UI only hides what is not allowed.
- Names say what things are; avoid needless nesting; Microsoft C# conventions; `BusinessException(message, field)` for errors a person
  can fix (the UI shows it at the field via `FormFields`).
- UI: CRUD = list page (toolbar with search/filter/sort above, actions below left from positive to negative with delete separated,
  pagination below right) + form page (Speichern, Zurück, gap, Löschen); tabs for areas; only the fields that matter show; icons from
  the MatDesktop sprite; colours only from MatDesktop resources (`Use(...)`), except the fixed colour-label colours (`LabelColors`).
  About opens from the version at the foot of the menu. No command palette.
- Versioning: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Git: branches `main` (release) and `dev` (nightly). Commits only under the owner's name – no co-author trailers, no assistant
  names in commits, PRs or branch names.
