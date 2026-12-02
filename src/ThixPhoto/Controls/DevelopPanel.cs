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

/// <summary>
/// The sliders of the development, grouped as in Lightroom: Licht, Farbe, Details und Effekte, Geometrie (rotate, mirror, straighten, crop with an aspect ratio).
/// A double click on a slider's name sets it back. Used by the develop view (for a photo) and by the form of a develop preset (without one: geometry hidden).
/// </summary>
internal sealed class DevelopPanel : StackPanel
{
    private static readonly (string Key, string Text, double? Ratio)[] Ratios =
    [
        ("free", "Frei", null),
        ("original", "Original", 0),
        ("1:1", "1 : 1", 1),
        ("4:3", "4 : 3", 4.0 / 3),
        ("3:2", "3 : 2", 3.0 / 2),
        ("16:9", "16 : 9", 16.0 / 9),
        ("5:4", "5 : 4", 5.0 / 4),
    ];

    private readonly List<SliderRow> _rows = [];
    private readonly ToggleSwitch _grayscale = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _flip = new() { OnContent = "", OffContent = "" };
    private readonly ComboBox _ratio = new() { MinWidth = 140 };
    private readonly StackPanel _geometry = new() { Spacing = 6 };
    private DevelopSettings _settings = DevelopSettings.Default;
    private bool _isLoading;

    public DevelopPanel(bool withGeometry)
    {
        Spacing = 4;
        AddGroup("Licht", "sun",
        [
            new("Belichtung", -5, 5, 0.05, s => s.Exposure, (s, v) => s with { Exposure = v }, isExposure: true),
            new("Kontrast", -100, 100, 1, s => s.Contrast, (s, v) => s with { Contrast = v }),
            new("Lichter", -100, 100, 1, s => s.Highlights, (s, v) => s with { Highlights = v }),
            new("Tiefen", -100, 100, 1, s => s.Shadows, (s, v) => s with { Shadows = v }),
            new("Weiß", -100, 100, 1, s => s.Whites, (s, v) => s with { Whites = v }),
            new("Schwarz", -100, 100, 1, s => s.Blacks, (s, v) => s with { Blacks = v }),
        ]);
        var color = AddGroup("Farbe", "palette",
        [
            new("Temperatur", -100, 100, 1, s => s.Temperature, (s, v) => s with { Temperature = v }),
            new("Tönung", -100, 100, 1, s => s.Tint, (s, v) => s with { Tint = v }),
            new("Dynamik", -100, 100, 1, s => s.Vibrance, (s, v) => s with { Vibrance = v }),
            new("Sättigung", -100, 100, 1, s => s.Saturation, (s, v) => s with { Saturation = v }),
        ]);
        AutomationProperties.SetName(_grayscale, "Schwarzweiß");
        color.Children.Add(SwitchRow("Schwarzweiß", _grayscale));
        _grayscale.IsCheckedChanged += (_, _) => Change(_settings with { Grayscale = _grayscale.IsChecked == true });
        AddGroup("Details und Effekte", "sparkles",
        [
            new("Klarheit", -100, 100, 1, s => s.Clarity, (s, v) => s with { Clarity = v }),
            new("Dunst entfernen", -100, 100, 1, s => s.Dehaze, (s, v) => s with { Dehaze = v }),
            new("Schärfen", 0, 150, 1, s => s.Sharpness, (s, v) => s with { Sharpness = v }),
            new("Vignette", -100, 100, 1, s => s.Vignette, (s, v) => s with { Vignette = v }),
        ]);

        if (withGeometry)
        {
            BuildGeometry();
        }
    }

    /// <summary>The settings changed by the person (every step of a slider).</summary>
    public event EventHandler<DevelopSettings>? Changed;

    /// <summary>The width divided by the height of the photo as it stands (after the quarter turns): for the aspect ratios of the crop.</summary>
    public double ImageAspect { get; set; } = 1.5;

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
            }
            finally
            {
                _isLoading = false;
            }
        }
    }

    /// <summary>The slider of a setting by its German name (tests, keys).</summary>
    public Slider SliderOf(string name) => _rows.First(row => row.Name == name).Slider;

    private void Change(DevelopSettings settings)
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

        Changed?.Invoke(this, settings);
    }

    private StackPanel AddGroup(string title, string icon, IReadOnlyList<SliderRow> rows)
    {
        var body = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 10) };
        foreach (var row in rows)
        {
            row.Slider.ValueChanged += (_, _) =>
            {
                if (!_isLoading)
                {
                    Change(row.Set(_settings, row.Value));
                }
            };
            row.Reset += (_, _) => Change(row.Set(_settings, 0));
            _rows.Add(row);
            body.Children.Add(row);
        }

        Children.Add(Header(title, icon));
        Children.Add(body);
        return body;
    }

    private static Control Header(string title, string icon) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Margin = new Thickness(0, 8, 0, 2),
        Children =
        {
            new MatIcon { Icon = icon, Size = 16 }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
            Ui.Text(title, "MatText.SectionTitle", MatTokens.Type.FsMd),
        },
    };

    private static Control SwitchRow(string title, ToggleSwitch toggle) => new DockPanel
    {
        Margin = new Thickness(0, 2),
        Children = { Ui.Docked(toggle, Dock.Right), Ui.Text(title, size: MatTokens.Type.FsSm) },
    };

    private void BuildGeometry()
    {
        var left = Ui.Button("undo", "Links");
        var right = Ui.Button("redo", "Rechts");
        ToolTip.SetTip(left, "Um 90° nach links drehen (Strg+[)");
        ToolTip.SetTip(right, "Um 90° nach rechts drehen (Strg+])");
        left.Click += (_, _) => Change(_settings with { Rotation = (_settings.Rotation + 3) % 4 });
        right.Click += (_, _) => Change(_settings with { Rotation = (_settings.Rotation + 1) % 4 });
        AutomationProperties.SetName(_flip, "Spiegeln");
        _flip.IsCheckedChanged += (_, _) => Change(_settings with { FlipHorizontal = _flip.IsChecked == true });
        _ratio.ItemsSource = Ratios.Select(ratio => ratio.Text).ToList();
        _ratio.SelectedIndex = 0;
        AutomationProperties.SetName(_ratio, "Seitenverhältnis");
        _ratio.SelectionChanged += (_, _) =>
        {
            if (!_isLoading && _ratio.SelectedIndex > 0)
            {
                Change(CropTo(_settings, Ratios[_ratio.SelectedIndex].Ratio!.Value));
            }
        };
        var resetCrop = Ui.Button("x", "Zuschnitt aufheben", "MatButton.Ghost");
        resetCrop.Click += (_, _) =>
        {
            _isLoading = true;
            _ratio.SelectedIndex = 0;
            _isLoading = false;
            Change(_settings with { Angle = 0, CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 });
        };

        _geometry.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { left, right } });
        _geometry.Children.Add(SwitchRow("Spiegeln", _flip));
        var rows = new SliderRow[]
        {
            new("Ausrichten", -45, 45, 0.1, s => s.Angle, (s, v) => s with { Angle = v }, unit: "°"),
            new("Links", 0, 90, 1, s => s.CropLeft * 100, (s, v) => s with { CropLeft = Math.Min(v / 100, s.CropRight - 0.05) }, unit: " %"),
            new("Oben", 0, 90, 1, s => s.CropTop * 100, (s, v) => s with { CropTop = Math.Min(v / 100, s.CropBottom - 0.05) }, unit: " %"),
            new("Rechts", 10, 100, 1, s => s.CropRight * 100, (s, v) => s with { CropRight = Math.Max(v / 100, s.CropLeft + 0.05) }, unit: " %", resetValue: 100),
            new("Unten", 10, 100, 1, s => s.CropBottom * 100, (s, v) => s with { CropBottom = Math.Max(v / 100, s.CropTop + 0.05) }, unit: " %", resetValue: 100),
        };
        _geometry.Children.Add(new DockPanel { Children = { Ui.Docked(_ratio, Dock.Right), Ui.Text("Seitenverhältnis", size: MatTokens.Type.FsSm) } });
        foreach (var row in rows)
        {
            row.Slider.ValueChanged += (_, _) =>
            {
                if (!_isLoading)
                {
                    Change(row.Set(_settings, row.Value));
                }
            };
            row.Reset += (_, _) => Change(row.Set(_settings, row.ResetValue));
            _rows.Add(row);
            _geometry.Children.Add(row);
        }

        _geometry.Children.Add(resetCrop);
        Children.Add(Header("Geometrie", "crop"));
        Children.Add(_geometry);
    }

    /// <summary>The largest crop of this aspect ratio in the middle of the photo (the ratio turns with the photo: 3 : 2 on a portrait is 2 : 3).</summary>
    private DevelopSettings CropTo(DevelopSettings settings, double ratio)
    {
        var aspect = ImageAspect <= 0 ? 1.5 : ImageAspect;
        if (ratio == 0)
        {
            ratio = aspect;
        }
        else if (aspect < 1 && ratio > 1)
        {
            ratio = 1 / ratio;
        }

        // width and height as shares of the photo
        double width = 1, height = 1;
        if (ratio > aspect)
        {
            height = aspect / ratio;
        }
        else
        {
            width = ratio / aspect;
        }

        return settings with { CropLeft = (1 - width) / 2, CropRight = (1 + width) / 2, CropTop = (1 - height) / 2, CropBottom = (1 + height) / 2 };
    }

    /// <summary>A setting with its name, its value and its slider; a double click on the name sets it back.</summary>
    private sealed class SliderRow : StackPanel
    {
        private readonly Func<DevelopSettings, double> _get;
        private readonly Func<DevelopSettings, double, DevelopSettings> _set;
        private readonly TextBlock _value = new() { FontSize = MatTokens.Type.FsSm, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly bool _isExposure;
        private readonly string _unit;

        public SliderRow(string name, double min, double max, double step, Func<DevelopSettings, double> get, Func<DevelopSettings, double, DevelopSettings> set,
            bool isExposure = false, string unit = "", double resetValue = 0)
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
            ToolTip.SetTip(label, "Doppelklick: zurücksetzen");
            label.DoubleTapped += (_, _) => Reset?.Invoke(this, EventArgs.Empty);
            Children.Add(new DockPanel { Children = { Ui.Docked(_value, Dock.Right), label } });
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
                : (value > 0 && _unit.Length == 0 ? "+" : "") + value.ToString(_unit == "°" ? "0.0" : "0", Formats.German) + _unit;
        }
    }
}
