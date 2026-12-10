using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SkiaSharp;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ThixPhoto.Core.Imaging;

/// <summary>
/// The image model of the inbox (MatPhoto's docs/INBOX-RULES.md, step 4) – a port of MatPhoto's <c>Services/Images/ImageModel</c> (change both together): CLIP
/// ViT-B/32 int8 (OpenAI, MIT; ONNX of Xenova) for pictures, the multilingual text encoder of sentence-transformers clip-ViT-B-32-multilingual-v1
/// (Apache-2.0) for words, in the same space of 512. CPU only, loaded at the first use; the files come with <see cref="ImageModels.DownloadAsync"/>.
/// </summary>
public sealed class ImageModel : IDisposable
{
    public const string VisionFile = "clip_vit_b32_vision_int8.onnx";
    public const string TextFile = "clip_multilingual_text_quint8.onnx";
    public const string DenseFile = "clip_multilingual_dense.safetensors";
    public const string VocabFile = "clip_multilingual_vocab.txt";

    /// <summary>The files the model needs, in <see cref="Folder"/>.</summary>
    public static readonly string[] Files = [VisionFile, TextFile, DenseFile, VocabFile];

    /// <summary>The length of an embedding.</summary>
    public const int Size = 512;

    private static readonly float[] Mean = [0.48145466f, 0.4578275f, 0.40821073f];
    private static readonly float[] Std = [0.26862954f, 0.26130258f, 0.27577711f];

    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<string, float[]> _words = new(StringComparer.Ordinal);
    private InferenceSession? _vision;
    private InferenceSession? _text;
    private float[]? _dense;
    private WordPiece? _tokenizer;

    public ImageModel(string folder)
    {
        Folder = folder;
        IsAvailable = Files.All(file => File.Exists(Path.Combine(folder, file)));
    }

    /// <summary>The folder the files are looked for in.</summary>
    public string Folder { get; }

    /// <summary>Every file of the model is there.</summary>
    public bool IsAvailable { get; }

    /// <summary>The embedding of a picture (a JPEG, upright): its shortest side 224, the middle 224 × 224, CLIP's mean and deviation.</summary>
    public float[] Embed(byte[] picture)
    {
        using var decoded = SKBitmap.Decode(picture) ?? throw new ArgumentException("The picture cannot be decoded.", nameof(picture));
        var scale = 224.0 / Math.Min(decoded.Width, decoded.Height);
        var width = Math.Max(224, (int)Math.Round(decoded.Width * scale));
        var height = Math.Max(224, (int)Math.Round(decoded.Height * scale));
        using var resized = decoded.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.High)
            ?? throw new ArgumentException("The picture cannot be scaled.", nameof(picture));
        var left = (width - 224) / 2;
        var top = (height - 224) / 2;
        var tensor = new DenseTensor<float>([1, 3, 224, 224]);
        for (var row = 0; row < 224; row++)
        {
            for (var col = 0; col < 224; col++)
            {
                var pixel = resized.GetPixel(left + col, top + row);
                tensor[0, 0, row, col] = (pixel.Red / 255f - Mean[0]) / Std[0];
                tensor[0, 1, row, col] = (pixel.Green / 255f - Mean[1]) / Std[1];
                tensor[0, 2, row, col] = (pixel.Blue / 255f - Mean[2]) / Std[2];
            }
        }

        var vision = Vision();
        using var results = vision.Run([NamedOnnxValue.CreateFromTensor(vision.InputMetadata.Keys.First(), tensor)]);
        var output = results.FirstOrDefault(r => r.Name == "image_embeds") ?? results.First();
        return Normalize([.. output.AsEnumerable<float>()]);
    }

    /// <summary>The embedding of words (kept: a rule asks for the same words again and again).</summary>
    public float[] EmbedText(string text) => _words.GetOrAdd(text.Trim(), EmbedTextNow);

    private float[] EmbedTextNow(string text)
    {
        var (session, dense, tokenizer) = Text();
        var ids = tokenizer.Encode(text, 128);
        var length = ids.Length;
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids.Select(i => (long)i).ToArray(), [1, length])),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, length).ToArray(), [1, length])),
        };
        using var results = session.Run(inputs);
        var hidden = results.First().AsTensor<float>();
        var pooled = new float[768];
        for (var t = 0; t < length; t++)
        {
            for (var d = 0; d < 768; d++)
            {
                pooled[d] += hidden[0, t, d] / length;
            }
        }

        var projected = new float[Size];
        for (var o = 0; o < Size; o++)
        {
            float sum = 0;
            for (var d = 0; d < 768; d++)
            {
                sum += dense[o * 768 + d] * pooled[d];
            }

            projected[o] = sum;
        }

        return Normalize(projected);
    }

    public static float Cosine(float[] a, float[] b)
    {
        float sum = 0;
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }

    private InferenceSession Vision()
    {
        lock (_gate)
        {
            return _vision ??= new InferenceSession(Path.Combine(Folder, VisionFile), Options());
        }
    }

    private (InferenceSession, float[], WordPiece) Text()
    {
        lock (_gate)
        {
            _text ??= new InferenceSession(Path.Combine(Folder, TextFile), Options());
            _dense ??= ReadSafetensor(Path.Combine(Folder, DenseFile));
            _tokenizer ??= new WordPiece(File.ReadAllLines(Path.Combine(Folder, VocabFile)));
            return (_text, _dense, _tokenizer);
        }
    }

    private static Microsoft.ML.OnnxRuntime.SessionOptions Options() => new()
    {
        LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 2),
    };

    private static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return norm == 0 ? v : [.. v.Select(x => x / norm)];
    }

    /// <summary>The one tensor of a safetensors file (float32): the length of the JSON header, the header, then the data.</summary>
    public static float[] ReadSafetensor(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var headerLength = (int)BitConverter.ToUInt64(bytes, 0);
        using var header = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 8, headerLength));
        var tensor = header.RootElement.EnumerateObject().First(p => p.Name != "__metadata__").Value;
        var offsets = tensor.GetProperty("data_offsets").EnumerateArray().Select(e => e.GetInt64()).ToArray();
        var count = (int)(offsets[1] - offsets[0]) / 4;
        var values = new float[count];
        Buffer.BlockCopy(bytes, 8 + headerLength + (int)offsets[0], values, 0, count * 4);
        return values;
    }

    public void Dispose()
    {
        _vision?.Dispose();
        _text?.Dispose();
    }
}

/// <summary>
/// The files of the image model: downloaded once per computer when a person switches it on (like <c>FaceModels</c>), pinned to the commits MatPhoto's
/// Dockerfile takes, each checked against its SHA-256, into <c>models/</c> of ThixPhoto's data.
/// </summary>
public static class ImageModels
{
    private const string Vision = "https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/6b7c523703ae26e39be4b03774966f8571c7f523";
    private const string Text = "https://huggingface.co/sentence-transformers/clip-ViT-B-32-multilingual-v1/resolve/58edf8cada9e398793dca955574a48cbb7f18be2";

    internal static readonly (string File, string Url, string Sha256, long Size)[] Files =
    [
        (ImageModel.VisionFile, Vision + "/onnx/vision_model_int8.onnx", "0ab0c1b3ace708e539633af1744d5a95247fe4e14d3e08ff197ef82a6cb9bd93", 88_648_877),
        (ImageModel.TextFile, Text + "/onnx/model_quint8_avx2.onnx", "fbc8fbeaa5237d96bd1bf430057c70d34de8334a463e933a5faa305f6caeed9c", 135_377_779),
        (ImageModel.DenseFile, Text + "/2_Dense/model.safetensors", "d12568dc7300970a4d3dbb49068ad16cd89b99840b74b026f8e48071e9414f74", 1_572_984),
        (ImageModel.VocabFile, Text + "/vocab.txt", "fe0fda7c425b48c516fc8f160d594c8022a0808447475c1a7c6d6479763f310c", 995_526),
    ];

    /// <summary>Where the downloads come from in the tests (no internet there).</summary>
    internal static HttpMessageHandler? HandlerForTests { get; set; }

    /// <summary>The folder of the models on this computer (<c>THIXPHOTO_IMAGE_MODEL</c> names another: the tests with the real model).</summary>
    public static string Folder => Environment.GetEnvironmentVariable("THIXPHOTO_IMAGE_MODEL") is { Length: > 0 } folder
        ? folder
        : Path.Combine(Infrastructure.AppPaths.DataDirectory, "models");

    /// <summary>Every file is there (its size is right; the hash is checked when it is downloaded).</summary>
    public static bool AreThere => Files.All(model => new FileInfo(Path.Combine(Folder, model.File)) is { Exists: true } file && file.Length == model.Size);

    public static int DownloadMegabytes => (int)Math.Ceiling(Files.Sum(model => model.Size) / 1048576.0);

    /// <summary>Downloads the files that are missing; a file whose checksum does not match is never kept. Progress in kilobytes of the whole download.</summary>
    public static async Task DownloadAsync(IProgress<Models.WorkProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Folder);
        using var client = HandlerForTests is { } handler ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        client.Timeout = TimeSpan.FromMinutes(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixPhoto/{Infrastructure.AppInfo.Version}");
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

            var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var output = File.Create(temporary))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        done += read;
                        progress?.Report(new Models.WorkProgress((int)(done / 1024), (int)(total / 1024), file));
                    }
                }

                await using (var check = File.OpenRead(temporary))
                {
                    if (!Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(check, cancellationToken)).Equals(sha256, StringComparison.Ordinal))
                    {
                        throw new Models.BusinessException("Das Bildmodell kam nicht unverändert an (die Prüfsumme stimmt nicht). Versuch es später noch einmal.");
                    }
                }

                File.Move(temporary, target, overwrite: true);
            }
            catch (HttpRequestException ex)
            {
                throw new Models.BusinessException($"Das Bildmodell konnte nicht geladen werden: {ex.Message}");
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new Models.BusinessException("Das Bildmodell konnte nicht geladen werden: keine Antwort.");
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}

/// <summary>BERT's tokenizer (cased, multilingual): split on spaces and punctuation (CJK apart), then WordPiece with <c>##</c>, between [CLS] and [SEP].</summary>
public sealed class WordPiece
{
    private readonly Dictionary<string, int> _vocab = new(StringComparer.Ordinal);

    public WordPiece(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            _vocab.TryAdd(lines[i], i);
        }
    }

    public int[] Encode(string text, int max)
    {
        var ids = new List<int> { _vocab["[CLS]"] };
        foreach (var word in Basic(text))
        {
            ids.AddRange(Pieces(word));
        }

        if (ids.Count > max - 1)
        {
            ids = ids[..(max - 1)];
        }

        ids.Add(_vocab["[SEP]"]);
        return [.. ids];
    }

    private IEnumerable<int> Pieces(string word)
    {
        if (word.Length > 100)
        {
            return [_vocab["[UNK]"]];
        }

        var pieces = new List<int>();
        var start = 0;
        while (start < word.Length)
        {
            var end = word.Length;
            int? found = null;
            while (start < end)
            {
                if (_vocab.TryGetValue((start > 0 ? "##" : string.Empty) + word[start..end], out var id))
                {
                    found = id;
                    break;
                }

                end--;
            }

            if (found is null)
            {
                return [_vocab["[UNK]"]];
            }

            pieces.Add(found.Value);
            start = end;
        }

        return pieces;
    }

    private static IEnumerable<string> Basic(string text)
    {
        var word = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormC))
        {
            if (c == 0 || c == 0xFFFD || (char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
            {
                continue;
            }

            if (char.IsWhiteSpace(c) || IsPunctuation(c) || IsCjk(c))
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                if (!char.IsWhiteSpace(c))
                {
                    yield return c.ToString();
                }
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    private static bool IsPunctuation(char c) =>
        c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~') || char.GetUnicodeCategory(c) is UnicodeCategory.ConnectorPunctuation
            or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    private static bool IsCjk(char c) => c is (>= '一' and <= '鿿') or (>= '㐀' and <= '䶿') or (>= '豈' and <= '﫿');
}
