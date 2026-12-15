using System.Globalization;
using System.Text;
using System.Text.Json;
using MatPhoto.Core.Models;

namespace MatPhoto.Core.Files;

/// <summary>What a rule of the inbox does with a file it fits (<c>then</c>).</summary>
public enum InboxRuleAction
{
    /// <summary>Into "Aufräumen?" of the review; the person decides.</summary>
    Suggest = 0,

    /// <summary>The file's fate Ablehnen: imported, rejected.</summary>
    Reject = 1,

    /// <summary>The file's fate Verwerfen: not imported (moved: into the trash of the system).</summary>
    Discard = 2,
}

/// <summary>
/// A rule of the inbox of a library (MatPhoto's docs/INBOX-RULES.md, step 3; the same JSON as MatPhoto's <c>GET/PUT libraries/{id}/inbox-rules</c> and
/// <c>.thixphoto/inbox-rules.json</c>, FORMAT.md): when a file fits every condition it names (a list when one of its entries fits), <see cref="Then"/>.
/// </summary>
public sealed record InboxRule
{
    public string Name { get; init; } = "";

    public bool Enabled { get; init; } = true;

    /// <summary>MatPhoto's type kinds: <c>videos</c>, <c>screenshots</c>, <c>selfies</c>, <c>panoramas</c>, <c>live</c>, <c>animated</c>, <c>raw</c>, <c>nodate</c>, <c>noplace</c>.</summary>
    public IReadOnlyList<string> Kinds { get; init; } = [];

    /// <summary>Words of the folder the file came from, compared without the case.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>Words of the camera model, compared without the case.</summary>
    public IReadOnlyList<string> Cameras { get; init; } = [];

    /// <summary><c>square</c>, <c>portrait</c>, <c>landscape</c>, <c>tall</c>, <c>wide</c>.</summary>
    public IReadOnlyList<string> Aspects { get; init; } = [];

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    public InboxRuleAction Then { get; init; }

    /// <summary>Step 4: alike the rejected photos (<c>loose</c>, <c>normal</c>, <c>strict</c>), or null.</summary>
    public string? Similar { get; init; }

    /// <summary>Step 4: words of what the picture shows ("Zähler", "Kassenzettel").</summary>
    public IReadOnlyList<string> Contents { get; init; } = [];

    /// <summary>The rule asks the image model (a file without an embedding fits none of it).</summary>
    public bool NeedsImageModel => Similar is not null || Contents.Count > 0;

    public bool HasCondition => Kinds.Count > 0 || Sources.Count > 0 || Cameras.Count > 0 || Aspects.Count > 0 || From is not null || To is not null || NeedsImageModel;
}

/// <summary>
/// What the image model needs to decide a rule of step 4 – a port of MatPhoto's (the same thresholds and captions): the examples (rejected photos), the
/// counter-examples and the words.
/// </summary>
public sealed class InboxContext(IReadOnlyList<float[]> examples, IReadOnlyList<float[]> counters, Func<string, float[]>? words)
{
    /// <summary>SigLIP 2's thresholds of MatPhoto's docs/INBOX-MODEL-TEST.md: <c>strict</c> 0.86, <c>normal</c> 0.82, <c>loose</c> 0.78.</summary>
    public static float Threshold(string strictness) => strictness switch { "strict" => 0.86f, "loose" => 0.78f, _ => 0.82f };

    /// <summary>How likely SigLIP must find that a picture shows a word (its own sigmoid).</summary>
    public const double MinProbability = 0.1;

    public IReadOnlyList<float[]> Examples { get; } = examples;

    public bool IsSimilar(float[] embedding, string strictness)
    {
        if (Examples.Count == 0)
        {
            return false;
        }

        var best = Examples.Max(e => Imaging.ImageModel.Cosine(embedding, e));
        var counter = counters.Count == 0 ? -1f : counters.Max(c => Imaging.ImageModel.Cosine(embedding, c));
        return best >= Threshold(strictness) && best > counter;
    }

    public bool Shows(float[] embedding, IReadOnlyList<string> contents)
    {
        if (words is null)
        {
            return false;
        }

        return contents.Any(word => Imaging.ImageModel.Probability(Imaging.ImageModel.Cosine(embedding, words(word))) >= MinProbability);
    }
}

/// <summary>The rules of a library as the open library tells them: its own (<see cref="Custom"/>) or the default, and whether this computer may change them.</summary>
public sealed record InboxRuleSet(IReadOnlyList<InboxRule> Rules, bool Custom, bool CanChange)
{
    public static InboxRuleSet Default(bool canChange) => new(InboxRules.Default, false, canChange);
}

/// <summary>
/// The rules of the inbox: the JSON (<see cref="Parse(string)"/>, <see cref="ToJson"/>), which rule fits a file of an import (<see cref="Match"/>), the words of its
/// reason. A port of MatPhoto's <c>InboxRules</c> – change both together. MatPhoto tells fewer kinds than MatPhoto: no selfies, Live Photos and animations at the
/// import (those entries fit nothing), a panorama by its shape (2.5 : 1, as Entdecken).
/// </summary>
public static class InboxRules
{
    public const int MaxRules = 50;

    public const int MaxEntries = 20;

    public const int MaxText = 100;

    /// <summary>The file of a folder library: <c>.thixphoto/inbox-rules.json</c>.</summary>
    public const string FileName = "inbox-rules.json";

    public static readonly string[] Kinds = ["videos", "screenshots", "selfies", "panoramas", "live", "animated", "raw", "nodate", "noplace"];

    public static readonly string[] Aspects = ["square", "portrait", "landscape", "tall", "wide"];

    public static readonly string[] SimilarKinds = ["loose", "normal", "strict"];

    public static string SimilarName(string similar) => similar switch
    {
        "loose" => T("ungefähr wie abgelehnte Fotos", "roughly like rejected photos"),
        "strict" => T("fast wie abgelehnte Fotos", "almost like rejected photos"),
        _ => T("ähnlich wie abgelehnte Fotos", "similar to rejected photos"),
    };

    /// <summary>A library without rules of its own: screenshots into "Aufräumen?".</summary>
    public static IReadOnlyList<InboxRule> Default { get; } = [new InboxRule { Kinds = ["screenshots"], Then = InboxRuleAction.Suggest }];

    public static string KindName(string kind) => kind switch
    {
        "videos" => "Videos",
        "screenshots" => T("Bildschirmfotos", "Screenshots"),
        "selfies" => "Selfies",
        "panoramas" => T("Panoramen", "Panoramas"),
        "live" => "Live Photos",
        "animated" => T("Animationen", "Animations"),
        "raw" => T("RAW-Fotos", "RAW photos"),
        "nodate" => T("Ohne Datum", "No date"),
        "noplace" => T("Ohne Ort", "No place"),
        _ => kind,
    };

    public static string AspectName(string aspect) => aspect switch
    {
        "square" => T("Quadratisch", "Square"),
        "portrait" => T("Hochformat", "Portrait"),
        "landscape" => T("Querformat", "Landscape"),
        "tall" => T("Sehr hoch (1:2 und höher)", "Very tall (1:2 and taller)"),
        "wide" => T("Sehr breit (2:1 und breiter)", "Very wide (2:1 and wider)"),
        _ => aspect,
    };

    public static string ActionName(InboxRuleAction action) => action switch
    {
        InboxRuleAction.Reject => "reject",
        InboxRuleAction.Discard => "discard",
        _ => "suggest",
    };

    public static string ActionText(InboxRuleAction action) => action switch
    {
        InboxRuleAction.Reject => T("Ablehnen (importiert, nicht in den Erinnerungen)", "Reject (imported, not in the memories)"),
        InboxRuleAction.Discard => T("Verwerfen (nicht importiert)", "Discard (not imported)"),
        _ => T("Vorschlagen (in „Aufräumen?“)", "Suggest (in “Clean up?”)"),
    };

    public static InboxRuleAction? ActionOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "suggest" => InboxRuleAction.Suggest,
        "reject" => InboxRuleAction.Reject,
        "discard" => InboxRuleAction.Discard,
        _ => null,
    };

    /// <summary>The first enabled rule that fits the file, with its place in the list, or null.</summary>
    public static (int Index, InboxRule Rule)? Match(IReadOnlyList<InboxRule> rules, ImportItem item, InboxContext? context = null)
    {
        for (var i = 0; i < rules.Count; i++)
        {
            if (rules[i].Enabled && rules[i].HasCondition && Fits(rules[i], item, context))
            {
                return (i, rules[i]);
            }
        }

        return null;
    }

    public static bool Fits(InboxRule rule, ImportItem item, InboxContext? context = null)
    {
        if (rule.NeedsImageModel && (context is null || item.Embedding is null))
        {
            return false;
        }

        if (rule.Similar is { } strictness && !context!.IsSimilar(item.Embedding!, strictness))
        {
            return false;
        }

        if (rule.Contents.Count > 0 && !context!.Shows(item.Embedding!, rule.Contents))
        {
            return false;
        }

        if (rule.Kinds.Count > 0 && !rule.Kinds.Any(kind => IsKind(kind, item)))
        {
            return false;
        }

        var folder = (Path.GetDirectoryName(item.SourcePath) ?? "").Replace('\\', '/');
        if (rule.Sources.Count > 0 && !rule.Sources.Any(word => folder.Contains(word, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (rule.Cameras.Count > 0 && (item.CameraModel is not { Length: > 0 } camera || !rule.Cameras.Any(word => camera.Contains(word, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }

        if (rule.Aspects.Count > 0 && !rule.Aspects.Any(aspect => IsAspect(aspect, item.Width, item.Height)))
        {
            return false;
        }

        if (rule.From is not null || rule.To is not null)
        {
            if (item.DateSource == ImportDateSource.FileTime)
            {
                return false;
            }

            var day = DateOnly.FromDateTime(item.TakenDate);
            if ((rule.From is { } from && day < from) || (rule.To is { } to && day > to))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsKind(string kind, ImportItem item) => kind switch
    {
        "videos" => item.Kind == MediaKind.Video,
        "screenshots" => item.IsScreenshot,
        "panoramas" => item.Width > 0 && item.Height > 0 && Math.Max(item.Width, item.Height) >= 2.5 * Math.Min(item.Width, item.Height),
        "raw" => item.IsRaw,
        "nodate" => item.DateSource == ImportDateSource.FileTime,
        "noplace" => item.Latitude is null && item.Kind == MediaKind.Photo && !item.IsScreenshot,
        _ => false,
    };

    /// <summary>A shape by the ratio of width to height as shown: square 0.9 … 1/0.9, portrait below, landscape above, tall 1:2 and taller, wide 2:1 and wider.</summary>
    public static bool IsAspect(string aspect, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var ratio = (double)width / height;
        return aspect switch
        {
            "square" => ratio >= 0.9 && ratio <= 1 / 0.9,
            "portrait" => ratio < 0.9,
            "landscape" => ratio > 1 / 0.9,
            "tall" => ratio <= 0.5,
            "wide" => ratio >= 2,
            _ => false,
        };
    }

    /// <summary>The words of the reason: the rule's name, else its conditions ("Bildschirmfotos · aus „WhatsApp“").</summary>
    public static string Reason(InboxRule rule)
    {
        if (rule.Name.Length > 0)
        {
            return rule.Name;
        }

        var parts = new List<string>();
        if (rule.Kinds.Count > 0)
        {
            parts.Add(string.Join(" / ", rule.Kinds.Select(KindName)));
        }

        if (rule.Sources.Count > 0)
        {
            parts.Add(F("aus „{0}“", "from “{0}”", string.Join(" / ", rule.Sources)));
        }

        if (rule.Cameras.Count > 0)
        {
            parts.Add(F("Kamera {0}", "Camera {0}", string.Join(" / ", rule.Cameras)));
        }

        if (rule.Aspects.Count > 0)
        {
            parts.Add(string.Join(" / ", rule.Aspects.Select(AspectName)));
        }

        if (rule.Similar is { } similar)
        {
            parts.Add(SimilarName(similar));
        }

        if (rule.Contents.Count > 0)
        {
            parts.Add(string.Join(" / ", rule.Contents));
        }

        var culture = CultureInfo.CurrentCulture;
        if (rule.From is { } from && rule.To is { } to)
        {
            parts.Add($"{from.ToString("d", culture)} – {to.ToString("d", culture)}");
        }
        else if (rule.From is { } start)
        {
            parts.Add(F("ab {0}", "from {0}", start.ToString("d", culture)));
        }
        else if (rule.To is { } end)
        {
            parts.Add(F("bis {0}", "until {0}", end.ToString("d", culture)));
        }

        return string.Join(" · ", parts);
    }

    // ---- JSON ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The rules as their file: <c>{ "version": 1, "rules": [...] }</c>.</summary>
    public static string ToJson(IReadOnlyList<InboxRule> rules)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WritePropertyName("rules");
            WriteRules(writer, rules);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The body of MatPhoto's <c>PUT libraries/{id}/inbox-rules</c>: <c>{ "rules": [...] }</c>, or <c>{ "rules": null }</c> for the default.</summary>
    public static string ToBody(IReadOnlyList<InboxRule>? rules)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("rules");
            if (rules is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                WriteRules(writer, rules);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteRules(Utf8JsonWriter writer, IReadOnlyList<InboxRule> rules)
    {
        writer.WriteStartArray();
        foreach (var rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("name", rule.Name);
            writer.WriteBoolean("enabled", rule.Enabled);
            writer.WritePropertyName("when");
            writer.WriteStartObject();
            Strings(writer, "kinds", rule.Kinds);
            Strings(writer, "sources", rule.Sources);
            Strings(writer, "cameras", rule.Cameras);
            Strings(writer, "aspects", rule.Aspects);
            Strings(writer, "contents", rule.Contents);
            if (rule.Similar is { } similar)
            {
                writer.WriteString("similar", similar);
            }

            if (rule.From is { } from)
            {
                writer.WriteString("from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }

            if (rule.To is { } to)
            {
                writer.WriteString("to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }

            writer.WriteEndObject();
            writer.WriteString("then", ActionName(rule.Then));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void Strings(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        writer.WritePropertyName(name);
        writer.WriteStartArray();
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// Reads the rules (the whole file, MatPhoto's answer – <c>{ "rules": [...] }</c> – or the list alone): the rules, or the first error in words and its field
    /// (<c>rules[2].when.kinds</c>), MatPhoto's rules. Unknown properties are left alone.
    /// </summary>
    public static (IReadOnlyList<InboxRule>? Rules, string? Error, string? Field) Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return (null, T("Die Regeln lassen sich nicht lesen.", "The rules cannot be read."), "rules");
        }
    }

    public static (IReadOnlyList<InboxRule>? Rules, string? Error, string? Field) Parse(JsonElement root)
    {
        var list = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("rules", out var inner) ? inner : root;
        if (list.ValueKind != JsonValueKind.Array)
        {
            return (null, T("Die Regeln lassen sich nicht lesen.", "The rules cannot be read."), "rules");
        }

        if (list.GetArrayLength() > MaxRules)
        {
            return (null, F("Höchstens {0} Regeln.", "At most {0} rules.", MaxRules), "rules");
        }

        var rules = new List<InboxRule>();
        var index = 0;
        foreach (var element in list.EnumerateArray())
        {
            var field = $"rules[{index}]";
            if (element.ValueKind != JsonValueKind.Object)
            {
                return (null, T("Die Regeln lassen sich nicht lesen.", "The rules cannot be read."), field);
            }

            var name = "";
            if (element.TryGetProperty("name", out var nameElement) && nameElement.ValueKind != JsonValueKind.Null)
            {
                if (nameElement.ValueKind != JsonValueKind.String || (name = nameElement.GetString()!.Trim()).Length > MaxText)
                {
                    return (null, F("Ein Text von höchstens {0} Zeichen.", "A text of at most {0} characters.", MaxText), field + ".name");
                }
            }

            var enabled = true;
            if (element.TryGetProperty("enabled", out var enabledElement) && enabledElement.ValueKind != JsonValueKind.Null)
            {
                if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return (null, T("Die Regeln lassen sich nicht lesen.", "The rules cannot be read."), field + ".enabled");
                }

                enabled = enabledElement.GetBoolean();
            }

            if (!element.TryGetProperty("then", out var thenElement) || thenElement.ValueKind != JsonValueKind.String || ActionOf(thenElement.GetString()) is not { } then)
            {
                return (null, T("Dann: vorschlagen, ablehnen oder verwerfen.", "Then: suggest, reject or discard."), field + ".then");
            }

            var rule = new InboxRule { Name = name, Enabled = enabled, Then = then };
            if (element.TryGetProperty("when", out var when) && when.ValueKind == JsonValueKind.Object)
            {
                foreach (var (key, allowed) in new (string, string[]?)[] { ("kinds", Kinds), ("sources", null), ("cameras", null), ("aspects", Aspects), ("contents", null) })
                {
                    var (values, error) = ReadStrings(when, key, allowed);
                    if (error is not null)
                    {
                        return (null, error, $"{field}.when.{key}");
                    }

                    rule = key switch
                    {
                        "kinds" => rule with { Kinds = values },
                        "sources" => rule with { Sources = values },
                        "cameras" => rule with { Cameras = values },
                        "aspects" => rule with { Aspects = values },
                        _ => rule with { Contents = values },
                    };
                }

                if (when.TryGetProperty("similar", out var similar) && similar.ValueKind != JsonValueKind.Null)
                {
                    if (similar.ValueKind != JsonValueKind.String || !SimilarKinds.Contains(similar.GetString()))
                    {
                        return (null, T("Ähnlich: locker, normal oder streng.", "Similar: loose, normal or strict."), field + ".when.similar");
                    }

                    rule = rule with { Similar = similar.GetString() };
                }

                foreach (var key in new[] { "from", "to" })
                {
                    if (when.TryGetProperty(key, out var day) && day.ValueKind != JsonValueKind.Null)
                    {
                        if (day.ValueKind != JsonValueKind.String
                            || !DateOnly.TryParseExact(day.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
                        {
                            return (null, T("Ein Tag als JJJJ-MM-TT.", "A day as YYYY-MM-DD."), $"{field}.when.{key}");
                        }

                        rule = key == "from" ? rule with { From = value } : rule with { To = value };
                    }
                }
            }

            if (rule.From is { } first && rule.To is { } last && first > last)
            {
                return (null, T("Der letzte Tag liegt vor dem ersten.", "The last day is before the first."), field + ".when.to");
            }

            if (!rule.HasCondition)
            {
                return (null, T("Eine Regel braucht mindestens eine Bedingung.", "A rule needs at least one condition."), field + ".when");
            }

            rules.Add(rule);
            index++;
        }

        return (rules, null, null);
    }

    private static (IReadOnlyList<string> Values, string? Error) ReadStrings(JsonElement when, string key, string[]? allowed)
    {
        if (!when.TryGetProperty(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return ([], null);
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > MaxEntries)
        {
            return ([], F("Höchstens {0} Einträge.", "At most {0} entries.", MaxEntries));
        }

        var values = new List<string>();
        foreach (var entry in element.EnumerateArray())
        {
            var value = entry.ValueKind == JsonValueKind.String ? entry.GetString()!.Trim() : null;
            if (value is null || value.Length == 0 || value.Length > MaxText)
            {
                return ([], F("Ein Text von höchstens {0} Zeichen.", "A text of at most {0} characters.", MaxText));
            }

            if (allowed is not null && !allowed.Contains(value))
            {
                return ([], key == "kinds" ? F("„{0}“ ist keine Art, die MatPhoto kennt.", "“{0}” is not a kind MatPhoto knows.", value) : F("„{0}“ ist kein Seitenverhältnis, das MatPhoto kennt.", "“{0}” is not an aspect ratio MatPhoto knows.", value));
            }

            if (!values.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                values.Add(value);
            }
        }

        return (values, null);
    }
}
