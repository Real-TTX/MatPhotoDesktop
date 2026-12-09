using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ThixPhoto.Core.Faces;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Core.Infrastructure;

/// <summary>A face as the index keeps it.</summary>
internal sealed record IndexedFace(long Id, long PhotoId, double X, double Y, double Width, double Height, float Score, long? PersonId, bool Confirmed, bool Ignored,
    bool InFile, bool HasEmbedding);

/// <summary>
/// The faces and people of the index (<see cref="FaceService"/>, <see cref="Business.PeopleService"/>): a cache like everything here. The truth is in the sidecars –
/// the named faces and the faces a person said are not someone (<see cref="PhotoMarks.Faces"/>, column <c>Photo.Faces</c>); the features of the faces
/// (<c>Face.Embedding</c>) and the people without a name exist only on this computer.
/// <list type="bullet">
/// <item><c>Face</c>: a face of a photo (found by the recognition, or only named in the sidecar: no features); <c>InFile</c> = the sidecar has its region,
/// <c>Confirmed</c> = a person or the sidecar decided who it is (the grouping never moves it), <c>Ignored</c> = nobody worth naming, <c>Grouped</c> = the
/// grouping looked at it;</item>
/// <item><c>Person</c>: a name (unique without case) or none yet;</item>
/// <item><c>FaceRejection</c>: "Nicht diese Person" – of a person of this computer (<c>PersonId</c>) or of a name the sidecar says (<c>Name</c>);</item>
/// <item><c>FaceLook</c>: per photo the file the recognition looked at (<c>Stamp</c>: size and time, <c>State</c> 1 done, 2 failed) and the regions of the sidecar
/// the faces were brought in line with (<c>Regions</c>).</item>
/// </list>
/// </summary>
internal sealed partial class CatalogStore
{
    /// <summary>How much a region of the sidecar and a face found must overlap to be the same face.</summary>
    internal const double SameFace = 0.3;

    private const string FaceSchema = """
        CREATE TABLE IF NOT EXISTS Person (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Name TEXT NULL COLLATE NOCASE,
            CoverFaceId INTEGER NULL
        );
        CREATE INDEX IF NOT EXISTS IX_Person_Name ON Person (Name);
        CREATE TABLE IF NOT EXISTS Face (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            PhotoId INTEGER NOT NULL,
            X REAL NOT NULL,
            Y REAL NOT NULL,
            Width REAL NOT NULL,
            Height REAL NOT NULL,
            Score REAL NOT NULL DEFAULT 0,
            Embedding BLOB NULL,
            PersonId INTEGER NULL,
            Confirmed INTEGER NOT NULL DEFAULT 0,
            Ignored INTEGER NOT NULL DEFAULT 0,
            Grouped INTEGER NOT NULL DEFAULT 0,
            InFile INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS IX_Face_Photo ON Face (PhotoId);
        CREATE INDEX IF NOT EXISTS IX_Face_Person ON Face (PersonId);
        CREATE TABLE IF NOT EXISTS FaceRejection (
            FaceId INTEGER NOT NULL,
            PersonId INTEGER NULL,
            Name TEXT NULL COLLATE NOCASE
        );
        CREATE INDEX IF NOT EXISTS IX_FaceRejection_Face ON FaceRejection (FaceId);
        CREATE TABLE IF NOT EXISTS FaceLook (
            PhotoId INTEGER NOT NULL PRIMARY KEY,
            Stamp TEXT NOT NULL DEFAULT '',
            State INTEGER NOT NULL DEFAULT 0,
            Regions TEXT NOT NULL DEFAULT ''
        );
        """;

    private void AddFacesColumn()
    {
        using var command = Connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Photo') WHERE name = 'Faces'";
        if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            command.CommandText = "ALTER TABLE Photo ADD COLUMN Faces TEXT NOT NULL DEFAULT ''";
            command.ExecuteNonQuery();
        }
    }

    internal static string FacesJson(IReadOnlyList<FaceRegion> faces) => faces.Count == 0 ? "" : JsonSerializer.Serialize(faces, Json);

    internal static IReadOnlyList<FaceRegion> ParseFaces(string json)
    {
        if (json.Length == 0)
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<FaceRegion>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The face regions the index knows of a photo's sidecar.</summary>
    public IReadOnlyList<FaceRegion> FacesOf(long photoId)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = "SELECT Faces FROM Photo WHERE Id = $id";
            command.Parameters.AddWithValue("$id", photoId);
            return command.ExecuteScalar() is string json ? ParseFaces(json) : [];
        }
    }

    // ---- The regions of the sidecars -----------------------------------------------------------------------------------

    /// <summary>The photos whose sidecar regions changed since the faces were brought in line with them (and the regions they have now).</summary>
    public List<(long PhotoId, IReadOnlyList<FaceRegion> Regions)> RegionsToApply()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT p.Id, p.Faces FROM Photo p LEFT JOIN FaceLook l ON l.PhotoId = p.Id
                WHERE p.Faces <> IFNULL(l.Regions, '')
                """;
            using var reader = command.ExecuteReader();
            var list = new List<(long, IReadOnlyList<FaceRegion>)>();
            while (reader.Read())
            {
                list.Add((reader.GetInt64(0), ParseFaces(reader.GetString(1))));
            }

            return list;
        }
    }

    /// <summary>
    /// Brings the faces of a photo in line with the regions of its sidecar: a region goes onto the face found there (overlapping by <see cref="SameFace"/>), else it
    /// is a face of its own (named in the file, without features); its name is its person (made when no person has it), confirmed; its <c>NotNames</c> are
    /// rejections. A face whose region left the file keeps its features but loses the name that came from the file (it is not grouped again by itself); one
    /// that only the file knew goes.
    /// </summary>
    public void ApplyRegions(long photoId, IReadOnlyList<FaceRegion> regions)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            var faces = FacesOfPhotoUnlocked(transaction, photoId);
            var taken = new HashSet<long>();
            foreach (var region in regions)
            {
                var match = faces.Where(face => !taken.Contains(face.Id))
                    .Select(face => (Face: face, Overlap: FaceRegion.Overlap(face.X, face.Y, face.Width, face.Height, region.X, region.Y, region.Width, region.Height)))
                    .Where(item => item.Overlap >= SameFace).OrderByDescending(item => item.Overlap).Select(item => item.Face).FirstOrDefault();
                long faceId;
                long? personId = region.Name.Length > 0 ? PersonOfNameUnlocked(transaction, region.Name, create: true) : null;
                if (match is null)
                {
                    faceId = Execute(transaction, """
                        INSERT INTO Face (PhotoId, X, Y, Width, Height, PersonId, Confirmed, Grouped, InFile) VALUES ($photo, $x, $y, $w, $h, $person, $confirmed, 1, 1);
                        SELECT last_insert_rowid();
                        """, ("$photo", photoId), ("$x", region.X), ("$y", region.Y), ("$w", region.Width), ("$h", region.Height), ("$person", personId),
                        ("$confirmed", personId is null ? 0 : 1));
                }
                else
                {
                    faceId = match.Id;

                    // a region without a name keeps a person of this computer the face has (an unnamed one), but never one the region says it is not
                    var keep = personId ?? (match.PersonId is { } current && NameOfUnlocked(transaction, current) is null ? current : null);
                    Execute(transaction, """
                        UPDATE Face SET X = $x, Y = $y, Width = $w, Height = $h, PersonId = $person, Confirmed = $confirmed, Ignored = CASE WHEN $person IS NULL THEN Ignored ELSE 0 END,
                            Grouped = 1, InFile = 1 WHERE Id = $id
                        """, ("$id", faceId), ("$x", region.X), ("$y", region.Y), ("$w", region.Width), ("$h", region.Height), ("$person", keep),
                        ("$confirmed", personId is null ? 0 : 1));
                }

                taken.Add(faceId);
                Execute(transaction, "DELETE FROM FaceRejection WHERE FaceId = $id AND Name IS NOT NULL", ("$id", faceId));
                foreach (var name in region.NotNames)
                {
                    Execute(transaction, "INSERT INTO FaceRejection (FaceId, Name) VALUES ($id, $name)", ("$id", faceId), ("$name", name));
                }
            }

            foreach (var face in faces.Where(face => face.InFile && !taken.Contains(face.Id)))
            {
                if (!face.HasEmbedding)
                {
                    Execute(transaction, "DELETE FROM Face WHERE Id = $id; DELETE FROM FaceRejection WHERE FaceId = $id", ("$id", face.Id));
                }
                else
                {
                    Execute(transaction, """
                        UPDATE Face SET InFile = 0, Confirmed = 0, Grouped = 1,
                            PersonId = CASE WHEN PersonId IN (SELECT Id FROM Person WHERE Name IS NOT NULL) THEN NULL ELSE PersonId END WHERE Id = $id;
                        DELETE FROM FaceRejection WHERE FaceId = $id AND Name IS NOT NULL;
                        """, ("$id", face.Id));
                }
            }

            Execute(transaction, """
                INSERT INTO FaceLook (PhotoId, Regions) VALUES ($photo, $regions) ON CONFLICT (PhotoId) DO UPDATE SET Regions = $regions
                """, ("$photo", photoId), ("$regions", FacesJson(regions)));
            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    // ---- Looking for faces ------------------------------------------------------------------------------------------

    /// <summary>
    /// The photos the recognition has not looked at in the file they are now (new, or their file changed), newest first: photos only (no videos), of a folder
    /// library. <paramref name="failedToo"/>: also the ones it could not read before.
    /// </summary>
    public List<PhotoRecord> PhotosToLook(int take)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = $"""
                SELECT {string.Join(", ", PhotoColumns.Split(',').Select(column => "p." + column.Trim()))} FROM Photo p LEFT JOIN FaceLook l ON l.PhotoId = p.Id
                WHERE p.Kind = 0 AND IFNULL(l.Stamp, '') <> (p.Size || '|' || p.Modified)
                ORDER BY p.TakenDate DESC LIMIT {take}
                """;
            using var reader = command.ExecuteReader();
            var photos = new List<PhotoRecord>();
            while (reader.Read())
            {
                photos.Add(ReadPhoto(reader));
            }

            return photos;
        }
    }

    /// <summary>The stamp of the file a photo was looked at in.</summary>
    internal static string LookStamp(PhotoRecord photo) => $"{photo.Size}|{photo.Modified.ToUnixTimeMilliseconds()}";

    /// <summary>
    /// What the recognition found on a photo (or that it could not read it: <paramref name="failed"/>): the faces it found before go, the new ones come – a face of
    /// the sidecar keeps its region, its name and its id and takes the features of the face found there.
    /// </summary>
    public void SaveLook(PhotoRecord photo, IReadOnlyList<FoundFace> found, bool failed)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            if (Scalar(transaction, "SELECT COUNT(*) FROM Photo WHERE Id = $id AND Size = $size AND Modified = $modified", ("$id", photo.Id), ("$size", photo.Size),
                ("$modified", photo.Modified.ToUnixTimeMilliseconds())) == 0)
            {
                return; // the photo changed or left meanwhile: it is looked at again
            }

            var faces = FacesOfPhotoUnlocked(transaction, photo.Id);
            var kept = faces.Where(face => face.InFile).ToList();
            foreach (var face in faces.Where(face => !face.InFile))
            {
                Execute(transaction, "DELETE FROM Face WHERE Id = $id; DELETE FROM FaceRejection WHERE FaceId = $id", ("$id", face.Id));
            }

            var used = new HashSet<long>();
            foreach (var face in found)
            {
                var embedding = new byte[face.Embedding.Length * sizeof(float)];
                Buffer.BlockCopy(face.Embedding, 0, embedding, 0, embedding.Length);
                var match = kept.Where(known => !used.Contains(known.Id))
                    .Select(known => (Face: known, Overlap: FaceRegion.Overlap(known.X, known.Y, known.Width, known.Height, face.X, face.Y, face.Width, face.Height)))
                    .Where(item => item.Overlap >= SameFace).OrderByDescending(item => item.Overlap).Select(item => item.Face).FirstOrDefault();
                if (match is not null)
                {
                    used.Add(match.Id);
                    Execute(transaction, "UPDATE Face SET Score = $score, Embedding = $embedding WHERE Id = $id", ("$id", match.Id), ("$score", face.Score),
                        ("$embedding", embedding));
                    continue;
                }

                Execute(transaction, """
                    INSERT INTO Face (PhotoId, X, Y, Width, Height, Score, Embedding) VALUES ($photo, $x, $y, $w, $h, $score, $embedding)
                    """, ("$photo", photo.Id), ("$x", Math.Round(face.X, 4)), ("$y", Math.Round(face.Y, 4)), ("$w", Math.Round(face.Width, 4)),
                    ("$h", Math.Round(face.Height, 4)), ("$score", face.Score), ("$embedding", embedding));
            }

            Execute(transaction, """
                INSERT INTO FaceLook (PhotoId, Stamp, State) VALUES ($photo, $stamp, $state) ON CONFLICT (PhotoId) DO UPDATE SET Stamp = $stamp, State = $state
                """, ("$photo", photo.Id), ("$stamp", LookStamp(photo)), ("$state", failed ? 2 : 1));
            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    // ---- Grouping ---------------------------------------------------------------------------------------------------

    /// <summary>What the grouping needs: every face with features, the ones not grouped yet, and who each face is not.</summary>
    public (List<GroupFace> All, List<long> Pending, HashSet<(long FaceId, long PersonId)> Rejected) GroupingInput()
    {
        lock (_gate)
        {
            var all = new List<GroupFace>();
            var pending = new List<long>();
            using (var command = Connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, PersonId, Embedding, Confirmed, Ignored, Grouped FROM Face WHERE Embedding IS NOT NULL";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var bytes = (byte[])reader.GetValue(2);
                    var vector = new float[bytes.Length / sizeof(float)];
                    Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * sizeof(float));
                    var face = new GroupFace(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), vector, reader.GetInt32(3) != 0, reader.GetInt32(4) != 0);
                    all.Add(face);
                    if (reader.GetInt32(5) == 0 && !face.Ignored)
                    {
                        pending.Add(face.Id);
                    }
                }
            }

            return (all, pending, RejectedUnlocked());
        }
    }

    /// <summary>
    /// What the grouping decided: new people (negative numbers) are made, without a name, shown by their clearest largest face; the faces go to their people and
    /// every face that was pending counts as grouped. Answers the photos whose faces went to a named person (their sidecars should name them).
    /// </summary>
    public List<long> ApplyGrouping(IReadOnlyDictionary<long, long> changes, IReadOnlyCollection<long> pending)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            var created = new Dictionary<long, long>();
            foreach (var group in changes.Where(change => change.Value < 0).GroupBy(change => change.Value))
            {
                var ids = group.Select(change => change.Key).ToList();
                var cover = Scalar(transaction, "SELECT Id FROM Face WHERE Id IN (SELECT value FROM json_each($ids)) ORDER BY Score * Width * Height DESC LIMIT 1",
                    ("$ids", JsonSerializer.Serialize(ids)));
                created[group.Key] = Execute(transaction, "INSERT INTO Person (CoverFaceId) VALUES ($cover); SELECT last_insert_rowid();", ("$cover", cover));
            }

            foreach (var (faceId, person) in changes)
            {
                Execute(transaction, "UPDATE Face SET PersonId = $person WHERE Id = $id", ("$id", faceId), ("$person", person < 0 ? created[person] : person));
            }

            Execute(transaction, "UPDATE Face SET Grouped = 1 WHERE Id IN (SELECT value FROM json_each($ids))", ("$ids", JsonSerializer.Serialize(pending)));
            var photos = new List<long>();
            using (var command = Connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT DISTINCT f.PhotoId FROM Face f JOIN Person p ON p.Id = f.PersonId
                    WHERE p.Name IS NOT NULL AND f.InFile = 0 AND f.Id IN (SELECT value FROM json_each($ids))
                    """;
                command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(changes.Keys));
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    photos.Add(reader.GetInt64(0));
                }
            }

            transaction.Commit();
            return photos;
        }
    }

    // ---- People -----------------------------------------------------------------------------------------------------

    /// <summary>Every person with a face that is not ignored: the cards of the page Personen (named first is the business layer's).</summary>
    public List<PersonCard> People()
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT p.Id, p.Name, COUNT(DISTINCT f.PhotoId),
                    IFNULL((SELECT c.Id FROM Face c JOIN Photo cp ON cp.Id = c.PhotoId AND cp.Flag <> 2 WHERE c.Id = p.CoverFaceId AND c.PersonId = p.Id AND c.Ignored = 0), MAX(f.Id))
                FROM Person p JOIN Face f ON f.PersonId = p.Id AND f.Ignored = 0 JOIN Photo ph ON ph.Id = f.PhotoId AND ph.Flag <> 2
                GROUP BY p.Id
                """;
            using var reader = command.ExecuteReader();
            var people = new List<PersonCard>();
            while (reader.Read())
            {
                people.Add(new PersonCard(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
            }

            return people;
        }
    }

    public string? NameOf(long personId)
    {
        lock (_gate)
        {
            return NameOfUnlocked(null, personId);
        }
    }

    public bool PersonExists(long personId)
    {
        lock (_gate)
        {
            return Scalar(null, "SELECT COUNT(*) FROM Person WHERE Id = $id", ("$id", personId)) > 0;
        }
    }

    /// <summary>The person who has this name (without case), or null.</summary>
    public long? PersonOfName(string name)
    {
        lock (_gate)
        {
            return PersonOfNameUnlocked(null, name, create: false);
        }
    }

    /// <summary>The person of a name: the one who has it, else a new one.</summary>
    public long EnsurePerson(string name)
    {
        lock (_gate)
        {
            return PersonOfNameUnlocked(null, name, create: true)!.Value;
        }
    }

    /// <summary>The faces of a person, newest photo first.</summary>
    public List<IndexedFace> FacesOfPerson(long personId)
    {
        lock (_gate)
        {
            return FacesWhere(null, "f.PersonId = $person AND f.Ignored = 0 ORDER BY ph.TakenDate DESC, f.Id DESC", ("$person", personId));
        }
    }

    /// <summary>The faces of a photo (left to right).</summary>
    public List<IndexedFace> FacesOfPhoto(long photoId)
    {
        lock (_gate)
        {
            return FacesWhere(null, "f.PhotoId = $photo ORDER BY f.X", ("$photo", photoId));
        }
    }

    public List<IndexedFace> FacesById(IReadOnlyCollection<long> faceIds)
    {
        lock (_gate)
        {
            return FacesWhere(null, "f.Id IN (SELECT value FROM json_each($ids))", ("$ids", JsonSerializer.Serialize(faceIds)));
        }
    }

    /// <summary>The names the sidecar should say a face is not: the named people of its rejections.</summary>
    public Dictionary<long, List<string>> NotNamesOf(IReadOnlyCollection<long> faceIds)
    {
        lock (_gate)
        {
            using var command = Connection.CreateCommand();
            command.CommandText = """
                SELECT r.FaceId, IFNULL(p.Name, r.Name) FROM FaceRejection r LEFT JOIN Person p ON p.Id = r.PersonId
                WHERE r.FaceId IN (SELECT value FROM json_each($ids)) AND IFNULL(p.Name, r.Name) IS NOT NULL
                ORDER BY 2
                """;
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(faceIds));
            using var reader = command.ExecuteReader();
            var names = new Dictionary<long, List<string>>();
            while (reader.Read())
            {
                var list = names.TryGetValue(reader.GetInt64(0), out var known) ? known : names[reader.GetInt64(0)] = [];
                if (!list.Contains(reader.GetString(1), StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(reader.GetString(1));
                }
            }

            return names;
        }
    }

    /// <summary>Faces go to a person (null: to nobody), as a person decided (confirmed, never ignored); a person they leave is rejected for them.</summary>
    public void AssignFaces(IReadOnlyCollection<long> faceIds, long? personId, bool rejectFormer)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            foreach (var face in FacesWhere(transaction, "f.Id IN (SELECT value FROM json_each($ids))", ("$ids", JsonSerializer.Serialize(faceIds))))
            {
                if (rejectFormer && face.PersonId is { } former && former != personId)
                {
                    Execute(transaction, "INSERT INTO FaceRejection (FaceId, PersonId) VALUES ($id, $person)", ("$id", face.Id), ("$person", former));
                }

                if (personId is { } person)
                {
                    Execute(transaction, "DELETE FROM FaceRejection WHERE FaceId = $id AND (PersonId = $person OR Name = (SELECT Name FROM Person WHERE Id = $person))",
                        ("$id", face.Id), ("$person", person));
                }

                Execute(transaction, "UPDATE Face SET PersonId = $person, Confirmed = $confirmed, Ignored = 0, Grouped = 1 WHERE Id = $id", ("$id", face.Id),
                    ("$person", personId), ("$confirmed", personId is null ? 0 : 1));
            }

            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    /// <summary>Faces are nobody worth naming: they leave their person and are never grouped again.</summary>
    public void IgnoreFaces(IReadOnlyCollection<long> faceIds)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            Execute(transaction, "UPDATE Face SET PersonId = NULL, Confirmed = 0, Ignored = 1, Grouped = 1 WHERE Id IN (SELECT value FROM json_each($ids))",
                ("$ids", JsonSerializer.Serialize(faceIds)));
            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    public void RenamePerson(long personId, string? name)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            Execute(transaction, "UPDATE Person SET Name = $name WHERE Id = $id", ("$id", personId), ("$name", name));
            transaction.Commit();
        }
    }

    /// <summary>A person joins another one: the faces and the rejections go there, the first person is gone; the one that stays keeps its name, else takes the other's.</summary>
    public void MergePeople(long personId, long intoId)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            Execute(transaction, """
                UPDATE Person SET Name = IFNULL(Name, (SELECT Name FROM Person WHERE Id = $from)),
                    CoverFaceId = IFNULL(CoverFaceId, (SELECT CoverFaceId FROM Person WHERE Id = $from)) WHERE Id = $into;
                UPDATE Face SET PersonId = $into WHERE PersonId = $from;
                UPDATE FaceRejection SET PersonId = $into WHERE PersonId = $from;
                DELETE FROM Person WHERE Id = $from;
                """, ("$from", personId), ("$into", intoId));
            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    public void SetCover(long personId, long faceId)
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            Execute(transaction, "UPDATE Person SET CoverFaceId = $face WHERE Id = $id", ("$id", personId), ("$face", faceId));
            transaction.Commit();
        }
    }

    /// <summary>The numbers of the recognition: photos, looked at, faces, people, named.</summary>
    public (int Photos, int Looked, int Faces, int People, int Named) FaceNumbers()
    {
        lock (_gate)
        {
            return ((int)Scalar(null, "SELECT COUNT(*) FROM Photo WHERE Kind = 0"),
                (int)Scalar(null, "SELECT COUNT(*) FROM FaceLook l JOIN Photo p ON p.Id = l.PhotoId WHERE l.Stamp = (p.Size || '|' || p.Modified)"),
                (int)Scalar(null, "SELECT COUNT(*) FROM Face WHERE Ignored = 0"),
                (int)Scalar(null, "SELECT COUNT(DISTINCT PersonId) FROM Face WHERE Ignored = 0 AND PersonId IS NOT NULL"),
                (int)Scalar(null, "SELECT COUNT(DISTINCT f.PersonId) FROM Face f JOIN Person p ON p.Id = f.PersonId WHERE f.Ignored = 0 AND p.Name IS NOT NULL"));
        }
    }

    /// <summary>Forgets everything the recognition found (the regions of the sidecars come again by themselves).</summary>
    public void ForgetFaces()
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            Execute(transaction, "DELETE FROM FaceRejection; DELETE FROM Face; DELETE FROM Person; DELETE FROM FaceLook;");
            transaction.Commit();
        }
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------------

    private HashSet<(long FaceId, long PersonId)> RejectedUnlocked()
    {
        using var command = Connection.CreateCommand();
        command.CommandText = """
            SELECT r.FaceId, r.PersonId FROM FaceRejection r WHERE r.PersonId IS NOT NULL
            UNION SELECT r.FaceId, p.Id FROM FaceRejection r JOIN Person p ON p.Name = r.Name WHERE r.Name IS NOT NULL
            """;
        using var reader = command.ExecuteReader();
        var rejected = new HashSet<(long, long)>();
        while (reader.Read())
        {
            rejected.Add((reader.GetInt64(0), reader.GetInt64(1)));
        }

        return rejected;
    }

    private List<IndexedFace> FacesOfPhotoUnlocked(SqliteTransaction transaction, long photoId) =>
        FacesWhere(transaction, "f.PhotoId = $photo", ("$photo", photoId));

    private List<IndexedFace> FacesWhere(SqliteTransaction? transaction, string condition, params (string Name, object? Value)[] parameters)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT f.Id, f.PhotoId, f.X, f.Y, f.Width, f.Height, f.Score, f.PersonId, f.Confirmed, f.Ignored, f.InFile, f.Embedding IS NOT NULL
            FROM Face f JOIN Photo ph ON ph.Id = f.PhotoId WHERE {condition}
            """;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using var reader = command.ExecuteReader();
        var faces = new List<IndexedFace>();
        while (reader.Read())
        {
            faces.Add(new IndexedFace(reader.GetInt64(0), reader.GetInt64(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5),
                (float)reader.GetDouble(6), reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.GetInt32(8) != 0, reader.GetInt32(9) != 0, reader.GetInt32(10) != 0,
                reader.GetInt32(11) != 0));
        }

        return faces;
    }

    private string? NameOfUnlocked(SqliteTransaction? transaction, long personId)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Name FROM Person WHERE Id = $id";
        command.Parameters.AddWithValue("$id", personId);
        return command.ExecuteScalar() as string;
    }

    private long? PersonOfNameUnlocked(SqliteTransaction? transaction, string name, bool create)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM Person WHERE Name = $name ORDER BY Id LIMIT 1";
        command.Parameters.AddWithValue("$name", name);
        if (command.ExecuteScalar() is long id)
        {
            return id;
        }

        return create ? Execute(transaction, "INSERT INTO Person (Name) VALUES ($name); SELECT last_insert_rowid();", ("$name", name)) : null;
    }

    /// <summary>What a photo or a face that went leaves behind goes; a person without a face goes, a cover that left is chosen anew.</summary>
    private void TidyUnlocked(SqliteTransaction transaction) => Execute(transaction, """
        DELETE FROM Face WHERE PhotoId NOT IN (SELECT Id FROM Photo);
        DELETE FROM FaceLook WHERE PhotoId NOT IN (SELECT Id FROM Photo);
        DELETE FROM FaceRejection WHERE FaceId NOT IN (SELECT Id FROM Face);
        DELETE FROM FaceRejection WHERE PersonId IS NOT NULL AND PersonId NOT IN (SELECT Id FROM Person);
        DELETE FROM Person WHERE Id NOT IN (SELECT PersonId FROM Face WHERE PersonId IS NOT NULL AND Ignored = 0);
        UPDATE Person SET CoverFaceId = NULL WHERE CoverFaceId IS NOT NULL AND CoverFaceId NOT IN (SELECT Id FROM Face WHERE PersonId = Person.Id AND Ignored = 0);
        """);

    /// <summary>Tidies after photos left the index (the business layer calls it before it reads people).</summary>
    public void TidyFaces()
    {
        lock (_gate)
        {
            using var transaction = Connection.BeginTransaction();
            TidyUnlocked(transaction);
            transaction.Commit();
        }
    }

    private long Execute(SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command.ExecuteScalar() is long id ? id : 0;
    }

    private long Scalar(SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters) =>
        Execute(transaction, sql, parameters);
}
