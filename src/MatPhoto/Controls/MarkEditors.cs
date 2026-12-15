using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>Five stars: a click sets the rating, a click on the star that is set takes it away (keys 0–5 do the same in the grid).</summary>
internal sealed class RatingStars : StackPanel
{
    private readonly List<Button> _stars = [];
    private int _rating;

    public RatingStars(double size = 20)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        for (var value = 1; value <= 5; value++)
        {
            var star = value;
            var button = new Button
            {
                Content = new MatIcon { Icon = "star", Size = size },
                Padding = new Thickness(3),
                MinHeight = 0,
            }.Themed("MatButton.Icon");
            AutomationProperties.SetName(button, star == 1 ? T("1 Stern", "1 star") : F("{0} Sterne", "{0} stars", star));
            ToolTip.SetTip(button, $"{star} ({star})");
            button.Click += (_, _) => Changed?.Invoke(this, _rating == star ? 0 : star);
            _stars.Add(button);
            Children.Add(button);
        }
    }

    /// <summary>The rating the person chose (0: none).</summary>
    public event EventHandler<int>? Changed;

    public int Rating
    {
        get => _rating;
        set
        {
            _rating = value;
            for (var index = 0; index < _stars.Count; index++)
            {
                var icon = (MatIcon)_stars[index].Content!;
                icon.IsFilled = index < value;
                icon.Use(MatIcon.ForegroundProperty, index < value ? "Mat.Warning" : "Mat.TextFaint");
            }
        }
    }
}

/// <summary>Favourite (P), rejected (X) or neither (U) – Lightroom's flags; a favourite is the heart of Fotos.</summary>
internal sealed class FlagButtons : StackPanel
{
    private readonly ToggleButton _pick = Toggle("heart", T("Favorit (P)", "Favorite (P)"));
    private readonly ToggleButton _reject = Toggle("x-circle", T("Abgelehnt (X)", "Rejected (X)"));
    private bool _isSetting;

    public FlagButtons()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        Children.Add(_pick);
        Children.Add(_reject);
        _pick.IsCheckedChanged += (_, _) => OnToggle(_pick, PhotoFlag.Pick);
        _reject.IsCheckedChanged += (_, _) => OnToggle(_reject, PhotoFlag.Reject);
    }

    public event EventHandler<PhotoFlag>? Changed;

    public PhotoFlag Flag
    {
        get => _pick.IsChecked == true ? PhotoFlag.Pick : _reject.IsChecked == true ? PhotoFlag.Reject : PhotoFlag.None;
        set
        {
            _isSetting = true;
            _pick.IsChecked = value == PhotoFlag.Pick;
            _reject.IsChecked = value == PhotoFlag.Reject;
            ((MatIcon)_pick.Content!).IsFilled = value == PhotoFlag.Pick;
            _isSetting = false;
        }
    }

    private void OnToggle(ToggleButton button, PhotoFlag flag)
    {
        if (_isSetting)
        {
            return;
        }

        Changed?.Invoke(this, button.IsChecked == true ? flag : PhotoFlag.None);
    }

    private static ToggleButton Toggle(string icon, string name)
    {
        var button = new ToggleButton { Content = new MatIcon { Icon = icon, Size = 18 }, Padding = new Thickness(8, 4), MinHeight = 0 };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }
}

/// <summary>The colour labels as dots (6–9 and 0 in the grid: red, yellow, green, blue); a click on the label that is set takes it away.</summary>
internal sealed class LabelPicker : StackPanel
{
    private readonly Dictionary<ColorLabel, Border> _dots = [];
    private ColorLabel _label;

    public LabelPicker()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        foreach (var label in LabelColors.All)
        {
            var dot = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = LabelColors.Brush(label),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            AutomationProperties.SetName(dot, F("Farbe {0}", "Color {0}", LabelColors.Name(label)));
            ToolTip.SetTip(dot, LabelColors.Name(label));
            var chosen = label;
            dot.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                Changed?.Invoke(this, _label == chosen ? ColorLabel.None : chosen);
            };
            _dots[label] = dot;
            Children.Add(dot);
        }
    }

    public event EventHandler<ColorLabel>? Changed;

    public ColorLabel Label
    {
        get => _label;
        set
        {
            _label = value;
            foreach (var (label, dot) in _dots)
            {
                if (label == value)
                {
                    dot.Use(Border.BorderBrushProperty, "Mat.Text");
                }
                else
                {
                    dot.BorderBrush = Brushes.Transparent;
                }
            }
        }
    }
}

/// <summary>The keywords of the chosen photos as chips (× takes one away from all of them) and a box that adds one (with the keywords of the library as suggestions).</summary>
internal sealed class KeywordEditor : StackPanel
{
    private readonly WrapPanel _chips = new();
    private readonly AutoCompleteBox _box = new() { Watermark = T("Stichwort hinzufügen (Familie|Julius)", "Add keyword (Family|Julius)"), MinimumPrefixLength = 1, FilterMode = AutoCompleteFilterMode.ContainsOrdinal };

    public KeywordEditor()
    {
        Spacing = 8;
        AutomationProperties.SetName(_box, T("Stichwort hinzufügen", "Add keyword"));
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_box.Text))
            {
                e.Handled = true;
                Added?.Invoke(this, _box.Text.Trim());
                _box.Text = "";
            }
        };
        Children.Add(_chips);
        Children.Add(_box);
    }

    public event EventHandler<string>? Added;

    public event EventHandler<string>? Removed;

    public void Show(IEnumerable<string> keywords, IEnumerable<string> suggestions)
    {
        _box.ItemsSource = suggestions.ToList();
        _chips.Children.Clear();
        foreach (var keyword in keywords)
        {
            var remove = new Button { Content = new MatIcon { Icon = "x", Size = 12 }, Padding = new Thickness(2), MinHeight = 0, Margin = new Thickness(4, 0, 0, 0) }.Themed("MatButton.Icon");
            AutomationProperties.SetName(remove, F("{0} entfernen", "Remove {0}", keyword));
            var word = keyword;
            remove.Click += (_, _) => Removed?.Invoke(this, word);
            var chip = new Border
            {
                Padding = new Thickness(10, 3, 4, 3),
                Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = new CornerRadius(999),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Text(keyword.Replace("|", " › "), size: MatTokens.Type.FsSm), remove } },
            };
            chip.Use(Border.BackgroundProperty, "Mat.AccentSoft");
            _chips.Children.Add(chip);
        }
    }
}

/// <summary>The colour distribution of the developed photo (red, green, blue over each other, as in Lightroom); its background is the border around it.</summary>
internal sealed class HistogramView : Control
{
    private Core.Imaging.Histogram? _histogram;

    public HistogramView()
    {
        Height = 110;
        ClipToBounds = true;
    }

    public void Show(Core.Imaging.Histogram? histogram)
    {
        _histogram = histogram;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (_histogram is null)
        {
            return;
        }

        var max = 1.0;
        foreach (var channel in new[] { _histogram.Red, _histogram.Green, _histogram.Blue })
        {
            // the extremes (clipped black and white) would flatten everything else
            for (var index = 2; index < 254; index++)
            {
                max = Math.Max(max, channel[index]);
            }
        }

        Draw(context, _histogram.Red, Color.FromArgb(120, 230, 70, 70), max, bounds);
        Draw(context, _histogram.Green, Color.FromArgb(120, 70, 200, 90), max, bounds);
        Draw(context, _histogram.Blue, Color.FromArgb(120, 70, 120, 240), max, bounds);
    }

    private static void Draw(DrawingContext context, int[] values, Color color, double max, Rect bounds)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(0, bounds.Height), true);
            for (var index = 0; index < 256; index++)
            {
                var x = index / 255.0 * bounds.Width;
                var y = bounds.Height - Math.Min(1, values[index] / max) * (bounds.Height - 6);
                path.LineTo(new Point(x, y));
            }

            path.LineTo(new Point(bounds.Width, bounds.Height));
            path.EndFigure(true);
        }

        context.DrawGeometry(new SolidColorBrush(color), null, geometry);
    }
}
