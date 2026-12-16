using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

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
    private readonly PageFrame _frame = new(T("Personen", "People"), T("Die Gesichter auf den Fotos, zu Personen zusammengefasst. Ein Name kommt in die XMP-Dateien der Fotos.",
        "The faces in the photos, grouped into people. A name goes into the XMP files of the photos."));
    private readonly ListToolbar _toolbar = new(T("Personen suchen", "Search people"));
    private readonly ComboBox _filter;
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _empty = Ui.Text("", "MatText.Muted");
    private readonly Button _settings = Ui.Button("settings", T("Gesichtserkennung einschalten …", "Turn on face recognition …"));

    public PeoplePage()
    {
        _filter = _toolbar.AddChoice(T("Personen", "People"), [T("Alle Personen", "All people"), T("Mit Namen", "With a name"), T("Ohne Namen", "Without a name")], 160);
        _toolbar.Changed += (_, _) => Refresh();
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.MaxWidth = 640;
        _empty.HorizontalAlignment = HorizontalAlignment.Left;
        _settings.Click += (_, _) => Ui.MainOf(this)?.ShowSettings(SettingsPage.PeopleTab);
        _settings.HorizontalAlignment = HorizontalAlignment.Left;
        var body = new StackPanel { Spacing = 16, Children = { _empty, _settings, _cards } };
        // a part of Entdecken
        _frame.SetBack(T("Entdecken", "Explore"), () => Ui.MainOf(this)?.GoBack());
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
        _empty.Text = LibraryService.Current is null ? T("Keine Bibliothek geöffnet.", "No library open.")
            : Shown.Count > 0 ? T("Die Gesichtserkennung ist aus: hier stehen die Personen, die die XMP-Dateien nennen.", "Face recognition is off: here are the people the XMP files name.")
            : _toolbar.SearchText.Length > 0 || filter != PeopleFilter.All ? T("Keine Person passt dazu.", "No person matches.")
            : status.IsEnabled ? F("Noch keine Personen – MatPhoto sieht sich die Fotos an ({0} von {1}).", "No people yet – MatPhoto is looking at the photos ({0} of {1}).", Formats.Count(status.Looked), Formats.Count(status.Photos))
            : T("Noch keine Personen. Schalte die Gesichtserkennung ein: MatPhoto findet die Gesichter auf diesem Computer und fasst sie zu Personen zusammen.",
                "No people yet. Turn on face recognition: MatPhoto finds the faces on this computer and groups them into people.");
        _frame.Subtitle = status.IsEnabled && status.Looked < status.Photos
            ? F("MatPhoto sieht sich die Fotos an: {0} von {1}.", "MatPhoto is looking at the photos: {0} of {1}.", Formats.Count(status.Looked), Formats.Count(status.Photos))
            : T("Die Gesichter auf den Fotos, zu Personen zusammengefasst. Ein Name kommt in die XMP-Dateien der Fotos.", "The faces in the photos, grouped into people. A name goes into the XMP files of the photos.");
    }

    private Control Card(PersonCard person)
    {
        var name = Ui.Text(person.Name ?? T("Wer ist das?", "Who is this?"), person.Name is null ? "MatText.Muted" : null, weight: FontWeight.SemiBold);
        name.TextAlignment = TextAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var count = Ui.Text(person.Photos == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(person.Photos)), "MatText.Muted", 12);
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
        AutomationProperties.SetName(card, person.Name ?? T("Person ohne Namen", "Person without a name"));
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
    private readonly TextBox _name = new() { Watermark = T("Wer ist das?", "Who is this?"), MinWidth = 320 };
    private readonly Button _saveName = Ui.Button("check", T("Speichern", "Save"), "MatButton.Primary");
    private readonly WrapPanel _faces = new() { Orientation = Orientation.Horizontal };
    private readonly Button _photos = Ui.Button("image", T("Fotos zeigen", "Show photos"), "MatButton.Primary");
    private readonly Button _merge = Ui.Button("users", T("Dieselbe Person wie …", "Same person as …"));
    private readonly Button _move = Ui.Button("user", T("Verschieben zu …", "Move to …"));
    private readonly Button _reject = Ui.Button("x", T("Nicht diese Person", "Not this person"));
    private readonly Button _cover = Ui.Button("image", T("Als Bild der Person", "Use as the person’s picture"));
    private readonly Button _forget = Ui.Button("trash", T("Vergessen", "Forget"), "MatButton.Danger");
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
            return Task.FromResult(T("Das ist jetzt das Bild der Person.", "This is now the person’s picture."));
        });
        _forget.Click += async (_, _) => await ForgetAsync();
        ActionBar.SetSeparated(_forget, true);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _name, _saveName } };
        var hint = Ui.Text(T("Hake Gesichter an, die nicht zu dieser Person gehören, und verschiebe sie oder sag „Nicht diese Person“.",
            "Tick the faces that don’t belong to this person, then move them or choose “Not this person”."), "MatText.Muted");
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
            _frame.Subtitle = T("Diese Person gibt es nicht mehr.", "This person no longer exists.");
            _faces.Children.Clear();
            UpdateActions(canWrite: false);
            return;
        }

        _frame.TitleText.Text = person.Name ?? T("Wer ist das?", "Who is this?");
        _frame.Subtitle = person.Photos == 1 ? T("Auf 1 Foto", "In 1 photo") : F("Auf {0} Fotos", "In {0} photos", Formats.Count(person.Photos));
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
            AutomationProperties.SetName(box, T("Gesicht auswählen", "Select face"));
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
        return before != _personId ? F("Zusammengeführt mit „{0}“.", "Merged with “{0}”.", name) : name is null ? T("Der Name ist weg.", "The name is gone.")
            : F("„{0}“ steht jetzt in den XMP-Dateien der Fotos.", "“{0}” is now in the XMP files of the photos.", name);
    });

    private async Task MergeAsync()
    {
        var others = PeopleService.List().Where(person => person.Id != _personId).ToList();
        if (others.Count == 0)
        {
            ShowMessage(T("Es gibt keine andere Person.", "There is no other person."), InfoSeverity.Info);
            return;
        }

        var entries = others.Select(person => new ChoiceEntry(person.Id.ToString(), "user", person.Name ?? T("Person ohne Namen", "Person without a name"),
            person.Photos == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(person.Photos)))).ToList();
        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), T("Dieselbe Person wie …", "Same person as …"), T("Zusammenführen", "Merge"), entries) is not { } key)
        {
            return;
        }

        await Run(async () =>
        {
            _personId = await PeopleService.MergeAsync(_personId, long.Parse(key));
            return T("Zusammengeführt.", "Merged.");
        });
    }

    private async Task MoveAsync()
    {
        var entries = PeopleService.List().Where(person => person.Id != _personId).Select(person => new ChoiceEntry(person.Id.ToString(), "user",
            person.Name ?? T("Person ohne Namen", "Person without a name"), person.Photos == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(person.Photos)))).ToList();
        if (entries.Count == 0)
        {
            ShowMessage(T("Es gibt keine andere Person. Gib dem Gesicht auf dem Foto einen Namen (Informationen › Personen).",
                "There is no other person. Give the face in the photo a name (Info › People)."), InfoSeverity.Info);
            return;
        }

        if (await ChooseDialog.ShowAsync(Ui.WindowOf(this), T("Verschieben zu …", "Move to …"), T("Verschieben", "Move"), entries) is not { } key)
        {
            return;
        }

        var faces = _ticked.ToList();
        await Run(async () =>
        {
            await PeopleService.AssignToAsync(faces, long.Parse(key));
            return faces.Count == 1 ? T("1 Gesicht verschoben.", "1 face moved.") : F("{0} Gesichter verschoben.", "{0} faces moved.", faces.Count);
        });
    }

    private Task RejectAsync()
    {
        var faces = _ticked.ToList();
        return Run(async () =>
        {
            var count = await PeopleService.RejectAsync(_personId, faces);
            return count == 1 ? T("1 Gesicht gehört nicht mehr dazu.", "1 face no longer belongs to this person.") : F("{0} Gesichter gehören nicht mehr dazu.", "{0} faces no longer belong to this person.", count);
        });
    }

    private async Task ForgetAsync()
    {
        var name = PeopleService.Get(_personId)?.Name;
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Person vergessen?", "Forget person?"),
                name is null ? T("Die Gesichter bleiben ohne Person und werden nicht mehr zusammengefasst.", "The faces stay without a person and are no longer grouped.")
                    : F("„{0}“ verschwindet aus den XMP-Dateien der Fotos; die Gesichter bleiben ohne Person.", "“{0}” disappears from the XMP files of the photos; the faces stay without a person.", name),
                T("Vergessen", "Forget"), isDestructive: true))
        {
            return;
        }

        try
        {
            await PeopleService.ForgetAsync(_personId);
            if (Ui.MainOf(this) is { } main)
            {
                main.GoBackTo<PeoplePage>()?.ShowMessage(name is null ? T("Vergessen.", "Forgotten.") : F("„{0}“ ist vergessen.", "“{0}” is forgotten.", name), InfoSeverity.Success);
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
