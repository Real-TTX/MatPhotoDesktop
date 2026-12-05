using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>The round picture of a face (<see cref="PeopleService.FacePictureAsync"/>), loaded when it is shown.</summary>
internal sealed class FacePicture : Border
{
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };

    public FacePicture(long faceId, double size)
    {
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        ClipToBounds = true;
        Child = _image;
        this.Use(BackgroundProperty, "Mat.Surface2");
        _ = LoadAsync(faceId);
    }

    private async Task LoadAsync(long faceId)
    {
        try
        {
            if (await PeopleService.FacePictureAsync(faceId) is { } jpeg)
            {
                using var stream = new MemoryStream(jpeg);
                _image.Source = new Bitmap(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or BusinessException)
        {
            // no picture: the circle stays empty
        }
    }
}

/// <summary>
/// The people of the library as a grid of faces (like the people album of Fotos and MatPhoto): named people first, then the ones with the most photos – the ones
/// worth naming; a search by name and a filter above. A click opens the person.
/// </summary>
public sealed class PeoplePage : UserControl
{
    private readonly PageFrame _frame = new("Personen", "Die Gesichter auf den Fotos, zu Personen zusammengefasst. Ein Name kommt in die XMP-Dateien der Fotos.");
    private readonly ListToolbar _toolbar = new("Personen suchen");
    private readonly ComboBox _filter;
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _empty = Ui.Text("", "MatText.Muted");
    private readonly Button _settings = Ui.Button("settings", "Gesichtserkennung einschalten …");

    public PeoplePage()
    {
        _filter = _toolbar.AddChoice("Personen", ["Alle Personen", "Mit Namen", "Ohne Namen"], 160);
        _toolbar.Changed += (_, _) => Refresh();
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.MaxWidth = 640;
        _empty.HorizontalAlignment = HorizontalAlignment.Left;
        _settings.Click += (_, _) => Ui.MainOf(this)?.ShowSettings(SettingsPage.PeopleTab);
        _settings.HorizontalAlignment = HorizontalAlignment.Left;
        var body = new StackPanel { Spacing = 16, Children = { _empty, _settings, _cards } };
        _frame.SetToolbar(_toolbar);
        _frame.Body = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = _frame;
        Ui.WhileShown(this, () =>
        {
            FaceService.PeopleChanged += OnChanged;
            LibraryService.Changed += OnChanged;
        }, () =>
        {
            FaceService.PeopleChanged -= OnChanged;
            LibraryService.Changed -= OnChanged;
        }, Refresh);
    }

    /// <summary>The cards shown (tests).</summary>
    internal IReadOnlyList<PersonCard> Shown { get; private set; } = [];

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        var filter = (PeopleFilter)Math.Max(0, _filter.SelectedIndex);
        Shown = PeopleService.List(_toolbar.SearchText, filter);
        _cards.Children.Clear();
        foreach (var person in Shown)
        {
            _cards.Children.Add(Card(person));
        }

        var status = FaceService.Status();
        _settings.IsVisible = !status.IsEnabled && !Core.Business.AccessPolicy.IsAiDisabled;
        _empty.IsVisible = Shown.Count == 0 || !status.IsEnabled;
        _empty.Text = LibraryService.Current is null ? "Keine Bibliothek geöffnet."
            : Shown.Count > 0 ? "Die Gesichtserkennung ist aus: hier stehen die Personen, die die XMP-Dateien nennen."
            : _toolbar.SearchText.Length > 0 || filter != PeopleFilter.All ? "Keine Person passt dazu."
            : status.IsEnabled ? $"Noch keine Personen – ThixPhoto sieht sich die Fotos an ({Formats.Count(status.Looked)} von {Formats.Count(status.Photos)})."
            : "Noch keine Personen. Schalte die Gesichtserkennung ein: ThixPhoto findet die Gesichter auf diesem Computer und fasst sie zu Personen zusammen.";
        _frame.Subtitle = status.IsEnabled && status.Looked < status.Photos
            ? $"ThixPhoto sieht sich die Fotos an: {Formats.Count(status.Looked)} von {Formats.Count(status.Photos)}."
            : "Die Gesichter auf den Fotos, zu Personen zusammengefasst. Ein Name kommt in die XMP-Dateien der Fotos.";
    }

    private Control Card(PersonCard person)
    {
        var name = Ui.Text(person.Name ?? "Wer ist das?", person.Name is null ? "MatText.Muted" : null, weight: FontWeight.SemiBold);
        name.TextAlignment = TextAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var count = Ui.Text(person.Photos == 1 ? "1 Foto" : $"{Formats.Count(person.Photos)} Fotos", "MatText.Muted", 12);
        count.TextAlignment = TextAlignment.Center;
        var card = new Button
        {
            Width = 136,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(8, 12),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { new FacePicture(person.CoverFaceId, 104) { HorizontalAlignment = HorizontalAlignment.Center }, name, count },
            },
        };
        AutomationProperties.SetName(card, person.Name ?? "Person ohne Namen");
        card.Click += (_, _) => Ui.MainOf(this)?.ShowPerson(person.Id);
        return card;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}

/// <summary>
/// One person: the name (a name another person has joins the two), the faces – ticked ones move to another person or are "Nicht diese Person" – and below
/// Fotos zeigen, Dieselbe Person wie …, Verschieben zu …, Nicht diese Person, Als Bild der Person and, with a gap, Vergessen.
/// </summary>
public sealed class PersonPage : UserControl
{
    private readonly PageFrame _frame = new("Person");
    private readonly TextBox _name = new() { Watermark = "Wer ist das?", MinWidth = 320 };
    private readonly Button _saveName = Ui.Button("check", "Speichern", "MatButton.Primary");
    private readonly WrapPanel _faces = new() { Orientation = Orientation.Horizontal };
    private readonly Button _photos = Ui.Button("image", "Fotos zeigen", "MatButton.Primary");
    private readonly Button _merge = Ui.Button("users", "Dieselbe Person wie …");
    private readonly Button _move = Ui.Button("user", "Verschieben zu …");
    private readonly Button _reject = Ui.Button("x", "Nicht diese Person");
    private readonly Button _cover = Ui.Button("image", "Als Bild der Person");
    private readonly Button _forget = Ui.Button("trash", "Vergessen", "MatButton.Danger");
    private readonly HashSet<long> _ticked = [];
    private long _personId;

    public PersonPage()
    {
        AutomationProperties.SetName(_name, "Name");
        _saveName.Click += async (_, _) => await RenameAsync();
        _name.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await RenameAsync();
            }
        };
        _photos.Click += (_, _) =>
        {
            var name = PeopleService.Get(_personId)?.Name;
            Ui.MainOf(this)?.ShowPhotosOf(name ?? $"#{_personId}");
        };
        _merge.Click += async (_, _) => await MergeAsync();
        _move.Click += async (_, _) => await MoveAsync();
        _reject.Click += async (_, _) => await RejectAsync();
        _cover.Click += async (_, _) => await Run(() =>
        {
            PeopleService.SetCover(_personId, _ticked.Single());
            return Task.FromResult("Das ist jetzt das Bild der Person.");
        });
        _forget.Click += async (_, _) => await ForgetAsync();
        ActionBar.SetSeparated(_forget, true);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _name, _saveName } };
        var hint = Ui.Text("Hake Gesichter an, die nicht zu dieser Person gehören, und verschiebe sie oder sag „Nicht diese Person“.", "MatText.Muted");
        hint.TextWrapping = TextWrapping.Wrap;
        _frame.Body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Spacing = 14, Children = { nameRow, hint, _faces } },
        };
        _frame.SetFooter(new ActionBar { Children = { _photos, _merge, _move, _reject, _cover, _forget } });
        Content = _frame;
        Ui.WhileShown(this, () => FaceService.PeopleChanged += OnChanged, () => FaceService.PeopleChanged -= OnChanged, Refresh);
    }

    internal long PersonId => _personId;

    internal TextBox NameBox => _name;

    internal Button SaveNameButton => _saveName;

    internal Button RejectButton => _reject;

    internal Button MergeButton => _merge;

    internal IReadOnlyCollection<long> Ticked => _ticked;

    /// <summary>Ticks a face as a click would (tests).</summary>
    internal void Tick(long faceId)
    {
        _ticked.Add(faceId);
        Refresh();
    }

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Show(long personId)
    {
        _personId = personId;
        _ticked.Clear();
        _frame.Message.Hide();
        Refresh();
    }

    public void Refresh()
    {
        if (PeopleService.Get(_personId) is not { } person)
        {
            _frame.TitleText.Text = "Person";
            _frame.Subtitle = "Diese Person gibt es nicht mehr.";
            _faces.Children.Clear();
            UpdateActions(canWrite: false);
            return;
        }

        _frame.TitleText.Text = person.Name ?? "Wer ist das?";
        _frame.Subtitle = person.Photos == 1 ? "Auf 1 Foto" : $"Auf {Formats.Count(person.Photos)} Fotos";
        if (!_name.IsFocused)
        {
            _name.Text = person.Name ?? "";
        }

        var faces = PeopleService.FacesOf(_personId);
        _ticked.IntersectWith(faces.Select(face => face.Id));
        _faces.Children.Clear();
        foreach (var face in faces)
        {
            var box = new CheckBox { IsChecked = _ticked.Contains(face.Id), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(box, "Gesicht auswählen");
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked == true)
                {
                    _ticked.Add(face.Id);
                }
                else
                {
                    _ticked.Remove(face.Id);
                }

                UpdateActions(LibraryService.CanWrite);
            };
            _faces.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 12, 12),
                Children = { new FacePicture(face.Id, 88), box },
            });
        }

        UpdateActions(LibraryService.CanWrite);
    }

    private void UpdateActions(bool canWrite)
    {
        _name.IsEnabled = _saveName.IsEnabled = _merge.IsEnabled = _forget.IsEnabled = canWrite;
        _move.IsEnabled = _reject.IsEnabled = canWrite && _ticked.Count > 0;
        _cover.IsEnabled = _ticked.Count == 1;
    }

    private Task RenameAsync() => Run(async () =>
    {
        var before = _personId;
        _personId = await PeopleService.RenameAsync(_personId, _name.Text);
        var name = PeopleService.Get(_personId)?.Name;
        return before != _personId ? $"Zusammengeführt mit „{name}“." : name is null ? "Der Name ist weg." : $"„{name}“ steht jetzt in den XMP-Dateien der Fotos.";
    });

    private async Task MergeAsync()
    {
        var others = PeopleService.List().Where(person => person.Id != _personId).ToList();
        if (others.Count == 0)
        {
            ShowMessage("Es gibt keine andere Person.", InfoSeverity.Info);
            return;
        }

        var entries = others.Select(person => new ChoiceEntry(person.Id.ToString(), "user", person.Name ?? "Person ohne Namen",
            person.Photos == 1 ? "1 Foto" : $"{Formats.Count(person.Photos)} Fotos")).ToList();
        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Dieselbe Person wie …", "Zusammenführen", entries) is not { } key)
        {
            return;
        }

        await Run(async () =>
        {
            _personId = await PeopleService.MergeAsync(_personId, long.Parse(key));
            return "Zusammengeführt.";
        });
    }

    private async Task MoveAsync()
    {
        var entries = PeopleService.List().Where(person => person.Id != _personId).Select(person => new ChoiceEntry(person.Id.ToString(), "user",
            person.Name ?? "Person ohne Namen", person.Photos == 1 ? "1 Foto" : $"{Formats.Count(person.Photos)} Fotos")).ToList();
        if (entries.Count == 0)
        {
            ShowMessage("Es gibt keine andere Person. Gib dem Gesicht auf dem Foto einen Namen (Informationen › Personen).", InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), "Verschieben zu …", "Verschieben", entries) is not { } key)
        {
            return;
        }

        var faces = _ticked.ToList();
        await Run(async () =>
        {
            await PeopleService.AssignToAsync(faces, long.Parse(key));
            return faces.Count == 1 ? "1 Gesicht verschoben." : $"{faces.Count} Gesichter verschoben.";
        });
    }

    private Task RejectAsync()
    {
        var faces = _ticked.ToList();
        return Run(async () =>
        {
            var count = await PeopleService.RejectAsync(_personId, faces);
            return count == 1 ? "1 Gesicht gehört nicht mehr dazu." : $"{count} Gesichter gehören nicht mehr dazu.";
        });
    }

    private async Task ForgetAsync()
    {
        var name = PeopleService.Get(_personId)?.Name;
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Person vergessen?",
                name is null ? "Die Gesichter bleiben ohne Person und werden nicht mehr zusammengefasst." : $"„{name}“ verschwindet aus den XMP-Dateien der Fotos; die Gesichter bleiben ohne Person.",
                "Vergessen", isDestructive: true))
        {
            return;
        }

        try
        {
            await PeopleService.ForgetAsync(_personId);
            if (Ui.MainOf(this) is { } main)
            {
                main.GoBackTo<PeoplePage>()?.ShowMessage(name is null ? "Vergessen." : $"„{name}“ ist vergessen.", InfoSeverity.Success);
            }
        }
        catch (BusinessException ex)
        {
            ShowMessage(ex.Message, InfoSeverity.Error);
        }
    }

    private async Task Run(Func<Task<string>> action)
    {
        try
        {
            var message = await action();
            _ticked.Clear();
            Refresh();
            ShowMessage(message, InfoSeverity.Success);
        }
        catch (BusinessException ex)
        {
            ShowMessage(ex.Message, InfoSeverity.Error);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}
