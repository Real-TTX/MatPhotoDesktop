using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;
using MatPhoto.Pages;

namespace MatPhoto.UiTests;

/// <summary>
/// The pages that are no item of the menu: Importieren (the button of Alle Fotos, Ctrl/Cmd+I) and Papierkorb ("…" of Alle Fotos) with Alle Fotos as the item
/// of the menu and the link back to it – back finds Alle Fotos as it was –, the same pages opened from elsewhere (the tray, a notification) leading back to Alle
/// Fotos too; the presets as the tab Vorgaben of the settings with their forms going back there.
/// </summary>
public sealed class NavigationWindowTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });

    private static Button BackOf(Control page, string to) =>
        page.GetLogicalDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == $"Zurück zu {to}");

    [AvaloniaFact]
    public async Task Importieren_is_a_button_of_Alle_Fotos_and_back_finds_Alle_Fotos_as_it_was()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        var photos = window.PhotosPage;
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "Alle Fotos");

        // the primary button beside the title of Alle Fotos – not on the other views
        Assert.True(photos.ImportButton.IsEffectivelyVisible && photos.MoreButton.IsEffectivelyVisible);
        photos.Toolbar.SearchBox.Text = "Lissabon";
        await TestData.UntilAsync(() => photos.Grid.Photos.Count is > 0 and < 16, "the search");
        var found = photos.Grid.Photos.Count;
        Click(photos.ImportButton);
        var import = Assert.IsType<ImportPage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.AllKey, menu.Current);
        Assert.True(menu.ItemOf(PhotoSidebar.AllKey)!.IsCurrent);

        // the link back above the title: Alle Fotos with its search
        Click(BackOf(import, "Alle Fotos"));
        Assert.Same(photos, window.CurrentPage);
        Assert.Equal(("Lissabon", PhotoScope.All, PhotoSidebar.AllKey), (photos.Toolbar.SearchText, photos.Query.Scope, menu.Current));
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == found, "the photos of the search again");

        // Ctrl/Cmd+I from another view: Importieren under Alle Fotos; Esc leads to Alle Fotos
        window.ShowPhotos(PhotoScope.Favorites);
        Assert.False(photos.ImportButton.IsVisible || photos.MoreButton.IsVisible);
        Press(window, Key.I, Ui.CommandKey.Modifier);
        Assert.IsType<ImportPage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.AllKey, menu.Current);
        Press(window, Key.Escape);
        Assert.Same(photos, window.CurrentPage);
        Assert.Equal((PhotoScope.All, PhotoSidebar.AllKey), (photos.Query.Scope, menu.Current));
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "Alle Fotos again");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Papierkorb_and_Abgelehnt_are_in_the_menu_of_Alle_Fotos_and_lead_back_to_it()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;
        var photos = window.PhotosPage;
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "Alle Fotos");

        // "…": Abgelehnt and Papierkorb
        var entries = photos.MoreMenu().Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Abgelehnt", "Papierkorb"], entries.Select(entry => entry.Header as string));
        entries[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var trash = Assert.IsType<TrashPage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.AllKey, menu.Current);
        Click(BackOf(trash, "Alle Fotos"));
        Assert.Same(photos, window.CurrentPage);
        Assert.Equal((PhotoScope.All, PhotoSidebar.AllKey), (photos.Query.Scope, menu.Current));

        // opened from elsewhere (the tray, a notification): under Alle Fotos all the same, and back leads there
        window.ShowSettings();
        window.ShowTrash();
        Assert.IsType<TrashPage>(window.CurrentPage);
        Assert.Equal(PhotoSidebar.AllKey, menu.Current);
        window.GoBack();
        Assert.Same(photos, window.CurrentPage);
        Assert.Equal((PhotoScope.All, PhotoSidebar.AllKey), (photos.Query.Scope, menu.Current));

        // Abgelehnt: Esc leads to Alle Fotos as well
        window.ShowRejected();
        await TestData.UntilAsync(() => photos.Query.Scope == PhotoScope.Rejected && photos.Grid.Photos.Count == 1, "the rejected photo");
        Assert.Equal(PhotoSidebar.AllKey, menu.Current);
        Press(window, Key.Escape);
        Assert.Equal((PhotoScope.All, PhotoSidebar.AllKey), (photos.Query.Scope, menu.Current));
        await TestData.UntilAsync(() => photos.Grid.Photos.Count == 16, "Alle Fotos again");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_presets_are_the_tab_Vorgaben_of_the_settings_and_their_forms_go_back_there()
    {
        await _data.OpenSamplesAsync();
        var window = await TestData.WindowAsync();
        var menu = window.Menu;

        window.ShowPresets(PresetsPage.ExportTab);
        var settings = Assert.IsType<SettingsPage>(window.CurrentPage);
        var tabs = settings.FindControl<TabControl>("Tabs")!;
        Assert.Equal("Vorgaben", ((TabItem)tabs.SelectedItem!).Header);
        Assert.Same(window.PresetsPage, ((TabItem)tabs.SelectedItem!).Content);
        Assert.Equal((PresetsPage.ExportTab, PhotoSidebar.SettingsKey), (window.PresetsPage.ShownTab, menu.Current));
        await TestData.SettleAsync(2);
        Assert.True(window.PresetsPage.DevelopTable.ItemCount > 0 && window.PresetsPage.ExportTable.ItemCount > 0);

        // a new develop preset: saved, back on the tab with the message there
        window.ShowDevelopPresetForm(null, null);
        var form = window.DevelopPresetForm;
        form.NameBox.Text = "Navigation";
        Click(form.SaveButton);
        Assert.Same(settings, window.CurrentPage);
        Assert.Same(window.PresetsPage, ((TabItem)tabs.SelectedItem!).Content);
        Assert.Equal(PhotoSidebar.SettingsKey, menu.Current);
        Assert.Contains(PresetService.ListDevelop(), preset => preset.Name == "Navigation");
        await TestData.SettleAsync(1);
        Assert.Contains(settings.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "„Navigation“ ist gespeichert." && text.IsEffectivelyVisible);

        // the settings' own tabs are still there
        window.ShowSettings(SettingsPage.GeneralTab);
        Assert.Equal("Allgemein", ((TabItem)tabs.SelectedItem!).Header);
        window.IsExiting = true;
        window.Close();
    }
}
