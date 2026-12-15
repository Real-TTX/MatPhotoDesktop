using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Pages;

/// <summary>What MatPhoto is, version and channel ("Version 1.0.0 · release", SETUP-07), build, system, where the data lives and the licences.</summary>
public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        BuildText.Text = AppInfo.BuildNumber > 0 ? $"#{AppInfo.BuildNumber}" : "–";
        ChannelText.Text = AppInfo.Channel switch { "release" => T("Release (stabil)", "Release (stable)"), "nightly" => T("Nightly (Vorschau)", "Nightly (preview)"), _ => T("Lokaler Build", "Local build") };
        SystemText.Text = $"{RuntimeInformation.OSDescription} ({UpdateService.PlatformKey}), .NET {Environment.Version}";
        DataText.Text = AppPaths.DataDirectory;
        VideoText.Text = Core.Video.VideoLicenses.InUse();
        VideoLicenseText.Text = Core.Video.VideoLicenses.Notice;
        AttachedToVisualTree += (_, _) =>
        {
            PageMessage.Hide();
            RefreshUpdate();
        };
        UpdateCoordinator.Checked += (_, _) => Ui.Post(RefreshUpdate);
    }

    /// <summary>Says under the title what the window did meanwhile (an album dragged in the menu went elsewhere, or why not).</summary>
    internal void ShowMessage(string message, InfoSeverity severity)
    {
        PageMessage.Show(message, severity);
        PageMessage.BringIntoView();
    }

    /// <summary>What the last update check found; the button leads to Einstellungen › Updates (install or check there).</summary>
    private void RefreshUpdate()
    {
        var result = UpdateService.LastResult;
        var available = result is { IsUpdateAvailable: true, Manifest: not null };
        UpdateTitle.Text = available ? F("Version {0} ist verfügbar", "Version {0} is available", result!.Manifest!.Version) : AppInfo.IsLocalBuild ? T("Lokaler Build", "Local build") : "Updates";
        UpdateText.Text = available
            ? T("Installieren dauert nur einen Moment, deine Bibliotheken, Fotos und Vorgaben bleiben erhalten.", "Installing only takes a moment; your libraries, photos and presets are kept.")
            : AppInfo.IsLocalBuild
                ? MatVersion.LocalNote(AppInfo.Channel)
                : result is null
                    ? T("Noch nicht geprüft.", "Not checked yet.")
                    : F("{0} Zuletzt geprüft: {1}.", "{0} Last checked: {1}.", result.Message, UpdateService.LastCheck is { } last ? Controls.Formats.When(last) : "–");
        UpdateLabel.Text = available ? T("Update installieren …", "Install update …") : T("Nach Updates suchen …", "Check for updates …");
        if (available)
        {
            UpdateButton.Themed("MatButton.Primary");
        }
        else
        {
            UpdateButton.ClearValue(ThemeProperty);
        }

        UpdateIcon.Use(MatIcon.ForegroundProperty, available ? "Mat.AccentText" : "Mat.TextMuted");
    }

    private void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowSettings(SettingsPage.UpdatesTab);
        }
    }

    private void OnGitHubClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal($"https://github.com/{AppInfo.Repository}");

    /// <summary>The release of the video natives: the libraries, their build script and the sources they were built from.</summary>
    private void OnVideoSourceClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(Core.Video.VideoLicenses.ReleaseUrl);

    /// <summary>Shows (or hides) the licence texts shipped inside the program, one at a time.</summary>
    private void OnLicensesClick(object? sender, RoutedEventArgs e)
    {
        if (LicenseChoice.ItemCount == 0)
        {
            _licenses = Core.Video.VideoLicenses.Texts();
            LicenseChoice.ItemsSource = _licenses.Select(license => license.Name).ToList();
            LicenseChoice.SelectedIndex = 0;
        }

        LicensePanel.IsVisible = !LicensePanel.IsVisible;
    }

    private IReadOnlyList<(string Name, string Text)> _licenses = [];

    private void OnLicenseChosen(object? sender, SelectionChangedEventArgs e) =>
        LicenseText.Text = LicenseChoice.SelectedIndex >= 0 && LicenseChoice.SelectedIndex < _licenses.Count ? _licenses[LicenseChoice.SelectedIndex].Text : "";

    /// <summary>The names of the licence texts (tests).</summary>
    internal IReadOnlyList<string> LicenseNames => [.. Core.Video.VideoLicenses.Texts().Select(license => license.Name)];

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.GoBack();
        }
    }
}
