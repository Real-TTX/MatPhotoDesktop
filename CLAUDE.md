# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixPhoto is

A **photo library and editor** for **Windows and macOS** (desktop app with a window and a tray / menu bar icon) – an alternative to
Adobe Lightroom without a catalog only one computer can read. A **library** is a folder of human-readable album folders
(`2024/2024.07.14 Sommer am See`) with an **XMP sidecar** beside each photo (rating, flag, colour label, keywords, title, caption,
non-destructive development) and `.thixphoto/` (manifest, collections, per-device journals, shared thumbnails, trash) –
[docs/FORMAT.md](docs/FORMAT.md). A library lives in a **folder** here, on an **SMB share** (several computers open the same NAS
library at once) or in **MatPhoto** (its app API: [docs/MATPHOTO-API.md](docs/MATPHOTO-API.md)). **ThixCloud** = MatCloud
(sibling repository `../MatCloud`, app id `photo`, the general sync) keeps libraries (never passwords or tokens) and presets the same on
every device. **Local AI** (like IMatch's AutoTagger): a model in Ollama / LM Studio / any OpenAI-compatible service describes photos
(title, description, keywords into the XMP) and makes the search by meaning possible (text embeddings, cosine). UI language German;
code, comments and identifiers English.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** with **MatDesktop 0.4.0** (the desktop toolkit of MatDesign, branch `dev`: the ribbon line and the window placement), SQLite
(Microsoft.Data.Sqlite), **SkiaSharp 2.88** (decode, develop, encode – use the 2.88 APIs), **Magick.NET-Q8** (HEIC, TIFF, RAW via
LibRaw, EXIF writing; optional at run time: `MagickSupport.IsAvailable` – Magick.NET 15 has no native library for Intel Macs, there
ThixPhoto reads only what Skia reads, the sample photos have no EXIF and `[MagickFact]` tests are skipped), **MetadataExtractor** (EXIF, XMP, QuickTime). The scaffolding (setup, updates, autostart, tray, self test,
snapshots, CI) comes from ThixSync; the app follows MatDesign's rules DESK, TRAY, SETUP.

## Build / run / test

- `dotnet build ThixPhoto.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`,
  elsewhere `net10.0` (`DesktopTargetFramework` in `Directory.Build.props`).
- `dotnet test ThixPhoto.slnx`:
  - `tests/ThixPhoto.Tests` (no UI): the format (`FormatTests`: album names, XMP round trip incl. foreign properties and Adobe-named
    sidecars, journals, media types), folder libraries (`LibraryTests`: read, search, marks into XMP + journal, **two computers on one
    share** via `TestData.UseComputer`, scan of foreign changes, albums, trash, collections, import, export, policies), the develop
    engine (`DevelopTests`), MatPhoto against `FakeMatPhoto` (`MatPhotoTests`: also photos of one change feed that swap paths or take the
    path another one leaves; `Round4CoreTests`: `developRead` false and an unreachable MatPhoto copy nothing, the answer for one photo moves
    a moved photo and never brings back one moved or trashed while it was under way, an undeveloped stand-in picture is never kept; the fake
    speaks `developRead`, `X-MatPhoto-Picture: undeveloped`, holds a single-photo GET and can be down), ThixCloud against `FakeCloud` (`CloudSyncTests`),
    the AI against `FakeAi` (`AiTests`: OpenAI API with a chat that answers per album and concept vectors – the UI tests link it too;
    `RealAiTests` only with `THIXPHOTO_REAL_AI=http://localhost:11434/v1`: a real model describes the samples, a report shows the
    similarities of nine searches – run it after changing the prompt, the embedding prefixes or the cut),
    setup/autostart/updates (`PlatformTests`). No internet, no accounts.
  - `tests/ThixPhoto.UiTests`: the UI rendered headless (`WindowTests`: first start, grid keys writing XMP, panel, menu tree, develop
    view writing sliders, album form, smart collection, the KI tab with describing and the search by meaning, the photo view (a look and its
    strength, the crop frame, Esc out of cropping, before | after, zoom, E, the assistant, undo; the crop as a mode of its own – leaving it
    or switching the library writes nothing, never into another library –, the crop frame by pointer with and without a ratio, Enter in the
    crop bar and in the wish, the assistant's answer on the settings of now and dropped after leaving, undo per slider, turning with the
    crop, the full size kept while zoomed and never over the before view, wheel and zoom limits, the looks redrawn, a read-only library,
    "Nur das Foto" folding the menu, a photo whose size the index did not know; a star given while the next photo loads stays with its photo,
    a photo that cannot be read does not stop the develop of the next, zoomed out (or the full size failing) the change shows, back from a form
    opened while cropping, a library switch from the tray or the form takes the view away, a crop started before the size is known, V while
    cropping, the before picture never beside another crop, turn or mirror, the zoom kept within the rounding of a preview, a change of the
    display scaling, an upright ratio on a panorama, Strg+← → turning in the grid; the saves one after the other – an undo while a save runs is
    written after it, a late save never lands on the next photo –, a full size that fails while newer settings wait, a saved narrow strip of a
    panorama taken again unchanged, the open library chosen again keeping the view, a paste right after a copy, a paste after a copy that could not
    read the development (nothing pasted, and it says so), turning with icons of its own; in a MatPhoto library (`FakeMatPhoto`, linked from the
    core tests) a copy of a development MatPhoto cannot read (nothing copied, the paste says so) and the photo view of one (a note, no preset
    until MatPhoto read it; the same while MatPhoto cannot be reached)),
    every page light/dark).
  `THIXPHOTO_LOOK_SHEET=<folder>` (`LookSheetTests`) draws every look and tool on four samples into PNG contact sheets – look at them after
  changing the engine or a look.
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`). `SamplePhotos` (Core) draws 17 photos in five
  albums with EXIF (dates, cameras, places) and marks/developments: tests, self test and snapshots use it.
- **Snapshots:** `dotnet run --project src/ThixPhoto -- --snapshot docs/images` draws every window headless (light, dark) from the
  sample library "Familienfotos" (+ a NAS and a MatPhoto library that stay closed, two collections) with pinned clock 12.11.2026 14:32,
  version 1.0.0, computer ANNA-PC: `setup-*`, `main-{photos,album,favorites,develop,albums,album-form,collections,collection-form,import,
  libraries,library-form,library-connection,develop-looks,develop-compare,develop-crop,viewer,presets,presets-export,preset-form,export-preset-form,trash,settings-<tab>,about,folded}`,
  `toast`, `tray-icon-*`. A new page: add it to `Snapshot.cs` (`ThemedPictures`).
- `ThixPhoto.exe --self-test <report>` checks the published (trimmed) program (JSON, SQLite, Skia, Magick, EXIF, XMP, develop,
  export, token store, shortcuts, every window); CI runs it after every Windows publish.
- **The MatCloud contract** (`src/ThixPhoto.Core/MatCloud/`) is a COPY: never edit it here. Change it in MatCloud and copy it again
  with `node ../MatCloud/tools/contract-copy.js src/ThixPhoto.Core`. Sync collection names must match `^[a-z0-9][a-z0-9._-]*$`
  (`libraries`, `develop-presets`, `export-presets`).
- **MatDesktop** (`src/ThixPhoto/MatDesktop/`) is a COPY from MatDesign: never edit it here (the sidebar is our own
  `Controls/PhotoSidebar` built from `MatNavItem`s because `MatNav` has no tree).
- Icons: `cd tools && npm install && node logo.js && node render-icons.js` renders `branding/*.svg` into `branding/png` and
  `src/ThixPhoto/Assets` (accent `#B81F8A`, the same orchid MatPhoto wears).
- `THIXPHOTO_DATA_DIR=<folder>` runs an own instance with its own data (and its own device id: a second "computer").
- `scripts/package-macos.sh` builds `ThixPhoto.app`, the update zip and the dmg.

## Map

```
src/ThixPhoto.Core     (no UI) models, business layer (static classes), library format, imaging, sources, infrastructure, native code
  MatCloud/            COPY of MatCloud's contract (CloudApps.Photo, general sync, sign-in, CloudHandoff)
  Models/              Photo (PhotoRecord, PhotoMarks, PhotoFlag, ColorLabel, AlbumRecord, PhotoMetadata), Develop (DevelopSettings,
                       DevelopPreset, ExportPreset), Query (PhotoQuery, PhotoScope, PhotoFilter, PhotoSort, PhotoCollection), Library,
                       Import, Trash, AppSettings (with the main window's WindowX / WindowY / WindowWidth / WindowHeight / WindowMode – MatDesktop's
                       MatWindowPlacement, only SettingsService.Remember writes it), SyncState, InstallerConfig, BusinessException
  Files/               the format: LibraryLayout (paths), AlbumNames, MediaFormats, XmpSidecar (read/update/write, keeps foreign
                       properties; Read tells "none" from "cannot be read now" (SidecarStatus): such a sidecar keeps what the index knows
                       (a new photo is indexed without it: PhotoRecord.SidecarUnread – so is a known one the scan after an update cannot read)
                       and is read at every scan until it can, a change reads it first, nothing is written over it), LibraryJournal (own file
                       per device, whole lines only),
                       LibraryFiles (manifest, collections JSON)
  Imaging/             ImageDecoder (Skia, else Magick; RAW: the camera's JPEG, else LibRaw – what is edited and exported (preview, full
                       size) comes from one picture per photo, the JPEG only when it is about the sensor's size; thumbnails may take a
                       smaller JPEG), MetadataReader, DevelopEngine (geometry →
                       noise reduction → [Verstärken: Analyze + Enhanced add to the sliders] → white balance/exposure → tone curve →
                       colour, foliage, sky (SkyMask), golden hour, split toning → vignette → texture → clarity → glow → sharpening →
                       grain; the radii follow the long edge, so a thumbnail looks like the export made small (noise
                       reduction: radii for 4000 px of the photo before the crop, small ones exact in ExactBlur, colour noise only above
                       25 – Lightroom's value for RAWs is the zero line, DevelopSettings.ColorNoiseAmount; grain: cells of 1/1600 of the
                       cropped picture, weaker below 1600 px);
                       Blur pads the photo with its own edge pixels; histogram), ImageEncoder, ThumbnailCache (keyed by the stamp of a
                       development, DevelopSettings.Stamp: a change of the engine adds a revision to the stamps of the tools it changed and
                       raises CatalogStore's schema, which makes the stored stamps again). MatPhoto's
                       server has a port of this engine (../MatPhoto, Services/Library/DevelopEngine.cs): change both together
  Sources/             IPhotoSource (the contract of a library), FolderSource (folder and SMB share: scan with sidecar stamps,
                       journals, albums, trash, import, collections), MatPhotoClient + MatPhotoSource (the app API; a development
                       change (DevelopEdit) goes onto the development MatPhoto has: only what changed plus what is not at its default;
                       when MatPhoto answers none, every setting as the view shows it (DevelopEdit.Shown) but Lightroom's colour noise
                       reduction; the server's pictures are kept per the version of its pictures, `pictureVersion` → PhotoRecord.PictureVersion,
                       which a mark leaves as it is – an undeveloped stand-in (`X-MatPhoto-Picture: undeveloped`, ServerPicture.IsUndeveloped)
                       is kept nowhere; RefreshAsync: `GET …/media/{id}` → PhotoAnswer (the development, `developRead`), put into the index only
                       onto the row still where it was asked (CatalogStore.PutAnswer: never brings back a photo that moved or left meanwhile; a
                       photo MatPhoto moved moves with its row); PollChangesAsync: CatalogStore.ApplyRemoteChanges moves rows by RemoteId in two
                       steps (swaps and chains keep every id, no second row))
  Infrastructure/      AppStore (thixphoto.db: libraries, presets, sync state), CatalogStore (index.db per library: the index –
                       a cache, rebuilt from the files; also the vectors of the search by meaning), AppPaths, AppInfo, SettingsStore,
                       TokenStore (DPAPI / Keychain), CloudClient, AiClient (OpenAI API: models, chat with a picture, embeddings), Log
  Platform/            NetworkShares (SMB connect on Windows, mount on macOS), StorageException, FileSystemActions, Windows/, Mac/
  Business/            LibraryService (CRUD, open, scan, watch loop: journals every WatchIntervalSeconds, full scan every 15 min,
                       PollAsync, MatPhoto sign-in), LibrarySession (the open library; ChangeOneByOneAsync serialises marks changes),
                       CatalogService (query, marks) + TrashService, AlbumService, CollectionService, DevelopService, ThumbnailService,
                       PresetService, ImportService, ExportService, SettingsService, AccessPolicy, CloudSyncService + CloudSyncItems,
                       UpdateService, AutostartService, InstallService, InstallerOptions, MacAppBundle, SamplePhotos, Database,
                       LookService (the 22 looks in six groups, Apply with a strength via DevelopSettings.Blend, ApplyAsync for many
                       photos, Recommend by words and ImageStatistics, RenderPreviewsAsync), ExportService.SaveCopyAsync ("Kopie
                       speichern": a developed JPEG beside the original), DevelopService.RenderFullAsync (100 % zoom), DevelopService.GetAsync (the
                       development the library has: the sidecar's while the index is outdated – ChangeAsync and the exports start from
                       it too; the sidecars read again then do not count as a change: CatalogStore.UpdateReadAgain; a MatPhoto library is asked
                       for the photo first, so "Entwicklung kopieren" and the photo view never start from a reading the server replaced;
                       GetToCopyAsync for the copy: a BusinessException while MatPhoto is offline or answers `developRead` false; ReadAsync for
                       the photo view: DevelopReading with a Doubt when the library cannot confirm it – the index stands in, no preset of it),
                       ThumbnailService.TrimThumbnails (after a scan: this computer's thumbnail cache loses what no photo shows any more; the
                       library's own cache on a share is never trimmed), DevelopService.SaveAsync
                       (with `from`, the settings the view started from: only what the view changed goes on what the library has),
                       DevelopSettings.Turned/Mirrored (a turn or mirror as seen: the crop and the straightening go with it),
                       AiService (settings + API key in the token store, AdjustAsync = the assistant of the photo view (a wish → slider
                       values; ApplyAdjustment puts only what it changed on the settings of when the answer arrives), check/suggest models, DescribeAsync: developed preview ≤ 1024 px
                       → JSON {title, description, keywords} → marks as the settings say; DescribeInBackground after an import;
                       SearchAsync: filters of the view + cosine, cut 40 % from the median to the best match, plain matches first;
                       EmbeddingPrefixes: the task prefixes of embeddinggemma/nomic/mxbai; IndexAsync)
src/ThixPhoto          the app (Avalonia): App (start, single instance, setup, tray), MainWindow (starts where it was: MatWindow.RestorePlacement –
                       off the screens connected now centred in its default size, maximised or full screen again on the screen where it was, else the
                       primary one, with normal bounds that fit; PlacementChanged → SettingsService.Remember; title bar with the library chooser,
                       PhotoSidebar, page host with history), Pages/ (PhotosPage + InfoPanel, DevelopPage, AlbumPages, CollectionPages,
                       LibraryPages, PresetPages, ImportPage, TrashPage, SettingsPage, AboutPage), Controls/ (PhotoGrid (virtualised
                       rows), PhotoSidebar, PageFrame, EntryList, DataTable, ListToolbar, Pager, ActionBar, DevelopPanel (tool groups
                       that open and close), PhotoStage (fit/zoom/pan, before | after divider), CropOverlay (the crop frame on the
                       photo), LookGallery, MarkEditors, PhotoImages, …). DevelopPage is the photo view: viewer and editor in one (the shown photo is tied to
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
                       Dialogs/ (ChooseDialog, ExportDialog, ConfirmDialog, FolderPicker), Tray/, Setup/, SelfTest, Snapshot
tests/                 ThixPhoto.Tests, ThixPhoto.UiTests
docs/                  FORMAT.md (the library format), MATPHOTO-API.md (what MatPhoto provides), images/ (snapshots)
```

## Rules

- **The files are the truth.** The index (`CatalogStore`) is a cache per computer; never put a database on the share. Every write to a
  library goes through `IPhotoSource` (sidecar atomically, then a journal line of THIS device), then the index.
- The AI never writes anything of its own into a library: only the normal marks (`dc:title`, `dc:description`, `dc:subject`) through
  `CatalogService.ChangeMarksAsync`. Photos go only to the service the person chose; `DisableAi` stops everything in the business layer.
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
