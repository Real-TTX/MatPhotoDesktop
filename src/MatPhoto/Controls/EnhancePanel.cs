using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace MatPhoto.Controls;

/// <summary>
/// "Verbessern": the few sliders most photos need – Verstärken, then the landscape (Himmel, Goldene Stunde, Dunst, Laub und Grün), then Belichtung and Vignette.
/// They are sliders of <see cref="DevelopPanel"/> on the same settings, only fewer.
/// </summary>
internal sealed class EnhancePanel : SliderPanel
{
    public EnhancePanel()
    {
        Spacing = 2;
        Margin = new Thickness(6, 6, 0, 10);
        AddRow(this, SliderRow.Enhance());
        AddLine();
        AddRow(this, SliderRow.Sky());
        AddRow(this, SliderRow.GoldenHour());
        AddRow(this, SliderRow.Dehaze());
        AddRow(this, SliderRow.Foliage());
        AddLine();
        AddRow(this, SliderRow.Exposure());
        AddRow(this, SliderRow.Vignette());
    }

    private void AddLine() => Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 0, 10) }.Use(Border.BackgroundProperty, "Mat.Border"));
}
