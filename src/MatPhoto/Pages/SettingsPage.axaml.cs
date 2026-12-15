using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Faces;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The settings of this computer in tabs. Every change goes through the business layer (SettingsService, AutostartService,
/// CloudSyncService, UpdateService), which checks values and policies; an error is shown at its field or above the
/// tabs. A configuration locked by the organisation (<see cref="AccessPolicy.IsConfigurationLocked"/>) is shown read-only.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string LibraryTab = "library";
    public const string ImportTab = "import";
    public const string AiTab = "ai";
    public const string PeopleTab = "people";
    public const string CloudTab = "cloud";
    public const string UpdatesTab = "updates";
    public const string AdvancedTab = "advanced";

    private bool _isLoading;
    private bool _isAiEdited;
    private UpdateManifest? _availableUpdate;
    private CancellationTokenSource? _browserSignIn;
    private string? _browserAddress;

    public SettingsPage()
    {
        InitializeComponent();
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        ScanOnStartSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ScanOnStart = ScanOnStartSwitch.IsChecked == true }));
        WatchIntervalBox.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { WatchIntervalSeconds = Whole(WatchIntervalBox) }));
        ShareThumbnailsSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShareThumbnails = ShareThumbnailsSwitch.IsChecked == true }));
        ThumbnailSizeSlider.ValueChanged += (_, _) => Apply(() => SettingsService.Remember(settings => settings with { ThumbnailSize = (int)Math.Round(ThumbnailSizeSlider.Value) }));
        ImportModeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ImportMode = (ImportMode)Math.Max(0, ImportModeChoice.SelectedIndex) }));
        SkipDuplicatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ImportSkipsDuplicates = SkipDuplicatesSwitch.IsChecked == true }));
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        WireAi();
        FacesSwitch.IsCheckedChanged += async (_, _) => await SwitchFacesAsync();
        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Ui.WhileShown(this, Subscribe, Unsubscribe, Load);
        Load();
    }

    /// <summary>A sign-in in the browser is waiting for its confirmation (the main window stays open meanwhile).</summary>
    public bool IsSigningInInBrowser => _browserSignIn is not null;

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        LibraryTab => LibraryTabItem,
        ImportTab => ImportTabItem,
        AiTab => AiTabItem,
        PeopleTab => PeopleTabItem,
        CloudTab => CloudTabItem,
        UpdatesTab => UpdatesTabItem,
        AdvancedTab => AdvancedTabItem,
        _ => GeneralTabItem,
    };

    private void Subscribe()
    {
        SettingsService.Changed += OnSettingsChanged;
        CloudSyncService.StatusChanged += OnCloudStatus;
        FaceService.Progressed += OnFacesProgressed;
    }

    private void Unsubscribe()
    {
        SettingsService.Changed -= OnSettingsChanged;
        CloudSyncService.StatusChanged -= OnCloudStatus;
        FaceService.Progressed -= OnFacesProgressed;
    }

    private void OnFacesProgressed(object? sender, EventArgs e) => Ui.Post(LoadFaces);

    /// <summary>The tab Personen: the switch, how far the recognition is in the open library.</summary>
    private void LoadFaces()
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            var status = FaceService.Status();
            FacesSwitch.IsChecked = status.IsEnabled;
            FacesSwitch.IsEnabled = !AccessPolicy.IsAiDisabled && !AccessPolicy.IsConfigurationLocked && !_isDownloadingFaces;
            FacesForgetButton.IsEnabled = FacesSwitch.IsEnabled && LibraryService.Current is not null;
            if (!_isDownloadingFaces)
            {
                FacesRow.Description = FaceService.ModelsThere
                    ? "Sieht sich die Fotos im Hintergrund an, neue gleich nach dem Import. Die Modelle sind auf diesem Computer."
                    : $"Sieht sich die Fotos im Hintergrund an, neue gleich nach dem Import. Beim ersten Einschalten lädt MatPhoto zwei Modelle (YuNet und SFace aus dem OpenCV Model Zoo, {FaceModels.DownloadMegabytes} MB).";
                FacesProgress.Value = status.Photos == 0 ? 0 : 100.0 * status.Looked / status.Photos;
            }

            FacesStatusRow.Description = LibraryService.Current is null
                ? "Keine Bibliothek geöffnet."
                : $"{Formats.Count(status.Looked)} von {Formats.Count(status.Photos)} Fotos angesehen · {Formats.Count(status.Faces)} Gesichter · {Formats.Count(status.People)} Personen, davon {Formats.Count(status.Named)} mit Namen";
            if (AccessPolicy.IsAiDisabled)
            {
                FacesMessage.Show("Die KI wurde von einem Administrator deaktiviert (Richtlinie DisableAi) – auch die Gesichtserkennung.", InfoSeverity.Info);
            }
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    private bool _isDownloadingFaces;

    private async Task SwitchFacesAsync()
    {
        if (_isLoading)
        {
            return;
        }

        var on = FacesSwitch.IsChecked == true;
        FacesMessage.Hide();
        _isDownloadingFaces = on && !FaceService.ModelsThere;
        FacesSwitch.IsEnabled = false;
        var progress = new Progress<WorkProgress>(step =>
        {
            FacesRow.Description = $"Lädt die Modelle … {step.Done / 1024} von {step.Total / 1024} MB";
            FacesProgress.Value = step.Total == 0 ? 0 : 100.0 * step.Done / step.Total;
        });
        try
        {
            await FaceService.SetEnabledAsync(on, progress);
            if (on)
            {
                FacesMessage.Show("Die Gesichtserkennung läuft. Die Personen findest du im Menü unter „Personen“.", InfoSeverity.Success);
            }
        }
        catch (BusinessException ex)
        {
            FacesMessage.Show(ex.Message, InfoSeverity.Error);
        }
        finally
        {
            _isDownloadingFaces = false;
            LoadFaces();
        }
    }

    private async void OnFacesForgetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Gefundene Gesichter vergessen?",
                "Die Erkennung wird ausgeschaltet, und dieser Computer vergisst die Gesichter und die Personen ohne Namen der geöffneten Bibliothek. Die Namen in den XMP-Dateien bleiben – sie erscheinen wieder.",
                "Vergessen", isDestructive: true))
        {
            return;
        }

        try
        {
            await FaceService.SetEnabledAsync(false, forget: true);
            FacesMessage.Show("Vergessen. Die Namen aus den XMP-Dateien sind wieder da.", InfoSeverity.Success);
        }
        catch (BusinessException ex)
        {
            FacesMessage.Show(ex.Message, InfoSeverity.Error);
        }

        LoadFaces();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Load);

    private void OnCloudStatus(object? sender, SyncStatus status) => Ui.Post(LoadCloud);

    /// <summary>Shows the stored settings (again after every change, also from the tray or the sidebar).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            if (locked)
            {
                PolicyNote.Show("Von deiner Organisation festgelegt: die Einstellungen sind gesperrt (Richtlinie LockConfiguration). Du kannst sie ansehen, aber nicht ändern.", InfoSeverity.Info);
            }
            else if (AccessPolicy.IsCloudDisabled || AccessPolicy.AreUpdatesDisabled || AccessPolicy.IsDeleteDisabled || AccessPolicy.IsMatPhotoDisabled || AccessPolicy.IsAiDisabled)
            {
                PolicyNote.Show("Von deiner Organisation festgelegt: was eine Richtlinie bestimmt, ist hier ausgeschaltet.", InfoSeverity.Info);
            }
            else
            {
                PolicyNote.Hide();
            }

            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            TraySwitch.IsEnabled = !locked;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            ScanOnStartSwitch.IsChecked = settings.ScanOnStart;
            WatchIntervalBox.Value = settings.WatchIntervalSeconds;
            ShareThumbnailsSwitch.IsChecked = settings.ShareThumbnails;
            ThumbnailSizeSlider.Value = settings.ThumbnailSize;
            ImportModeChoice.SelectedIndex = (int)settings.ImportMode;
            SkipDuplicatesSwitch.IsChecked = settings.ImportSkipsDuplicates;
            ExportFolderRow.Description = settings.ExportFolder.Length > 0 ? settings.ExportFolder : "Noch kein Export – der erste schlägt den Bilder-Ordner vor.";
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            foreach (var control in new Control[]
                     {
                         ThemeChoice, LanguageRow, ScanOnStartSwitch, WatchIntervalBox, ShareThumbnailsSwitch, ImportModeChoice, SkipDuplicatesSwitch, ResetButton,
                     })
            {
                control.IsEnabled = !locked;
            }

            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => "Release (Branch main)",
                "nightly" => "Nightly (Branch dev)",
                _ => "Lokaler Build – keine Updates",
            };
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Formats.When(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;

            DataFolderRow.Description = AppPaths.DataDirectory;
            if (!_isAiEdited)
            {
                LoadAi();
            }

            LoadCloud();
            LoadFaces();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadCloud()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        CloudLogin.IsVisible = !cloud.IsConnected;
        CloudConnected.IsVisible = cloud.IsConnected;
        CloudLogin.IsEnabled = !AccessPolicy.IsCloudDisabled;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show("Von deiner Organisation festgelegt: die Cloud-Synchronisierung ist ausgeschaltet (Richtlinie DisableCloud).", InfoSeverity.Warning);
        }
        else if (status.State == CloudState.SignedOut)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }

        if (!cloud.IsConnected)
        {
            if (string.IsNullOrEmpty(ServerUrlBox.Text))
            {
                ServerUrlBox.Text = cloud.ServerUrl;
            }

            if (string.IsNullOrEmpty(UserNameBox.Text))
            {
                UserNameBox.Text = cloud.UserName;
            }

            if (string.IsNullOrEmpty(DeviceNameBox.Text))
            {
                DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
            }

            return;
        }

        CloudServerText.Text = cloud.ServerUrl;
        CloudAccountText.Text = cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName;
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
        CloudLastSyncText.Text = status.LastSync is { } last ? Formats.When(last) : "–";
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    /// <summary>Says above the tabs what the window did meanwhile (an album dragged in the menu went elsewhere, or why not).</summary>
    internal void ShowMessage(string message, InfoSeverity severity)
    {
        PageMessage.Show(message, severity);
        PageMessage.BringIntoView();
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    private static int Whole(NumericUpDown box) => (int)Math.Round(box.Value ?? 0);

    // ---------------------------------------------------------------------------------------------------------------- Import und Export

    private async void OnPickExportFolderClick(object? sender, RoutedEventArgs e)
    {
        if (await Dialogs.FolderPicker.PickAsync(this, "Exportordner wählen", SettingsService.Get().ExportFolder) is { } folder)
        {
            Apply(() => SettingsService.Remember(settings => settings with { ExportFolder = folder }));
            Load();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- Erweitert

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Einstellungen zurücksetzen?",
                "Erscheinungsbild, Bibliothek, Import, Export und Updates gehen auf den Anfang. Bibliotheken, Vorgaben und die Cloud bleiben.",
                "Zurücksetzen", isDestructive: true))
        {
            return;
        }

        Apply(() =>
        {
            SettingsService.Update(current => new AppSettings
            {
                FirstStartDone = current.FirstStartDone,
                WindowWidth = current.WindowWidth,
                WindowHeight = current.WindowHeight,
                WindowX = current.WindowX,
                WindowY = current.WindowY,
                WindowMode = current.WindowMode,
            });
            PageMessage.Show("Die Einstellungen sind zurückgesetzt.", InfoSeverity.Success);
        });
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }

    // ---------------------------------------------------------------------------------------------------------------- KI

    private void WireAi()
    {
        void Edited()
        {
            if (!_isLoading)
            {
                _isAiEdited = true;
                ShowAiHints();
            }
        }

        AiEndpointBox.TextChanged += (_, _) => Edited();
        AiKeyBox.TextChanged += (_, _) => Edited();
        foreach (var model in new[] { AiVisionModelChoice, AiEmbeddingModelChoice })
        {
            model.PropertyChanged += (_, e) =>
            {
                if (e.Property == ComboBox.TextProperty || e.Property == SelectingItemsControl.SelectedItemProperty)
                {
                    Edited();
                }
            };
        }

        foreach (var choice in new[] { AiLanguageChoice, AiKeywordModeChoice })
        {
            choice.SelectionChanged += (_, _) => Edited();
        }

        foreach (var toggle in new ToggleButton[] { AiEnabledSwitch, AiWritesTitleBox, AiWritesDescriptionBox, AiWritesKeywordsBox, AiOnlyEmptySwitch, AiDescribeImportsSwitch })
        {
            toggle.IsCheckedChanged += (_, _) => Edited();
        }

        AiProviderChoice.SelectionChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            // a new service: its usual address, unless the person typed an own one
            var endpoint = (AiEndpointBox.Text ?? "").Trim().TrimEnd('/');
            if (endpoint.Length == 0 || Enum.GetValues<AiProvider>().Any(provider => AiSettings.DefaultEndpoint(provider) == endpoint))
            {
                AiEndpointBox.Text = AiSettings.DefaultEndpoint(SelectedProvider);
            }

            Edited();
        };
    }

    private AiProvider SelectedProvider => (AiProvider)Math.Max(0, AiProviderChoice.SelectedIndex);

    /// <summary>Shows the stored settings of the AI (not while the person is editing them).</summary>
    private void LoadAi()
    {
        var ai = AiService.Settings;
        var allowed = !AccessPolicy.IsAiDisabled && !AccessPolicy.IsConfigurationLocked;
        AiEnabledSwitch.IsChecked = ai.IsEnabled;
        AiProviderChoice.SelectedIndex = (int)ai.Provider;
        AiEndpointBox.Text = ai.Endpoint;
        AiKeyBox.Text = "";
        AiKeyBox.Watermark = ai.HasApiKey ? "gespeichert – leer lassen, um ihn zu behalten" : "";
        AiVisionModelChoice.Text = ai.VisionModel;
        AiEmbeddingModelChoice.Text = ai.EmbeddingModel;
        AiLanguageChoice.SelectedIndex = ai.Language == "en" ? 1 : 0;
        AiWritesTitleBox.IsChecked = ai.WritesTitle;
        AiWritesDescriptionBox.IsChecked = ai.WritesDescription;
        AiWritesKeywordsBox.IsChecked = ai.WritesKeywords;
        AiKeywordModeChoice.SelectedIndex = (int)ai.KeywordMode;
        AiOnlyEmptySwitch.IsChecked = ai.OnlyEmptyFields;
        AiDescribeImportsSwitch.IsChecked = ai.DescribesImports;
        foreach (var control in new Control[]
                 {
                     AiEnabledSwitch, AiServiceForm, AiLanguageChoice, AiWritesTitleBox, AiWritesDescriptionBox, AiWritesKeywordsBox, AiKeywordModeChoice,
                     AiOnlyEmptySwitch, AiDescribeImportsSwitch, AiSaveButton,
                 })
        {
            control.IsEnabled = allowed;
        }

        if (AccessPolicy.IsAiDisabled)
        {
            AiMessage.Show("Von deiner Organisation festgelegt: die KI ist ausgeschaltet (Richtlinie DisableAi).", InfoSeverity.Warning);
        }

        ShowAiHints();
    }

    /// <summary>The key only for another service; the note when photos would leave this computer.</summary>
    private void ShowAiHints()
    {
        AiKeyField.IsVisible = SelectedProvider == AiProvider.OpenAiCompatible;
        if (AiService.LeavesComputer(AiEndpointBox.Text ?? ""))
        {
            AiPrivacyNote.Show("Die Fotos gehen an diesen Dienst (verkleinert auf 1024 Pixel) – liegt er im Internet, verlassen sie deinen Computer.", InfoSeverity.Warning);
        }
        else
        {
            AiPrivacyNote.Hide();
        }
    }

    private AiSettings AiFromForm() => AiService.Settings with
    {
        IsEnabled = AiEnabledSwitch.IsChecked == true,
        Provider = SelectedProvider,
        Endpoint = AiEndpointBox.Text ?? "",
        VisionModel = ModelOf(AiVisionModelChoice),
        EmbeddingModel = ModelOf(AiEmbeddingModelChoice),
        Language = AiLanguageChoice.SelectedIndex == 1 ? "en" : "de",
        WritesTitle = AiWritesTitleBox.IsChecked == true,
        WritesDescription = AiWritesDescriptionBox.IsChecked == true,
        WritesKeywords = AiWritesKeywordsBox.IsChecked == true,
        KeywordMode = (AiKeywordMode)Math.Max(0, AiKeywordModeChoice.SelectedIndex),
        OnlyEmptyFields = AiOnlyEmptySwitch.IsChecked == true,
        DescribesImports = AiDescribeImportsSwitch.IsChecked == true,
    };

    private static string ModelOf(ComboBox choice) => (choice.Text is { Length: > 0 } typed ? typed : choice.SelectedItem as string ?? "").Trim();

    /// <summary>The key typed in (null: keep the saved one; empty: remove it – a local service needs none).</summary>
    private string? TypedKey(AiProvider provider) => provider == AiProvider.OpenAiCompatible
        ? AiKeyBox.Text is { Length: > 0 } typed ? typed : null
        : AiService.Settings.HasApiKey ? "" : null;

    private void ShowAiError(BusinessException exception)
    {
        if (!FormErrors.ShowError(this, exception.Field, exception.Message))
        {
            AiMessage.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void OnAiSaveClick(object? sender, RoutedEventArgs e)
    {
        FormErrors.ShowError(this, null, "");
        AiMessage.Hide();
        try
        {
            var form = AiFromForm();
            var saved = AiService.Save(form, TypedKey(form.Provider));
            _isAiEdited = false;
            LoadAi();
            AiMessage.Show(saved.IsEnabled
                ? "Gespeichert. Wähle Fotos und „Mit KI beschreiben“ – oder suche mit „Nach Bedeutung“."
                : "Gespeichert. Die KI ist aus.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowAiError(exception);
        }
    }

    /// <summary>Asks the service for its models: they become the choices of both model fields, empty fields get a suggestion.</summary>
    private async void OnAiCheckClick(object? sender, RoutedEventArgs e)
    {
        FormErrors.ShowError(this, null, "");
        AiMessage.Hide();
        AiCheckButton.IsEnabled = false;
        try
        {
            var form = AiFromForm();
            var check = await AiService.CheckAsync(form, form.Provider == AiProvider.OpenAiCompatible ? TypedKey(form.Provider) : null);
            var vision = form.VisionModel.Length > 0 ? form.VisionModel : AiService.SuggestVisionModel(check.Models);
            var embedding = form.EmbeddingModel.Length > 0 ? form.EmbeddingModel : AiService.SuggestEmbeddingModel(check.Models);
            AiVisionModelChoice.ItemsSource = check.Models;
            AiEmbeddingModelChoice.ItemsSource = check.Models;
            AiVisionModelChoice.Text = vision;
            AiEmbeddingModelChoice.Text = embedding;
            _isAiEdited = true;
            if (check.Models.Count == 0)
            {
                AiMessage.Show("Der Dienst antwortet, hat aber noch keine Modelle. In Ollama zum Beispiel: ollama pull gemma3 und ollama pull embeddinggemma.", InfoSeverity.Warning);
                return;
            }

            var missing = new List<string>();
            if (vision.Length > 0 && !AiService.Offers(check.Models, vision))
            {
                missing.Add($"das Bildmodell „{vision}“");
            }

            if (embedding.Length > 0 && !AiService.Offers(check.Models, embedding))
            {
                missing.Add($"das Textmodell „{embedding}“");
            }

            var list = string.Join(", ", check.Models.Take(8)) + (check.Models.Count > 8 ? " …" : "");
            AiMessage.Show(missing.Count == 0
                ? $"Verbunden – der Dienst hat {check.Models.Count} {(check.Models.Count == 1 ? "Modell" : "Modelle")}: {list}. Speichern nicht vergessen."
                : $"Verbunden, aber {string.Join(" und ", missing)} fehlt dort. Der Dienst hat: {list}.", missing.Count == 0 ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (BusinessException exception)
        {
            ShowAiError(exception);
        }
        finally
        {
            AiCheckButton.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- Cloud

    /// <summary>The first way: MatCloud shows a code, the browser opens, the person confirms it there; MatPhoto waits (Abbrechen ends it).</summary>
    private async void OnBrowserConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_browserSignIn is not null)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _browserSignIn = new CancellationTokenSource();
        ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = false;
        try
        {
            if (await CloudSyncService.ConnectInBrowserAsync(ServerUrlBox.Text ?? "", DeviceNameBox.Text ?? "", start => Ui.Post(() => ShowBrowserCode(start)),
                    Ui.OpenExternal, _browserSignIn.Token))
            {
                CloudMessage.Show("Verbunden. Deine Bibliotheken und Vorgaben werden jetzt mit der MatCloud abgeglichen.", InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _browserSignIn.Dispose();
            _browserSignIn = null;
            ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = true;
            ShowSignInWay(password: false);
            LoadCloud();
        }
    }

    /// <summary>The code of a started sign-in in the browser, big, with the hint to confirm it there.</summary>
    internal void ShowBrowserCode(DeviceLinkStart start)
    {
        _browserAddress = start.VerificationUrl;
        BrowserCodeText.Text = start.Code;
        BrowserSignIn.IsVisible = PasswordSignIn.IsVisible = false;
        BrowserCode.IsVisible = true;
        FocusAfterLayout(CancelLinkButton);
    }

    /// <summary>The way to sign in: in the browser (first) or with user name and password (second).</summary>
    internal void ShowSignInWay(bool password)
    {
        BrowserCode.IsVisible = false;
        BrowserSignIn.IsVisible = !password;
        PasswordSignIn.IsVisible = password;
    }

    private void OnShowPasswordSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: true);
        FocusAfterLayout(string.IsNullOrEmpty(UserNameBox.Text) ? UserNameBox : PasswordBox);
    }

    private void OnShowBrowserSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: false);
        FocusAfterLayout(BrowserConnectButton);
    }

    /// <summary>A control that has just become visible takes the focus once it is laid out (before that it cannot).</summary>
    private static void FocusAfterLayout(Control control) =>
        Dispatcher.UIThread.Post(() => control.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);

    private void OnOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_browserAddress is not null)
        {
            Ui.OpenExternal(_browserAddress);
        }
    }

    private void OnCancelLinkClick(object? sender, RoutedEventArgs e) => _browserSignIn?.Cancel();

    /// <summary>The second way: user name and password of a local account of MatCloud.</summary>
    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        CloudMessage.Hide();
        try
        {
            FormErrors.ShowError(this, null, "");
            await CloudSyncService.ConnectAsync(ServerUrlBox.Text ?? "", UserNameBox.Text ?? "", PasswordBox.Text ?? "", DeviceNameBox.Text ?? "");
            PasswordBox.Text = "";
            CloudMessage.Show("Verbunden. Deine Bibliotheken und Vorgaben werden jetzt mit der MatCloud abgeglichen.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            LoadCloud();
        }
    }

    private void OnSyncNowClick(object? sender, RoutedEventArgs e) => CloudSyncService.Kick();

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(SettingsService.Get().Cloud.ServerUrl);

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Von der Cloud abmelden?",
                "Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Bibliotheken und Vorgaben auf diesem Computer bleiben erhalten.",
                "Abmelden", isDestructive: true))
        {
            return;
        }

        await CloudSyncService.DisconnectAsync();
        CloudMessage.Show("Abgemeldet.", InfoSeverity.Info);
        LoadCloud();
    }

    // ---------------------------------------------------------------------------------------------------------------- Updates

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Formats.When(last) : "–";
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result.IsUpdateAvailable;
        UpdateMessage.Show(result.Message, result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value));
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException)
        {
            UpdateMessage.Show($"Das Update ist fehlgeschlagen: {exception.Message}", InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));
}
