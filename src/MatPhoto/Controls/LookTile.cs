using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>A look to choose: one of MatPhoto's or a develop preset of the person (its tone only).</summary>
internal sealed record LookChoice(string Key, string Name, string Group, string Description, DevelopSettings Settings)
{
    public static LookChoice Of(Look look) => new("look:" + look.Key, look.Name, look.Group, look.Description, look.Settings);
}

/// <summary>A look on the photo as a small picture with its name (the gallery "Looks", the row below the photo); the look put on has the accent around it.</summary>
internal sealed class LookTile : Button
{
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _frame = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), ClipToBounds = true };
    private bool _isActive;

    public LookTile(LookChoice choice)
    {
        Choice = choice;
        _frame.Child = _image;
        _frame.Use(Border.BorderBrushProperty, "Mat.Border");
        Padding = new Thickness(4);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = new StackPanel { Children = { _frame, NameText } };
        this.Themed("MatButton.Ghost");
        NameText.Text = choice.Name;
        AutomationProperties.SetName(this, $"Look {choice.Name}");
        ToolTip.SetTip(this, choice.Description.Length > 0 ? $"{choice.Name}: {choice.Description}" : choice.Name);
    }

    public LookChoice Choice { get; }

    /// <summary>The photo with the look (null: not drawn yet).</summary>
    public IImage? Picture
    {
        get => _image.Source;
        set => _image.Source = value;
    }

    public double PictureHeight
    {
        get => _frame.Height;
        set => _frame.Height = value;
    }

    /// <summary>The look is the one put on.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            _frame.Use(Border.BorderBrushProperty, value ? "Mat.Accent" : "Mat.Border");
        }
    }

    internal TextBlock NameText { get; } = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 2, 0) };

    protected override Type StyleKeyOverride => typeof(Button);
}
