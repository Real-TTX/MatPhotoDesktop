using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>A look to choose in the gallery: one of MatPhoto's or a develop preset of the person (its tone only).</summary>
internal sealed record LookChoice(string Key, string Name, string Group, string Description, DevelopSettings Settings);

/// <summary>
/// The looks of the photo view (like Luminar's presets): the photo itself with every look – first the ones for this photo (by its words and by what the analysis
/// finds), then MatPhoto's groups, then the person's own presets – and, for the look put on last, its strength. A click puts a look on; the strength fades it.
/// The strength stays above the gallery, which scrolls under it (always there, so the tiles never move under the pointer; without a look it rests).
/// </summary>
internal sealed class LookGallery : DockPanel
{
    public static string OwnGroup => T("Eigene Vorgaben", "My presets");
    private const int PreviewEdge = 240;

    private readonly StackPanel _sections = new() { Spacing = 6 };
    private readonly Border _strengthCard = new() { Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 8) };
    private readonly TextBlock _strengthTitle = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _strengthValue = new() { FontSize = MatTokens.Type.FsSm };
    private readonly Slider _strength = new() { Minimum = 0, Maximum = 100, Value = 100, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4) };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly ContentControl _footer = new();
    private readonly Dictionary<string, Border> _frames = [];
    private bool _isShowingStrength;
    private bool _canApply = true;
    private int _version;

    public LookGallery()
    {
        _status.Themed("MatText.Muted");
        _strengthValue.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _strengthCard.Use(Border.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(_strength, T("Stärke des Looks", "Strength of the look"));
        _strength.ValueChanged += (_, _) =>
        {
            if (!_isShowingStrength)
            {
                _strengthValue.Text = F("{0:0} %", "{0:0}%", _strength.Value);
                StrengthChanged?.Invoke(this, _strength.Value / 100);
            }
        };
        _strengthCard.Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new DockPanel { Children = { Ui.Docked(_strengthValue, Dock.Right), _strengthTitle } },
                _strength,
            },
        };
        _list.Children.Add(_status);
        _list.Children.Add(_sections);
        _list.Children.Add(_footer);
        Children.Add(Ui.Docked(_strengthCard, Dock.Top));
        Children.Add(new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 10, 0) });
        ShowActive(null);
    }

    /// <summary>A look was clicked.</summary>
    public event EventHandler<LookChoice>? Chosen;

    /// <summary>The strength of the look put on last (0 to 1).</summary>
    public event EventHandler<double>? StrengthChanged;

    /// <summary>The key of the look put on last (null: none, or the person changed a slider since).</summary>
    public string? ActiveKey { get; private set; }

    /// <summary>The looks shown, in their order (tests).</summary>
    public IReadOnlyList<LookChoice> Choices { get; private set; } = [];

    /// <summary>The keys recommended for the photo shown.</summary>
    public IReadOnlyList<string> Recommended { get; private set; } = [];

    internal Slider Strength => _strength;

    /// <summary>What stands below the looks, at the end of the list (the page's "Als Vorgabe speichern …").</summary>
    public Control? Footer
    {
        get => _footer.Content as Control;
        set => _footer.Content = value;
    }

    /// <summary>Looks can be put on (a library without write access only shows them: tiles and strength rest, the list still scrolls).</summary>
    public bool CanApply
    {
        get => _canApply;
        set
        {
            _canApply = value;
            _sections.IsEnabled = value;
            _strength.IsEnabled = value && ActiveKey is not null;
        }
    }

    /// <summary>Marks a look as put on, with its strength.</summary>
    public void ShowActive(LookChoice? choice, double strength = 1)
    {
        ActiveKey = choice?.Key;
        foreach (var (key, frame) in _frames)
        {
            frame.Use(Border.BorderBrushProperty, ActiveKey is not null && (key == ActiveKey || key == ActiveKey + "#for") ? "Mat.Accent" : "Mat.Border");
        }

        _isShowingStrength = true;
        _strength.IsEnabled = _canApply && choice is not null;
        _strengthTitle.Text = choice?.Name ?? T("Stärke: erst einen Look wählen", "Strength: choose a look first");
        _strengthTitle.Use(TextBlock.ForegroundProperty, choice is null ? "Mat.TextMuted" : "Mat.Text");
        if (choice is not null)
        {
            _strength.Value = Math.Round(strength * 100);
        }

        _strengthValue.Text = choice is null ? "" : F("{0:0} %", "{0:0}%", _strength.Value);
        _isShowingStrength = false;
    }

    /// <summary>Draws the looks on the photo (its crop and turn) and shows them, the ones for this photo first.</summary>
    public async Task ShowAsync(PhotoRecord photo, DevelopSettings current)
    {
        var version = ++_version;
        var choices = new List<LookChoice>();
        choices.AddRange(LookService.All.Select(look => new LookChoice("look:" + look.Key, look.Name, look.Group, look.Description, look.Settings)));
        choices.AddRange(PresetService.ListDevelop().Select(preset =>
            new LookChoice("preset:" + preset.Id.ToString("N"), preset.Name, OwnGroup, preset.Group, preset.Settings.ToneOnly())));
        _status.Text = T("Die Looks werden auf dieses Foto gerechnet …", "Rendering the looks on this photo …");
        _status.IsVisible = true;
        LookPreviews previews;
        try
        {
            previews = await LookService.RenderPreviewsAsync(photo, current, [.. choices.Select(choice => choice.Settings)], PreviewEdge);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException or InvalidOperationException)
        {
            Log.Warning($"Looks of {photo.Path}: {exception.Message}");
            if (version == _version)
            {
                _status.Text = F("Die Vorschauen konnten nicht gerechnet werden: {0}", "The previews could not be rendered: {0}", exception.Message);
            }

            return;
        }

        var bitmaps = previews.Images.Select(image =>
        {
            var bitmap = PhotoImages.ToBitmap(image);
            image.Dispose();
            return bitmap;
        }).ToList();
        if (version != _version)
        {
            return;
        }

        Choices = choices;
        Recommended = [.. LookService.Recommend(photo, previews.Statistics).Select(look => "look:" + look.Key)];
        _frames.Clear();
        _sections.Children.Clear();
        var byKey = choices.Select((choice, index) => (choice, bitmap: bitmaps[index])).ToDictionary(item => item.choice.Key);
        AddSection(LookService.ForThisPhoto, "sparkles", [.. Recommended.Select(key => byKey[key])], recommended: true);
        foreach (var group in LookService.Groups.Append(OwnGroup))
        {
            var items = byKey.Values.Where(item => item.choice.Group == group).ToList();
            if (items.Count > 0)
            {
                AddSection(group, null, items, recommended: false);
            }
        }

        _status.IsVisible = false;
        ShowActive(choices.FirstOrDefault(choice => choice.Key == ActiveKey), _strength.Value / 100);
    }

    private void AddSection(string title, string? icon, IReadOnlyList<(LookChoice Choice, WriteableBitmap Bitmap)> items, bool recommended)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 2) };
        if (icon is not null)
        {
            header.Children.Add(new MatIcon { Icon = icon, Size = 15 }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"));
        }

        header.Children.Add(Ui.Text(title, "MatText.SectionTitle", MatTokens.Type.FsMd));
        var grid = new UniformGrid { Columns = 2 };
        foreach (var (choice, bitmap) in items)
        {
            grid.Children.Add(Tile(choice, bitmap, recommended));
        }

        _sections.Children.Add(header);
        _sections.Children.Add(grid);
    }

    private Control Tile(LookChoice choice, WriteableBitmap bitmap, bool recommended)
    {
        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            ClipToBounds = true,
            Height = 88,
            Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill },
        };
        frame.Use(Border.BorderBrushProperty, "Mat.Border");
        if (!recommended)
        {
            _frames[choice.Key] = frame;
        }
        else if (!_frames.ContainsKey(choice.Key + "#for"))
        {
            _frames[choice.Key + "#for"] = frame;
        }

        var name = new TextBlock { Text = choice.Name, FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 2, 0) };
        var button = new Button
        {
            Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Children = { frame, name } },
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, $"Look {choice.Name}");
        ToolTip.SetTip(button, choice.Description.Length > 0 ? $"{choice.Name}: {choice.Description}" : choice.Name);
        button.Click += (_, _) => Chosen?.Invoke(this, choice);
        return button;
    }
}
