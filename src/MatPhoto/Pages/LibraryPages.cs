using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The libraries of this computer (with the cloud: of every computer): a folder here, a share of the NAS that several computers open at the same time, or a library
/// of MatPhoto. One is open; Öffnen switches.
/// </summary>
public sealed class LibrariesPage : UserControl
{
    private readonly PageFrame _frame = new(T("Bibliotheken", "Libraries"), T("Wo deine Fotos liegen. Jeder Computer mit derselben Verbindung sieht dieselbe Bibliothek – mit Alben, Bewertungen und Entwicklungen.",
        "Where your photos are. Every computer with the same connection sees the same library – with albums, ratings and developments."));
    private readonly EntryList<LibrarySummary> _list;
    private readonly Button _open = Ui.Button("folder-open", T("Öffnen", "Open"), "MatButton.Primary");
    private readonly Button _openInMatPhoto = Ui.Button("external", T("In MatPhoto öffnen", "Open in MatPhoto"));
    private readonly Button _add = Ui.Button("plus", T("Neue Bibliothek", "New library"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _scan = Ui.Button("refresh", T("Neu einlesen", "Rescan"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");
    private readonly Dictionary<Guid, string> _shownAddresses = [];

    public LibrariesPage()
    {
        _list = new EntryList<LibrarySummary>(T("Bibliotheken suchen", "Search libraries"), T("Bibliotheken", "Libraries"), LibraryService.Summaries,
            (summary, search) => EntryList<LibrarySummary>.Has(summary.Library.Name, search) || EntryList<LibrarySummary>.Has(summary.Library.Address, search), summary => summary.Library.Id);
        var kind = _list.Toolbar.AddChoice(T("Art", "Kind"), [T("Alle Arten", "All kinds"), T("Ordner", "Folder"), T("Netzwerkfreigabe", "Network share"), "MatPhoto"], 180);
        _list.Arrange = entries => (kind.SelectedIndex > 0 ? entries.Where(summary => (int)summary.Library.Kind == kind.SelectedIndex - 1) : entries)
            .OrderByDescending(summary => summary.IsCurrent).ThenBy(summary => summary.Library.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn(T("Bibliothek", "Library"), "2*", Cell)
            .AddColumn(T("Ort", "Location"), "3*", summary => DataTable<LibrarySummary>.TextCell(_shownAddresses.GetValueOrDefault(summary.Library.Id) ?? summary.Library.Address, "Mat.TextMuted"))
            .AddColumn(T("Fotos", "Photos"), "100", summary => DataTable<LibrarySummary>.TextCell(summary.PhotoCount >= 0 ? Formats.Count(summary.PhotoCount) : "–"), alignRight: true)
            .AddColumn(T("Zustand", "State"), "200", summary => State(summary));
        _list.Table.EmptyText = T("Noch keine Bibliothek – lege eine an.", "No library yet – create one.");
        _list.Table.ItemActivated += async (_, summary) => await OpenAsync(summary.Library);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                await OpenAsync(summary.Library);
            }
        };
        ToolTip.SetTip(_openInMatPhoto, T("Die Bibliothek im Browser in MatPhoto zeigen", "Show the library in MatPhoto in the browser"));
        _openInMatPhoto.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && LibraryService.WebUrl(summary.Library) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowLibraryForm(null);
        _edit.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                Ui.MainOf(this)?.ShowLibraryForm(summary.Library.Id);
            }
        };
        _scan.Click += async (_, _) =>
        {
            try
            {
                var result = await LibraryService.ScanAsync();
                ShowMessage(result.HasChanges
                    ? F("Eingelesen: {0} neu, {1} geändert, {2} entfernt.", "Scanned: {0} new, {1} changed, {2} removed.", result.Added, result.Changed, result.Removed)
                    : T("Eingelesen – nichts hat sich geändert.", "Scanned – nothing has changed."), InfoSeverity.Success);
            }
            catch (BusinessException exception)
            {
                ShowMessage(exception.Message, InfoSeverity.Error);
            }

            Refresh();
        };
        _delete.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary && await LibraryForm.ConfirmDeleteAsync(this, summary.Library))
            {
                try
                {
                    LibraryService.Delete(summary.Library.Id);
                    ShowMessage(F("„{0}“ ist entfernt – die Fotos sind unberührt.", "“{0}” has been removed – the photos are untouched.", summary.Library.Name), InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    ShowMessage(exception.Message, InfoSeverity.Error);
                }

                Refresh();
            }
        };
        ActionBar.SetSeparated(_delete, true);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _openInMatPhoto, _add, _edit, _scan, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    internal DataTable<LibrarySummary> Table => _list.Table;

    /// <summary>The column Ort names the place of a library as <paramref name="address"/> (the snapshots: the same folder on every machine).</summary>
    internal void ShowAddressAs(Guid id, string address)
    {
        _shownAddresses[id] = address;
        Refresh();
    }

    internal Button OpenInMatPhotoButton => _openInMatPhoto;

    public void ShowMessage(string message, InfoSeverity severity) => _frame.Message.Show(message, severity);

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private void Subscribe()
    {
        LibraryService.ListChanged += OnChanged;
        LibraryService.CurrentChanged += OnChanged;
        LibraryService.StatusChanged += OnStatus;
    }

    private void Unsubscribe()
    {
        LibraryService.ListChanged -= OnChanged;
        LibraryService.CurrentChanged -= OnChanged;
        LibraryService.StatusChanged -= OnStatus;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void OnStatus(object? sender, LibraryStatus status) => Ui.Post(() =>
    {
        if (status.State is LibraryState.Ready or LibraryState.Offline)
        {
            Refresh();
        }
    });

    private void UpdateActions()
    {
        var chosen = _list.Table.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _open.IsEnabled = chosen is { IsCurrent: false };
        _openInMatPhoto.IsEnabled = chosen is not null && LibraryService.WebUrl(chosen.Library) is not null;
        _add.IsEnabled = !locked;
        _edit.IsEnabled = chosen is not null;
        _scan.IsEnabled = chosen is { IsCurrent: true } && LibraryService.Status.State is LibraryState.Ready or LibraryState.Offline;
        _delete.IsEnabled = chosen is not null && !locked;
    }

    private async Task OpenAsync(Library library)
    {
        if (Ui.MainOf(this) is { } window)
        {
            if (!await window.OpenLibraryAsync(library.Id) && LibraryService.Current?.Id != library.Id)
            {
                return; // the person stays with the review of the import
            }
        }
        else
        {
            await LibraryService.OpenAsync(library.Id);
        }

        Ui.MainOf(this)?.ShowPhotos(PhotoScope.All);
    }

    private static Control Cell(LibrarySummary summary)
    {
        var tile = Ui.IconTile(LibraryForm.IconOf(summary.Library.Kind), 34, 17);
        tile.Margin = new Thickness(0, 0, 12, 0);
        var name = new TextBlock { Text = summary.Library.Name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Text = LibraryForm.KindName(summary.Library.Kind) + (summary.IsCurrent ? T(" · geöffnet", " · open") : ""), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }

    private static Control State(LibrarySummary summary)
    {
        if (!summary.IsCurrent)
        {
            return DataTable<LibrarySummary>.TextCell(T("Nicht geöffnet", "Not open"), "Mat.TextMuted");
        }

        var status = LibraryService.Status;
        return status.State switch
        {
            LibraryState.Ready => new StatePill(T("Bereit", "Ready"), "check-circle", Tone.Success),
            LibraryState.Offline => new StatePill(T("Nicht erreichbar", "Not reachable"), "alert", Tone.Warning),
            LibraryState.Scanning => new StatePill(T("Liest ein …", "Scanning …"), "refresh", Tone.Accent),
            _ => new StatePill(T("Öffnet …", "Opening …"), "refresh", Tone.Accent),
        };
    }
}

/// <summary>
/// Creates or edits a library in tabs: Allgemein (name and kind), Verbindung (the folder, the share with its account, or MatPhoto with the sign-in in the browser and the
/// choice of its library) and Alben (how new albums are named). Only the fields of the chosen kind show.
/// </summary>
public sealed class LibraryForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neue Bibliothek", "New library"));
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = T("Allgemein", "General") };
    private readonly TabItem _connectionTab = new() { Header = T("Verbindung", "Connection") };
    private readonly TabItem _albumsTab = new() { Header = T("Alben", "Albums") };
    private readonly TabItem _importTab = new() { Header = "Import" };
    private readonly InboxRulesEditor _inboxRules = new();
    private readonly TextBox _name = new();
    private readonly ChoiceCards _kind = new(T("Art", "Kind"), [
        new CardChoice("folder", "hard-drive", T("Ordner", "Folder"), T("Ein Ordner auf diesem Computer oder einem Laufwerk.", "A folder on this computer or a drive.")),
        new CardChoice("share", "network", T("Netzwerkfreigabe", "Network share"), T("Eine Freigabe auf der NAS (SMB) – mehrere Computer öffnen sie zugleich.", "A share on the NAS (SMB) – several computers open it at the same time.")),
        new CardChoice("matphoto", "server", "MatPhoto", T("Eine Bibliothek deines MatPhoto-Servers.", "A library of your MatPhoto server.")),
    ]);
    private readonly StackPanel _folderPart = new();
    private readonly StackPanel _sharePart = new();
    private readonly StackPanel _matPhotoPart = new();
    private readonly TextBox _folder = new();
    private readonly TextBox _share = new() { Watermark = T(@"\\nas\fotos  oder  smb://nas/fotos", @"\\nas\photos  or  smb://nas/photos") };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _serverUrl = new() { Watermark = "https://photo.example.com" };
    private readonly Button _signIn = Ui.Button("globe", T("Im Browser anmelden", "Sign in in the browser"), "MatButton.Primary");
    private readonly Button _openInMatPhoto = Ui.Button("external", T("In MatPhoto öffnen", "Open in MatPhoto"));
    private readonly Border _codeCard = new() { IsVisible = false };
    private readonly TextBlock _code = new() { FontSize = MatTokens.Type.Fs2xl, FontWeight = FontWeight.SemiBold, LetterSpacing = 3 };
    private readonly TextBlock _account = new();
    private readonly ComboBox _remoteLibrary = new() { MinWidth = 320 };
    private readonly ToggleSwitch _yearFolders = new() { OnContent = "", OffContent = "" };
    private readonly ComboBox _dateFormat = new() { MinWidth = 220, ItemsSource = DateFormats.Select(format => format.Text).ToList() };
    private readonly ComboBox _rejectedTrash = new() { MinWidth = 260 };
    private readonly MatFormField _rejectedTrashField;
    private IReadOnlyList<int> _rejectedTrashValues = RejectedTrash.Choices;

    /// <summary>The setting as the library has it (null: not known here – the field is hidden).</summary>
    private RejectedTrash? _rejectedTrashLoaded;
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");
    private IReadOnlyList<MatPhotoLibraryDto> _remoteLibraries = [];
    private string? _token;
    private string _accountName = "";
    private Guid? _id;
    private CancellationTokenSource? _signingIn;

    private static readonly (string Format, string Text)[] DateFormats =
    [
        ("yyyy.MM.dd", "2026.06.01 Name"),
        ("yyyy-MM-dd", "2026-06-01 Name"),
        ("yyyyMMdd", "20260601 Name"),
        ("dd.MM.yyyy", "01.06.2026 Name"),
    ];

    public LibraryForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_folder, T("Ordner", "Folder"));
        AutomationProperties.SetName(_share, T("Freigabe", "Share"));
        AutomationProperties.SetName(_userName, T("Benutzername", "User name"));
        AutomationProperties.SetName(_password, T("Passwort", "Password"));
        AutomationProperties.SetName(_serverUrl, T("Adresse", "Address"));
        AutomationProperties.SetName(_remoteLibrary, T("Bibliothek in MatPhoto", "Library in MatPhoto"));
        AutomationProperties.SetName(_yearFolders, T("Jahresordner", "Year folders"));
        AutomationProperties.SetName(_dateFormat, T("Datum im Albumnamen", "Date in the album name"));
        AutomationProperties.SetName(_rejectedTrash, T("Abgelehnte in den Papierkorb", "Rejected into the trash"));
        _rejectedTrashField = _fields.Add("RejectedTrashDays", T("Abgelehnte Fotos", "Rejected photos"), _rejectedTrash, tab: _generalTab);
        _rejectedTrashField.IsVisible = false;
        _kind.SelectionChanged += (_, _) => ShowKind();

        var browse = Ui.Button("folder-open", T("Durchsuchen …", "Browse …"));
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, T("Ordner der Bibliothek wählen", "Choose the library folder"), _folder.Text) is { } folder)
            {
                _folder.Text = folder;
                if (string.IsNullOrWhiteSpace(_name.Text))
                {
                    _name.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
        };

        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(LibraryInput.Name), "Name", _name, T("So heißt die Bibliothek in MatPhoto, z. B. „Familienfotos“.", "The name of the library in MatPhoto, e.g. “Family photos”."), _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), T("Art", "Kind"), _kind, tab: _generalTab),
                _rejectedTrashField,
            },
        };

        _folderPart.Children.Add(_fields.Add(nameof(LibraryInput.FolderPath), T("Ordner", "Folder"), new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            T("Der Ordner mit den Alben. MatPhoto legt darin den Ordner .thixphoto an (Sammlungen, Änderungsprotokoll, Vorschaubilder).",
                "The folder with the albums. MatPhoto creates the folder .thixphoto in it (collections, change log, thumbnails)."), _connectionTab));
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), T("Freigabe", "Share"), _share,
            T("Die Freigabe auf der NAS. Jeder Computer mit derselben Freigabe sieht dieselbe Bibliothek; Bewertungen und Entwicklungen stehen in XMP-Dateien neben den Fotos.",
                "The share on the NAS. Every computer with the same share sees the same library; ratings and developments are in XMP files beside the photos."), _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), T("Benutzername", "User name"), _userName, T("Leer: die Anmeldung von Windows bzw. macOS.", "Empty: the sign-in of Windows or macOS."), _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), T("Passwort", "Password"), _password, T("Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", "Stays on this computer (encrypted), never in the cloud."), _connectionTab)));

        var codeHint = new TextBlock { Text = T("Bestätige diesen Code im Browser. Die App verbindet sich, sobald du dort zugestimmt hast.", "Confirm this code in the browser. The app connects as soon as you have agreed there."), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
        var cancelSignIn = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancelSignIn.Click += (_, _) => _signingIn?.Cancel();
        _code.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        _code.FontFamily = (FontFamily?)Application.Current?.FindResource("Mat.Mono") ?? FontFamily.Default;
        _codeCard.Child = new StackPanel { Spacing = 8, Children = { Ui.Text(T("Dein Code", "Your code"), "MatText.Muted"), _code, codeHint, new ActionBar { Children = { cancelSignIn } } } };
        _codeCard.Themed("MatCard");
        _codeCard.Margin = new Thickness(0, 8, 0, 8);
        _signIn.Click += async (_, _) => await SignInAsync();
        ToolTip.SetTip(_openInMatPhoto, T("Die Bibliothek im Browser in MatPhoto zeigen", "Show the library in MatPhoto in the browser"));
        _openInMatPhoto.Click += (_, _) =>
        {
            if (MatPhotoWebUrl() is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _serverUrl.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty)
            {
                ShowOpenInMatPhoto();
            }
        };
        _remoteLibrary.SelectionChanged += (_, _) => ShowOpenInMatPhoto();
        _account.Themed("MatText.Muted");
        _matPhotoPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), T("Adresse von MatPhoto", "Address of MatPhoto"), _serverUrl, tab: _connectionTab));
        _matPhotoPart.Children.Add(new ActionBar { Margin = new Thickness(0, 4, 0, 4), Children = { _signIn, _openInMatPhoto } });
        _matPhotoPart.Children.Add(_codeCard);
        _matPhotoPart.Children.Add(_account);
        _matPhotoPart.Children.Add(_fields.Add(nameof(LibraryInput.RemoteLibraryId), T("Bibliothek in MatPhoto", "Library in MatPhoto"), _remoteLibrary, tab: _connectionTab));
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matPhotoPart } };

        _albumsTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.SwitchRow(T("Jahresordner", "Year folders"), T("Neue Alben liegen in einem Ordner ihres Jahres: 2026/2026.06.01 Name.", "New albums go into a folder of their year: 2026/2026.06.01 Name."), _yearFolders),
                _fields.Add(nameof(LibraryInput.AlbumDateFormat), T("Datum im Albumnamen", "Date in the album name"), _dateFormat, T("Wie neue Alben heißen. Bestehende Alben behalten ihren Namen.", "How new albums are named. Existing albums keep their names."), _albumsTab),
            },
        };

        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_connectionTab);
        _tabs.Items.Add(_albumsTab);
        _importTab.Content = new ScrollViewer { Content = _inboxRules, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _tabs.Items.Add(_importTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && LibraryService.Find(id) is { } library && await ConfirmDeleteAsync(this, library))
            {
                try
                {
                    LibraryService.Delete(id);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _frame.Body = PageFrame.FormBody(_tabs, 820);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
        DetachedFromVisualTree += (_, _) => _signingIn?.Cancel();
    }

    /// <summary>Called with the saved library (null after removing it).</summary>
    public Action<Library?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox FolderBox => _folder;

    internal ChoiceCards KindCards => _kind;

    internal TabControl Tabs => _tabs;

    internal Button SaveButton => _save;

    internal Button OpenInMatPhotoButton => _openInMatPhoto;

    internal TextBox ServerUrlBox => _serverUrl;

    /// <summary>"Abgelehnte Fotos": nie, nach 7, 30 or 90 Tagen in den Papierkorb (tests).</summary>
    internal ComboBox RejectedTrashBox => _rejectedTrash;

    internal MatFormField RejectedTrashField => _rejectedTrashField;

    /// <summary>The read of the setting of the library shown (it may ask its folder or MatPhoto's answer of the opening).</summary>
    internal Task RejectedTrashLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The tab "Import": the rules of the inbox of the library (the UI tests fill them).</summary>
    internal InboxRulesEditor InboxRules => _inboxRules;

    internal TabItem ImportTab => _importTab;

    internal Task InboxRulesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The line below the title names the library's place as <paramref name="address"/> (the snapshots: the same folder on every machine).</summary>
    internal void ShowAddressAs(string address)
    {
        if (_id is { } id && LibraryService.Find(id) is { } library)
        {
            _frame.Subtitle = $"{KindName(library.Kind)} · {address}";
        }
    }

    /// <summary>
    /// The rules of the inbox (MatPhoto's docs/INBOX-RULES.md) as the open library tells them: its <c>.thixphoto/inbox-rules.json</c>, MatPhoto's own; a library that
    /// is not open shows a note (its rules are read through the library).
    /// </summary>
    private async Task LoadInboxRulesAsync(Guid id)
    {
        if (LibraryService.Current?.Id != id)
        {
            _inboxRules.Show(null, T("Öffne die Bibliothek, um ihre Importregeln zu bearbeiten.", "Open the library to edit its import rules."));
            return;
        }

        try
        {
            var set = await ImportService.RulesAsync();
            if (_id == id)
            {
                _inboxRules.Show(set);
            }
        }
        catch (Exception ex) when (ex is BusinessException or LibraryClosedException)
        {
            _inboxRules.Show(null, ex.Message);
        }
    }

    /// <summary>
    /// "Abgelehnte Fotos" as the library has it: a folder library in its manifest (shown when the folder can be reached), MatPhoto's own read only ("in MatPhoto
    /// eingestellt"); hidden while it is not known here (a share not connected, a MatPhoto library that is not open).
    /// </summary>
    private async Task LoadRejectedTrashAsync(Guid id)
    {
        RejectedTrash? setting;
        try
        {
            setting = await LibraryService.RejectedTrashOfAsync(id);
        }
        catch (BusinessException)
        {
            setting = null;
        }

        if (_id != id || setting is null)
        {
            return;
        }

        _rejectedTrashLoaded = setting;
        _rejectedTrashValues = RejectedTrash.Choices.Contains(setting.Days) ? RejectedTrash.Choices : [.. RejectedTrash.Choices.Append(setting.Days).Order()];
        _rejectedTrash.ItemsSource = _rejectedTrashValues.Select(days => days == 0
            ? T("Behalten (nie automatisch in den Papierkorb)", "Keep (never into the trash automatically)")
            : days == 1 ? F("Nach {0} Tagen in den Papierkorb", "Into the trash after {0} day", days) : F("Nach {0} Tagen in den Papierkorb", "Into the trash after {0} days", days)).ToList();
        _rejectedTrash.SelectedIndex = Math.Max(0, _rejectedTrashValues.ToList().IndexOf(setting.Days));
        _rejectedTrash.IsEnabled = setting.CanChange;
        _rejectedTrashField.Hint = setting.IsSetInMatPhoto
            ? T("In MatPhoto eingestellt – MatPhoto legt abgelehnte Fotos selbst in den Papierkorb.", "Set in MatPhoto – MatPhoto moves rejected photos into the trash itself.")
            : setting.CanChange
                ? T("Gilt auf jedem Computer: Fotos, die du abgelehnt hast (X), kommen so viele Tage danach in den Papierkorb – von dort holst du sie zurück. Von Lightroom abgelehnte Fotos bleiben.",
                    "Applies on every computer: photos you rejected (X) go into the trash that many days later – you can get them back from there. Photos rejected in Lightroom stay.")
                : T("Die Bibliothek kann hier nur gelesen werden.", "The library is read only here.");
        _rejectedTrashField.IsVisible = true;
    }

    public static string IconOf(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => "network",
        LibraryKind.MatPhoto => "server",
        _ => "hard-drive",
    };

    public static string KindName(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => T("Netzwerkfreigabe", "Network share"),
        LibraryKind.MatPhoto => "MatPhoto",
        _ => T("Ordner", "Folder"),
    };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Library library) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ entfernen?", "Remove “{0}”?", library.Name),
        T("MatPhoto vergisst die Bibliothek auf diesem Computer (mit der Cloud auf allen). Die Fotos, Alben und XMP-Dateien bleiben, wo sie sind – du kannst sie jederzeit wieder als Bibliothek anlegen.",
            "MatPhoto forgets the library on this computer (with the cloud on all of them). The photos, albums and XMP files stay where they are – you can add them as a library again at any time."),
        T("Entfernen", "Remove"), isDestructive: true);

    public void Load(Guid? id)
    {
        _id = id;
        _token = null;
        _accountName = "";
        _signingIn?.Cancel();
        _fields.Clear();
        _frame.Message.Hide();
        var library = id is { } known ? LibraryService.Find(known) : null;
        _frame.TitleText.Text = library is null ? T("Neue Bibliothek", "New library") : F("Bibliothek „{0}“", "Library “{0}”", library.Name);
        _frame.Subtitle = library is null ? "" : $"{KindName(library.Kind)} · {library.Address}";
        _name.Text = library?.Name ?? "";
        _kind.SelectedKey = library?.Kind switch { LibraryKind.NetworkShare => "share", LibraryKind.MatPhoto => "matphoto", _ => "folder" };
        _kind.IsEnabled = library is null;
        _folder.Text = library?.FolderPath ?? "";
        _share.Text = library?.ShareAddress ?? "";
        _userName.Text = library?.UserName ?? "";
        _password.Text = "";
        _password.Watermark = library?.HasSecret == true ? T("gespeichert – leer lassen, um es zu behalten", "saved – leave empty to keep it") : "";
        _serverUrl.Text = library?.ServerUrl ?? "";
        _accountName = library?.AccountName ?? "";
        _remoteLibraries = library is { Kind: LibraryKind.MatPhoto } ? [new MatPhotoLibraryDto(library.RemoteLibraryId, library.Name, 0, true, library.AlbumDateFormat)] : [];
        ShowRemoteLibraries(library?.RemoteLibraryId);
        _account.Text = _accountName.Length > 0 ? F("Angemeldet als {0}.", "Signed in as {0}.", _accountName) : "";
        _codeCard.IsVisible = false;
        _yearFolders.IsChecked = library?.UsesYearFolders ?? true;
        _dateFormat.SelectedIndex = Math.Max(0, Array.FindIndex(DateFormats, format => format.Format == (library?.AlbumDateFormat ?? "yyyy.MM.dd")));
        _rejectedTrashLoaded = null;
        _rejectedTrashField.IsVisible = false;
        RejectedTrashLoaded = library is null ? Task.CompletedTask : LoadRejectedTrashAsync(library.Id);
        _importTab.IsVisible = library is not null;
        InboxRulesLoaded = library is null ? Task.CompletedTask : LoadInboxRulesAsync(library.Id);
        _delete.IsVisible = library is not null;
        _save.IsEnabled = _delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        if (AccessPolicy.IsConfigurationLocked)
        {
            _frame.Message.Show(T("Von deiner Organisation festgelegt: Bibliotheken können nicht geändert werden (Richtlinie LockConfiguration).", "Set by your organization: libraries can’t be changed (policy LockConfiguration)."), InfoSeverity.Info);
        }

        _tabs.SelectedIndex = 0;
        ShowKind();
    }

    private LibraryKind Kind => _kind.SelectedKey switch { "share" => LibraryKind.NetworkShare, "matphoto" => LibraryKind.MatPhoto, _ => LibraryKind.Folder };

    private void ShowKind()
    {
        _folderPart.IsVisible = Kind == LibraryKind.Folder;
        _sharePart.IsVisible = Kind == LibraryKind.NetworkShare;
        _matPhotoPart.IsVisible = Kind == LibraryKind.MatPhoto;
        ShowOpenInMatPhoto();

        // a library of MatPhoto names its albums as MatPhoto does
        _albumsTab.IsVisible = Kind != LibraryKind.MatPhoto;
        if (Kind == LibraryKind.MatPhoto && !AccessPolicy.IsLibraryKindAllowed(LibraryKind.MatPhoto))
        {
            _frame.Message.Show(T("Von deiner Organisation festgelegt: Bibliotheken in MatPhoto sind ausgeschaltet (Richtlinie DisableMatPhoto).", "Set by your organization: libraries in MatPhoto are turned off (policy DisableMatPhoto)."), InfoSeverity.Warning);
        }
    }

    /// <summary>The page of the library in MatPhoto's web UI from the address typed and the library chosen (none chosen: the albums of the server).</summary>
    private string? MatPhotoWebUrl()
    {
        var remote = _remoteLibrary.SelectedIndex >= 0 && _remoteLibrary.SelectedIndex < _remoteLibraries.Count ? _remoteLibraries[_remoteLibrary.SelectedIndex] : null;
        return LibraryService.MatPhotoWebUrl(_serverUrl.Text ?? "", remote?.Id);
    }

    /// <summary>"In MatPhoto öffnen" shows once there is an address to open (an existing library has one).</summary>
    private void ShowOpenInMatPhoto() => _openInMatPhoto.IsVisible = Kind == LibraryKind.MatPhoto && MatPhotoWebUrl() is not null;

    private void ShowRemoteLibraries(string? chosenId)
    {
        _remoteLibrary.ItemsSource = _remoteLibraries.Select(library => library.PhotoCount > 0 ? F("{0} · {1} Fotos", library.PhotoCount == 1 ? "{0} · {1} photo" : "{0} · {1} photos", library.Name, Formats.Count(library.PhotoCount)) : library.Name).ToList();
        _remoteLibrary.SelectedIndex = _remoteLibraries.Count == 0 ? -1 : Math.Max(0, _remoteLibraries.ToList().FindIndex(library => library.Id == chosenId));
        _remoteLibrary.IsEnabled = _remoteLibraries.Count > 0;
    }

    private async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        _fields.Clear();
        _frame.Message.Hide();
        _signingIn = new CancellationTokenSource();
        _signIn.IsEnabled = false;
        var serverUrl = (_serverUrl.Text ?? "").Trim();
        try
        {
            var start = await LibraryService.StartMatPhotoSignInAsync(serverUrl, _signingIn.Token);
            _code.Text = start.UserCode;
            _codeCard.IsVisible = true;
            Ui.OpenExternal(start.VerificationUrl);
            var token = await LibraryService.WaitForMatPhotoSignInAsync(serverUrl, start, _signingIn.Token);
            _token = token.Token;
            _accountName = token.AccountName;
            _account.Text = F("Angemeldet als {0}.", "Signed in as {0}.", _accountName);
            _remoteLibraries = await LibraryService.ListMatPhotoLibrariesAsync(serverUrl, token.Token, _signingIn.Token);
            ShowRemoteLibraries(null);
            if (string.IsNullOrWhiteSpace(_name.Text) && _remoteLibraries.Count > 0)
            {
                _name.Text = _remoteLibraries[0].Name;
            }

            _frame.Message.Show(_remoteLibraries.Count == 0
                ? T("Angemeldet – aber dein Konto hat in MatPhoto keine Bibliothek.", "Signed in – but your account has no library in MatPhoto.")
                : T("Angemeldet. Wähle die Bibliothek und speichere.", "Signed in. Choose the library and save."), InfoSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            _frame.Message.Show(T("Die Anmeldung wurde abgebrochen.", "The sign-in was canceled."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _codeCard.IsVisible = false;
            _signIn.IsEnabled = true;
            _signingIn.Dispose();
            _signingIn = null;
        }
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        var remote = _remoteLibrary.SelectedIndex >= 0 && _remoteLibrary.SelectedIndex < _remoteLibraries.Count ? _remoteLibraries[_remoteLibrary.SelectedIndex] : null;
        var input = new LibraryInput
        {
            Id = _id,
            Name = (_name.Text ?? "").Trim(),
            Kind = Kind,
            FolderPath = (_folder.Text ?? "").Trim(),
            ShareAddress = (_share.Text ?? "").Trim(),
            UserName = (_userName.Text ?? "").Trim(),
            Password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text,
            ServerUrl = (_serverUrl.Text ?? "").Trim(),
            RemoteLibraryId = remote?.Id ?? "",
            AccountName = _accountName,
            Token = _token,
            UsesYearFolders = _yearFolders.IsChecked == true,
            AlbumDateFormat = Kind == LibraryKind.MatPhoto && remote is not null ? remote.AlbumDateFormat : DateFormats[Math.Max(0, _dateFormat.SelectedIndex)].Format,
        };
        try
        {
            var library = LibraryService.Save(input);
            _password.Text = "";

            // "Abgelehnte Fotos" lives in the library itself (its manifest), not in the list of libraries
            var rejectedDays = _rejectedTrash.SelectedIndex >= 0 && _rejectedTrash.SelectedIndex < _rejectedTrashValues.Count ? _rejectedTrashValues[_rejectedTrash.SelectedIndex] : 0;
            if (_rejectedTrashLoaded is { CanChange: true } loaded && _rejectedTrashField.IsVisible && rejectedDays != loaded.Days)
            {
                await LibraryService.SetRejectedTrashDaysAsync(library.Id, rejectedDays);
                _rejectedTrashLoaded = loaded with { Days = rejectedDays };
            }

            // the rules of the inbox live in the library too (its file, MatPhoto's own)
            if (_importTab.IsVisible && _inboxRules.IsChanged && LibraryService.Current?.Id == library.Id)
            {
                await ImportService.SaveRulesAsync(_inboxRules.Rules);
            }

            if (_id is null || LibraryService.Current?.Id == library.Id)
            {
                // through the window: the photo view of the library before goes
                if (Ui.MainOf(this) is { } window)
                {
                    await window.OpenLibraryAsync(library.Id);
                }
                else
                {
                    await LibraryService.OpenAsync(library.Id);
                }
            }

            Closed?.Invoke(library);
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
