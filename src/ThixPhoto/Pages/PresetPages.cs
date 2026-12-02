using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The presets in two tabs: Entwicklung (a look applied in one click: Lightroom's presets) and Export (format, size, quality, names, watermark). With the cloud they are
/// the same on every computer.
/// </summary>
public sealed class PresetsPage : UserControl
{
    public const string DevelopTab = "develop";
    public const string ExportTab = "export";

    private readonly PageFrame _frame = new("Vorgaben", "Entwicklungen und Exporte, die du immer wieder brauchst – mit der Cloud auf allen Computern gleich.");
    private readonly TabControl _tabs = new();
    private readonly EntryList<DevelopPreset> _develop;
    private readonly EntryList<ExportPreset> _export;

    public PresetsPage()
    {
        _develop = new EntryList<DevelopPreset>("Vorgaben suchen", "Entwicklungsvorgaben", PresetService.ListDevelop,
            (preset, search) => EntryList<DevelopPreset>.Has(preset.Name, search) || EntryList<DevelopPreset>.Has(preset.Group, search), preset => preset.Id);
        _develop.Arrange = entries => entries.OrderBy(preset => preset.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase);
        _develop.Table
            .AddColumn("Vorgabe", "2*", preset => DataTable<DevelopPreset>.TextCell(preset.Name, isStrong: true))
            .AddColumn("Gruppe", "*", preset => DataTable<DevelopPreset>.TextCell(preset.Group, "Mat.TextMuted"))
            .AddColumn("Einstellungen", "3*", preset => DataTable<DevelopPreset>.TextCell(Describe(preset.Settings), "Mat.TextMuted"));
        _develop.Table.ItemActivated += (_, preset) => Ui.MainOf(this)?.ShowDevelopPresetForm(preset.Id, null);

        _export = new EntryList<ExportPreset>("Vorgaben suchen", "Exportvorgaben", PresetService.ListExport, (preset, search) => EntryList<ExportPreset>.Has(preset.Name, search), preset => preset.Id);
        _export.Arrange = entries => entries.OrderBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase);
        _export.Table
            .AddColumn("Vorgabe", "2*", preset => DataTable<ExportPreset>.TextCell(preset.Name, isStrong: true))
            .AddColumn("Format", "90", preset => DataTable<ExportPreset>.TextCell(preset.Format.ToString().ToUpperInvariant()))
            .AddColumn("Größe", "140", preset => DataTable<ExportPreset>.TextCell(preset.LongEdge > 0 ? $"{preset.LongEdge} px" : "Original", "Mat.TextMuted"))
            .AddColumn("Qualität", "90", preset => DataTable<ExportPreset>.TextCell(preset.Format == ExportFormat.Png ? "–" : preset.Quality.ToString(), "Mat.TextMuted"), alignRight: true)
            .AddColumn("Dateiname", "2*", preset => DataTable<ExportPreset>.TextCell(preset.FileNamePattern + preset.Extension, "Mat.TextMuted"));
        _export.Table.ItemActivated += (_, preset) => Ui.MainOf(this)?.ShowExportPresetForm(preset.Id);

        _tabs.Items.Add(new TabItem { Header = "Entwicklung", Content = ListTab(_develop, isDevelop: true) });
        _tabs.Items.Add(new TabItem { Header = "Export", Content = ListTab(_export, isDevelop: false) });
        _frame.Body = _tabs;
        Content = _frame;
        Ui.WhileShown(this, () => PresetService.Changed += OnChanged, () => PresetService.Changed -= OnChanged, Refresh);
    }

    internal DataTable<DevelopPreset> DevelopTable => _develop.Table;

    internal DataTable<ExportPreset> ExportTable => _export.Table;

    public void SelectTab(string tab) => _tabs.SelectedIndex = tab == ExportTab ? 1 : 0;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _develop.Refresh();
        _export.Refresh();
    }

    /// <summary>The settings of a develop preset in words ("Belichtung +0,30 · Kontrast +15 · Schwarzweiß").</summary>
    public static string Describe(DevelopSettings settings)
    {
        var parts = new List<string>();
        void Add(string name, double value, string format = "0")
        {
            if (value != 0)
            {
                parts.Add($"{name} {(value > 0 ? "+" : "")}{value.ToString(format, Formats.German)}");
            }
        }

        Add("Belichtung", settings.Exposure, "0.00");
        Add("Kontrast", settings.Contrast);
        Add("Lichter", settings.Highlights);
        Add("Tiefen", settings.Shadows);
        Add("Weiß", settings.Whites);
        Add("Schwarz", settings.Blacks);
        Add("Temperatur", settings.Temperature);
        Add("Tönung", settings.Tint);
        Add("Dynamik", settings.Vibrance);
        Add("Sättigung", settings.Saturation);
        Add("Klarheit", settings.Clarity);
        Add("Dunst", settings.Dehaze);
        Add("Schärfen", settings.Sharpness);
        Add("Vignette", settings.Vignette);
        if (settings.Grayscale)
        {
            parts.Add("Schwarzweiß");
        }

        return parts.Count == 0 ? "Keine Änderung" : string.Join(" · ", parts);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private Control ListTab<T>(EntryList<T> list, bool isDevelop)
        where T : class
    {
        var add = Ui.Button("plus", "Neue Vorgabe", "MatButton.Primary");
        var edit = Ui.Button("edit", "Bearbeiten");
        var delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
        ActionBar.SetSeparated(delete, true);
        add.Click += (_, _) =>
        {
            if (isDevelop)
            {
                Ui.MainOf(this)?.ShowDevelopPresetForm(null, null);
            }
            else
            {
                Ui.MainOf(this)?.ShowExportPresetForm(null);
            }
        };
        edit.Click += (_, _) =>
        {
            switch (list.Table.SelectedItem)
            {
                case DevelopPreset develop:
                    Ui.MainOf(this)?.ShowDevelopPresetForm(develop.Id, null);
                    break;
                case ExportPreset export:
                    Ui.MainOf(this)?.ShowExportPresetForm(export.Id);
                    break;
            }
        };
        delete.Click += async (_, _) =>
        {
            var (id, name) = list.Table.SelectedItem switch
            {
                DevelopPreset develop => (develop.Id, develop.Name),
                ExportPreset export => (export.Id, export.Name),
                _ => (Guid.Empty, ""),
            };
            if (id == Guid.Empty || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{name}“ löschen?", "Fotos, die mit dieser Vorgabe entwickelt sind, bleiben, wie sie sind.", "Löschen", isDestructive: true))
            {
                return;
            }

            try
            {
                if (isDevelop)
                {
                    PresetService.DeleteDevelop(id);
                }
                else
                {
                    PresetService.DeleteExport(id);
                }

                ShowMessage($"„{name}“ ist gelöscht.", InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                ShowMessage(exception.Message, InfoSeverity.Error);
            }
        };
        list.Table.SelectionChanged += (_, _) => edit.IsEnabled = delete.IsEnabled = list.Table.SelectedItem is not null;
        var actions = new DockPanel { Margin = new Thickness(0, 14, 0, 0), Children = { Ui.Docked(list.Pager, Dock.Right), new ActionBar { Children = { add, edit, delete } } } };
        var panel = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(Ui.Docked(list.Toolbar, Dock.Top));
        panel.Children.Add(Ui.Docked(actions, Dock.Bottom));
        panel.Children.Add(list.Table);
        return panel;
    }
}

/// <summary>A develop preset: name, group and the sliders (without the crop, which belongs to each photo).</summary>
public sealed class DevelopPresetForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Entwicklungsvorgabe");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly AutoCompleteBox _group = new() { MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.StartsWith };
    private readonly DevelopPanel _panel = new(withGeometry: false);
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private Guid? _id;

    public DevelopPresetForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_group, "Gruppe");
        _save.IsDefault = true;
        _save.Click += (_, _) => Save();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{_name.Text}“ löschen?", "Fotos, die mit dieser Vorgabe entwickelt sind, bleiben, wie sie sind.", "Löschen", isDestructive: true))
            {
                Run(() =>
                {
                    PresetService.DeleteDevelop(id);
                    Closed?.Invoke(null);
                });
            }
        };
        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Pair(_fields.Add(nameof(DevelopPreset.Name), "Name", _name), _fields.Add(nameof(DevelopPreset.Group), "Gruppe", _group, "Vorgaben einer Gruppe stehen beieinander.")),
                new Border { Child = _panel, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) },
            },
        };
        _frame.Body = PageFrame.FormBody(form);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    public Action<DevelopPreset?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal DevelopPanel Panel => _panel;

    internal Button SaveButton => _save;

    /// <summary>Opens a preset (null: a new one, starting from <paramref name="from"/>, e.g. the development of a photo).</summary>
    public void Load(Guid? id, DevelopSettings? from)
    {
        _id = id;
        _fields.Clear();
        _frame.Message.Hide();
        var preset = id is { } known ? PresetService.FindDevelop(known) : null;
        _frame.TitleText.Text = preset is null ? "Neue Entwicklungsvorgabe" : $"Vorgabe „{preset.Name}“";
        _frame.Subtitle = preset is null && from is not null ? "Aus der Entwicklung des Fotos – ohne Zuschnitt und Drehung." : "";
        _name.Text = preset?.Name ?? "";
        _group.ItemsSource = PresetService.ListDevelop().Select(each => each.Group).Where(group => group.Length > 0).Distinct().ToList();
        _group.Text = preset?.Group ?? "Eigene";
        _panel.Settings = preset?.Settings ?? from?.ToneOnly() ?? DevelopSettings.Default;
        _delete.IsVisible = preset is not null;
    }

    private void Save() => Run(() => Closed?.Invoke(PresetService.SaveDevelop(_id, (_name.Text ?? "").Trim(), (_group.Text ?? "").Trim(), _panel.Settings)));

    private void Run(Action action)
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}

/// <summary>An export preset: format, quality (not for PNG), size, the file name with its placeholders and a watermark.</summary>
public sealed class ExportPresetForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Exportvorgabe");
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _format = new() { MinWidth = 200, ItemsSource = new[] { "JPEG", "PNG", "WebP" } };
    private readonly NumericUpDown _quality = new() { Minimum = 1, Maximum = 100, Increment = 1, FormatString = "0", Width = 160 };
    private readonly ComboBox _size = new() { MinWidth = 200, ItemsSource = Sizes.Select(size => size == 0 ? "Originalgröße" : $"{size} px").Append("Eigene …").ToList() };
    private readonly NumericUpDown _edge = new() { Minimum = 64, Maximum = 30000, Increment = 100, FormatString = "0", Width = 160 };
    private readonly TextBox _pattern = new();
    private readonly TextBox _watermark = new() { Watermark = "z. B. © Matthias" };
    private readonly MatFormField _qualityField;
    private readonly MatFormField _edgeField;
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Löschen", "MatButton.Danger");
    private Guid? _id;

    private static readonly int[] Sizes = [0, 1080, 2048, 3840];

    public ExportPresetForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_format, "Format");
        AutomationProperties.SetName(_quality, "Qualität");
        AutomationProperties.SetName(_size, "Größe");
        AutomationProperties.SetName(_edge, "Lange Kante");
        AutomationProperties.SetName(_pattern, "Dateiname");
        AutomationProperties.SetName(_watermark, "Wasserzeichen");
        _qualityField = _fields.Add(nameof(ExportPreset.Quality), "Qualität", _quality, "90 ist kaum vom Original zu unterscheiden; 75 halbiert etwa die Größe.");
        _edgeField = _fields.Add(nameof(ExportPreset.LongEdge), "Lange Kante in Pixel", _edge);
        _format.SelectionChanged += (_, _) => _qualityField.IsVisible = _format.SelectedIndex != (int)ExportFormat.Png;
        _size.SelectionChanged += (_, _) => _edgeField.IsVisible = _size.SelectedIndex == Sizes.Length;
        _save.IsDefault = true;
        _save.Click += (_, _) => Save();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && await ConfirmDialog.AskAsync(Ui.WindowOf(this), $"„{_name.Text}“ löschen?", "Bereits exportierte Fotos bleiben.", "Löschen", isDestructive: true))
            {
                Run(() =>
                {
                    PresetService.DeleteExport(id);
                    Closed?.Invoke(null);
                });
            }
        };
        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(ExportPreset.Name), "Name", _name),
                FormFields.Pair(_fields.Add(nameof(ExportPreset.Format), "Format", _format), _qualityField),
                FormFields.Pair(_fields.Add("Size", "Größe", _size), _edgeField),
                _fields.Add(nameof(ExportPreset.FileNamePattern), "Dateiname", _pattern, "Platzhalter: {name} Name des Originals, {album} Album, {date} Aufnahmetag, {n} laufende Nummer."),
                _fields.Add(nameof(ExportPreset.Watermark), "Wasserzeichen", _watermark, "Ein Text unten rechts im Bild. Leer: keines."),
            },
        };
        _frame.Body = PageFrame.FormBody(form, 680);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    public Action<ExportPreset?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal Button SaveButton => _save;

    public void Load(Guid? id)
    {
        _id = id;
        _fields.Clear();
        _frame.Message.Hide();
        var preset = id is { } known ? PresetService.FindExport(known) : null;
        var value = preset ?? new ExportPreset { Name = "", LongEdge = 2048, FileNamePattern = "{album} {n}" };
        _frame.TitleText.Text = preset is null ? "Neue Exportvorgabe" : $"Vorgabe „{preset.Name}“";
        _name.Text = value.Name;
        _format.SelectedIndex = (int)value.Format;
        _quality.Value = value.Quality;
        var sizeIndex = Array.IndexOf(Sizes, value.LongEdge);
        _size.SelectedIndex = sizeIndex >= 0 ? sizeIndex : Sizes.Length;
        _edge.Value = value.LongEdge > 0 ? value.LongEdge : 2048;
        _pattern.Text = value.FileNamePattern;
        _watermark.Text = value.Watermark;
        _qualityField.IsVisible = value.Format != ExportFormat.Png;
        _edgeField.IsVisible = sizeIndex < 0;
        _delete.IsVisible = preset is not null;
    }

    private void Save() => Run(() =>
    {
        var existing = _id is { } id ? PresetService.FindExport(id) : null;
        var edge = _size.SelectedIndex >= 0 && _size.SelectedIndex < Sizes.Length ? Sizes[_size.SelectedIndex] : (int)Math.Round(_edge.Value ?? 0);
        var preset = (existing ?? new ExportPreset()) with
        {
            Name = (_name.Text ?? "").Trim(),
            Format = (ExportFormat)Math.Max(0, _format.SelectedIndex),
            Quality = (int)Math.Round(_quality.Value ?? 90),
            LongEdge = edge,
            FileNamePattern = (_pattern.Text ?? "").Trim(),
            Watermark = (_watermark.Text ?? "").Trim(),
        };
        Closed?.Invoke(PresetService.SaveExport(preset));
    });

    private void Run(Action action)
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}
