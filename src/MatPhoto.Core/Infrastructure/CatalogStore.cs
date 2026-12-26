using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Infrastructure;

/// <summary>What the index knows about a file: enough to tell whether it changed since the last scan.</summary>
internal sealed record FileState(long Id, long Size, long Modified, long SidecarModified, bool TraitsUnread = false);

/// <summary>
/// The index of ONE library on this computer (SQLite, <c>libraries/&lt;id&gt;/index.db</c>): every photo with its metadata, marks and development, so the grid,
/// the search and the filters answer at once even when the library is on a slow NAS. It is a cache – the files and their sidecars are the truth, and a scan
/// makes it again. Only the business layer uses this class.
///
/// Tables follow the relational rules of the project (PascalCase, key "Id", audit columns, UpdateState). Dates of files are Unix milliseconds (UTC); the time
/// a photo was taken is the wall clock of the camera as text (<c>2023-11-09T14:22:33</c>), so it sorts.
/// </summary>
internal sealed partial class CatalogStore : IDisposable
{
    /// <summary>
    /// The sidecar time of a photo whose sidecar could not be read (<see cref="PhotoRecord.SidecarUnread"/>): never the time of a real one, so every scan reads
    /// that sidecar again until it can.
    /// </summary>
    public const long SidecarUnread = -1;

    /// <summary>
    /// 2: the developments are read with Struktur, Farbstimmung, Korn and Rauschen, and the stamps know the engine's blur revision. 3: the stamps know the
    /// engine revision of grain, foliage and noise reduction. 4: the content hash of a photo (the import's duplicates). 5: the photos know the face
    /// regions of their sidecars (Faces), and the index keeps faces and people (Face, Person, FaceRejection, FaceLook) – the next scan reads every sidecar again.
    /// 6: videos – what the engine read (VideoFacts, DurationMs) and what a person set (VideoEdit, with the turn and mirror the poster shows); the stamp of a video
    /// is the stamp of its edit (<see cref="StampOf"/>). Every column is added only when it is not there (an index an older MatPhoto opened meanwhile is
    /// version 5 again with the columns kept).
    /// 7: the sidecars of videos are read again once – what a person set on a video (the four video properties) comes into the index.
    /// 8: Entdecken – the town and country of a position (City, CountryCode: <see cref="GeoPlaces.Nearest"/>, made from the position whenever a photo is written,
    /// so every library has them) and what only the file tells (Traits: <see cref="PhotoTraits"/>); the files of a folder library that may tell something (without
    /// a camera, GIFs, WebPs) are read again once (<see cref="TraitsUnread"/>).
    /// 9: the moment of a rejection (RejectedAt, Unix ms: <see cref="PhotoMarks.RejectedAt"/>); only the sidecars of the rejected photos of a folder library are
    /// read again by the next scan (no other photo can have one).
    /// </summary>
    private const int SchemaVersion = 9;

    /// <summary>The condition of a photo that is no memory (<see cref="PhotoQuery.LeavesOutRejected"/>): not rejected.</summary>
    private const string NotRejected = "Flag <> 2";

    /// <summary>
    /// A bit of Traits beside the <see cref="PhotoTraits"/>: the file was not read since the index knows them (an index of before schema 8) – the next scan of a
    /// folder library reads it again (<see cref="FileState.TraitsUnread"/>). Never part of <see cref="PhotoRecord.Traits"/>.
    /// </summary>
    private const int TraitsUnread = 1 << 16;

    /// <summary>A Live Photo: a photo and a video of at most this length with the same name in the same folder (MatPhoto's rule).</summary>
    private const int LiveVideoMs = 5000;

    private const string DevelopOutdatedKey = "develop-outdated";

    private const string ScanWantedKey = "scan-wanted";

    /// <summary>The <see cref="GeoPlaces.DataStamp"/> of the towns the index found its photos' City and CountryCode with (State).</summary>
    private const string GeoDataKey = "geo-data";

    /// <summary>
    /// The stamp of the towns every index of schema 8 and 9 was made with before it kept one: <c>Resources/Geo</c> from 4.12.2026 (the towns of GeoNames' dump of
    /// then; the German columns of 16.12.2026 changed none of them).
    /// </summary>
    private const string GeoDataBefore = "220805f4f81aa7bc";

    private const string PhotoColumns = """
        Id, Path, AlbumPath, FileName, Kind, IsRaw, Size, Modified, TakenDate, Width, Height, CameraMake, CameraModel, LensModel, FNumber, ExposureTime, Iso,
        FocalLength, Latitude, Longitude, Rating, Flag, Label, Keywords, Title, Caption, Creator, Copyright, Develop, EditStamp, RemoteId, SidecarModified, ContentHash,
        Faces, DurationMs, VideoFacts, VideoEdit, Traits, RejectedAt
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;
    private bool _closed;

    public CatalogStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 30 }.ToString());
        _connection.Open();
        // the name of a file without its extension: a Live Photo is a photo and a video of the same stem
        _connection.CreateFunction("stem", (string name) => Path.GetFileNameWithoutExtension(name), isDeterministic: true);
        CreateSchema();
    }

    // ---- Photos ----------------------------------------------------------------------------------------------------

    /// <summary>The state of every file (path → size, time, sidecar time): what a scan compares.</summary>
    public Dictionary<string, FileState> FileStates()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT Path, Id, Size, Modified, SidecarModified, (Traits & {TraitsUnread}) <> 0 FROM Photo";
            using var reader = command.ExecuteReader();
            var states = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                states[reader.GetString(0)] = new FileState(reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5) != 0);
            }

            return states;
        }
    }

    /// <summary>Adds or replaces photos (by path) in one transaction.</summary>
    public void Upsert(IEnumerable<(PhotoRecord Photo, DevelopSettings Develop, long SidecarModified)> photos)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            UpsertIn(transaction, photos);
            transaction.Commit();
        }
    }

    /// <summary>
    /// The change feed of a library whose photos have ids of their own (MatPhoto) in one step: the photos of <paramref name="deleted"/> leave the index, and every
    /// photo of <paramref name="records"/> keeps its row and its id wherever it moved. The moves go in two steps – every moving row first to a place of its own,
    /// then each to its path –, so photos that swap their paths, or one that takes the path another one leaves in the same feed, keep their ids and leave no
    /// second row behind. A row on a path a photo of the feed takes that is not that photo's leaves (it never becomes that photo under its id), and so do
    /// further rows of one photo (left by an older MatPhoto); then the records are put in.
    /// </summary>
    public void ApplyRemoteChanges(IReadOnlyCollection<string> deleted, IReadOnlyList<(PhotoRecord Photo, DevelopSettings Develop, long SidecarModified)> records)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            SqliteCommand Command(string sql)
            {
                var command = Connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                return command;
            }

            using (var delete = Command("DELETE FROM Photo WHERE RemoteId IN (SELECT value FROM json_each($ids))"))
            {
                delete.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(deleted));
                delete.ExecuteNonQuery();
            }

            var targets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (photo, _, _) in records)
            {
                if (photo.RemoteId is { } remote)
                {
                    targets[remote] = photo.Path;
                }
            }

            var rows = new List<(long Id, string Path, string Remote)>();
            using (var select = Command("SELECT Id, Path, RemoteId FROM Photo WHERE RemoteId IN (SELECT value FROM json_each($ids))"))
            {
                select.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(targets.Keys));
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
                }
            }

            // per photo the row that stays: the one on its path, else the oldest; a row that is not on its path moves
            var moving = new List<(long Id, string To)>();
            var surplus = new List<long>();
            foreach (var photoRows in rows.GroupBy(row => row.Remote, StringComparer.Ordinal))
            {
                var to = targets[photoRows.Key];
                var keep = photoRows.Where(row => string.Equals(row.Path, to, StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(photoRows.MinBy(row => row.Id)).First();
                surplus.AddRange(photoRows.Where(row => row.Id != keep.Id).Select(row => row.Id));
                if (!string.Equals(keep.Path, to, StringComparison.Ordinal))
                {
                    moving.Add((keep.Id, to));
                }
            }

            using (var delete = Command("DELETE FROM Photo WHERE Id IN (SELECT value FROM json_each($ids))"))
            {
                delete.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(surplus));
                delete.ExecuteNonQuery();
            }

            using (var park = Command("UPDATE Photo SET Path = $parked WHERE Id = $id"))
            {
                var parked = park.Parameters.Add("$parked", SqliteType.Text);
                var id = park.Parameters.Add("$id", SqliteType.Integer);
                foreach (var row in moving)
                {
                    // a path no photo has (paths never begin with a control character)
                    parked.Value = $"\u0001moving/{row.Id}";
                    id.Value = row.Id;
                    park.ExecuteNonQuery();
                }
            }

            using (var free = Command("DELETE FROM Photo WHERE Path = $path AND (RemoteId IS NULL OR RemoteId <> $remote)"))
            {
                var path = free.Parameters.Add("$path", SqliteType.Text);
                var remote = free.Parameters.Add("$remote", SqliteType.Text);
                foreach (var (photo, _, _) in records)
                {
                    path.Value = photo.Path;
                    remote.Value = (object?)photo.RemoteId ?? DBNull.Value;
                    free.ExecuteNonQuery();
                }
            }

            // paths compare without case (the column's collation): two photos that move onto paths differing only in case meet on one row, the later wins
            using (var clear = Command("DELETE FROM Photo WHERE Path = $to AND Id <> $id"))
            using (var move = Command("UPDATE Photo SET Path = $to, UpdateDate = $now, UpdateState = 2 WHERE Id = $id"))
            {
                var clearTo = clear.Parameters.Add("$to", SqliteType.Text);
                var clearId = clear.Parameters.Add("$id", SqliteType.Integer);
                var to = move.Parameters.Add("$to", SqliteType.Text);
                var id = move.Parameters.Add("$id", SqliteType.Integer);
                move.Parameters.AddWithValue("$now", Now());
                foreach (var row in moving)
                {
                    clearTo.Value = to.Value = row.To;
                    clearId.Value = id.Value = row.Id;
                    clear.ExecuteNonQuery();
                    move.ExecuteNonQuery();
                }
            }

            UpsertIn(transaction, records);
            transaction.Commit();
        }
    }

    /// <summary>
    /// One photo as its library answered for it just now (<see cref="Sources.IPhotoSource.RefreshAsync"/>), put onto the row with its remote id – only while that
    /// row is still on <paramref name="askedAt"/>, where it was when the library was asked: an answer never brings back a photo that left the index or moved
    /// while the library answered (the change feed or this MatPhoto knew newer). A photo the library moved before it answered moves with its row (its id stays),
    /// unless another row holds its new path (the change feed sorts that out). False when nothing was written.
    /// </summary>
    public bool PutAnswer(string askedAt, (PhotoRecord Photo, DevelopSettings Develop, long SidecarModified) answer)
    {
        if (answer.Photo.RemoteId is not { } remote)
        {
            return false;
        }

        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            long id;
            using (var find = Connection.CreateCommand())
            {
                find.Transaction = transaction;
                find.CommandText = "SELECT Id FROM Photo WHERE RemoteId = $remote AND Path = $path ORDER BY Id LIMIT 1";
                find.Parameters.AddWithValue("$remote", remote);
                find.Parameters.AddWithValue("$path", askedAt);
                if (find.ExecuteScalar() is not long found)
                {
                    return false;
                }

                id = found;
            }

            using (var taken = Connection.CreateCommand())
            {
                taken.Transaction = transaction;
                taken.CommandText = "SELECT COUNT(*) FROM Photo WHERE Path = $path AND Id <> $id";
                taken.Parameters.AddWithValue("$path", answer.Photo.Path);
                taken.Parameters.AddWithValue("$id", id);
                if (Convert.ToInt64(taken.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                {
                    return false;
                }
            }

            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE Photo SET Path = $path, AlbumPath = $album, FileName = $name, Kind = $kind, IsRaw = $raw, Size = $size, Modified = $modified, TakenDate = $taken,
                    Width = $width, Height = $height, CameraMake = $make, CameraModel = $model, LensModel = $lens, FNumber = $f, ExposureTime = $exposure, Iso = $iso,
                    FocalLength = $focal, Latitude = $lat, Longitude = $lon, Rating = $rating, Flag = $flag, Label = $label, Keywords = $keywords, Title = $title,
                    Caption = $caption, Creator = $creator, Copyright = $copyright, Develop = $develop, EditStamp = $stamp, SidecarModified = $sidecar,
                    Faces = $faces, RemoteId = $remote, SearchText = $search, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2, VideoEdit = $videoedit,
                    Traits = $traits, City = $city, CountryCode = $country, RejectedAt = $rejected,
                    ContentHash = CASE WHEN $hash IS NOT NULL THEN $hash WHEN Size = $size AND Modified = $modified THEN ContentHash ELSE NULL END,
                    VideoFacts = CASE WHEN $facts IS NOT NULL THEN $facts WHEN Size = $size AND Modified = $modified THEN VideoFacts ELSE NULL END,
                    DurationMs = CASE WHEN $duration IS NOT NULL THEN $duration WHEN Size = $size AND Modified = $modified THEN DurationMs ELSE NULL END
                WHERE Id = $id
                """;
            var parameters = PhotoParameters(command);
            command.Parameters.AddWithValue("$id", id);
            SetPhoto(parameters, answer.Photo, answer.Develop, answer.SidecarModified);
            command.ExecuteNonQuery();
            transaction.Commit();
            return true;
        }
    }

    /// <summary>Adds or replaces photos (by path) within a transaction that is open.</summary>
    private void UpsertIn(SqliteTransaction transaction, IEnumerable<(PhotoRecord Photo, DevelopSettings Develop, long SidecarModified)> photos)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Photo (Path, AlbumPath, FileName, Kind, IsRaw, Size, Modified, TakenDate, Width, Height, CameraMake, CameraModel, LensModel, FNumber,
                ExposureTime, Iso, FocalLength, Latitude, Longitude, Rating, Flag, Label, Keywords, Title, Caption, Creator, Copyright, Develop, EditStamp,
                SidecarModified, Faces, RemoteId, SearchText, ContentHash, VideoFacts, DurationMs, VideoEdit, Traits, City, CountryCode, RejectedAt, ChangeDate, CreateDate,
                CreateUserId, UpdateDate, UpdateUserId, UpdateState)
            VALUES ($path, $album, $name, $kind, $raw, $size, $modified, $taken, $width, $height, $make, $model, $lens, $f, $exposure, $iso, $focal, $lat, $lon,
                $rating, $flag, $label, $keywords, $title, $caption, $creator, $copyright, $develop, $stamp, $sidecar, $faces, $remote, $search, $hash, $facts,
                $duration, $videoedit, $traits, $city, $country, $rejected, $now, $now, 1, $now, 1, 1)
            ON CONFLICT (Path) DO UPDATE SET AlbumPath = $album, FileName = $name, Kind = $kind, IsRaw = $raw, Size = $size, Modified = $modified,
                TakenDate = $taken, Width = $width, Height = $height, CameraMake = $make, CameraModel = $model, LensModel = $lens, FNumber = $f,
                ExposureTime = $exposure, Iso = $iso, FocalLength = $focal, Latitude = $lat, Longitude = $lon, Rating = $rating, Flag = $flag, Label = $label,
                Keywords = $keywords, Title = $title, Caption = $caption, Creator = $creator, Copyright = $copyright, Develop = $develop, EditStamp = $stamp,
                SidecarModified = $sidecar, Faces = $faces, RemoteId = $remote, SearchText = $search, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2,
                VideoEdit = $videoedit, Traits = $traits, City = $city, CountryCode = $country, RejectedAt = $rejected,
                ContentHash = CASE WHEN $hash IS NOT NULL THEN $hash WHEN Size = $size AND Modified = $modified THEN ContentHash ELSE NULL END,
                VideoFacts = CASE WHEN $facts IS NOT NULL THEN $facts WHEN Size = $size AND Modified = $modified THEN VideoFacts ELSE NULL END,
                DurationMs = CASE WHEN $duration IS NOT NULL THEN $duration WHEN Size = $size AND Modified = $modified THEN DurationMs ELSE NULL END
            """;
        var parameters = PhotoParameters(command);
        foreach (var (photo, develop, sidecarModified) in photos)
        {
            SetPhoto(parameters, photo, develop, sidecarModified);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The parameters of a photo's columns (<see cref="SetPhoto"/> fills them).</summary>
    private static Dictionary<string, SqliteParameter> PhotoParameters(SqliteCommand command) =>
        new[] { "$path", "$album", "$name", "$kind", "$raw", "$size", "$modified", "$taken", "$width", "$height", "$make", "$model", "$lens",
            "$f", "$exposure", "$iso", "$focal", "$lat", "$lon", "$rating", "$flag", "$label", "$keywords", "$title", "$caption", "$creator", "$copyright",
            "$develop", "$stamp", "$sidecar", "$remote", "$search", "$hash", "$now", "$faces", "$facts", "$duration", "$videoedit", "$traits", "$city", "$country", "$rejected" }
            .ToDictionary(name => name, name => command.Parameters.Add(name, SqliteType.Text));

    private static void SetPhoto(Dictionary<string, SqliteParameter> parameters, PhotoRecord photo, DevelopSettings develop, long sidecarModified)
    {
        void Set(string name, object? value) => parameters[name].Value = value ?? DBNull.Value;
        Set("$path", photo.Path);
        Set("$album", photo.AlbumPath);
        Set("$name", photo.FileName);
        Set("$kind", (int)photo.Kind);
        Set("$raw", photo.IsRaw ? 1 : 0);
        Set("$size", photo.Size);
        Set("$modified", photo.Modified.ToUnixTimeMilliseconds());
        Set("$taken", FormatTaken(photo.TakenDate));
        Set("$width", photo.Width);
        Set("$height", photo.Height);
        Set("$make", photo.CameraMake);
        Set("$model", photo.CameraModel);
        Set("$lens", photo.LensModel);
        Set("$f", photo.FNumber);
        Set("$exposure", photo.ExposureTime);
        Set("$iso", photo.Iso);
        Set("$focal", photo.FocalLength);
        Set("$lat", photo.Latitude);
        Set("$lon", photo.Longitude);
        var place = PlaceOf(photo.Latitude, photo.Longitude);
        Set("$city", place?.City);
        Set("$country", place?.CountryCode);
        Set("$traits", (int)photo.Traits);
        SetMarks(parameters, photo.Marks);
        Set("$develop", DevelopJson(develop));
        Set("$stamp", StampOf(photo.Kind, develop, photo.VideoEdit));
        Set("$videoedit", VideoEditJson(photo.Kind, photo.VideoEdit, develop));
        Set("$facts", photo.Video is { } facts ? FactsJson(facts, photo.Size, photo.Modified.ToUnixTimeMilliseconds()) : null);
        Set("$duration", photo.Video is { Failed: false } known && known.DurationMs > 0 ? known.DurationMs : photo.DurationMs);
        Set("$sidecar", sidecarModified);
        Set("$remote", photo.RemoteId);
        Set("$search", SearchTextOf(photo));
        Set("$hash", Files.ContentHash.IsHash(photo.ContentHash) ? photo.ContentHash : null);
        Set("$now", Now());
    }

    /// <summary>The marks and the development of photos changed (by this computer, another one or another program).</summary>
    public void UpdateMarks(IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)> changes) => Update(changes, changed: true);

    /// <summary>
    /// The marks and the development of photos as this MatPhoto reads sidecars that did not change (after an update, <see cref="DevelopOutdated"/>): nobody
    /// changed the photos, so the time of their last change ("Zuletzt geändert") stays.
    /// </summary>
    public void UpdateReadAgain(IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)> changes) => Update(changes, changed: false);

    /// <summary>
    /// The sidecars of these photos could not be read now: the index keeps their marks and development, and every scan reads them again until it can
    /// (<see cref="SidecarUnread"/>).
    /// </summary>
    public void MarkSidecarUnread(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET SidecarModified = $unread, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2 WHERE Id IN (SELECT value FROM json_each($ids))";
            command.Parameters.AddWithValue("$unread", SidecarUnread);
            command.Parameters.AddWithValue("$now", Now());
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            command.ExecuteNonQuery();
        }
    }

    private void Update(IReadOnlyList<(long Id, PhotoMarks Marks, DevelopSettings Develop, long SidecarModified)> changes, bool changed)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                UPDATE Photo SET Rating = $rating, Flag = $flag, Label = $label, Keywords = $keywords, Title = $title, Caption = $caption, Creator = $creator,
                    Copyright = $copyright, Faces = $faces, RejectedAt = $rejected, Develop = $develop, EditStamp = $stamp, VideoEdit = $videoedit,
                    SidecarModified = $sidecar, {(changed ? "ChangeDate = $now, " : "")}UpdateDate = $now, UpdateUserId = 1, UpdateState = 2
                WHERE Id = $id
                """;
            var parameters = new[] { "$id", "$rating", "$flag", "$label", "$keywords", "$title", "$caption", "$creator", "$copyright", "$develop", "$stamp",
                "$sidecar", "$now", "$faces", "$videoedit", "$rejected" }.ToDictionary(name => name, name => command.Parameters.Add(name, SqliteType.Text));
            var videos = VideoEditsOf(transaction, changes.Select(change => change.Id));
            foreach (var (id, marks, develop, sidecarModified) in changes)
            {
                // a change of marks or of the development leaves a video's edit as it is (only a video edit writes it); its turn and mirror follow the development
                var (kind, edit) = videos.GetValueOrDefault(id, (MediaKind.Photo, VideoEdit.Empty));
                parameters["$id"].Value = id;
                SetMarks(parameters, marks);
                parameters["$develop"].Value = (object?)DevelopJson(develop) ?? DBNull.Value;
                parameters["$stamp"].Value = StampOf(kind, develop, edit);
                parameters["$videoedit"].Value = (object?)VideoEditJson(kind, edit, develop) ?? DBNull.Value;
                parameters["$sidecar"].Value = sidecarModified;
                parameters["$now"].Value = Now();
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            RefreshSearchText(changes.Select(change => change.Id));
        }
    }

    public PhotoRecord? Find(long id)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadPhoto(reader) : null;
        }
    }

    public PhotoRecord? FindByPath(string path)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Path = $path";
            command.Parameters.AddWithValue("$path", path);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadPhoto(reader) : null;
        }
    }

    /// <summary>The photo of a server's library by its id there.</summary>
    public PhotoRecord? FindByRemoteId(string remoteId)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE RemoteId = $id LIMIT 1";
            command.Parameters.AddWithValue("$id", remoteId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadPhoto(reader) : null;
        }
    }

    public List<PhotoRecord> FindMany(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Id IN (SELECT value FROM json_each($ids))";
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            using var reader = command.ExecuteReader();
            var photos = new List<PhotoRecord>();
            while (reader.Read())
            {
                photos.Add(ReadPhoto(reader));
            }

            return photos;
        }
    }

    /// <summary>The development of a photo as the index knows it (default when none).</summary>
    public DevelopSettings DevelopOf(long id)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Develop FROM Photo WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() is string json ? Deserialize<DevelopSettings>(json) ?? DevelopSettings.Default : DevelopSettings.Default;
        }
    }

    /// <summary>
    /// What the video engine read from a video – kept only while the file is the one that was read (size and time): a file that changed meanwhile keeps
    /// nothing. A failed reading is kept too, so a broken file is not read again until it changes. False when nothing was written.
    /// </summary>
    public bool SetVideoFacts(long id, VideoFacts facts, long size, DateTimeOffset modified)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                UPDATE Photo SET VideoFacts = $facts, DurationMs = $duration, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2
                WHERE Id = $id AND Size = $size AND Modified = $modified
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$facts", FactsJson(facts, size, modified.ToUnixTimeMilliseconds()));
            command.Parameters.AddWithValue("$duration", facts is { Failed: false, DurationMs: > 0 } ? facts.DurationMs : DBNull.Value);
            command.Parameters.AddWithValue("$size", size);
            command.Parameters.AddWithValue("$modified", modified.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$now", Now());
            return command.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>
    /// What the sidecars of videos say of their edits (the scan, a video edit): the column with the turn and mirror of the development the index has, and the
    /// stamp. Photos in the list are left as they are (a photo has no video edit).
    /// </summary>
    public void UpdateVideoEdits(IReadOnlyCollection<(long Id, VideoEdit Edit)> edits)
    {
        if (edits.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            var rows = new Dictionary<long, (MediaKind Kind, DevelopSettings Develop)>();
            using (var select = Connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT Id, Kind, Develop FROM Photo WHERE Id IN (SELECT value FROM json_each($ids))";
                select.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(edits.Select(edit => edit.Id)));
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    rows[reader.GetInt64(0)] = ((MediaKind)reader.GetInt32(1),
                        reader.IsDBNull(2) ? DevelopSettings.Default : Deserialize<DevelopSettings>(reader.GetString(2)) ?? DevelopSettings.Default);
                }
            }

            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE Photo SET VideoEdit = $videoedit, EditStamp = $stamp, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2 WHERE Id = $id AND Kind = 1";
            var id = command.Parameters.Add("$id", SqliteType.Integer);
            var json = command.Parameters.Add("$videoedit", SqliteType.Text);
            var stamp = command.Parameters.Add("$stamp", SqliteType.Text);
            command.Parameters.AddWithValue("$now", Now());
            foreach (var (photoId, edit) in edits)
            {
                if (rows.TryGetValue(photoId, out var row) && row.Kind == MediaKind.Video)
                {
                    id.Value = photoId;
                    json.Value = (object?)VideoEditJson(row.Kind, edit, row.Develop) ?? DBNull.Value;
                    stamp.Value = StampOf(row.Kind, row.Develop, edit);
                    command.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    /// <summary>The edit of a video as the index knows it (empty for a photo or an unknown id).</summary>
    public VideoEdit VideoEditOf(long id) => Find(id)?.VideoEdit ?? VideoEdit.Empty;

    /// <summary>Forgets what the engine read from a video ("Erneut versuchen": read it again).</summary>
    public void ForgetVideoFacts(long id)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET VideoFacts = NULL, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2 WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// The stamp of a photo's picture – the one place every writer takes it from: a photo's development (<see cref="DevelopSettings.Stamp"/>), a video's edit
    /// with its turn and mirror (<see cref="VideoEdit.Stamp"/>; other development values on a video are kept but not applied).
    /// </summary>
    internal static string StampOf(MediaKind kind, DevelopSettings develop, VideoEdit edit) =>
        kind == MediaKind.Video ? edit.Stamp(develop.Rotation, develop.FlipHorizontal) : develop.Stamp();

    /// <summary>The size of a photo as its pixels are, upright (the metadata did not say it, or said it wrongly).</summary>
    public void UpdateSize(long id, int width, int height)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET Width = $width, Height = $height, UpdateDate = $now, UpdateUserId = 1, UpdateState = 2 WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$width", width);
            command.Parameters.AddWithValue("$height", height);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
        }
    }

    public void Delete(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Photo WHERE Path = $path";
            var parameter = command.Parameters.Add("$path", SqliteType.Text);
            foreach (var path in paths)
            {
                parameter.Value = path;
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>A photo moved: its row keeps its id (and so its place in collections of this computer's views).</summary>
    public void Move(string from, string to, string album, string fileName)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                DELETE FROM Photo WHERE Path = $to AND Path <> $from;
                UPDATE Photo SET Path = $to, AlbumPath = $album, FileName = $name, UpdateDate = $now, UpdateState = 2 WHERE Path = $from;
                """;
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$to", to);
            command.Parameters.AddWithValue("$album", album);
            command.Parameters.AddWithValue("$name", fileName);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
            RefreshSearchTextWhere("Path = $path", ("$path", to));
        }
    }

    /// <summary>A folder was renamed or moved: every photo and folder below it follows (a folder the index knew at the new place already is the same one).</summary>
    public void MoveFolder(string from, string to)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE Photo SET Path = $to || substr(Path, length($from) + 1), AlbumPath = $to || substr(AlbumPath, length($from) + 1), UpdateDate = $now, UpdateState = 2
                    WHERE AlbumPath = $from OR AlbumPath LIKE $prefix ESCAPE '\';
                UPDATE OR REPLACE Folder SET Path = $to || substr(Path, length($from) + 1) WHERE Path = $from OR Path LIKE $prefix ESCAPE '\';
                """;
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$to", to);
            command.Parameters.AddWithValue("$prefix", EscapeLike(from) + "/%");
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
            transaction.Commit();
            RefreshSearchTextWhere("AlbumPath = $album OR AlbumPath LIKE $prefix ESCAPE '\\'", ("$album", to), ("$prefix", EscapeLike(to) + "/%"));
        }
    }

    // ---- Queries ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// A page of photos. <paramref name="collectionPaths"/>: the paths of a plain collection (scope Collection); <paramref name="smartFilter"/>: the filter
    /// of a smart collection (scope Collection).
    /// </summary>
    public Page<PhotoRecord> Query(PhotoQuery query, IReadOnlyList<string>? collectionPaths = null, PhotoFilter? smartFilter = null)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            var where = new List<string>();
            switch (query.Scope)
            {
                case PhotoScope.Favorites:
                    where.Add($"Flag = {(int)PhotoFlag.Pick}");
                    break;
                case PhotoScope.Rejected:
                    where.Add($"Flag = {(int)PhotoFlag.Reject}");
                    break;
                case PhotoScope.Edited:
                    where.Add("EditStamp <> ''");
                    break;
                case PhotoScope.Videos:
                    where.Add($"Kind = {(int)MediaKind.Video}");
                    break;
                case PhotoScope.Raw:
                    where.Add("IsRaw = 1");
                    break;
                case PhotoScope.Album:
                    if (query.IncludeSubAlbums && query.AlbumPath.Length > 0)
                    {
                        where.Add("(AlbumPath = $album OR AlbumPath LIKE $albumPrefix ESCAPE '\\')");
                        command.Parameters.AddWithValue("$albumPrefix", EscapeLike(query.AlbumPath) + "/%");
                    }
                    else if (!query.IncludeSubAlbums)
                    {
                        where.Add("AlbumPath = $album");
                    }

                    command.Parameters.AddWithValue("$album", query.AlbumPath);
                    break;
                case PhotoScope.Collection when smartFilter is not null:
                    AddFilter(command, where, smartFilter, "s");
                    break;
                case PhotoScope.Collection:
                    where.Add("(Path IN (SELECT value FROM json_each($items)) OR ('matphoto:' || RemoteId) IN (SELECT value FROM json_each($items)))");
                    command.Parameters.AddWithValue("$items", JsonSerializer.Serialize(collectionPaths ?? []));
                    break;
                case PhotoScope.Explore:
                    where.Add(ExploreCondition(command, query.Explore));
                    break;
            }

            AddFilter(command, where, query.Filter, "f");

            // rejected photos are no memories (a smart collection that asks for them shows them, like a filter of the grid)
            if (query.LeavesOutRejected && smartFilter?.Flag != PhotoFlag.Reject)
            {
                where.Add(NotRejected);
            }

            var condition = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
            command.CommandText = $"SELECT COUNT(*) FROM Photo {condition}";
            var total = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);

            var order = query.Sort switch
            {
                PhotoSort.OldestFirst => "TakenDate ASC, FileName ASC",
                PhotoSort.Name => "FileName COLLATE NOCASE ASC, Path ASC",
                PhotoSort.Rating => "Rating DESC, TakenDate DESC",
                PhotoSort.RecentlyChanged => "ChangeDate DESC, TakenDate DESC",
                _ => "TakenDate DESC, FileName DESC",
            };
            var limit = query.Limit > 0 ? $"LIMIT {query.Limit} OFFSET {Math.Max(0, query.Offset)}" : "";
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo {condition} ORDER BY {order} {limit}";
            using var reader = command.ExecuteReader();
            var photos = new List<PhotoRecord>();
            while (reader.Read())
            {
                photos.Add(ReadPhoto(reader));
            }

            return new Page<PhotoRecord>(photos, total, query.Offset);
        }
    }

    /// <summary>How many photos a scope has (the numbers of the menu).</summary>
    public int Count(PhotoScope scope)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = scope switch
            {
                PhotoScope.Favorites => $"SELECT COUNT(*) FROM Photo WHERE Flag = {(int)PhotoFlag.Pick}",
                PhotoScope.Rejected => $"SELECT COUNT(*) FROM Photo WHERE Flag = {(int)PhotoFlag.Reject}",
                PhotoScope.Edited => "SELECT COUNT(*) FROM Photo WHERE EditStamp <> ''",
                PhotoScope.Videos => $"SELECT COUNT(*) FROM Photo WHERE Kind = {(int)MediaKind.Video}",
                PhotoScope.Raw => "SELECT COUNT(*) FROM Photo WHERE IsRaw = 1",
                _ => "SELECT COUNT(*) FROM Photo",
            };
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The ids of a scope in the order of the grid (select all, the loupe's next and previous).</summary>
    public List<long> Ids(PhotoQuery query, IReadOnlyList<string>? collectionPaths = null, PhotoFilter? smartFilter = null) =>
        [.. Query(query with { Offset = 0, Limit = 0 }, collectionPaths, smartFilter).Items.Select(photo => photo.Id)];

    /// <summary>The rejected photos whose rejection is older than <paramref name="before"/> (a reject without its moment never), the oldest rejection first.</summary>
    public List<PhotoRecord> RejectedBefore(DateTimeOffset before)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Flag = {(int)PhotoFlag.Reject} AND RejectedAt IS NOT NULL AND RejectedAt < $before ORDER BY RejectedAt";
            command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            using var reader = command.ExecuteReader();
            var photos = new List<PhotoRecord>();
            while (reader.Read())
            {
                photos.Add(ReadPhoto(reader));
            }

            return photos;
        }
    }

    /// <summary>Every album: the folders with photos and the folders the scan or a person made (empty ones too).</summary>
    public List<AlbumRecord> Albums()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                WITH Counted AS (
                    SELECT AlbumPath, COUNT(*) AS PhotoCount, MIN(TakenDate) AS FirstTaken, MAX(TakenDate) AS LastTaken,
                        (SELECT p.Id FROM Photo p WHERE p.AlbumPath = Photo.AlbumPath AND p.Flag <> 2 ORDER BY p.Flag = 1 DESC, p.Rating DESC, p.TakenDate LIMIT 1) AS CoverId
                    FROM Photo GROUP BY AlbumPath)
                SELECT f.Path, IFNULL(c.PhotoCount, 0), c.FirstTaken, c.LastTaken, IFNULL(c.CoverId, 0) FROM Folder f LEFT JOIN Counted c ON c.AlbumPath = f.Path
                UNION
                SELECT c.AlbumPath, c.PhotoCount, c.FirstTaken, c.LastTaken, IFNULL(c.CoverId, 0) FROM Counted c WHERE c.AlbumPath NOT IN (SELECT Path FROM Folder)
                """;
            using var reader = command.ExecuteReader();
            var albums = new List<AlbumRecord>();
            while (reader.Read())
            {
                var path = reader.GetString(0);
                var name = Files.LibraryLayout.NameOf(path);
                var (date, title) = Files.AlbumNames.Parse(name);
                var first = reader.IsDBNull(2) ? (DateTime?)null : ParseTaken(reader.GetString(2));
                albums.Add(new AlbumRecord
                {
                    Path = path,
                    Name = path.Length == 0 ? "" : name,
                    Date = date ?? (first is { } taken ? DateOnly.FromDateTime(taken) : null),
                    Title = date is null ? name : title,
                    PhotoCount = reader.GetInt32(1),
                    FirstTaken = first,
                    LastTaken = reader.IsDBNull(3) ? null : ParseTaken(reader.GetString(3)),
                    CoverPhotoId = reader.GetInt64(4),
                });
            }

            return albums;
        }
    }

    /// <summary>
    /// The groups of Entdecken, each with its number of photos and its cover (the newest photo of the group – SQLite takes the bare Id from the row of MAX):
    /// the towns and the countries by their number, the cameras (model and make) by their number, the years newest first, and every type of
    /// <see cref="ExploreScope.TypeKinds"/> (0 photos: cover 0).
    /// </summary>
    public ExploreGroups ExploreGroups()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            List<(string Key, string? Second, int Count, long Cover)> Groups(string sql)
            {
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                var groups = new List<(string, string?, int, long)>();
                while (reader.Read())
                {
                    groups.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
                }

                return groups;
            }

            var towns = Groups($"""
                SELECT CountryCode, City, COUNT(*), Id, MAX(TakenDate) FROM Photo WHERE CountryCode IS NOT NULL AND City IS NOT NULL AND {NotRejected}
                GROUP BY CountryCode, City ORDER BY COUNT(*) DESC, City
                """);
            var countries = Groups($"""
                SELECT CountryCode, NULL, COUNT(*), Id, MAX(TakenDate) FROM Photo WHERE CountryCode IS NOT NULL AND {NotRejected}
                GROUP BY CountryCode ORDER BY COUNT(*) DESC, CountryCode
                """);
            var cameras = Groups($"""
                SELECT CameraModel, CameraMake, COUNT(*), Id, MAX(TakenDate) FROM Photo WHERE CameraModel IS NOT NULL AND {NotRejected}
                GROUP BY CameraModel, CameraMake ORDER BY COUNT(*) DESC, CameraModel
                """);
            var years = Groups($"SELECT substr(TakenDate, 1, 4), NULL, COUNT(*), Id, MAX(TakenDate) FROM Photo WHERE {NotRejected} GROUP BY substr(TakenDate, 1, 4) ORDER BY 1 DESC");
            var types = new List<(string Kind, int Count, long Cover)>();
            foreach (var kind in ExploreScope.TypeKinds)
            {
                command.Parameters.Clear();
                command.CommandText = $"SELECT COUNT(*), Id, MAX(TakenDate) FROM Photo WHERE {ExploreCondition(command, new ExploreScope(kind))} AND {NotRejected}";
                using var reader = command.ExecuteReader();
                reader.Read();
                var count = reader.GetInt32(0);
                types.Add((kind, count, count > 0 ? reader.GetInt64(1) : 0));
            }

            return new ExploreGroups(towns, countries, cameras, years, types);
        }
    }

    /// <summary>The photos of an automatic album as a condition (MatPhoto's rules of its scopes; no scope: none).</summary>
    private static string ExploreCondition(SqliteCommand command, ExploreScope? scope)
    {
        switch (scope?.Kind)
        {
            case ExploreScope.Place:
                var (country, city) = scope.PlaceParts;
                command.Parameters.AddWithValue("$xcountry", country);
                if (city is null)
                {
                    return "CountryCode = $xcountry";
                }

                command.Parameters.AddWithValue("$xcity", city);
                return "(CountryCode = $xcountry AND City = $xcity)";
            case ExploreScope.Camera:
                command.Parameters.AddWithValue("$xcamera", scope.Value ?? "");
                return "CameraModel = $xcamera";
            case ExploreScope.Year:
                command.Parameters.AddWithValue("$xfrom", $"{scope.YearValue:D4}-");
                command.Parameters.AddWithValue("$xto", $"{scope.YearValue + 1:D4}-");
                return "(TakenDate >= $xfrom AND TakenDate < $xto)";
            case "videos":
                return $"Kind = {(int)MediaKind.Video}";
            case "screenshots":
                return $"(Traits & {(int)PhotoTraits.Screenshot}) <> 0";
            case "selfies":
                // the front camera of a phone names itself in the lens
                return $"(Kind = {(int)MediaKind.Photo} AND LensModel LIKE '%front%')";
            case "panoramas":
                return $"(Kind = {(int)MediaKind.Photo} AND Width > 0 AND Height > 0 AND MAX(Width, Height) >= 2.5 * MIN(Width, Height))";
            case "live":
                return $"""
                    (Kind = {(int)MediaKind.Photo} AND EXISTS (SELECT 1 FROM Photo v WHERE v.AlbumPath = Photo.AlbumPath AND v.Kind = {(int)MediaKind.Video}
                        AND (v.DurationMs IS NULL OR v.DurationMs <= {LiveVideoMs}) AND stem(v.FileName) = stem(Photo.FileName) COLLATE NOCASE))
                    """;
            case "animated":
                return $"(Traits & {(int)PhotoTraits.Animated}) <> 0";
            case "raw":
                return "IsRaw = 1";
            case "nodate":
                return $"(Traits & {(int)PhotoTraits.Undated}) <> 0";
            case "noplace":
                return $"(Latitude IS NULL AND Kind = {(int)MediaKind.Photo} AND (Traits & {(int)PhotoTraits.Screenshot}) = 0)";
            default:
                return "0";
        }
    }

    /// <summary>Every keyword of the library with how many photos carry it.</summary>
    public List<(string Keyword, int Count)> Keywords()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Keywords FROM Photo WHERE Keywords <> ''";
            using var reader = command.ExecuteReader();
            var counts = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            while (reader.Read())
            {
                foreach (var keyword in reader.GetString(0).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    counts[keyword] = counts.GetValueOrDefault(keyword) + 1;
                }
            }

            return [.. counts.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase).Select(pair => (pair.Key, pair.Value))];
        }
    }

    /// <summary>Every camera of the library (for the filter).</summary>
    public List<string> Cameras()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT DISTINCT IFNULL(CameraMake, ''), IFNULL(CameraModel, '') FROM Photo WHERE CameraModel IS NOT NULL OR CameraMake IS NOT NULL";
            using var reader = command.ExecuteReader();
            var cameras = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
            while (reader.Read())
            {
                var camera = new PhotoRecord { CameraMake = reader.GetString(0), CameraModel = reader.GetString(1) }.Camera;
                if (camera.Length > 0)
                {
                    cameras.Add(camera);
                }
            }

            return [.. cameras];
        }
    }

    /// <summary>
    /// The photos of the library with one of these sizes: the only ones that can have the content of a file of that size (the import's duplicate check, which
    /// hashes only them).
    /// </summary>
    public List<PhotoRecord> WithSizes(IReadOnlyCollection<long> sizes)
    {
        if (sizes.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Size IN (SELECT value FROM json_each($sizes))";
            command.Parameters.AddWithValue("$sizes", JsonSerializer.Serialize(sizes));
            using var reader = command.ExecuteReader();
            var photos = new List<PhotoRecord>();
            while (reader.Read())
            {
                photos.Add(ReadPhoto(reader));
            }

            return photos;
        }
    }

    /// <summary>
    /// Keeps the content hash of a photo – only while its file is still the one hashed (the same size and time): a scan that found it changed meanwhile wins.
    /// </summary>
    public void SetContentHash(long id, string hash, long size, DateTimeOffset modified)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET ContentHash = $hash WHERE Id = $id AND Size = $size AND Modified = $modified";
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$size", size);
            command.Parameters.AddWithValue("$modified", modified.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
    }

    // ---- Folders ---------------------------------------------------------------------------------------------------

    /// <summary>The folders a scan found (replaces what the index had).</summary>
    public void ReplaceFolders(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Folder";
            command.ExecuteNonQuery();
            command.CommandText = "INSERT OR IGNORE INTO Folder (Path, CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState) VALUES ($path, $now, 1, $now, 1, 1)";
            var path = command.Parameters.Add("$path", SqliteType.Text);
            command.Parameters.AddWithValue("$now", Now());
            foreach (var folder in paths)
            {
                path.Value = folder;
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>The folders the index knows (what the scan found, the albums made or listed by the library) – not the folders only its photos name.</summary>
    public HashSet<string> Folders()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Path FROM Folder";
            using var reader = command.ExecuteReader();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                folders.Add(reader.GetString(0));
            }

            return folders;
        }
    }

    public void AddFolder(string path)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO Folder (Path, CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState) VALUES ($path, $now, 1, $now, 1, 1)";
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.AddWithValue("$now", Now());
            command.ExecuteNonQuery();
        }
    }

    public void RemoveFolder(string path)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "DELETE FROM Folder WHERE Path = $path OR Path LIKE $prefix ESCAPE '\\'; DELETE FROM Photo WHERE AlbumPath = $path OR AlbumPath LIKE $prefix ESCAPE '\\';";
            command.Parameters.AddWithValue("$path", path);
            command.Parameters.AddWithValue("$prefix", EscapeLike(path) + "/%");
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The paths of the photos in a folder and in the folders inside it.</summary>
    public List<string> PhotoPathsIn(string folder)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Path FROM Photo WHERE AlbumPath = $path OR AlbumPath LIKE $prefix ESCAPE '\\'";
            command.Parameters.AddWithValue("$path", folder);
            command.Parameters.AddWithValue("$prefix", EscapeLike(folder) + "/%");
            using var reader = command.ExecuteReader();
            var paths = new List<string>();
            while (reader.Read())
            {
                paths.Add(reader.GetString(0));
            }

            return paths;
        }
    }

    /// <summary>Whether the index has a folder or a photo at this path or inside it.</summary>
    public bool HasAnythingIn(string folder)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT EXISTS (SELECT 1 FROM Folder WHERE Path = $path OR Path LIKE $prefix ESCAPE '\')
                    OR EXISTS (SELECT 1 FROM Photo WHERE AlbumPath = $path OR AlbumPath LIKE $prefix ESCAPE '\')
                """;
            command.Parameters.AddWithValue("$path", folder);
            command.Parameters.AddWithValue("$prefix", EscapeLike(folder) + "/%");
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
        }
    }

    /// <summary>
    /// Whether the index still holds folders or photos of the import folder (<see cref="Files.LibraryLayout.ImportsFolder"/>, any case) – an index of a MatPhoto that
    /// read it as albums. The next scan lets them go.
    /// </summary>
    public bool HoldsImportsFolder()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT EXISTS (SELECT 1 FROM Folder WHERE Path LIKE $path ESCAPE '\' OR Path LIKE $prefix ESCAPE '\')
                    OR EXISTS (SELECT 1 FROM Photo WHERE AlbumPath LIKE $path ESCAPE '\' OR AlbumPath LIKE $prefix ESCAPE '\')
                """;
            command.Parameters.AddWithValue("$path", EscapeLike(Files.LibraryLayout.ImportsFolder));
            command.Parameters.AddWithValue("$prefix", EscapeLike(Files.LibraryLayout.ImportsFolder) + "/%");
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
        }
    }

    // ---- State -----------------------------------------------------------------------------------------------------

    public string? GetState(string key)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Value FROM State WHERE Key = $key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        }
    }

    public void SetState(string key, string value)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "INSERT INTO State (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = $value";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Not null when the index needs the whole library read again (a poll found a folder elsewhere than the lines of another computer put it – this computer moved
    /// a folder above it meanwhile): the watch loop scans at its next round. The value tells one want from the next: <see cref="ScanAnswered"/> takes only the
    /// one a scan started with.
    /// </summary>
    public string? ScanWanted => GetState(ScanWantedKey);

    /// <summary>The whole library is to be read again (<see cref="ScanWanted"/>).</summary>
    public void WantScan() => SetState(ScanWantedKey, Guid.NewGuid().ToString("N"));

    /// <summary>A scan that started with <paramref name="wanted"/> (<see cref="ScanWanted"/> then) is done: that want is answered – one made meanwhile stays.</summary>
    public void ScanAnswered(string? wanted)
    {
        if (wanted is null)
        {
            return;
        }

        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "DELETE FROM State WHERE Key = $key AND Value = $value";
            command.Parameters.AddWithValue("$key", ScanWantedKey);
            command.Parameters.AddWithValue("$value", wanted);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// The developments in the index were read by an older MatPhoto that read less of a sidecar (Struktur, Farbstimmung, Korn and Rauschen were other
    /// programs' then): the next scan reads every sidecar again and then calls <see cref="DevelopRead"/> – a sidecar it could not read is read again by
    /// itself (<see cref="MarkSidecarUnread"/>).
    /// </summary>
    public bool DevelopOutdated => GetState(DevelopOutdatedKey) is not null;

    /// <summary>A scan tried the sidecar of every photo as this MatPhoto reads it.</summary>
    public void DevelopRead()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "DELETE FROM State WHERE Key = $key";
            command.Parameters.AddWithValue("$key", DevelopOutdatedKey);
            command.ExecuteNonQuery();
        }
    }

    // ---- Vectors of the search by meaning (AiService) ---------------------------------------------------------------

    /// <summary>The vectors of one model: photo id → the hash of the text they were made from, the vector.</summary>
    public IReadOnlyDictionary<long, (string TextHash, float[] Vector)> Embeddings(string model)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT e.PhotoId, e.TextHash, e.Vector FROM Embedding e JOIN Photo p ON p.Id = e.PhotoId WHERE e.Model = $model";
            command.Parameters.AddWithValue("$model", model);
            using var reader = command.ExecuteReader();
            var vectors = new Dictionary<long, (string, float[])>();
            while (reader.Read())
            {
                var bytes = (byte[])reader.GetValue(2);
                var vector = new float[bytes.Length / sizeof(float)];
                Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * sizeof(float));
                vectors[reader.GetInt64(0)] = (reader.GetString(1), vector);
            }

            return vectors;
        }
    }

    public void SaveEmbeddings(string model, IEnumerable<(long PhotoId, string TextHash, float[] Vector)> vectors)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            using var command = Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Embedding (PhotoId, Model, TextHash, Vector) VALUES ($id, $model, $hash, $vector)
                ON CONFLICT (PhotoId) DO UPDATE SET Model = $model, TextHash = $hash, Vector = $vector
                """;
            var id = command.Parameters.Add("$id", SqliteType.Integer);
            command.Parameters.AddWithValue("$model", model);
            var hash = command.Parameters.Add("$hash", SqliteType.Text);
            var blob = command.Parameters.Add("$vector", SqliteType.Blob);
            foreach (var (photoId, textHash, vector) in vectors)
            {
                var bytes = new byte[vector.Length * sizeof(float)];
                Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
                id.Value = photoId;
                hash.Value = textHash;
                blob.Value = bytes;
                command.ExecuteNonQuery();
            }

            using var cleanup = Connection.CreateCommand();
            cleanup.Transaction = transaction;
            cleanup.CommandText = "DELETE FROM Embedding WHERE PhotoId NOT IN (SELECT Id FROM Photo)";
            cleanup.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            _connection.Dispose();
        }
    }

    /// <summary>
    /// The connection of the index; once the library is closed a <see cref="LibraryClosedException"/> (work that was still under way ends), not SQLite's
    /// "can only be called when the connection is open". Used under <see cref="_gate"/>, which <see cref="Dispose"/> takes too.
    /// </summary>
    private SqliteConnection Connection => _closed ? throw new LibraryClosedException() : _connection;

    // ---- Plumbing --------------------------------------------------------------------------------------------------

    private void CreateSchema()
    {
        using var command = Connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = $"""
            PRAGMA journal_mode = WAL;
            PRAGMA busy_timeout = 10000;
            CREATE TABLE IF NOT EXISTS Photo (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                AlbumPath TEXT NOT NULL COLLATE NOCASE,
                FileName TEXT NOT NULL,
                Kind INTEGER NOT NULL DEFAULT 0,
                IsRaw INTEGER NOT NULL DEFAULT 0,
                Size INTEGER NOT NULL DEFAULT 0,
                Modified INTEGER NOT NULL DEFAULT 0,
                TakenDate TEXT NOT NULL,
                Width INTEGER NOT NULL DEFAULT 0,
                Height INTEGER NOT NULL DEFAULT 0,
                CameraMake TEXT NULL,
                CameraModel TEXT NULL,
                LensModel TEXT NULL,
                FNumber REAL NULL,
                ExposureTime REAL NULL,
                Iso INTEGER NULL,
                FocalLength REAL NULL,
                Latitude REAL NULL,
                Longitude REAL NULL,
                Rating INTEGER NOT NULL DEFAULT 0,
                Flag INTEGER NOT NULL DEFAULT 0,
                Label INTEGER NOT NULL DEFAULT 0,
                Keywords TEXT NOT NULL DEFAULT '',
                Title TEXT NOT NULL DEFAULT '',
                Caption TEXT NOT NULL DEFAULT '',
                Creator TEXT NOT NULL DEFAULT '',
                Copyright TEXT NOT NULL DEFAULT '',
                Develop TEXT NULL,
                EditStamp TEXT NOT NULL DEFAULT '',
                SidecarModified INTEGER NOT NULL DEFAULT 0,
                Faces TEXT NOT NULL DEFAULT '',
                RemoteId TEXT NULL,
                ContentHash TEXT NULL,
                DurationMs INTEGER NULL,
                VideoFacts TEXT NULL,
                VideoEdit TEXT NULL,
                Traits INTEGER NOT NULL DEFAULT 0,
                City TEXT NULL,
                CountryCode TEXT NULL,
                RejectedAt INTEGER NULL,
                SearchText TEXT NOT NULL DEFAULT '',
                ChangeDate INTEGER NOT NULL DEFAULT 0,
                CreateDate INTEGER NOT NULL,
                CreateUserId INTEGER NOT NULL,
                UpdateDate INTEGER NOT NULL,
                UpdateUserId INTEGER NOT NULL,
                UpdateState INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS IX_Photo_Album ON Photo (AlbumPath);
            CREATE INDEX IF NOT EXISTS IX_Photo_Taken ON Photo (TakenDate);
            CREATE INDEX IF NOT EXISTS IX_Photo_Remote ON Photo (RemoteId);
            CREATE INDEX IF NOT EXISTS IX_Photo_Size ON Photo (Size);
            CREATE TABLE IF NOT EXISTS Folder (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                CreateDate INTEGER NOT NULL,
                CreateUserId INTEGER NOT NULL,
                UpdateDate INTEGER NOT NULL,
                UpdateUserId INTEGER NOT NULL,
                UpdateState INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS State (
                Key TEXT NOT NULL PRIMARY KEY,
                Value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Embedding (
                PhotoId INTEGER NOT NULL PRIMARY KEY,
                Model TEXT NOT NULL,
                TextHash TEXT NOT NULL,
                Vector BLOB NOT NULL
            );
            """;
        command.ExecuteNonQuery();
        if (version is > 0 and < 5)
        {
            AddFacesColumn();
        }

        command.CommandText = FaceSchema;
        command.ExecuteNonQuery();
        if (version > 0)
        {
            // also at version 5 again: an older MatPhoto opened an index of this one and set its version back, the columns stayed
            AddColumn("DurationMs", "INTEGER NULL");
            AddColumn("VideoFacts", "TEXT NULL");
            AddColumn("VideoEdit", "TEXT NULL");
            AddColumn("Traits", "INTEGER NOT NULL DEFAULT 0");
            AddColumn("City", "TEXT NULL");
            AddColumn("CountryCode", "TEXT NULL");
            AddColumn("RejectedAt", "INTEGER NULL");
        }

        command.CommandText = "CREATE INDEX IF NOT EXISTS IX_Photo_Place ON Photo (CountryCode, City)";
        command.ExecuteNonQuery();

        if (version is > 0 and < SchemaVersion)
        {
            Upgrade(version);
        }

        FindPlacesAgain(version);

        command.CommandText = $"PRAGMA user_version = {SchemaVersion}";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// An index of an older MatPhoto: the stamps of its developments are made again (the engine's revisions), and – before schema 5 – the next scan reads every
    /// sidecar again (<see cref="DevelopOutdated"/>): its developments lack what that MatPhoto did not read, its photos the face regions (Faces).
    /// </summary>
    private void Upgrade(int version)
    {
        AddColumn("ContentHash", "TEXT NULL");
        var stamps = new List<(long Id, string Stamp, string? VideoEdit)>();
        using (var select = Connection.CreateCommand())
        {
            select.CommandText = "SELECT Id, Develop, Kind, VideoEdit FROM Photo WHERE Develop IS NOT NULL OR Kind = 1";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var develop = reader.IsDBNull(1) ? DevelopSettings.Default : Deserialize<DevelopSettings>(reader.GetString(1)) ?? DevelopSettings.Default;
                var kind = (MediaKind)reader.GetInt32(2);
                var edit = reader.IsDBNull(3) ? null : Deserialize<IndexedVideoEdit>(reader.GetString(3));
                stamps.Add((reader.GetInt64(0), StampOf(kind, develop, edit?.Edit ?? VideoEdit.Empty), VideoEditJson(kind, edit?.Edit ?? VideoEdit.Empty, develop)));
            }
        }

        using var transaction = Connection.BeginTransaction();
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        // the stamps, and for videos the column of their edit with the turn and mirror of the development (an index of before schema 6, or one an older
        // MatPhoto wrote meanwhile – it turned videos without knowing the column)
        command.CommandText = "UPDATE Photo SET EditStamp = $stamp, VideoEdit = CASE WHEN Kind = 1 THEN $videoedit ELSE VideoEdit END WHERE Id = $id";
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var stamp = command.Parameters.Add("$stamp", SqliteType.Text);
        var videoEdit = command.Parameters.Add("$videoedit", SqliteType.Text);
        foreach (var photo in stamps)
        {
            id.Value = photo.Id;
            stamp.Value = photo.Stamp;
            videoEdit.Value = (object?)photo.VideoEdit ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        if (version < 9)
        {
            // the moment of a rejection: only a rejected photo can have one in its sidecar (MatPhoto or another computer wrote it meanwhile), so only the
            // sidecars of the rejected photos of a folder library are read again by the next scan – a MatPhoto library brings it with its next answers
            command.CommandText = $"UPDATE Photo SET SidecarModified = $unread WHERE Flag = {(int)PhotoFlag.Reject} AND RemoteId IS NULL";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$unread", SidecarUnread);
            command.ExecuteNonQuery();
        }

        if (version < 7)
        {
            // the sidecars of videos are read again at the next scan – also of one without a sidecar of its own, which an older MatPhoto gave the Adobe sidecar
            // of the photo of its Live Photo (its time stood for it): the time of every video counts as unread, so the scan reads what is there now (the video
            // properties come in, the photo's marks go); a video of MatPhoto keeps the version of its pictures there
            command.CommandText = "UPDATE Photo SET SidecarModified = $unread WHERE Kind = 1 AND RemoteId IS NULL";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$unread", SidecarUnread);
            command.ExecuteNonQuery();
        }

        if (version < 8)
        {
            FillExplore(transaction);
        }

        if (version < 5)
        {
            command.CommandText = "INSERT INTO State (Key, Value) VALUES ($key, '1') ON CONFLICT (Key) DO NOTHING";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$key", DevelopOutdatedKey);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Schema 8 (Entdecken): the town and country of every position, and what only the files tell – a screenshot by its name at once; the files of a folder
    /// library that may tell more (without a camera: screenshots, scans, downloads, most photos without a date; GIFs and WebPs: animations) are read again by the
    /// next scan (<see cref="TraitsUnread"/>), which is wanted at once (<see cref="WantScan"/>). A photo of a camera keeps its date (it has one).
    /// </summary>
    private void FillExplore(SqliteTransaction transaction)
    {
        var rows = new List<(long Id, string FileName, double? Latitude, double? Longitude, bool ReadAgain)>();
        using (var select = Connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT Id, FileName, Latitude, Longitude, RemoteId IS NULL AND (CameraModel IS NULL OR FileName LIKE '%.gif' OR FileName LIKE '%.webp') FROM Photo
                """;
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetDouble(2), reader.IsDBNull(3) ? null : reader.GetDouble(3),
                    reader.GetInt64(4) != 0));
            }
        }

        using var update = Connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE Photo SET City = $city, CountryCode = $country, Traits = $traits WHERE Id = $id";
        var id = update.Parameters.Add("$id", SqliteType.Integer);
        var city = update.Parameters.Add("$city", SqliteType.Text);
        var country = update.Parameters.Add("$country", SqliteType.Text);
        var traits = update.Parameters.Add("$traits", SqliteType.Integer);
        foreach (var row in rows)
        {
            var place = PlaceOf(row.Latitude, row.Longitude);
            id.Value = row.Id;
            city.Value = (object?)place?.City ?? DBNull.Value;
            country.Value = (object?)place?.CountryCode ?? DBNull.Value;
            traits.Value = (Imaging.MetadataReader.IsScreenshotName(row.FileName) ? (int)PhotoTraits.Screenshot : 0) | (row.ReadAgain ? TraitsUnread : 0);
            update.ExecuteNonQuery();
        }

        if (rows.Any(row => row.ReadAgain))
        {
            update.CommandText = "INSERT INTO State (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = $value";
            update.Parameters.Clear();
            update.Parameters.AddWithValue("$key", ScanWantedKey);
            update.Parameters.AddWithValue("$value", Guid.NewGuid().ToString("N"));
            update.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// The towns of the photos found again when the data of the towns changed since the index found them (<see cref="GeoPlaces.DataStamp"/>, kept in State): the
    /// City and CountryCode of every photo with a position, so Entdecken, its scopes and the search never split a town into the names of two data. A new index and
    /// one of before schema 8 (<see cref="FillExplore"/> found them just now) only keep the stamp; one without a stamp was made with <see cref="GeoDataBefore"/>.
    /// </summary>
    private void FindPlacesAgain(int version)
    {
        var stamp = GeoPlaces.DataStamp;
        var saved = GetState(GeoDataKey);
        var foundWith = version >= 8 ? saved ?? GeoDataBefore : stamp;
        if (foundWith == stamp)
        {
            if (saved != stamp)
            {
                SetState(GeoDataKey, stamp);
            }

            return;
        }

        var rows = new List<(long Id, string? City, string? Country, double Latitude, double Longitude)>();
        using (var select = Connection.CreateCommand())
        {
            select.CommandText = "SELECT Id, City, CountryCode, Latitude, Longitude FROM Photo WHERE Latitude IS NOT NULL AND Longitude IS NOT NULL";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetDouble(3), reader.GetDouble(4)));
            }
        }

        using var transaction = Connection.BeginTransaction();
        using var update = Connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE Photo SET City = $city, CountryCode = $country WHERE Id = $id";
        var id = update.Parameters.Add("$id", SqliteType.Integer);
        var city = update.Parameters.Add("$city", SqliteType.Text);
        var country = update.Parameters.Add("$country", SqliteType.Text);
        foreach (var row in rows)
        {
            var place = GeoPlaces.Nearest(row.Latitude, row.Longitude);
            if (place?.City != row.City || place?.CountryCode != row.Country)
            {
                id.Value = row.Id;
                city.Value = (object?)place?.City ?? DBNull.Value;
                country.Value = (object?)place?.CountryCode ?? DBNull.Value;
                update.ExecuteNonQuery();
            }
        }

        update.CommandText = "INSERT INTO State (Key, Value) VALUES ($key, $value) ON CONFLICT (Key) DO UPDATE SET Value = $value";
        update.Parameters.Clear();
        update.Parameters.AddWithValue("$key", GeoDataKey);
        update.Parameters.AddWithValue("$value", stamp);
        update.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>The town of a position (null: none, or none within <see cref="GeoPlaces.MaxDistanceKm"/>).</summary>
    private static Place? PlaceOf(double? latitude, double? longitude) =>
        latitude is { } lat && longitude is { } lon ? GeoPlaces.Nearest(lat, lon) : null;

    /// <summary>A column of the photos, added when the index does not have it yet.</summary>
    private void AddColumn(string name, string type)
    {
        using var columns = Connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Photo') WHERE name = $name";
        columns.Parameters.AddWithValue("$name", name);
        if (Convert.ToInt64(columns.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            columns.Parameters.Clear();
            columns.CommandText = $"ALTER TABLE Photo ADD COLUMN {name} {type}";
            columns.ExecuteNonQuery();
        }
    }

    private static void SetMarks(Dictionary<string, SqliteParameter> parameters, PhotoMarks marks)
    {
        parameters["$rating"].Value = marks.Rating;
        parameters["$flag"].Value = (int)marks.Flag;
        parameters["$label"].Value = (int)marks.Label;
        parameters["$keywords"].Value = string.Join('\n', marks.Keywords);
        parameters["$title"].Value = marks.Title;
        parameters["$caption"].Value = marks.Caption;
        parameters["$creator"].Value = marks.Creator;
        parameters["$copyright"].Value = marks.Copyright;
        parameters["$faces"].Value = FacesJson(marks.Faces);

        // the moment of a rejection only while the photo is rejected
        parameters["$rejected"].Value = marks is { Flag: PhotoFlag.Reject, RejectedAt: { } rejectedAt } ? rejectedAt.ToUnixTimeMilliseconds() : DBNull.Value;
    }

    /// <summary>A word of the search shorter than this finds no place by its name (one letter would name half of the towns of the world).</summary>
    private const int MinPlaceWord = 2;

    /// <summary>The filter of the toolbar or of a smart collection as SQL (parameters named with <paramref name="prefix"/>).</summary>
    private static void AddFilter(SqliteCommand command, List<string> where, PhotoFilter filter, string prefix)
    {
        var words = filter.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var index = 0; index < words.Length; index++)
        {
            var name = $"${prefix}w{index}";
            command.Parameters.AddWithValue(name, "%" + EscapeLike(words[index].ToLowerInvariant()) + "%");

            // a word also finds the place: the town the index keeps (Lisbon) by its own name and the German one (Lissabon), the country by both (Portugal) – GeoPlaces
            // turns the words into the towns the index keeps with their country (PT/Lisbon: "Neapel" finds Naples in Italy, not the one in Florida); City LIKE for a
            // town the data does not know any more
            var matches = new List<string> { $"SearchText LIKE {name} ESCAPE '\\'", $"City LIKE {name} ESCAPE '\\'" };
            if (words[index].Length >= MinPlaceWord)
            {
                if (GeoPlaces.TownsNamed(words[index]) is { Count: > 0 } towns)
                {
                    matches.Add($"CountryCode || '/' || City IN (SELECT value FROM json_each({name}t))");
                    command.Parameters.AddWithValue(name + "t", JsonSerializer.Serialize(towns));
                }

                if (GeoPlaces.CountriesNamed(words[index]) is { Count: > 0 } countries)
                {
                    matches.Add($"CountryCode IN (SELECT value FROM json_each({name}c))");
                    command.Parameters.AddWithValue(name + "c", JsonSerializer.Serialize(countries));
                }
            }

            where.Add("(" + string.Join(" OR ", matches) + ")");
        }

        if (filter.MinRating > 0)
        {
            where.Add($"Rating >= {Math.Clamp(filter.MinRating, 1, 5)}");
        }

        if (filter.Flag is { } flag)
        {
            where.Add($"Flag = {(int)flag}");
        }

        if (filter.Label is { } label)
        {
            where.Add($"Label = {(int)label}");
        }

        if (filter.Keyword.Length > 0)
        {
            where.Add($"('\n' || Keywords || '\n') LIKE ${prefix}k ESCAPE '\\'");
            command.Parameters.AddWithValue($"${prefix}k", "%\n" + EscapeLike(filter.Keyword) + "%");
        }

        if (filter.Camera.Length > 0)
        {
            where.Add($"(IFNULL(CameraMake, '') || ' ' || IFNULL(CameraModel, '')) LIKE ${prefix}c ESCAPE '\\'");
            command.Parameters.AddWithValue($"${prefix}c", "%" + EscapeLike(filter.Camera.Split(' ').Last()) + "%");
        }

        if (filter.Person.StartsWith('#') && long.TryParse(filter.Person[1..], out var personId))
        {
            where.Add($"Id IN (SELECT PhotoId FROM Face WHERE Ignored = 0 AND PersonId = ${prefix}person)");
            command.Parameters.AddWithValue($"${prefix}person", personId);
        }
        else if (filter.Person.Length > 0)
        {
            where.Add($"Id IN (SELECT f.PhotoId FROM Face f JOIN Person p ON p.Id = f.PersonId WHERE f.Ignored = 0 AND p.Name = ${prefix}person)");
            command.Parameters.AddWithValue($"${prefix}person", filter.Person);
        }

        if (filter.TakenFrom is { } from)
        {
            where.Add($"TakenDate >= ${prefix}from");
            command.Parameters.AddWithValue($"${prefix}from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (filter.TakenTo is { } to)
        {
            where.Add($"TakenDate < ${prefix}to");
            command.Parameters.AddWithValue($"${prefix}to", to.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }

    private void RefreshSearchText(IEnumerable<long> ids)
    {
        foreach (var photo in FindManyUnlocked(ids.ToList()))
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "UPDATE Photo SET SearchText = $search WHERE Id = $id";
            command.Parameters.AddWithValue("$search", SearchTextOf(photo));
            command.Parameters.AddWithValue("$id", photo.Id);
            command.ExecuteNonQuery();
        }
    }

    private void RefreshSearchTextWhere(string condition, params (string Name, string Value)[] parameters)
    {
        using var select = Connection.CreateCommand();
        select.CommandText = $"SELECT Id FROM Photo WHERE {condition}";
        foreach (var (name, value) in parameters)
        {
            select.Parameters.AddWithValue(name, value);
        }

        var ids = new List<long>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(reader.GetInt64(0));
            }
        }

        RefreshSearchText(ids);
    }

    private List<PhotoRecord> FindManyUnlocked(List<long> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        using var command = Connection.CreateCommand();
        command.CommandText = $"SELECT {PhotoColumns} FROM Photo WHERE Id IN (SELECT value FROM json_each($ids))";
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
        using var reader = command.ExecuteReader();
        var photos = new List<PhotoRecord>();
        while (reader.Read())
        {
            photos.Add(ReadPhoto(reader));
        }

        return photos;
    }

    /// <summary>The words the search looks in: name, album, title, caption, keywords, camera, lens (lower case). The place is matched apart (City, CountryCode: AddFilter).</summary>
    private static string SearchTextOf(PhotoRecord photo)
    {
        var text = new StringBuilder();
        text.Append(photo.FileName).Append(' ').Append(photo.AlbumPath).Append(' ').Append(photo.Marks.Title).Append(' ').Append(photo.Marks.Caption).Append(' ')
            .Append(string.Join(' ', photo.Marks.Keywords)).Append(' ').Append(photo.Camera).Append(' ').Append(photo.LensModel).Append(' ')
            .Append(photo.Marks.Creator);
        return text.ToString().ToLowerInvariant();
    }

    private static PhotoRecord ReadPhoto(SqliteDataReader reader)
    {
        string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
        double? Real(int index) => reader.IsDBNull(index) ? null : reader.GetDouble(index);
        var edit = Text(36) is { } editJson ? Deserialize<IndexedVideoEdit>(editJson) : null;
        var facts = ReadFacts(Text(35), reader.GetInt64(6), reader.GetInt64(7));
        return new PhotoRecord
        {
            Id = reader.GetInt64(0),
            Path = reader.GetString(1),
            AlbumPath = reader.GetString(2),
            FileName = reader.GetString(3),
            Kind = (MediaKind)reader.GetInt32(4),
            IsRaw = reader.GetInt32(5) != 0,
            Size = reader.GetInt64(6),
            Modified = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
            TakenDate = ParseTaken(reader.GetString(8)),
            Width = reader.GetInt32(9),
            Height = reader.GetInt32(10),
            CameraMake = Text(11),
            CameraModel = Text(12),
            LensModel = Text(13),
            FNumber = Real(14),
            ExposureTime = Real(15),
            Iso = reader.IsDBNull(16) ? null : reader.GetInt32(16),
            FocalLength = Real(17),
            Latitude = Real(18),
            Longitude = Real(19),
            Marks = new PhotoMarks
            {
                Rating = reader.GetInt32(20),
                Flag = (PhotoFlag)reader.GetInt32(21),
                Label = (ColorLabel)reader.GetInt32(22),
                Keywords = reader.GetString(23).Split('\n', StringSplitOptions.RemoveEmptyEntries),
                Title = reader.GetString(24),
                Caption = reader.GetString(25),
                Creator = reader.GetString(26),
                Copyright = reader.GetString(27),
                Faces = ParseFaces(reader.GetString(33)),
                RejectedAt = reader.IsDBNull(38) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(38)),
            },
            IsEdited = reader.GetString(29).Length > 0,
            EditStamp = reader.GetString(29),
            RemoteId = Text(30),

            // a MatPhoto photo keeps the version of the server's pictures where a folder library keeps the time of the sidecar
            PictureVersion = reader.IsDBNull(30) ? 0 : reader.GetInt64(31),
            SidecarUnread = reader.GetInt64(31) == SidecarUnread,
            ContentHash = Text(32),
            // the length is the facts' of the file as it is now (a server's own for a MatPhoto video, which has no facts of this computer)
            DurationMs = facts is { Failed: false, DurationMs: > 0 } ? facts.DurationMs : facts is null && !reader.IsDBNull(30) && !reader.IsDBNull(34) ? reader.GetInt32(34) : null,
            Video = facts,
            VideoEdit = edit?.Edit ?? VideoEdit.Empty,
            VideoRotation = edit?.Rotation ?? 0,
            VideoFlip = edit?.FlipHorizontal ?? false,
            Traits = (PhotoTraits)(reader.GetInt32(37) & ~TraitsUnread),
        };
    }

    /// <summary>A video's edit with the turn and mirror its poster shows, as the index keeps it (null: a photo, or a video neither edited nor turned).</summary>
    private static string? VideoEditJson(MediaKind kind, VideoEdit edit, DevelopSettings develop)
    {
        var rotation = ((develop.Rotation % 4) + 4) % 4;
        return kind != MediaKind.Video || (edit.IsDefault && rotation == 0 && !develop.FlipHorizontal)
            ? null
            : JsonSerializer.Serialize(new IndexedVideoEdit(edit, rotation, develop.FlipHorizontal), Json);
    }

    private static string FactsJson(VideoFacts facts, long size, long modified) => JsonSerializer.Serialize(new IndexedVideoFacts(facts, size, modified), Json);

    /// <summary>The facts of a video – only when they are of the file as it is now (an older MatPhoto may have indexed a changed file without forgetting them).</summary>
    private static VideoFacts? ReadFacts(string? json, long size, long modified) =>
        json is not null && Deserialize<IndexedVideoFacts>(json) is { } indexed && indexed.Size == size && indexed.Modified == modified ? indexed.Facts : null;

    /// <summary>The kind and the video edit of photos (within a transaction that is open).</summary>
    private Dictionary<long, (MediaKind Kind, VideoEdit Edit)> VideoEditsOf(SqliteTransaction transaction, IEnumerable<long> ids)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id, Kind, VideoEdit FROM Photo WHERE Id IN (SELECT value FROM json_each($ids))";
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids.ToList()));
        using var reader = command.ExecuteReader();
        var edits = new Dictionary<long, (MediaKind, VideoEdit)>();
        while (reader.Read())
        {
            var edit = reader.IsDBNull(2) ? null : Deserialize<IndexedVideoEdit>(reader.GetString(2));
            edits[reader.GetInt64(0)] = ((MediaKind)reader.GetInt32(1), edit?.Edit ?? VideoEdit.Empty);
        }

        return edits;
    }

    /// <summary>
    /// The development as the index keeps it: null only for none at all – a value that does not change the picture is kept too (Lightroom's colour noise
    /// reduction of 25 alone), so a change made from the index writes it back into the sidecar. Whether a photo is developed says its stamp.
    /// </summary>
    private static string? DevelopJson(DevelopSettings develop) => develop == DevelopSettings.Default ? null : JsonSerializer.Serialize(develop, Json);

    private static T? Deserialize<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string FormatTaken(DateTime taken) => taken.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static DateTime ParseTaken(string text) =>
        DateTime.TryParseExact(text, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken) ? taken : DateTime.MinValue;

    private static string EscapeLike(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static long Now() => AppClock.Now.ToUnixTimeMilliseconds();
}

/// <summary>The column VideoEdit: a video's edit and the turn and mirror of its development (what its poster and stamp need without the development).</summary>
internal sealed record IndexedVideoEdit(VideoEdit Edit, int Rotation, bool FlipHorizontal);

/// <summary>
/// What <see cref="CatalogStore.ExploreGroups"/> counts: towns (country code, town), countries (code), cameras (model, make) and years (the year as text), each with
/// its number of photos and its cover; the types in the order of <see cref="ExploreScope.TypeKinds"/>.
/// </summary>
internal sealed record ExploreGroups(
    IReadOnlyList<(string Key, string? Second, int Count, long Cover)> Towns,
    IReadOnlyList<(string Key, string? Second, int Count, long Cover)> Countries,
    IReadOnlyList<(string Key, string? Second, int Count, long Cover)> Cameras,
    IReadOnlyList<(string Key, string? Second, int Count, long Cover)> Years,
    IReadOnlyList<(string Kind, int Count, long Cover)> Types);

/// <summary>The column VideoFacts: what the engine read, with the size and time of the file it read.</summary>
internal sealed record IndexedVideoFacts(VideoFacts Facts, long Size, long Modified);
