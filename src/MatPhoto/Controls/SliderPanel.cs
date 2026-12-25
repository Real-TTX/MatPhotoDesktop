using Avalonia.Controls;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>A change in a panel: the settings, and the slider that was dragged (null: a button, a switch or a reset – a step of its own).</summary>
internal sealed record DevelopChange(DevelopSettings Settings, string? Slider);

/// <summary>
/// Sliders of a development: they show its settings and say every change a person makes. Verbessern (<see cref="EnhancePanel"/>) and Bearbeiten
/// (<see cref="DevelopPanel"/>) are two of them on the same settings.
/// </summary>
internal abstract class SliderPanel : StackPanel
{
    private readonly List<SliderRow> _rows = [];
    private DevelopSettings _settings = DevelopSettings.Default;
    private bool _isLoading;

    /// <summary>The settings changed by the person (every step of a slider).</summary>
    public event EventHandler<DevelopChange>? Changed;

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

                ShowMore();
            }
            finally
            {
                _isLoading = false;
            }
        }
    }

    /// <summary>The slider of a setting by its German name (tests, keys) – the name it shows is <c>T(German, English)</c>.</summary>
    public Slider SliderOf(string name) => _rows.First(row => row.Name == name).Slider;

    /// <summary>Puts a slider into <paramref name="host"/>: dragged it changes its setting, a double click on its name sets it back.</summary>
    protected void AddRow(Panel host, SliderRow row)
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
        host.Children.Add(row);
    }

    /// <summary>The person changed the settings (nothing while the panel only shows some).</summary>
    protected void Change(DevelopSettings settings, string? slider = null)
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

    /// <summary>The settings came from outside: what the panel has besides its sliders shows them too.</summary>
    protected virtual void ShowMore()
    {
    }

    /// <summary>The settings changed: what tells which part of the panel changes the photo.</summary>
    protected virtual void ShowEdited()
    {
    }
}
