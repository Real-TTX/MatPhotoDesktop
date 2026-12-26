# MatPhoto: the API for apps (what MatPhoto needs)

MatPhoto opens a library of **MatPhoto** like a folder on the NAS: it lists the photos with their marks, shows the server's
thumbnails, writes ratings, flags, colour labels, keywords and the development back, moves photos between albums, uses the trash and
the collections, uploads imported photos and follows the changes other devices make. This document is the contract MatPhoto codes
against (`src/MatPhoto.Core/Sources/MatPhotoClient.cs`, `MatPhotoSource.cs`, tested against `tests/MatPhoto.Tests/FakeMatPhoto.cs`).
MatPhoto implements it; until it does, a MatPhoto library in MatPhoto shows "nicht erreichbar".

## What MatPhoto lacks today (to be built in MatPhoto)

1. **An API for apps with a device sign-in** – today MatPhoto has only the web UI with its cookie session. Needed: a token for a
   device, issued after the person confirms a code in the browser (like MatCloud's device link), revocable in MatPhoto's settings
   ("Verbundene Apps").
2. **Ratings, flags and colour labels** per photo (0–5 stars, pick/reject, red/yellow/green/blue/purple) – stored in MatPhoto's
   XMP sidecars (`xmp:Rating`, `xmp:Label`, `thixphoto:Flag`, see [FORMAT.md](FORMAT.md)), shown and filterable in the web UI.
3. **Editable metadata**: keywords (hierarchical, `Familie|Julius`), title, caption, creator, copyright – in the sidecar.
4. **Non-destructive development** stored per photo (the settings of FORMAT.md in the sidecar) and **applied by the server** when it
   renders thumbnails, previews and downloads (same pipeline as MatPhoto: geometry, white balance/exposure, tone curve, colour,
   vignette, clarity, sharpening).
5. **Collections** (manual and smart) per library.
6. **A change feed** with a revision number, so devices learn what changed without listing everything again.
7. **A trash API** (list, restore, empty) and **upload into an album**.

## Basics

- Base URL: `<MatPhoto>/api/apps/v1/`, JSON (camelCase, enums as camelCase strings), UTF-8.
- Authentication: `Authorization: Bearer <token>` (from the device sign-in). Every request runs **with the permissions of the
  account** (libraries it may see; `canWrite` false = read only → 403 on writes). The token is scoped to the app API, never the
  web session.
- Errors: status code + `{"message": "…", "field": "…"}` (German message for people). 401 = sign in again, 403 = not allowed,
  404 = gone, 409 = conflict (e.g. an album exists), 413 = too large.
- Language: every request sends `Accept-Language` with the language of the program (`de` or `en`, since 16.12.2026): MatPhoto answers in it
  when the account has no language of its own – its messages, the names of the import's albums and the places (`city`, a group's `place`) of its review,
  which the desktop shows as they come and never names again. Places of the index are the desktop's own (from the positions, `GeoPlaces`).
- Paths of albums are relative to the library with `/` (`2024/2024.07.14 Sommer am See`), as MatPhoto's folders are.

## Device sign-in

| Request | Response |
|---|---|
| `POST device/start` `{ "client": "matphoto", "deviceName": "MatPhoto auf ANNA-PC" }` | `{ "deviceCode", "userCode": "WXYZ-1234", "verificationUrl", "interval": 5, "expiresIn": 600 }` |
| `POST device/poll` `{ "deviceCode" }` | waiting: **428** (or 202); confirmed: **200** `{ "token", "accountName" }`; denied/expired: 400 |

`verificationUrl` opens MatPhoto in the browser (after its own sign-in, also through MatIdentity), shows the code and asks
"MatPhoto auf ANNA-PC darf auf deine Fotos zugreifen?".

## Libraries and media

| Request | Response |
|---|---|
| `GET libraries` | `[{ "id", "name", "photoCount", "canWrite", "albumDateFormat": "yyyy.MM.dd", "rejectedTrashDays": 0 }]` (`rejectedTrashDays`: see "Abgelehnt") |
| `GET libraries/{lib}/media?limit=500&cursor=…` | `{ "items": [Media], "next": "<cursor or null>", "revision": 1234 }` (stable order) |
| `GET libraries/{lib}/changes?since=<revision>` | `{ "items": [Media changed or moved], "deleted": ["<id>"], "albums": ["<path>" of albums new, renamed, moved or counted again], "revision", "collectionsChanged": false, "albumsChanged": false }` (`albumsChanged` and the lists made in the web: additions of December 2026) |
| `GET libraries/{lib}/media/{id}` | the Media as MatPhoto has it now: a record older than MatPhoto's reading of sidecars reads the sidecar first and keeps what it read; when that read fails, the record as it is with `developRead: false`. 404 for what the pages hide (a photo in the trash, the video part of a Live Photo) |
| `GET libraries/{lib}/albums` | `[{ "path", "photoCount" }]` (also empty albums) |
| `GET libraries/{lib}/media/{id}/thumb` | JPEG, long edge ≥ 480, **developed** (see below for a picture the server cannot develop now) |
| `GET libraries/{lib}/media/{id}/preview` | JPEG, long edge ≥ 2048, **developed** |
| `GET libraries/{lib}/media/{id}/original` | the original file, with a single `Range` and `HEAD` (MatPhoto reads a video above 64 MB through ranges, see "Videos") |

**Media**:

```json
{
  "id": "1834",
  "albumPath": "2024/2024.07.14 Sommer am See",
  "fileName": "IMG_2041.JPG",
  "kind": "photo",
  "isRaw": false,
  "size": 4821933,
  "modified": "2024-07-14T10:12:05+02:00",
  "takenDate": "2024-07-14T10:12:05",
  "width": 6000, "height": 4000,
  "cameraMake": "Canon", "cameraModel": "Canon EOS R6", "lensModel": "RF24-105mm F4 L IS USM",
  "fNumber": 4.0, "exposureTime": 0.004, "iso": 100, "focalLength": 35,
  "latitude": 53.55, "longitude": 10.0,
  "marks": { "rating": 4, "flag": "pick", "label": "green", "keywords": ["Familie|Julius"], "title": "", "caption": "", "creator": "", "copyright": "",
             "faces": [ { "x": 0.2, "y": 0.3, "width": 0.12, "height": 0.16, "name": "Lena", "notNames": [] } ], "rejectedAt": null },
  "develop": { "exposure": 0.3, "contrast": 15, "highlights": 0, "shadows": 0, "whites": 0, "blacks": 0, "temperature": 0, "tint": 0,
               "vibrance": 25, "saturation": 0, "clarity": 12, "dehaze": 0, "sharpness": 0, "vignette": 0, "grayscale": false,
               "enhance": 0, "texture": 0, "sky": 0, "goldenHour": 0, "foliage": 0, "glow": 0, "shadowHue": 0, "shadowSaturation": 0,
               "highlightHue": 0, "highlightSaturation": 0, "toningBalance": 0, "grain": 0, "noiseReduction": 0, "colorNoiseReduction": 0,
               "rotation": 0, "flipHorizontal": false, "angle": 0, "cropLeft": 0, "cropTop": 0, "cropRight": 1, "cropBottom": 1 },
  "developRead": true,
  "version": "a41c9e",
  "pictureVersion": "9f2c41d07a3b5e61",
  "contentHash": "5f1b0e…64 hex digits"
}
```

`kind`: `photo` | `video`. `flag`: `none` | `pick` | `reject`. `label`: `none` | `red` | `yellow` | `green` | `blue` | `purple`.
`marks.rejectedAt` (string or `null`; an older MatPhoto sends none): the moment of the rejection, ISO 8601 UTC (`2026-12-09T10:15:00Z`) –
`thixphoto:RejectedAt` of the sidecar (FORMAT.md "Abgelehnt"). **MatPhoto sets it** in the write that turns `flag` to `reject` (also through a
sidecar it reads), keeps it while the flag stays `reject` and removes it when the flag leaves it; MatPhoto never sends it in `PUT …/marks`
(it reads it only while `flag` is `reject`). A reject without it (Lightroom's −1, one of before) is rejected all the same but never trashed
by the timer.
`marks.faces` (MatPhoto from December 2026 on; missing or `null` from an older one): the face regions the photo's sidecar names (FORMAT.md,
"Gesichter und Personen") – `x`/`y` the **top left** of the box, `width`/`height`, all 0 … 1 of the photo upright and undeveloped,
`name` (empty: only `notNames`). **Read only**: `PUT …/marks` keeps the faces the sidecar has (an app sends none), and `version` and the
change feed follow a change of them. People of a MatPhoto library are named in MatPhoto (its recognition runs on the server); MatPhoto shows
them on its page Personen and filters by them, and runs no recognition of its own on a MatPhoto library. There are no people endpoints: the names
live in the sidecars, which MatPhoto and MatPhoto (on the same NAS folder) both read and write.
The development has the fields (and ranges) of FORMAT.md; in `PUT …/develop` a field a client leaves out keeps the value the sidecar has (a
photo without a development starts from 0 and the crop 0, 0, 1, 1), so older clients keep working and erase nothing. `develop` is `null` for a
development that develops nothing (MatPhoto keeps such values only in the sidecar). MatPhoto develops the thumbnails and previews with the same
pipeline as MatPhoto (Verstärken, Himmel, Farbstimmung, Korn … included; `colorNoiseReduction` works only above 25, Lightroom's value for RAWs).
`takenDate` is local time without offset (as the camera wrote it). `version` changes whenever marks, development or the file change,
and whenever MatPhoto renders the thumbnails and previews of a photo anew (its engine changed) – such a photo appears in `changes.items`
too. `pictureVersion` changes only when the thumbnails and previews change (the development, the engine, the file) – never with a mark:
MatPhoto keeps the server's thumbnails and previews per `pictureVersion` (a MatPhoto without it: per MatPhoto's own stamp of the
development, so a mark never fetches them again). Every change raises the library's `revision`; a
moved photo keeps its `id` and appears in `changes.items` with its new `albumPath`. MatPhoto keeps a local id per photo (the grid and the
photo view hold it): it moves the photos of one feed by `id` in two steps (every moving photo first to a place of its own, then to its
path), so photos that swap their paths, or one that takes the path another one leaves, keep their ids and leave no second entry behind.
`changes.albums` names the albums that are new, renamed, moved or counted again – never the path an album left, never an album put into
the trash: when it names an album MatPhoto does not know (one made, renamed or moved into another album elsewhere), when `deleted` names
photos (an album put into the trash takes its photos along) or when the revision changed and the feed names nothing (an empty album put
into the trash), MatPhoto takes `GET albums` again, so the folder an album left shows nowhere as an empty album. **`albumsChanged`** is true
when any album changed, also one that is gone, which no name tells: MatPhoto Desktop then always takes `GET albums` again; a MatPhoto that does
not send it is read by the signs above. `collectionsChanged` is true when any collection the person sees changed, was deleted or is no longer
shared with them. A year folder a move or a
delete (`albums/trash`) left empty is no album of MatPhoto (it lists folders with photos and the albums apps made); MatPhoto's index forgets
it.

Before an album goes into a folder (`albums/rename` into another folder, `POST albums` inside one), MatPhoto asks `GET albums` whether
the folder is still an album or lies above one – `albums/rename` and `POST albums` make the folders above a new path, so an album another
device just put into the trash would come back as a plain folder. MatPhoto sends only paths MatPhoto's `CleanPath` takes: every part a
name MatPhoto would give (no two spaces in a row, no dot or space at the end – of any length: a date and a title of 110 characters make 121),
the whole path at most 1000 characters; an album its scan found with another name is neither renamed nor moved, and nothing goes into it.

`developRead` is `false` when MatPhoto could not read the photo's development: `develop` is then a reading of an older MatPhoto it could
not refresh (the sidecar is locked, the storage fails, …) or the sidecar cannot be read at all (no permission). MatPhoto copies nothing
from such a photo ("Entwicklung kopieren" says why) – its Lightroom values may be missing, and a paste would write 0 over them on other
photos; the photo view opens it with what MatPhoto has, says it may be incomplete and makes no preset of it until a later read is
confirmed. A MatPhoto without the field counts as `true`.

**A picture the server cannot develop now** (the original cannot be read at the moment): `thumb` and `preview` may answer the undeveloped
picture in its place with the header `X-MatPhoto-Picture: undeveloped` and `Cache-Control: no-store`. It is not the picture
`pictureVersion` names: MatPhoto shows it, keeps it nowhere (neither on disk nor in memory) and asks for it again the next time.

## Changes

| Request | Response |
|---|---|
| `PUT libraries/{lib}/media/{id}/marks` `Marks` | the Media |
| `PUT libraries/{lib}/media/{id}/develop` `Develop` | the Media (thumbnails are rendered again) |
| `POST libraries/{lib}/albums` `{ "path" }` | 200; 409 when it exists |
| `POST libraries/{lib}/albums/rename` `{ "path", "newPath" }` | `{ "path", "photoCount" }`: a new name, or a new place – `newPath` may lie in another folder (an album inside another album, back into a year folder): the folder moves with everything in it (photos keep their ids, the albums inside it move along), the folders above `newPath` are made; 400 for a path inside the album itself, 409 when an album is there |
| `POST libraries/{lib}/albums/trash` `{ "path" }` | 200 (album and photos into the trash) |
| `POST libraries/{lib}/media/move` `{ "ids": [], "albumPath" }` | `[Media]` (name clashes get " (2)"). When photos fail the others move all the same and the answer is the error, their names and why; MatPhoto Desktop sends 50 at a time (its progress, and "Abbrechen" between them; into the trash 200) and takes what moved from `changes` |
| `POST libraries/{lib}/media/trash` `{ "ids": [] }` | 200 |
| `GET libraries/{lib}/trash` | `[{ "id", "originalPath", "fileName", "size", "deletedDate", "kind" }]` |
| `POST libraries/{lib}/trash/restore` `{ "ids": [] }` | `[Media]` (back where they were) |
| `POST libraries/{lib}/trash/empty` `{}` | 200 |
| `POST libraries/{lib}/media` multipart: `albumPath`, `modified` (ISO), `duplicates` (`skip` or `keep`), `file`, then optionally `sidecar` | the new Media (the import); a file the library has: the Media that has it with `X-MatPhoto-Duplicate: true` |

A change of marks sends only `marks` (the development stays as MatPhoto has it). A change of the development first sends `marks` too:
the answer has the development of the sidecar, which may hold more than MatPhoto's index knows (Lightroom's texture or split toning
before MatPhoto read the sidecar again). MatPhoto puts its change on that one and sends `develop` only when that makes a difference,
with the fields the change made and every other field of the result that is not at its default – nothing else, so a MatPhoto that
merges keeps the rest and an older one that takes the body as the whole development loses nothing. When the answer has no development
(`null`: the sidecar holds at most values that develop nothing – a split toning hue without its saturation, a balance, a straightening
of a thousandth of a degree), MatPhoto sends every field as its view shows it (also such a value the view set before), so none of those
comes back with the change and none the view shows is lost – but
`colorNoiseReduction` only when the change made it (Lightroom's 25 of a RAW stays). MatPhoto keeps what the answers say. When MatPhoto did not keep what was changed (a version that does not know a tool yet), MatPhoto says "Bitte MatPhoto
aktualisieren" – compared as MatPhoto keeps it (a development that develops nothing comes back as `null`); the crop and the
straightening are sent rounded to five decimals, as MatPhoto keeps them.

"Entwicklung kopieren" and the photo view ask for the photo first (`GET …/media/{id}`) and keep the answer in the index, so a copy never
starts from a reading MatPhoto has replaced since (after its update read the sidecars again). The index takes the answer only onto the
photo's entry while that is still where it was when MatPhoto asked – a photo moved or trashed while the answer was under way never comes
back –, and a photo MatPhoto had moved before the change feed told it moves with its entry. A copy needs MatPhoto's confirmation: while
MatPhoto cannot be reached, or when it answers `developRead: false`, nothing is copied; the photo view then opens the photo from the
index with a note and no preset of it. A MatPhoto without that call (404, or 401 from the sign-in of its pages) leaves them to the index.

**The import.** `contentHash` is the SHA-256 of the file as lowercase hex, by MatPhoto's rule (`MediaIndexer`; MatPhoto's
`ContentHash` is the same): a photo whole; a video up to 64 MB whole, a larger one over its size (8 bytes, little endian), its first and
its last 4 MB. Empty or missing: unknown (an older MatPhoto). MatPhoto keeps it in its index and compares the files of an import with
the photos of the same size by it, so a photo the library has is found under any name without fetching its original (an older MatPhoto:
MatPhoto fetches the original of a photo of the same size and hashes it).

An upload (`POST …/media`) sends `file` before `sidecar` (an older MatPhoto takes the first file part and skips a second one):
- `sidecar`: the XMP sidecar of the file on the card (`IMG_1.JPG.xmp`, else Adobe's `IMG_1.xmp`). MatPhoto writes it beside the new
  file under its sidecar name before it reads the file, so the answered Media has its marks and development and the sidecar keeps what
  only Lightroom knows. When the answer lacks the sidecar's marks or development (an older MatPhoto), MatPhoto sends them with
  `PUT …/marks` / `PUT …/develop`.
- `duplicates`: `skip` (what MatPhoto sends for a file it did not find in the library) – a file whose content the library has
  (`contentHash` and `size`, not in the trash) is not written again; the answer is the Media that has it with the header
  `X-MatPhoto-Duplicate: true` (MatPhoto counts it as "hatte die Bibliothek schon" and, when it moves, leaves it on the card).
  `keep`: the person chose a file the library has (Einstellungen › Duplikate nicht importieren off) – it is written as before, beside a
  file of the same name as `IMG_1 (2).jpg`.

## A copy made in an editor

"In MatPixel öffnen": MatPhoto Desktop develops the photo itself (the original from `GET …/original`, the development of its sidecar) and hands it to MatPixel on
the same computer; what a person saves there comes back with one call.

| Call | Answer |
| --- | --- |
| `POST libraries/{lib}/media/{id}/edited?copy=<id>`, the raw picture as the body (`image/jpeg` or `image/png`) | the Media of the copy |

- `{id}` is the original. MatPhoto names the copy (`IMG_2041 (bearbeitet).jpg`, "(edited)" in English by `Accept-Language`; a taken name gets a number), puts it into the
  album the original lies in now and takes over its date, camera, place, title, caption, keywords, creator and copyright – not the development, the rating, the
  flag and the colour. The original never changes.
- `copy` (optional) names the copy an earlier picture of the same photo became: its file is replaced – with another ending when the kind changes –, its id and its marks
  stay. A copy that is gone, or that somebody else wrote since, is not replaced: a new one is made, and the answer has its id.
- 404 with MatPhoto's JSON: the original is gone. MatPhoto Desktop then uploads the picture into the album it remembers.
- A MatPhoto without the call (404, or 401 without JSON): the usual upload with `duplicates=keep`, the facts written into the picture's EXIF and the words into the
  `sidecar`. An upload cannot replace a photo: a later picture takes the marks and the development of the copy before with it, which goes into the trash after it (with
  `DisableDelete` both stay).
- MatPhoto cannot be reached: the picture waits on the computer and is sent when it is back.

## Videos

A video is a Media of `kind: "video"`. Its edit is the one of FORMAT.md ("Videos": `thixphoto:TrimStart`, `TrimEnd`, `PosterTime`,
`Mute` in the sidecar, the turn and mirror of the development) – MatPhoto writes it into the same sidecar, so a folder library on the
same NAS folder and a MatPhoto library see the same edit. Times are integer milliseconds from the first frame a player shows.

**In the Media** (from MatPhoto with the video API on):

- `"durationMs": 6040 | null` at the top (null: a photo, or not read yet);
- `"video"`, `null` for a photo:

```json
"video": {
  "durationMs": 6040, "width": 176, "height": 144, "frameRate": 15.0,
  "videoCodec": "h263", "audioCodec": "amr_nb",
  "trimStartMs": 1000, "trimEndMs": 4000, "posterTimeMs": 2500, "mute": true,
  "rotation": 1, "flipHorizontal": false,
  "play": "direct|browser|ready|pending|failed|none"
}
```

- `audioCodec: null` means no sound. `width` and `height` are upright: the sample aspect ratio applied, then the file's own rotation –
  before the person's turn.
- **Any field of `video` may be `null`**: a video MatPhoto has not read yet, one with sound alone, a MatPhoto without ffmpeg send
  `null` for what they do not know (`frameRate`, `durationMs`, `width`, `height`, the codecs). MatPhoto reads `null` as "not known"
  (0, no codec) – never as an error; a video without a length and without codecs has no facts yet.
- `trimEndMs: null` = to the end, `posterTimeMs: null` = automatic (FORMAT.md's poster rule). A range shorter than 100 ms counts as
  none; values beyond the duration are kept and applied when read (FORMAT.md's reading rules).
- For a video `develop` is `null`: its turn and mirror live in `video` (`rotation` 0–3 quarter turns clockwise, `flipHorizontal`).
  MatPhoto takes them from there in every answer (pages, the change feed, the answers to `PUT …/marks` and `PUT …/video`, one photo) –
  a star given to a video never loses its turn.
- `version` changes with a video edit; `pictureVersion` only when the tile changes (turn, mirror, range, poster – never the sound).

**Requests:**

| Request | Answer |
|---|---|
| `PUT libraries/{lib}/media/{id}/video` `{ "trimStartMs"?, "trimEndMs"?, "posterTimeMs"?, "mute"?, "rotation"?, "flipHorizontal"? }` | the Media. A field **left out keeps** its value. **`null` clears** `trimEndMs` (to the end) and `posterTimeMs` (automatic) – `null` for any other field is a 400. MatPhoto merges the body onto what it has and checks the result. **400** `{ message, field }` for `trimStartMs < 0`, `trimEndMs < trimStartMs + 100`, `posterTimeMs < 0`, `rotation` not 0–3, a wrong type, a name twice, a photo (`field: "video"`). Viewer: **403** (Editor and up). Hidden or unknown: **404** `{ message }` in MatPhoto's words. |
| `PUT …/media/{id}/develop` on a video | **400** `{ "message": "Videos werden über …/video bearbeitet.", "field": "develop" }` |
| `GET\|HEAD …/media/{id}/play` | **200**: the file, with a single `Range` and `HEAD` – the original with its MIME type when browsers play it (`direct`, `browser`), else MatPhoto's rendition (`video/mp4`). **202** `{ "state": "pending", "phase": "queued"\|"copy"\|"convert", "progress": 0–100, "queue": n }` with `Retry-After: 2` while MatPhoto prepares it (the request queues it). **503** `{ "state": "unavailable", "retryAfter": n }` with `Retry-After` while its storage cannot be reached. **422** `{ message, field: "play" }` when it failed. **404** `{ message }`. The header **`X-MatPhoto-Play: original|rendition`** says what came. Viewer and up, shared links too. |
| `GET\|HEAD …/media/{id}/render` | the frame-exact edited MP4 of the **current** edit: **200** (ranges, `Content-Disposition: attachment; filename="CLIP0001 (bearbeitet).mp4"`), **202** and **503** as above, **422** failed (also a MatPhoto without an H.264 encoder), **404** `{ message }` for a photo or a video gone, a **bare 404** for a video with no picture whose sound is removed (nothing to render). Without an edit "Als MP4" of the whole video. Viewer and up (a download). |

**What MatPhoto does with them** (`MatPhotoSource`, `MatPhotoClient`, `HttpRangeStream`):

- **It decodes `original` itself**, at full quality and without waiting: an original up to **64 MB** is downloaded once into this
  computer's temporary folder (`%TEMP%/MatPhoto/<library>`; streamed to disk through a `.part` file of its own and renamed at its end,
  one download per file at a time – the tile, the player and an export share it; the folder is kept under 2 GB, the files read longest ago
  go first, half downloads of an earlier run are removed). A larger one is read where it is through **HTTP ranges**: `HEAD` for its
  length, then ONE open response of `bytes=N-` for the reads one after the other – a seek forward of up to 256 KB reads on in it, any
  other seek opens the next one. The headers of every answer (`HEAD` too) and every read of a body wait at most 60 s (no overall timeout on
  these downloads); a range read also ends at once when the engine stops reading (its cancel, its deadline, a watchdog). The token goes
  in the `Authorization` header, never in an address.
- **`play`** only: as a fallback when its engine cannot decode the original, and for "Mit dem Player des Systems öffnen" (a 3GP becomes
  an H.264 MP4 every system player knows). `X-MatPhoto-Play` names the file: a rendition is `.mp4`, the original keeps its extension.
- **`render`** for the export "Als MP4 (von MatPhoto)", kept per edit.
- While MatPhoto answers 202 or 503, MatPhoto asks again after `Retry-After` and shows the progress; it gives up after 2 minutes in
  which neither `progress`, `phase`, `queue` nor `state` changed. 422: MatPhoto's message is shown.
- A 404 **in MatPhoto's words** (`{ message }`) means the video is gone: "Dieses Video gibt es nicht mehr." – editing stays on for the
  other videos. A **bare** 404 of `PUT …/video` or `play` is a route an older MatPhoto does not have (see below); one of `render` for a
  video without a picture says MatPhoto makes no MP4 of it.
- A change sends **only the fields the view changed** (another device's change of the other fields stays); the answer goes into the index
  as for marks (onto the row still where it was asked).
- **A MatPhoto without the video API** answers `video` missing and `PUT …/video`, `play`, `render` 404: MatPhoto plays the original and
  locks the panel "Bearbeiten" with "Zum Bearbeiten von Videos braucht MatPhoto ein Update."; "Als MP4" says MatPhoto needs an update.

## Abgelehnt (throwaway photos)

"Abgelehnt" (`flag: "reject"`) is the mark of a throwaway photo in every app of the family (MatPhoto's `docs/INBOX-RULES.md`, step 1). Rejected
photos are no memories: the timeline, Favoriten, Explore, the people, the covers and the search leave them out; albums and lists show them
dimmed ("Abgelehnte ausblenden"); a view "Abgelehnt" shows them all.

| Request | Response |
|---|---|
| `GET libraries` | `rejectedTrashDays`: "Abgelehnte nach … Tagen in den Papierkorb" of the library – `0` (off, the default), `7`, `30` or `90`; missing from an older MatPhoto (off). Set in MatPhoto (Administration → Storages → a library, tab General); **MatPhoto's background trashes** every photo whose `rejectedAt` is older (through its trash, recorded). |
| `GET explore`, `GET explore/media?scope=…` | leave rejected photos out (cards, numbers, covers, their photos) |
| `GET explore/media?scope=rejected` | the rejected photos of every library the account sees, newest first |
| `POST libraries/{lib}/media/trash` `{ "ids": [] }` | "Alle in den Papierkorb" of an app: the usual trash with the ids of the rejected photos |

`media` and `changes` keep answering every photo, the rejected ones too (an app's index needs them). **What MatPhoto does:** it reads
`marks.rejectedAt` into its index, shows `rejectedTrashDays` read only in the library form ("In MatPhoto eingestellt") and **never trashes by
the timer itself** in a MatPhoto library (the server does). It does not call `explore`: it leaves the rejected photos out of its own index's
views by the same rules (`PhotoQuery.LeavesOutRejected`). "Alle in den Papierkorb" sends `media/trash` with the ids of every rejected photo of
the library.

## The rules of the inbox and the fates of the import

Step 3 of MatPhoto's `docs/INBOX-RULES.md`: the rules of a library are the JSON of `.thixphoto/inbox-rules.json` (FORMAT.md).

| Request | Response |
|---|---|
| `GET libraries/{lib}/inbox-rules` | `{ "version": 1, "rules": [...], "custom": false, "canChange": true }` – `custom` false: none of its own, the default answered; `canChange`: the account is Editor of the library or an administrator. An older MatPhoto: a bare 404. |
| `PUT libraries/{lib}/inbox-rules` `{ "rules": [...] \| null }` | as `GET`; 400 with the field of the first error (`rules[2].when.kinds`), 403 for a Viewer |

Step 4: a rule may have `similar` and `contents` (the image model); `GET` answers `imageModel { enabled, available, done, total }` of MatPhoto's server.
MatPhoto decides `contents` of a MatPhoto library with its own model (when switched on here); `similar` needs MatPhoto's examples and fits nothing in
MatPhoto's import of a MatPhoto library.

**What MatPhoto Desktop does:** its import of a card or a folder of this computer reads the rules of the open library – a MatPhoto library's through
this API, an older MatPhoto or one offline: the default – and applies them itself; *Ablehnen* uploads the file and sets `flag: "reject"` through
`PUT …/marks` (MatPhoto stamps `rejectedAt`), *Verwerfen* uploads nothing. The rules are edited in the library form (tab Import) and saved with
`PUT`. What waits in MatPhoto's import folders (a phone's backup, a web upload) is sorted by MatPhoto itself: [below](#the-import-of-a-matphoto-library).

## The import of a MatPhoto library

"Wartet auf dich" and "Einsortieren" of a MatPhoto library use MatPhoto's own import (its `docs/APP-API.md` "The smart import"; client
`MatPhotoClient`, the review both ways in `MatPhotoImports`, the flow in `ImportService` – `ImportService.Server.cs`):

| Request | What MatPhoto Desktop does with it |
|---|---|
| `GET import/waiting` | "Wartet auf dich": the rows of the open library (`library` = its id), also a folder with `count` 0 whose files an open review holds; `review` → "Weiter prüfen" |
| `POST import` `{ "storage", "path", "move": true }` | "Einsortieren" of a row without `review` (`reopened: true` answers the open review) |
| `GET import/{token}` | asked every 2 s while `analyzing` or `importing` (not after the page went, nor after its library closed); `review`: shown as the desktop's own review; `collecting` (a web upload still under way): "Wird noch hochgeladen." – neither asked again nor cancelled; `done` of a run comes before MatPhoto's scan has recorded its new photos: the change feed is asked every 2 s until the index has them (`ImportedHere` – the files of the groups not in an album of another library –, at most 60 s; the rest comes with the next look at MatPhoto); its `albums` say where the files went (an older MatPhoto sends none: the names in the target folder) |
| `GET import/{token}/items/{id}/thumb`, `…/preview` | the thumbnails of the review (none asked when `hasThumb` is false), the picture of its viewer |
| `POST import/{token}/decide` | `start: false` before every `move`/`merge`, "Für später speichern", when the page is left and before another library opens; `start: true` is "Importieren". Sent: `target` (the library, the folder of "Neue Alben in" – MatPhoto's own target folder offered and kept also where no album lies yet –, `yearFolders` for a place "… (Jahresordner)": only to a MatPhoto that sends it), every group (`name` only when changed here – a choice in "Album" counts –, `include` false = skipped, `existingAlbum` always – an album of another library the group has is sent back as it is –, `fate` of a group not skipped), the files whose `fate`/`dismissed` changed since MatPhoto's last answer. MatPhoto refuses an album without a name on every decide: refused as the page goes, the edits stay in the desktop and are shown again |
| `POST import/{token}/move`, `…/merge` | "Verschieben nach …" (also a drop on another album), "Neues Album aus Auswahl" (`group: null`, `name`), "Zusammenführen mit …"; the answer replaces the albums |
| `POST import/{token}/cancel` | "Import abbrechen" (asked first) and "Abbrechen" while MatPhoto analyses – the files wait again |
| `GET import/history` | "Zuletzt importiert" adds MatPhoto's ended imports (done, failed, cancelled) to this computer's. `source` is the storage's name and the rows are of every library of the account; `path` (the folder, since 16.12.2026) names the row and `library` keeps only this library's – an older MatPhoto sends neither (the storage's name, every library) |

A group's key is MatPhoto's group id, a file's key its item id; a group's `name` is split into the date and the title of the card (an album the group goes
into names it). Every field of 15.12.2026 may be missing: without `canSkip` (an older MatPhoto – the only sign of it: a route MatPhoto does not have
answers **401** without JSON, from the sign-in of its pages, like an expired sign-in, never a bare 404), the review offers no move, merge, new album, skip of
a single file or preview and says once "Zum Verschieben und Zusammenführen braucht MatPhoto ein Update.";
`canSkip: false` (an upload into MatPhoto's volume) names a group's skip "Nicht importieren" and offers no skip of a file. In a skipped album (`include`
false) the review shows what MatPhoto's run does: a file's own discard holds (also the one a rule gave), an import or rejection the person gave comes in, one
a rule gave waits with the album. A 400 of `decide` saves nothing:
the review stays as it is with the message; a 409 (no longer in review) shows the import as MatPhoto has it now.

All of it is checked against a real MatPhoto by the opt-in `RealMatPhotoImportTests` and `RealMatPhotoWindowTests` (CLAUDE.md "Build / run / test"):
what the review shows before "Importieren" – each file's fate, the counts of its foot – is what MatPhoto's run does.

## Collections

| Request | Response |
|---|---|
| `GET libraries/{lib}/collections` | `[{ "id", "name", "description", "mediaIds": [], "smartFilter": Filter or null, "updateDate" }]` – also the lists made in the web: they belong to no library, come with every library they hold photos of and with all of them while they are empty |
| `PUT libraries/{lib}/collections/{id}` the collection | 200 (create or replace; the id comes from the device, a GUID) |
| `DELETE libraries/{lib}/collections/{id}` | 200 |

**Filter** (smart collection): `{ "search": "", "minRating": 0, "flag": null, "label": null, "keyword": "", "camera": "",
"takenFrom": "2025-01-01", "takenTo": null }` – the server evaluates it like MatPhoto (search in file name, album, keywords,
title, caption, camera).

## Web pages ("In MatPhoto öffnen")

Not the API, but MatPhoto's own web UI under the same address (`LibraryService.WebUrl`, `CatalogService.WebUrl`):

| What | Page | MatPhoto |
|---|---|---|
| A library | `{server}/Albums?storage={lib}` (the library id of the API is the id of the storage; the form before a library is chosen: `{server}/Albums`) | `src/MatPhoto/Pages/Albums/Index.cshtml` (`@page "/Albums"`, filter `storage`) |
| A photo | `{server}/Photos#m{id}` (the media id of the API) | `src/MatPhoto/Pages/Photos/Index.cshtml` (`@page "/Photos"`); its grid (`wwwroot/js/photos.js`, `openFromHash`) opens the viewer for `#m<id>` |

MatPhoto has no page of its own per photo and the API names albums by their folder (no album id), so a photo opens in the viewer over the timeline.

## Order of work for MatPhoto

1. Sidecar fields for marks and development (FORMAT.md) + web UI to show and set stars, flags, colours, keywords.
2. Device sign-in + tokens + "Verbundene Apps".
3. Read endpoints (`libraries`, `media`, `albums`, `thumb/preview/original`), revision + `changes`.
4. Write endpoints (marks, develop with server rendering, albums, move, trash, upload), collections.
5. Contract tests against this document (MatPhoto's `FakeMatPhoto` shows the expected behaviour).
