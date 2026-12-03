using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Controls;

/// <summary>A change in the panel: the settings, and the slider that was dragged (null: a button, a switch or a reset – a step of its own).</summary>
internal sealed record DevelopChange(DevelopSettings Settings, string? Slider);

/// <summary>
/// The tools of the development in groups that open and close (like Luminar's tool list): Wesentliches (Verstärken and the light), Farbe, Landschaft (Himmel,
/// Goldene Stunde, Laub, Dunst), Kreativ (Farbstimmung, Leuchten, Filmkorn, Vignette), Details (Struktur, Klarheit, Schärfen, Rauschen) and Geometrie (turn,
/// mirror, straighten; "Zuschneiden …" lays the crop frame on the photo). A group that changes the photo shows a dot and can be set back as a whole; a double click on a slider's name
/// sets that slider back. Used by the develop view (for a photo) and by the form of a develop preset (without one: geometry hidden, every group open).
/// </summary>
internal sealed class DevelopPanel : StackPanel
{
    /// <summary>The groups open in the develop view (for the whole session: the next photo shows the same tools).</summary>
    private static readonly HashSet<string> OpenGroups = ["Wesentliches", "Farbe"];

    private readonly List<SliderRow> _rows = [];
    private readonly List<ToolGroup> _groups = [];
    private readonly ToggleSwitch _grayscale = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _flip = new() { OnContent = "", OffContent = "" };
    private readonly bool _isForPhoto;
    private DevelopSettings _settings = DevelopSettings.Default;
    private bool _isLoading;

    public DevelopPanel(bool withGeometry)
    {
        _isForPhoto = withGeometry;
        Spacing = 2;
        AddGroup("Wesentliches", "sparkles", s => s with
        {
            Enhance = 0, Exposure = 0, Contrast = 0, Highlights = 0, Shadows = 0, Whites = 0, Blacks = 0,
        },
        [
            new("Verstärken", 0, 100, 1, s => s.Enhance, (s, v) => s with { Enhance = v },
                tip: "Ein Regler für Licht, Farbe und Details: ThixPhoto erkennt, was das Foto braucht."),
            new("Belichtung", -5, 5, 0.05, s => s.Exposure, (s, v) => s with { Exposure = v }, isExposure: true),
            new("Kontrast", -100, 100, 1, s => s.Contrast, (s, v) => s with { Contrast = v }),
            new("Lichter", -100, 100, 1, s => s.Highlights, (s, v) => s with { Highlights = v }),
            new("Tiefen", -100, 100, 1, s => s.Shadows, (s, v) => s with { Shadows = v }),
            new("Weiß", -100, 100, 1, s => s.Whites, (s, v) => s with { Whites = v }),
            new("Schwarz", -100, 100, 1, s => s.Blacks, (s, v) => s with { Blacks = v }),
        ]);
        var color = AddGroup("Farbe", "palette", s => s with { Temperature = 0, Tint = 0, Vibrance = 0, Saturation = 0, Grayscale = false },
        [
            new("Temperatur", -100, 100, 1, s => s.Temperature, (s, v) => s with { Temperature = v }),
            new("Tönung", -100, 100, 1, s => s.Tint, (s, v) => s with { Tint = v }),
            new("Dynamik", -100, 100, 1, s => s.Vibrance, (s, v) => s with { Vibrance = v }),
            new("Sättigung", -100, 100, 1, s => s.Saturation, (s, v) => s with { Saturation = v }),
        ]);
        AutomationProperties.SetName(_grayscale, "Schwarzweiß");
        color.Body.Children.Add(SwitchRow("Schwarzweiß", _grayscale));
        _grayscale.IsCheckedChanged += (_, _) => Change(_settings with { Grayscale = _grayscale.IsChecked == true });
        AddGroup("Landschaft", "image", s => s with { Sky = 0, GoldenHour = 0, Foliage = 0, Dehaze = 0 },
        [
            new("Himmel", 0, 100, 1, s => s.Sky, (s, v) => s with { Sky = v }, tip: "Ein tieferer, satterer Himmel – ThixPhoto findet ihn selbst."),
            new("Goldene Stunde", 0, 100, 1, s => s.GoldenHour, (s, v) => s with { GoldenHour = v }, tip: "Das warme Licht des Abends."),
            new("Laub und Grün", 0, 100, 1, s => s.Foliage, (s, v) => s with { Foliage = v }, tip: "Frischeres, satteres Grün von Wiesen und Bäumen."),
            new("Dunst entfernen", -100, 100, 1, s => s.Dehaze, (s, v) => s with { Dehaze = v }),
        ]);
        AddGroup("Kreativ", "fill", s => s with
        {
            ShadowHue = 0, ShadowSaturation = 0, HighlightHue = 0, HighlightSaturation = 0, ToningBalance = 0, Glow = 0, Grain = 0, Vignette = 0,
        },
        [
            new("Farbton der Tiefen", 0, 360, 1, s => s.ShadowHue, (s, v) => s with { ShadowHue = v }, unit: "°", isHue: true),
            new("Farbe der Tiefen", 0, 100, 1, s => s.ShadowSaturation, (s, v) => s with { ShadowSaturation = v }),
            new("Farbton der Lichter", 0, 360, 1, s => s.HighlightHue, (s, v) => s with { HighlightHue = v }, unit: "°", isHue: true),
            new("Farbe der Lichter", 0, 100, 1, s => s.HighlightSaturation, (s, v) => s with { HighlightSaturation = v }),
            new("Balance", -100, 100, 1, s => s.ToningBalance, (s, v) => s with { ToningBalance = v }, tip: "Mehr Farbe der Tiefen (−) oder der Lichter (+)."),
            new("Leuchten", 0, 100, 1, s => s.Glow, (s, v) => s with { Glow = v }, tip: "Ein weicher Schein der hellen Stellen."),
            new("Filmkorn", 0, 100, 1, s => s.Grain, (s, v) => s with { Grain = v }),
            new("Vignette", -100, 100, 1, s => s.Vignette, (s, v) => s with { Vignette = v }),
        ]);
        AddGroup("Details", "zoom-in", s => s with { Texture = 0, Clarity = 0, Sharpness = 0, NoiseReduction = 0, ColorNoiseReduction = 0 },
        [
            new("Struktur", -100, 100, 1, s => s.Texture, (s, v) => s with { Texture = v }, tip: "Feine Details hervorheben (+) oder glätten (−)."),
            new("Klarheit", -100, 100, 1, s => s.Clarity, (s, v) => s with { Clarity = v }),
            new("Schärfen", 0, 150, 1, s => s.Sharpness, (s, v) => s with { Sharpness = v }),
            new("Rauschen entfernen", 0, 100, 1, s => s.NoiseReduction, (s, v) => s with { NoiseReduction = v }),
            new("Farbrauschen entfernen", 0, 100, 1, s => s.ColorNoiseReduction, (s, v) => s with { ColorNoiseReduction = v },
                tip: "Bunte Flecken in dunklen, glatten Flächen glätten. Wirkt erst über 25 – so viel stellt Lightroom bei RAW-Dateien von sich aus ein."),
        ]);

        if (withGeometry)
        {
            BuildGeometry();
        }
    }

    /// <summary>The settings changed by the person (every step of a slider).</summary>
    public event EventHandler<DevelopChange>? Changed;

    /// <summary>"Zuschneiden …": the photo view lays the crop frame on the photo.</summary>
    public event EventHandler? CropRequested;

    public DevelopSettings Settings
    {
        get => _settings;
        set
        {
            _settings = value;
            _isLoading = true;
            try
            {
                foreach (var row in _rows)
                {
                    row.Show(value);
                }

                _grayscale.IsChecked = value.Grayscale;
                _flip.IsChecked = value.FlipHorizontal;
                ShowEdited();
            }
            finally
            {
                _isLoading = false;
            }
        }
    }

    /// <summary>The slider of a setting by its German name (tests, keys).</summary>
    public Slider SliderOf(string name) => _rows.First(row => row.Name == name).Slider;

    /// <summary>A group of tools by its title (tests).</summary>
    internal ToolGroup GroupOf(string title) => _groups.First(group => group.Title == title);

    private void Change(DevelopSettings settings, string? slider = null)
    {
        if (_isLoading)
        {
            return;
        }

        _settings = settings;
        foreach (var row in _rows)
        {
            row.ShowValue(settings);
        }

        ShowEdited();
        Changed?.Invoke(this, new DevelopChange(settings, slider));
    }

    private void ShowEdited()
    {
        foreach (var group in _groups)
        {
            group.IsEdited = group.Reset(_settings) != _settings;
        }
    }

    private ToolGroup AddGroup(string title, string icon, Func<DevelopSettings, DevelopSettings> reset, IReadOnlyList<SliderRow> rows)
    {
        var group = new ToolGroup(title, icon, reset, isOpen: !_isForPhoto || OpenGroups.Contains(title));
        group.Opened += (_, open) =>
        {
            if (_isForPhoto && !open)
            {
                OpenGroups.Remove(title);
            }
            else if (_isForPhoto)
            {
                OpenGroups.Add(title);
            }
        };
        group.ResetRequested += (_, _) => Change(reset(_settings));
        foreach (var row in rows)
        {
            row.Slider.ValueChanged += (_, _) =>
            {
                if (!_isLoading)
                {
                    Change(row.Set(_settings, row.Value), row.Name);
                }
            };
            row.Reset += (_, _) => Change(row.Set(_settings, row.ResetValue));
            _rows.Add(row);
            group.Body.Children.Add(row);
        }

        _groups.Add(group);
        Children.Add(group);
        return group;
    }

    private static Control SwitchRow(string title, ToggleSwitch toggle) => new DockPanel
    {
        Margin = new Thickness(0, 2),
        Children = { Ui.Docked(toggle, Dock.Right), Ui.Text(title, size: MatTokens.Type.FsSm) },
    };

    private void BuildGeometry()
    {
        var geometry = new ToolGroup("Geometrie", "crop", s => s with { Rotation = 0, FlipHorizontal = false, Angle = 0, CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 },
            isOpen: OpenGroups.Contains("Geometrie"));
        geometry.Opened += (_, open) =>
        {
            if (open)
            {
                OpenGroups.Add("Geometrie");
            }
            else
            {
                OpenGroups.Remove("Geometrie");
            }
        };
        geometry.ResetRequested += (_, _) => Change(geometry.Reset(_settings));
        // the arrows round (not the arrow of the group's reset, not the arrows of undo and redo); the crop turns with the photo
        var left = new Button { Content = new IconLabel { Icon = Ui.TurnIconName, Text = "Links", IsIconMirrored = true } };
        var right = new Button { Content = new IconLabel { Icon = Ui.TurnIconName, Text = "Rechts" } };
        ToolTip.SetTip(left, $"Um 90° nach links drehen ({Ui.CommandKey.Name}+←)");
        ToolTip.SetTip(right, $"Um 90° nach rechts drehen ({Ui.CommandKey.Name}+→)");
        left.Click += (_, _) => Change(_settings.Turned(-1));
        right.Click += (_, _) => Change(_settings.Turned(1));
        AutomationProperties.SetName(_flip, "Spiegeln");
        _flip.IsCheckedChanged += (_, _) =>
        {
            if ((_flip.IsChecked == true) != _settings.FlipHorizontal)
            {
                Change(_settings.Mirrored());
            }
        };
        var crop = Ui.Button("crop", "Zuschneiden …");
        ToolTip.SetTip(crop, "Den Rahmen am Foto ziehen, Seitenverhältnis und Ausrichten (R)");
        crop.Click += (_, _) => CropRequested?.Invoke(this, EventArgs.Empty);
        var resetCrop = Ui.Button("x", "Zuschnitt aufheben", "MatButton.Ghost");
        resetCrop.Click += (_, _) => Change(_settings with { Angle = 0, CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 });

        geometry.Body.Children.Add(new WrapPanel { Children = { Spaced(left), Spaced(right), Spaced(crop) } });
        geometry.Body.Children.Add(SwitchRow("Spiegeln", _flip));
        var straighten = new SliderRow("Ausrichten", -45, 45, 0.1, s => s.Angle, (s, v) => s with { Angle = v }, unit: "°");
        straighten.Slider.ValueChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                Change(straighten.Set(_settings, straighten.Value), straighten.Name);
            }
        };
        straighten.Reset += (_, _) => Change(straighten.Set(_settings, 0));
        _rows.Add(straighten);
        geometry.Body.Children.Add(straighten);
        geometry.Body.Children.Add(resetCrop);
        _groups.Add(geometry);
        Children.Add(geometry);
    }

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 6, 6);
        return control;
    }

    /// <summary>
    /// A group of tools: its header (icon, title, a dot when it changes the photo, a button to set the group back, a chevron) opens and closes the body.
    /// </summary>
    internal sealed class ToolGroup : StackPanel
    {
        private readonly Button _header = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly MatIcon _chevron = new() { Size = 16 };
        private readonly Border _dot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _resetButton = new Button { Content = new MatIcon { Icon = "restore", Size = 14 }, IsVisible = false, Padding = new Thickness(4) }.Themed("MatButton.Icon");
        private readonly Func<DevelopSettings, DevelopSettings> _reset;

        public ToolGroup(string title, string icon, Func<DevelopSettings, DevelopSettings> reset, bool isOpen)
        {
            Title = title;
            _reset = reset;
            Body.IsVisible = isOpen;
            _header.Themed("MatButton.Ghost");
            _header.Padding = new Thickness(6, 6);
            _dot.Use(Border.BackgroundProperty, "Mat.Accent");
            AutomationProperties.SetName(_header, title);
            AutomationProperties.SetName(_resetButton, $"{title} zurücksetzen");
            ToolTip.SetTip(_resetButton, $"{title} zurücksetzen");
            var row = new DockPanel();
            row.Children.Add(Ui.Docked(_chevron, Dock.Right));
            row.Children.Add(Ui.Docked(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { new MatIcon { Icon = icon, Size = 16 }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"), Ui.Text(title, "MatText.SectionTitle", MatTokens.Type.FsMd), _dot },
            }, Dock.Left));
            _header.Content = row;
            _header.Click += (_, _) => Toggle();
            _resetButton.Click += (_, _) => ResetRequested?.Invoke(this, EventArgs.Empty);
            ShowChevron();
            Children.Add(new DockPanel { Children = { Ui.Docked(_resetButton, Dock.Right), _header } });
            Children.Add(Body);
        }

        /// <summary>The group was opened (true) or closed (false) by the person.</summary>
        public event EventHandler<bool>? Opened;

        public event EventHandler? ResetRequested;

        public string Title { get; }

        public StackPanel Body { get; } = new() { Spacing = 2, Margin = new Thickness(6, 2, 0, 10) };

        public bool IsOpen => Body.IsVisible;

        /// <summary>The group changes the photo: the dot and the reset button show.</summary>
        public bool IsEdited
        {
            get => _dot.IsVisible;
            set => _dot.IsVisible = _resetButton.IsVisible = value;
        }

        /// <summary>The settings with this group set back.</summary>
        public DevelopSettings Reset(DevelopSettings settings) => _reset(settings);

        public void Toggle()
        {
            Body.IsVisible = !Body.IsVisible;
            ShowChevron();
            Opened?.Invoke(this, Body.IsVisible);
        }

        private void ShowChevron() => _chevron.Icon = Body.IsVisible ? "chevron-up" : "chevron-down";
    }

    /// <summary>A setting with its name, its value and its slider; a double click on the name sets it back. A hue shows its colour beside the value.</summary>
    private sealed class SliderRow : StackPanel
    {
        private readonly Func<DevelopSettings, double> _get;
        private readonly Func<DevelopSettings, double, DevelopSettings> _set;
        private readonly TextBlock _value = new() { FontSize = MatTokens.Type.FsSm, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Border? _swatch;
        private readonly bool _isExposure;
        private readonly string _unit;

        public SliderRow(string name, double min, double max, double step, Func<DevelopSettings, double> get, Func<DevelopSettings, double, DevelopSettings> set,
            bool isExposure = false, string unit = "", double resetValue = 0, bool isHue = false, string? tip = null)
        {
            Name = name;
            _get = get;
            _set = set;
            _isExposure = isExposure;
            _unit = unit;
            ResetValue = resetValue;
            Slider = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10, Margin = new Thickness(0, -6, 0, -6) };
            if (step >= 1)
            {
                Slider.TickFrequency = step;
                Slider.IsSnapToTickEnabled = true;
            }

            AutomationProperties.SetName(Slider, name);
            _value.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            var label = Ui.Text(name, size: MatTokens.Type.FsSm);
            label.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(label, tip is null ? "Doppelklick: zurücksetzen" : $"{tip}\nDoppelklick: zurücksetzen");
            label.DoubleTapped += (_, _) => Reset?.Invoke(this, EventArgs.Empty);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _value } };
            if (isHue)
            {
                // the hue itself – content of the photo, not a colour of the theme
                _swatch = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
                right.Children.Insert(0, _swatch);
            }

            Children.Add(new DockPanel { Children = { Ui.Docked(right, Dock.Right), label } });
            Children.Add(Slider);
        }

        public event EventHandler? Reset;

        public new string Name { get; }

        public Slider Slider { get; }

        public double ResetValue { get; }

        public double Value => Slider.Value;

        public DevelopSettings Set(DevelopSettings settings, double value) => _set(settings, value);

        public void Show(DevelopSettings settings)
        {
            Slider.Value = _get(settings);
            ShowValue(settings);
        }

        public void ShowValue(DevelopSettings settings)
        {
            var value = _get(settings);
            _value.Text = _isExposure
                ? (value > 0 ? "+" : "") + value.ToString("0.00", Formats.German)
                : (value > 0 && _unit.Length == 0 && Slider.Minimum < 0 ? "+" : "") + value.ToString(_unit == "°" && Slider.Maximum < 90 ? "0.0" : "0", Formats.German) + _unit;
            if (_swatch is not null)
            {
                _swatch.Background = new SolidColorBrush(HueColor(value));
            }
        }

        private static Color HueColor(double hue)
        {
            var h = ((hue % 360) + 360) % 360 / 60.0;
            var x = (byte)Math.Round(255 * (1 - Math.Abs(h % 2 - 1)));
            return (int)h switch
            {
                0 => Color.FromRgb(255, x, 0),
                1 => Color.FromRgb(x, 255, 0),
                2 => Color.FromRgb(0, 255, x),
                3 => Color.FromRgb(0, x, 255),
                4 => Color.FromRgb(x, 0, 255),
                _ => Color.FromRgb(255, 0, x),
            };
        }
    }
}
