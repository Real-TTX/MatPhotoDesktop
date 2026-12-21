using System.Security.Cryptography;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Faces;

/// <summary>
/// The two models of the face recognition (the same files MatPhoto's <c>scripts/models.js</c> fetches): downloaded once per computer when a person switches the
/// recognition on – not with every update of the app – from the OpenCV model zoo, each checked against its SHA-256, into <c>models/</c> of MatPhoto's data.
/// </summary>
public static class FaceModels
{
    public const string DetectorFile = "face_detection_yunet_2023mar.onnx";
    public const string RecognizerFile = "face_recognition_sface_2021dec.onnx";

    internal static readonly (string File, string Url, string Sha256, long Size)[] Files =
    [
        (DetectorFile, "https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx",
            "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4", 232_589),
        (RecognizerFile, "https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx",
            "0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79", 38_696_353),
    ];

    /// <summary>Where the downloads come from in the tests (no internet there).</summary>
    internal static HttpMessageHandler? HandlerForTests { get; set; }

    /// <summary>The folder of the models on this computer.</summary>
    public static string Folder => Path.Combine(AppPaths.DataDirectory, "models");

    /// <summary>Both models are there (their size is right; the hash is checked when they are downloaded).</summary>
    public static bool AreThere => Files.All(model => new FileInfo(Path.Combine(Folder, model.File)) is { Exists: true } file && file.Length == model.Size);

    /// <summary>How many megabytes the download is.</summary>
    public static int DownloadMegabytes => (int)Math.Ceiling(Files.Sum(model => model.Size) / 1048576.0);

    /// <summary>Downloads the models that are missing; a file whose checksum does not match is never kept. Progress in bytes of the whole download.</summary>
    public static async Task DownloadAsync(IProgress<WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Folder);
        using var client = HandlerForTests is { } handler ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        client.Timeout = TimeSpan.FromMinutes(10);
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MatPhoto/{AppInfo.Version}");
        var total = Files.Sum(model => model.Size);
        long done = 0;
        foreach (var (file, url, sha256, size) in Files)
        {
            var target = Path.Combine(Folder, file);
            if (new FileInfo(target) is { Exists: true } there && there.Length == size)
            {
                done += size;
                continue;
            }

            byte[] data;
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    memory.Write(buffer, 0, read);
                    progress?.Report(new WorkProgress((int)((done + memory.Length) / 1024), (int)(total / 1024), file));
                }

                data = memory.ToArray();
            }
            catch (HttpRequestException ex)
            {
                throw new BusinessException(F("Die Modelle der Gesichtserkennung konnten nicht geladen werden: {0}", "The face recognition models could not be downloaded: {0}", ex.Message));
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new BusinessException(T("Die Modelle der Gesichtserkennung konnten nicht geladen werden: keine Antwort.", "The face recognition models could not be downloaded: no answer."));
            }

            if (!Convert.ToHexStringLower(SHA256.HashData(data)).Equals(sha256, StringComparison.Ordinal))
            {
                throw new BusinessException(T("Die Modelle der Gesichtserkennung kamen nicht unverändert an (die Prüfsumme stimmt nicht). Versuch es später noch einmal.", "The face recognition models did not arrive intact (the checksum does not match). Try again later."));
            }

            var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            await File.WriteAllBytesAsync(temporary, data, cancellationToken);
            FileSwap.Replace(temporary, target);
            done += size;
        }
    }

    /// <summary>Removes the models (switching the recognition off on request).</summary>
    public static void Delete()
    {
        foreach (var (file, _, _, _) in Files)
        {
            var path = Path.Combine(Folder, file);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
