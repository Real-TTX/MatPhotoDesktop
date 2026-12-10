using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Models;
using ThixPhoto.Core.Sources;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The libraries of this computer (with the cloud: of every computer): a folder here, a share of the NAS that several computers open at the same time, or a library
/// of MatPhoto. One is open; Öffnen switches.
/// </summary>
public sealed class LibrariesPage : UserControl
{
    private readonly PageFrame _frame = new("Bibliotheken", "Wo deine Fotos liegen. Jeder Computer mit derselben Verbindung sieht dieselbe Bibliothek – mit Alben, Bewertungen und Entwicklungen.");
    private readonly EntryList<LibrarySummary> _list;
    private readonly Button _open = Ui.Button("folder-open", "Öffnen", "MatButton.Primary");
    private readonly Button _openInMatPhoto = Ui.Button("external", "In MatPhoto öffnen");
    private readonly Button _add = Ui.Button("plus", "Neue Bibliothek");
    private readonly Button _edit = Ui.Button("edit", "Bearbeiten");
    private readonly Button _scan = Ui.Button("refresh", "Neu einlesen");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");

    public LibrariesPage()
    {
        _list = new EntryList<LibrarySummary>("Bibliotheken suchen", "Bibliotheken", LibraryService.Summaries,
            (summary, search) => EntryList<LibrarySummary>.Has(summary.Library.Name, search) || EntryList<LibrarySummary>.Has(summary.Library.Address, search), summary => summary.Library.Id);
        var kind = _list.Toolbar.AddChoice("Art", ["Alle Arten", "Ordner", "Netzwerkfreigabe", "MatPhoto"], 180);
        _list.Arrange = entries => (kind.SelectedIndex > 0 ? entries.Where(summary => (int)summary.Library.Kind == kind.SelectedIndex - 1) : entries)
            .OrderByDescending(summary => summary.IsCurrent).ThenBy(summary => summary.Library.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.Table
            .AddColumn("Bibliothek", "2*", Cell)
            .AddColumn("Ort", "3*", summary => DataTable<LibrarySummary>.TextCell(summary.Library.Address, "Mat.TextMuted"))
            .AddColumn("Fotos", "100", summary => DataTable<LibrarySummary>.TextCell(summary.PhotoCount >= 0 ? Formats.Count(summary.PhotoCount) : "–"), alignRight: true)
            .AddColumn("Zustand", "200", summary => State(summary));
        _list.Table.EmptyText = "Noch keine Bibliothek – lege eine an.";
        _list.Table.ItemActivated += async (_, summary) => await OpenAsync(summary.Library);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } summary)
            {
                await OpenAsync(summary.Library);
            }
        };
        ToolTip.SetTip(_openInMatPhoto, "Die Bibliothek im Browser in MatPhoto zeigen");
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
                ShowMessage(result.HasChanges ? $"Eingelesen: {result.Added} neu, {result.Changed} geändert, {result.Removed} entfernt." : "Eingelesen – nichts hat sich geändert.", InfoSeverity.Success);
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
                    ShowMessage($"„{summary.Library.Name}“ ist entfernt – die Fotos sind unberührt.", InfoSeverity.Success);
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
            await window.OpenLibraryAsync(library.Id);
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
        var line = new TextBlock { Text = LibraryForm.KindName(summary.Library.Kind) + (summary.IsCurrent ? " · geöffnet" : ""), FontSize = MatTokens.Type.FsXs }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(tile, Dock.Left), new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } } } };
    }

    private static Control State(LibrarySummary summary)
    {
        if (!summary.IsCurrent)
        {
            return DataTable<LibrarySummary>.TextCell("Nicht geöffnet", "Mat.TextMuted");
        }

        var status = LibraryService.Status;
        return status.State switch
        {
            LibraryState.Ready => new StatePill("Bereit", "check-circle", Tone.Success),
            LibraryState.Offline => new StatePill("Nicht erreichbar", "alert", Tone.Warning),
            LibraryState.Scanning => new StatePill("Liest ein …", "refresh", Tone.Accent),
            _ => new StatePill("Öffnet …", "refresh", Tone.Accent),
        };
    }
}

/// <summary>
/// Creates or edits a library in tabs: Allgemein (name and kind), Verbindung (the folder, the share with its account, or MatPhoto with the sign-in in the browser and the
/// choice of its library) and Alben (how new albums are named). Only the fields of the chosen kind show.
/// </summary>
public sealed class LibraryForm : UserControl
{
    private readonly PageFrame _frame = new("Neue Bibliothek");
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = "Allgemein" };
    private readonly TabItem _connectionTab = new() { Header = "Verbindung" };
    private readonly TabItem _albumsTab = new() { Header = "Alben" };
    private readonly TabItem _importTab = new() { Header = "Import" };
    private readonly InboxRulesEditor _inboxRules = new();
    private readonly TextBox _name = new();
    private readonly ChoiceCards _kind = new("Art", [
        new CardChoice("folder", "hard-drive", "Ordner", "Ein Ordner auf diesem Computer oder einem Laufwerk."),
        new CardChoice("share", "network", "Netzwerkfreigabe", "Eine Freigabe auf der NAS (SMB) – mehrere Computer öffnen sie zugleich."),
        new CardChoice("matphoto", "server", "MatPhoto", "Eine Bibliothek deines MatPhoto-Servers."),
    ]);
    private readonly StackPanel _folderPart = new();
    private readonly StackPanel _sharePart = new();
    private readonly StackPanel _matPhotoPart = new();
    private readonly TextBox _folder = new();
    private readonly TextBox _share = new() { Watermark = @"\\nas\fotos  oder  smb://nas/fotos" };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _serverUrl = new() { Watermark = "https://photo.example.com" };
    private readonly Button _signIn = Ui.Button("globe", "Im Browser anmelden", "MatButton.Primary");
    private readonly Button _openInMatPhoto = Ui.Button("external", "In MatPhoto öffnen");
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
    private readonly Button _save = Ui.Button("save", "Speichern", "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", "Zurück");
    private readonly Button _delete = Ui.Button("trash", "Entfernen", "MatButton.Danger");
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
        AutomationProperties.SetName(_folder, "Ordner");
        AutomationProperties.SetName(_share, "Freigabe");
        AutomationProperties.SetName(_userName, "Benutzername");
        AutomationProperties.SetName(_password, "Passwort");
        AutomationProperties.SetName(_serverUrl, "Adresse");
        AutomationProperties.SetName(_remoteLibrary, "Bibliothek in MatPhoto");
        AutomationProperties.SetName(_yearFolders, "Jahresordner");
        AutomationProperties.SetName(_dateFormat, "Datum im Albumnamen");
        AutomationProperties.SetName(_rejectedTrash, "Abgelehnte in den Papierkorb");
        _rejectedTrashField = _fields.Add("RejectedTrashDays", "Abgelehnte Fotos", _rejectedTrash, tab: _generalTab);
        _rejectedTrashField.IsVisible = false;
        _kind.SelectionChanged += (_, _) => ShowKind();

        var browse = Ui.Button("folder-open", "Durchsuchen …");
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, "Ordner der Bibliothek wählen", _folder.Text) is { } folder)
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
                _fields.Add(nameof(LibraryInput.Name), "Name", _name, "So heißt die Bibliothek in ThixPhoto, z. B. „Familienfotos“.", _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), "Art", _kind, tab: _generalTab),
                _rejectedTrashField,
            },
        };

        _folderPart.Children.Add(_fields.Add(nameof(LibraryInput.FolderPath), "Ordner", new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            "Der Ordner mit den Alben. ThixPhoto legt darin den Ordner .thixphoto an (Sammlungen, Änderungsprotokoll, Vorschaubilder).", _connectionTab));
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), "Freigabe", _share,
            "Die Freigabe auf der NAS. Jeder Computer mit derselben Freigabe sieht dieselbe Bibliothek; Bewertungen und Entwicklungen stehen in XMP-Dateien neben den Fotos.", _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), "Benutzername", _userName, "Leer: die Anmeldung von Windows bzw. macOS.", _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), "Passwort", _password, "Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", _connectionTab)));

        var codeHint = new TextBlock { Text = "Bestätige diesen Code im Browser. ThixPhoto verbindet sich, sobald du dort zugestimmt hast.", TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
        var cancelSignIn = Ui.Button("x", "Abbrechen");
        cancelSignIn.Click += (_, _) => _signingIn?.Cancel();
        _code.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        _code.FontFamily = (FontFamily?)Application.Current?.FindResource("Mat.Mono") ?? FontFamily.Default;
        _codeCard.Child = new StackPanel { Spacing = 8, Children = { Ui.Text("Dein Code", "MatText.Muted"), _code, codeHint, new ActionBar { Children = { cancelSignIn } } } };
        _codeCard.Themed("MatCard");
        _codeCard.Margin = new Thickness(0, 8, 0, 8);
        _signIn.Click += async (_, _) => await SignInAsync();
        ToolTip.SetTip(_openInMatPhoto, "Die Bibliothek im Browser in MatPhoto zeigen");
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
        _matPhotoPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), "Adresse von MatPhoto", _serverUrl, tab: _connectionTab));
        _matPhotoPart.Children.Add(new ActionBar { Margin = new Thickness(0, 4, 0, 4), Children = { _signIn, _openInMatPhoto } });
        _matPhotoPart.Children.Add(_codeCard);
        _matPhotoPart.Children.Add(_account);
        _matPhotoPart.Children.Add(_fields.Add(nameof(LibraryInput.RemoteLibraryId), "Bibliothek in MatPhoto", _remoteLibrary, tab: _connectionTab));
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matPhotoPart } };

        _albumsTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.SwitchRow("Jahresordner", "Neue Alben liegen in einem Ordner ihres Jahres: 2026/2026.06.01 Name.", _yearFolders),
                _fields.Add(nameof(LibraryInput.AlbumDateFormat), "Datum im Albumnamen", _dateFormat, "Wie neue Alben heißen. Bestehende Alben behalten ihren Namen.", _albumsTab),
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

    /// <summary>
    /// The rules of the inbox (MatPhoto's docs/INBOX-RULES.md) as the open library tells them: its <c>.thixphoto/inbox-rules.json</c>, MatPhoto's own; a library that
    /// is not open shows a note (its rules are read through the library).
    /// </summary>
    private async Task LoadInboxRulesAsync(Guid id)
    {
        if (LibraryService.Current?.Id != id)
        {
            _inboxRules.Show(null, "Öffne die Bibliothek, um die Regeln ihres Eingangs zu sehen und zu ändern.");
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
        _rejectedTrash.ItemsSource = _rejectedTrashValues.Select(days => days == 0 ? "Behalten (nie automatisch in den Papierkorb)" : $"Nach {days} Tagen in den Papierkorb").ToList();
        _rejectedTrash.SelectedIndex = Math.Max(0, _rejectedTrashValues.ToList().IndexOf(setting.Days));
        _rejectedTrash.IsEnabled = setting.CanChange;
        _rejectedTrashField.Hint = setting.IsSetInMatPhoto
            ? "In MatPhoto eingestellt – MatPhoto legt abgelehnte Fotos selbst in den Papierkorb."
            : setting.CanChange
                ? "Gilt auf jedem Computer: Fotos, die du abgelehnt hast (X), kommen so viele Tage danach in den Papierkorb – von dort holst du sie zurück. Von Lightroom abgelehnte Fotos bleiben."
                : "Die Bibliothek kann hier nur gelesen werden.";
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
        LibraryKind.NetworkShare => "Netzwerkfreigabe",
        LibraryKind.MatPhoto => "MatPhoto",
        _ => "Ordner",
    };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Library library) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), $"„{library.Name}“ entfernen?",
        "ThixPhoto vergisst die Bibliothek auf diesem Computer (mit der Cloud auf allen). Die Fotos, Alben und XMP-Dateien bleiben, wo sie sind – du kannst sie jederzeit wieder als Bibliothek anlegen.",
        "Entfernen", isDestructive: true);

    public void Load(Guid? id)
    {
        _id = id;
        _token = null;
        _accountName = "";
        _signingIn?.Cancel();
        _fields.Clear();
        _frame.Message.Hide();
        var library = id is { } known ? LibraryService.Find(known) : null;
        _frame.TitleText.Text = library is null ? "Neue Bibliothek" : $"Bibliothek „{library.Name}“";
        _frame.Subtitle = library is null ? "" : $"{KindName(library.Kind)} · {library.Address}";
        _name.Text = library?.Name ?? "";
        _kind.SelectedKey = library?.Kind switch { LibraryKind.NetworkShare => "share", LibraryKind.MatPhoto => "matphoto", _ => "folder" };
        _kind.IsEnabled = library is null;
        _folder.Text = library?.FolderPath ?? "";
        _share.Text = library?.ShareAddress ?? "";
        _userName.Text = library?.UserName ?? "";
        _password.Text = "";
        _password.Watermark = library?.HasSecret == true ? "gespeichert – leer lassen, um es zu behalten" : "";
        _serverUrl.Text = library?.ServerUrl ?? "";
        _accountName = library?.AccountName ?? "";
        _remoteLibraries = library is { Kind: LibraryKind.MatPhoto } ? [new MatPhotoLibraryDto(library.RemoteLibraryId, library.Name, 0, true, library.AlbumDateFormat)] : [];
        ShowRemoteLibraries(library?.RemoteLibraryId);
        _account.Text = _accountName.Length > 0 ? $"Angemeldet als {_accountName}." : "";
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
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken können nicht geändert werden (Richtlinie LockConfiguration).", InfoSeverity.Info);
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
            _frame.Message.Show("Von deiner Organisation festgelegt: Bibliotheken in MatPhoto sind ausgeschaltet (Richtlinie DisableMatPhoto).", InfoSeverity.Warning);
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
        _remoteLibrary.ItemsSource = _remoteLibraries.Select(library => library.PhotoCount > 0 ? $"{library.Name} · {Formats.Count(library.PhotoCount)} Fotos" : library.Name).ToList();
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
            _account.Text = $"Angemeldet als {_accountName}.";
            _remoteLibraries = await LibraryService.ListMatPhotoLibrariesAsync(serverUrl, token.Token, _signingIn.Token);
            ShowRemoteLibraries(null);
            if (string.IsNullOrWhiteSpace(_name.Text) && _remoteLibraries.Count > 0)
            {
                _name.Text = _remoteLibraries[0].Name;
            }

            _frame.Message.Show(_remoteLibraries.Count == 0 ? "Angemeldet – aber dein Konto hat in MatPhoto keine Bibliothek." : "Angemeldet. Wähle die Bibliothek und speichere.", InfoSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            _frame.Message.Show("Die Anmeldung wurde abgebrochen.", InfoSeverity.Info);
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
