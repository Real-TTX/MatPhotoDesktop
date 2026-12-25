using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>A setting with its name, its value and its slider; a double click on the name sets it back. A hue shows its colour beside the value.</summary>
internal sealed class SliderRow : StackPanel
{
    private readonly Func<DevelopSettings, double> _get;
    private readonly Func<DevelopSettings, double, DevelopSettings> _set;
    private readonly TextBlock _value = new() { FontSize = MatTokens.Type.FsSm, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border? _swatch;
    private readonly bool _isExposure;
    private readonly string _unit;

    public SliderRow(string name, string nameEnglish, double min, double max, double step, Func<DevelopSettings, double> get, Func<DevelopSettings, double, DevelopSettings> set,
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

        var shown = T(name, nameEnglish);
        AutomationProperties.SetName(Slider, shown);
        _value.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var label = Ui.Text(shown, size: MatTokens.Type.FsSm);
        label.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(label, tip is null ? T("Doppelklick: zurücksetzen", "Double-click: reset") : tip + T("\nDoppelklick: zurücksetzen", "\nDouble-click: reset"));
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

    // the sliders "Verbessern" and "Bearbeiten" both show: one name, one range, one setting

    public static SliderRow Enhance() => new("Verstärken", "Enhance", 0, 100, 1, s => s.Enhance, (s, v) => s with { Enhance = v },
        tip: T("Ein Regler für Licht, Farbe und Details: MatPhoto erkennt, was das Foto braucht.", "One slider for light, color and detail: MatPhoto sees what the photo needs."));

    public static SliderRow Exposure() => new("Belichtung", "Exposure", -5, 5, 0.05, s => s.Exposure, (s, v) => s with { Exposure = v }, isExposure: true);

    public static SliderRow Sky() => new("Himmel", "Sky", 0, 100, 1, s => s.Sky, (s, v) => s with { Sky = v }, tip: T("Ein tieferer, satterer Himmel – MatPhoto findet ihn selbst.", "A deeper, richer sky – MatPhoto finds it by itself."));

    public static SliderRow GoldenHour() => new("Goldene Stunde", "Golden hour", 0, 100, 1, s => s.GoldenHour, (s, v) => s with { GoldenHour = v }, tip: T("Das warme Licht des Abends.", "The warm light of the evening."));

    public static SliderRow Foliage() => new("Laub und Grün", "Foliage", 0, 100, 1, s => s.Foliage, (s, v) => s with { Foliage = v }, tip: T("Frischeres, satteres Grün von Wiesen und Bäumen.", "Fresher, richer green of meadows and trees."));

    public static SliderRow Dehaze() => new("Dunst entfernen", "Dehaze", -100, 100, 1, s => s.Dehaze, (s, v) => s with { Dehaze = v });

    public static SliderRow Vignette() => new("Vignette", "Vignette", -100, 100, 1, s => s.Vignette, (s, v) => s with { Vignette = v });

    public event EventHandler? Reset;

    /// <summary>The German name (the key of the slider: <see cref="SliderPanel.SliderOf"/>, the history).</summary>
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
            ? (value > 0 ? "+" : "") + value.ToString("0.00", Formats.Culture)
            : (value > 0 && _unit.Length == 0 && Slider.Minimum < 0 ? "+" : "") + value.ToString(_unit == "°" && Slider.Maximum < 90 ? "0.0" : "0", Formats.Culture) + _unit;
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
