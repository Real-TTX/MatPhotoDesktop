using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Pages;

/// <summary>
/// Entdecken (like MatPhoto's Explore): the albums MatPhoto makes by itself from the index – the people with the most photos in a row on top (Personen is a part of Entdecken: "Alle anzeigen" opens the page of all people on top of it;
/// nothing without people – a library without faces or names), then the towns,
/// the countries (when there are two or more), the types, the years and the cameras as cards with the newest photo as the cover, the name and the number. A card
/// opens the grid of its photos (<see cref="PhotoScope.Explore"/>); back leads here.
/// </summary>
public sealed class ExplorePage : UserControl
{
    private const double CardSize = 172;

    /// <summary>The sprite of MatDesktop has no camera: the cameras wear the picture.</summary>
    private const string CameraIcon = "image";

    private readonly PageFrame _frame = new(T("Entdecken", "Explore"), T("Alben, die MatPhoto selbst bildet: Personen, Orte, Arten, Jahre und Kameras", "Albums MatPhoto makes by itself: people, places, kinds, years and cameras"));
    private readonly StackPanel _sections = new() { Spacing = 28, Margin = new Thickness(0, 0, 0, 16) };
    private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer _scroll;
    private readonly Avalonia.Threading.DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _covers;
    private int _loadVersion;

    public ExplorePage()
    {
        _scroll = new ScrollViewer { Content = _sections, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _frame.Body = _host;
        Content = _frame;
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            Refresh();
        };
        Ui.WhileShown(this, () =>
        {
            LibraryService.Changed += OnChanged;
            LibraryService.CurrentChanged += OnChanged;
            FaceService.PeopleChanged += OnChanged;
        }, () =>
        {
            LibraryService.Changed -= OnChanged;
            LibraryService.CurrentChanged -= OnChanged;
            FaceService.PeopleChanged -= OnChanged;
            _refreshTimer.Stop();
            _covers?.Cancel();
        }, Refresh);
    }

    /// <summary>The automatic albums shown (tests: null while they are being counted).</summary>
    internal ExploreModel? Shown { get; private set; }

    /// <summary>The people of the row on top (tests).</summary>
    internal IReadOnlyList<PersonCard> People { get; private set; } = [];

    /// <summary>"Alle anzeigen" of the people (tests), null while no people are shown.</summary>
    internal Button? AllPeopleButton { get; private set; }

    /// <summary>The loading of the covers shown (tests wait for it).</summary>
    internal Task Covers { get; private set; } = Task.CompletedTask;

    /// <summary>The card of an automatic album (tests), or null.</summary>
    internal Button? CardOf(ExploreScope scope) =>
        _sections.GetLogicalDescendants().OfType<Button>().FirstOrDefault(button => Equals(button.Tag, scope));

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    /// <summary>Counts the automatic albums again (on the thread pool: the index of a large library takes a moment) and shows them.</summary>
    public void Refresh()
    {
        var version = ++_loadVersion;
        Shown = null;
        if (LibraryService.Current is null)
        {
            Show(ExploreModel.Empty, []);
            return;
        }

        _ = Task.Run(() => (ExploreService.Explore(), ExploreService.People())).ContinueWith(task =>
        {
            if (version != _loadVersion)
            {
                return;
            }

            if (task.IsFaulted)
            {
                // the library was closed or switched meanwhile: its change brings the next refresh
                Core.Infrastructure.Log.Warning($"Entdecken: {task.Exception?.InnerException?.Message}");
                return;
            }

            Ui.Post(() =>
            {
                if (version == _loadVersion)
                {
                    Show(task.Result.Item1, task.Result.Item2);
                }
            });
        }, TaskScheduler.Default);
    }

    private void Show(ExploreModel model, IReadOnlyList<PersonCard> people)
    {
        _covers?.Cancel();
        _covers = new CancellationTokenSource();
        Shown = model;
        People = people;
        _sections.Children.Clear();
        AllPeopleButton = null;
        if (LibraryService.Current is null)
        {
            _host.Content = new EmptyState("compass", T("Keine Bibliothek geöffnet", "No library open"), T("Öffne eine Bibliothek: Hier stehen dann ihre Orte, Arten, Jahre und Kameras.", "Open a library: its places, kinds, years and cameras then show up here."));
            return;
        }

        if (model.IsEmpty)
        {
            _host.Content = new EmptyState("compass", T("Noch nichts zu entdecken", "Nothing to explore yet"), T("Sobald Fotos gelesen sind, erscheinen hier Orte, Arten und Jahre.", "As soon as photos have been read, places, kinds and years show up here."));
            return;
        }

        _host.Content = _scroll;
        if (people.Count > 0)
        {
            var all = new Button { Content = T("Alle anzeigen", "Show all"), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Link");
            AutomationProperties.SetName(all, T("Alle Personen anzeigen", "Show all people"));
            all.Click += (_, _) => Ui.MainOf(this)?.ShowPeople();
            AllPeopleButton = all;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var person in people)
            {
                row.Children.Add(PersonButton(person));
            }

            _sections.Children.Add(Section("users", T("Personen", "People"), new ScrollViewer
            {
                Content = row,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            }, all));
        }

        AddCards("pin", T("Orte", "Places"), model.Places);
        if (model.Countries.Count > 1)
        {
            AddCards("globe", T("Länder", "Countries"), model.Countries);
        }

        AddCards("sparkles", T("Arten", "Kinds"), model.Types);
        AddCards("calendar", T("Jahre", "Years"), model.Years);
        AddCards(CameraIcon, T("Kameras", "Cameras"), model.Cameras);
        Covers = LoadCoversAsync(model, _covers.Token);
    }

    private void AddCards(string icon, string title, IReadOnlyList<ExploreCard> cards)
    {
        if (cards.Count == 0)
        {
            return;
        }

        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var card in cards)
        {
            panel.Children.Add(Card(card));
        }

        _sections.Children.Add(Section(icon, title, panel));
    }

    private static Control Section(string icon, string title, Control content, Control? more = null)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new MatIcon { Icon = icon, Size = 18, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"));
        head.Children.Add(Ui.Text(title, size: MatTokens.Type.FsLg, weight: FontWeight.SemiBold));
        if (more is not null)
        {
            more.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(more);
        }

        AutomationProperties.SetName(content, title);
        return new StackPanel { Children = { head, content } };
    }

    /// <summary>A card: the cover (its icon until the picture is there), the icon and the name, the subtitle and the number.</summary>
    private Button Card(ExploreCard card)
    {
        var icon = IconOf(card.Scope);
        var cover = new Border
        {
            Width = CardSize,
            Height = CardSize,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = new MatIcon { Icon = icon, Size = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.TextMuted"),
        }.Use(Border.BackgroundProperty, "Mat.Surface2");
        var title = Ui.Text(card.Title, weight: FontWeight.SemiBold);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var name = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        name.Children.Add(Ui.Docked(new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }
            .Use(MatIcon.ForegroundProperty, "Mat.TextMuted"), Dock.Left));
        name.Children.Add(title);
        var count = card.Count == 1 ? T("1 Element", "1 item") : F("{0} Elemente", "{0} items", Formats.Count(card.Count));
        var meta = Ui.Text(card.Subtitle is null ? count : $"{card.Subtitle} · {count}", "MatText.Muted", MatTokens.Type.FsSm);
        meta.TextTrimming = TextTrimming.CharacterEllipsis;
        var button = new Button
        {
            Width = CardSize + 16,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Children = { cover, name, meta } },
            Tag = card.Scope,
        };
        AutomationProperties.SetName(button, card.Subtitle is null ? card.Title : $"{card.Title}, {card.Subtitle}");
        ToolTip.SetTip(button, $"{card.Title} · {count}");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowExplore(card.Scope);
        return button;
    }

    /// <summary>A person of the row on top: the round face, the name, the number of photos.</summary>
    private Button PersonButton(PersonCard person)
    {
        var name = Ui.Text(person.Name ?? T("Wer ist das?", "Who is this?"), person.Name is null ? "MatText.Muted" : null, weight: FontWeight.SemiBold);
        name.TextAlignment = TextAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var count = Ui.Text(person.Photos == 1 ? T("1 Foto", "1 photo") : F("{0} Fotos", "{0} photos", Formats.Count(person.Photos)), "MatText.Muted", MatTokens.Type.FsSm);
        count.TextAlignment = TextAlignment.Center;
        var button = new Button
        {
            Width = 112,
            Margin = new Thickness(0, 0, 8, 4),
            Padding = new Thickness(6, 8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { new FacePicture(person.CoverFaceId, 88) { HorizontalAlignment = HorizontalAlignment.Center }, name, count },
            },
        };
        AutomationProperties.SetName(button, person.Name ?? T("Person ohne Namen", "Unnamed person"));
        button.Click += (_, _) => Ui.MainOf(this)?.ShowPerson(person.Id);
        return button;
    }

    /// <summary>The covers, one after the other (a thumbnail may have to be made first); a newer showing stops the older one.</summary>
    private async Task LoadCoversAsync(ExploreModel model, CancellationToken cancellationToken)
    {
        var cards = model.Places.Concat(model.Countries).Concat(model.Types).Concat(model.Years).Concat(model.Cameras).Where(card => card.CoverPhotoId > 0).ToList();
        var photos = CatalogService.FindMany([.. cards.Select(card => card.CoverPhotoId).Distinct()]).ToDictionary(photo => photo.Id);
        foreach (var card in cards)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (photos.TryGetValue(card.CoverPhotoId, out var photo) && await PhotoImages.ThumbnailAsync(photo, cancellationToken) is { } bitmap
                && !cancellationToken.IsCancellationRequested && CardOf(card.Scope)?.Content is StackPanel { Children: [Border cover, ..] })
            {
                cover.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
            }
        }
    }

    /// <summary>The icon of an automatic album (MatPhoto's icons, as far as the sprite of MatDesktop has them).</summary>
    private static string IconOf(ExploreScope scope) => scope.Kind switch
    {
        ExploreScope.Place => scope.PlaceParts.City is null ? "globe" : "pin",
        ExploreScope.Camera => CameraIcon,
        ExploreScope.Year => "calendar",
        "videos" => "play",
        "screenshots" => "monitor",
        "selfies" => "user-circle",
        "panoramas" => "orientation",
        "live" => "circle",
        "animated" => "animation",
        "raw" => "file",
        "nodate" => "calendar",
        "noplace" => "pin",
        _ => "image",
    };

    /// <summary>A change of the library: counted again a moment later (a scan changes it many times).</summary>
    private void OnChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    });
}
