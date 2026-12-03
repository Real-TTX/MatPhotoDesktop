using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The photo view (viewer and editor in one, like Luminar's and Fotos'): the photo as large as the window allows – zoomed with the wheel, a double click or Z,
/// moved by dragging –, a slim bar above it with turning, mirroring and cropping on the photo, comparing before | after and whether the development is saved, a
/// slim bar below with the marks and the zoom, the filmstrip of the view (it can go), and the panel "Bearbeiten" at the right (it can go too: then it is a viewer)
/// with the tools in groups, the looks and the AI assistant. Every change shows at once and is written to the XMP file beside the photo a moment later
/// (non-destructive: the original stays as it is; Exportieren and "Kopie speichern" make developed pictures). Keys: ← → photos, \ before while held, Y compare,
/// Z zoom, + − zoom, R crop, E panel, F photo only, Ctrl/Cmd+Z/Y undo/redo, Ctrl/Cmd+[ ] turn, 0–5, P, X, U, 6–9 marks, Esc back (or out of cropping).
/// </summary>
public sealed class DevelopPage : UserControl
{
    private static readonly (string Text, double? Ratio)[] Ratios =
    [
        ("Frei", null),
        ("Original", 0),
        ("1 : 1", 1),
        ("4 : 3", 4.0 / 3),
        ("3 : 2", 3.0 / 2),
        ("16 : 9", 16.0 / 9),
        ("5 : 4", 5.0 / 4),
    ];

    /// <summary>Whether the panel "Bearbeiten" and the filmstrip show (for the whole session).</summary>
    private static bool _isPanelOpen = true;

    private static bool _isFilmstripOpen = true;

    private readonly PhotoStage _stage = new();
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _detail = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly RatingStars _rating = new(16);
    private readonly FlagButtons _flag = new();
    private readonly LabelPicker _label = new();
    private readonly ListBox _filmstrip = new() { Height = 78 };
    private readonly Border _filmstripHost = new() { Margin = new Thickness(12, 0, 12, 10) };
    private readonly HistogramView _histogram = new() { Height = 76 };
    private readonly DevelopPanel _panel = new(withGeometry: true);
    private readonly LookGallery _looks = new();
    private readonly TabControl _tabs = new() { Padding = new Thickness(0, 8, 0, 0) };
    private readonly TabItem _editTab = new() { Header = "Bearbeiten" };
    private readonly TabItem _looksTab = new() { Header = "Looks" };
    private readonly TabItem _assistantTab = new() { Header = "Assistent" };
    private readonly ToggleButton _compare = IconToggle("columns", "Vergleichen (Y): vorher | nachher");
    private readonly ToggleButton _panelToggle = new() { Content = new IconLabel { Icon = "sliders", Text = "Bearbeiten" } };
    private readonly ToggleButton _filmstripToggle = IconToggle("more-horizontal", "Filmstreifen zeigen oder ausblenden");
    private readonly Button _crop = IconButton("crop", "Zuschneiden und ausrichten am Foto (R)");
    private readonly Button _zoomText = new() { MinWidth = 86 };
    private readonly Border _saveChip = new() { Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _saveIcon = new() { Size = 14 };
    private readonly TextBlock _saveText = new() { FontSize = MatTokens.Type.FsSm };
    private readonly Border _side = new() { Width = 340, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly InfoBar _message = new();
    private readonly Border _cropBar = new() { IsVisible = false, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 6, 12, 6) };
    private readonly DockPanel _bottom = new() { Margin = new Thickness(14, 6, 12, 6) };
    private readonly ComboBox _ratio = new() { MinWidth = 110 };
    private readonly Slider _angle = new() { Minimum = -45, Maximum = 45, Width = 180, SmallChange = 0.1, LargeChange = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _angleValue = new() { MinWidth = 44, VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
    private readonly TextBox _wish = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76, Watermark = "Was soll sich ändern? Zum Beispiel: wärmer und etwas dramatischer" };
    private readonly Button _ask = Ui.Button("sparkles", "Anwenden", "MatButton.Primary");
    private readonly Button _stopAsking = Ui.Button("x", "Abbrechen");
    private readonly StackPanel _thinking = new() { Orientation = Orientation.Horizontal, Spacing = 10, IsVisible = false };
    private readonly InfoBar _assistantMessage = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _fullTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Stopwatch _sinceChange = Stopwatch.StartNew();
    private readonly List<DevelopSettings> _history = [];
    private IReadOnlyList<PhotoRecord> _photos = [];
    private PhotoRecord? _photo;
    private DevelopSettings _settings = DevelopSettings.Default;
    private DevelopSettings _saved = DevelopSettings.Default;
    private DevelopSettings _beforeCrop = DevelopSettings.Default;
    private DevelopSettings _lookBase = DevelopSettings.Default;
    private LookChoice? _look;
    private string _beforeStamp = "-";
    private string _fullStamp = "";
    private int _historyIndex = -1;
    private bool _canMerge;
    private bool _isRendering;
    private bool _renderPending;
    private bool _isSelecting;
    private bool _isSaving;
    private bool _looksStale = true;
    private bool _isHoldingBefore;
    private string? _saveError;
    private int _showVersion;
    private CancellationTokenSource? _asking;

    public DevelopPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _status.Themed("MatText.Muted");
        _detail.Themed("MatText.Muted");
        AutomationProperties.SetName(_stage, "Foto");
        AutomationProperties.SetName(_filmstrip, "Filmstreifen");
        AutomationProperties.SetName(_panelToggle, "Bearbeiten");
        ToolTip.SetTip(_panelToggle, "Werkzeuge, Looks und Assistent zeigen oder ausblenden (E) – ausgeblendet ist es ein reiner Betrachter");

        Content = BuildLayout();
        Focusable = true;

        _panel.Changed += (_, settings) => OnChanged(settings);
        _panel.CropRequested += (_, _) => StartCrop();
        _looks.Chosen += (_, choice) => PutOnLook(choice);
        _looks.StrengthChanged += (_, strength) => StrengthOfLook(strength);
        _compare.IsCheckedChanged += (_, _) =>
        {
            _stage.IsComparing = _compare.IsChecked == true;
            _ = RenderAsync();
        };
        _panelToggle.IsChecked = _isPanelOpen;
        _panelToggle.IsCheckedChanged += (_, _) => ShowPanels(_panelToggle.IsChecked == true, _isFilmstripOpen);
        _filmstripToggle.IsChecked = _isFilmstripOpen;
        _filmstripToggle.IsCheckedChanged += (_, _) => ShowPanels(_isPanelOpen, _filmstripToggle.IsChecked == true);
        _tabs.SelectionChanged += (_, _) =>
        {
            if (_tabs.SelectedItem == _looksTab && _looksStale)
            {
                _ = ShowLooksAsync();
            }
        };
        _stage.ZoomChanged += (_, _) => OnZoomChanged();
        _rating.Changed += (_, rating) => _ = MarkAsync(ids => CatalogService.SetRatingAsync(ids, rating));
        _flag.Changed += (_, flag) => _ = MarkAsync(ids => CatalogService.SetFlagAsync(ids, flag));
        _label.Changed += (_, label) => _ = MarkAsync(ids => CatalogService.SetLabelAsync(ids, label));
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await FlushAsync();
        };
        _fullTimer.Tick += (_, _) =>
        {
            _fullTimer.Stop();
            _ = RenderFullAsync();
        };
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DetachedFromVisualTree += async (_, _) => await FlushAsync();
        ShowPanels(_isPanelOpen, _isFilmstripOpen);
        ShowSaveState();
    }

    public PhotoRecord? Photo => _photo;

    public DevelopSettings Settings => _settings;

    /// <summary>The crop frame is on the photo (Esc leaves it instead of the view).</summary>
    public bool IsCropping => _stage.IsCropping;

    internal DevelopPanel Panel => _panel;

    internal LookGallery Looks => _looks;

    internal PhotoStage Stage => _stage;

    internal ListBox Filmstrip => _filmstrip;

    internal TabControl Tabs => _tabs;

    internal TabItem LooksTab => _looksTab;

    internal TabItem AssistantTab => _assistantTab;

    internal TextBox Wish => _wish;

    internal Button Ask => _ask;

    internal ToggleButton CompareToggle => _compare;

    internal ToggleButton PanelToggle => _panelToggle;

    /// <summary>The text of the save state (tests).</summary>
    internal string SaveState => _saveText.Text ?? "";

    /// <summary>The last develop task (tests wait for it).</summary>
    internal Task Rendering { get; private set; } = Task.CompletedTask;

    /// <summary>The last computing of the looks (tests wait for it).</summary>
    internal Task LooksShown { get; private set; } = Task.CompletedTask;

    /// <summary>The last question to the assistant (tests wait for it).</summary>
    internal Task Asking { get; private set; } = Task.CompletedTask;

    /// <summary>Opens a photo of the view; the filmstrip shows the view.</summary>
    public void Load(long photoId, IReadOnlyList<PhotoRecord> photos)
    {
        _photos = photos;
        _isSelecting = true;
        _filmstrip.ItemsSource = photos;
        _isSelecting = false;
        var photo = photos.FirstOrDefault(each => each.Id == photoId) ?? CatalogService.Find(photoId);
        if (photo is not null)
        {
            _ = ShowPhotoAsync(photo);
        }

        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Waits until the changes are written to the XMP file of the photo.</summary>
    public async Task FlushAsync()
    {
        _saveTimer.Stop();
        if (_photo is not { } photo || _settings == _saved || !LibraryService.CanWrite)
        {
            ShowSaveState();
            return;
        }

        var settings = _settings;
        _isSaving = true;
        ShowSaveState();
        try
        {
            await DevelopService.SaveAsync(photo.Id, settings);
            _saved = settings;
            _saveError = null;
            _message.Hide();
        }
        catch (BusinessException exception)
        {
            _saveError = exception.Message;
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            _saveError = exception.Message;
            _message.Show($"Die Entwicklung konnte nicht gespeichert werden: {exception.Message}", InfoSeverity.Error);
        }
        finally
        {
            _isSaving = false;
            ShowSaveState();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- layout

    private Control BuildLayout()
    {
        // the bar above: back, photos, name | turn, mirror, crop, compare | saved | panel
        var back = IconButton("back", "Zurück zum Raster (Esc)");
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        var previous = IconButton("chevron-left", "Vorheriges Foto (←)");
        var next = IconButton("chevron-right", "Nächstes Foto (→)");
        previous.Click += (_, _) => Step(-1);
        next.Click += (_, _) => Step(1);
        var rotateLeft = IconButton("undo", "Nach links drehen (Strg+[)");
        var rotateRight = IconButton("redo", "Nach rechts drehen (Strg+])");
        var flip = IconButton("orientation", "Spiegeln");
        rotateLeft.Click += (_, _) => Turn(-1);
        rotateRight.Click += (_, _) => Turn(1);
        flip.Click += (_, _) => ChangeNow(_settings with { FlipHorizontal = !_settings.FlipHorizontal });
        _crop.Click += (_, _) => StartCrop();
        var copy = IconButton("save-as", "Kopie speichern: das entwickelte Foto als JPEG neben das Original ins Album legen – für Programme, die die Entwicklung nicht lesen");
        copy.Click += async (_, _) => await SaveCopyAsync();
        _saveChip.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _saveIcon, _saveText } };
        AutomationProperties.SetName(_saveChip, "Gespeichert");

        var top = new DockPanel { Margin = new Thickness(10, 8, 12, 8) };
        top.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { back, previous, next } }, Dock.Left));
        top.Children.Add(Ui.Docked(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { rotateLeft, rotateRight, flip, _crop, Separator(), _compare, Separator(), _saveChip, copy, Spacer(4), _panelToggle },
        }, Dock.Right));
        top.Children.Add(new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _name, _detail } });

        // the stage: the photo with the crop bar over it
        var stageFrame = new Border { Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true };
        stageFrame.Use(Border.BackgroundProperty, "Mat.Bg2");
        BuildCropBar();
        stageFrame.Child = new Panel { Children = { _stage, _status } };

        // the bar below: marks | filmstrip, zoom
        var zoomOut = IconButton("zoom-out", "Verkleinern (−)");
        var zoomIn = IconButton("zoom-in", "Vergrößern (+)");
        zoomOut.Click += (_, _) => _stage.ZoomBy(1 / 1.25);
        zoomIn.Click += (_, _) => _stage.ZoomBy(1.25);
        _zoomText.Themed("MatButton.Ghost");
        ToolTip.SetTip(_zoomText, "Einpassen oder 100 % (Z, Doppelklick aufs Foto)");
        AutomationProperties.SetName(_zoomText, "Zoom");
        _zoomText.Click += (_, _) => _stage.ToggleZoom();
        var bottom = _bottom;
        bottom.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _filmstripToggle, Separator(), zoomOut, _zoomText, zoomIn } }, Dock.Right));
        bottom.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { _rating, _flag, _label } });

        _filmstrip.Themed("MatList");
        _filmstrip.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        _filmstrip.ItemTemplate = new FuncDataTemplate<PhotoRecord>((photo, _) => photo is null ? new Panel() : new FilmstripTile(photo), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Disabled);
        _filmstrip.SelectionChanged += (_, _) =>
        {
            if (!_isSelecting && _filmstrip.SelectedItem is PhotoRecord photo && photo.Id != _photo?.Id)
            {
                _ = ShowPhotoAsync(photo);
            }
        };
        _filmstripHost.Child = _filmstrip;

        var left = new DockPanel();
        left.Children.Add(Ui.Docked(_filmstripHost, Dock.Bottom));
        left.Children.Add(Ui.Docked(bottom, Dock.Bottom));
        left.Children.Add(Ui.Docked(_cropBar, Dock.Bottom));
        left.Children.Add(stageFrame);

        BuildSide();
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        body.Children.Add(left);
        body.Children.Add(Ui.Cell(_side, 0, 1));

        var page = new DockPanel();
        page.Children.Add(Ui.Docked(top, Dock.Top));
        page.Children.Add(body);
        return page;
    }

    private void BuildSide()
    {
        var reset = Ui.Button("restore", "Zurücksetzen");
        ToolTip.SetTip(reset, "Die ganze Entwicklung zurücksetzen (Zuschnitt und Drehung bleiben)");
        reset.Click += (_, _) => ChangeNow(_settings.WithToneOf(DevelopSettings.Default));
        var export = Ui.Button("export", "Exportieren …");
        export.Click += async (_, _) =>
        {
            await FlushAsync();
            if (_photo is not null && Ui.WindowOf(this) is { } window)
            {
                await ExportDialog.ShowAsync(window, [_photo.Id]);
            }
        };

        var hint = Ui.Text("Nicht-destruktiv: Das Original bleibt, wie es ist. Jede Änderung steht sofort in der XMP-Datei neben dem Foto – Lightroom, MatPhoto und deine anderen Computer sehen sie. Ein entwickeltes Bild machen „Exportieren“ und „Kopie speichern“.",
            "MatText.Muted", MatTokens.Type.FsSm);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(6, 12, 6, 16);
        _editTab.Content = Scroll(new StackPanel { Children = { _panel, hint } });

        var savePreset = Ui.Button("save", "Als Vorgabe speichern …");
        ToolTip.SetTip(savePreset, "Die Entwicklung dieses Fotos als eigene Vorgabe speichern (ohne Zuschnitt) – sie steht dann bei den Looks und in der ThixCloud");
        savePreset.Click += (_, _) => Ui.MainOf(this)?.ShowDevelopPresetForm(null, _settings.ToneOnly());
        _looksTab.Content = Scroll(new StackPanel { Spacing = 8, Children = { _looks, savePreset } });

        BuildAssistant();
        _tabs.Items.Add(_editTab);
        _tabs.Items.Add(_looksTab);
        _tabs.Items.Add(_assistantTab);
        _tabs.SelectedItem = _editTab;

        var head = new StackPanel { Spacing = 8, Margin = new Thickness(14, 12, 10, 0) };
        head.Children.Add(new Border { Child = _histogram, CornerRadius = new CornerRadius(8), ClipToBounds = true }.Use(Border.BackgroundProperty, "Mat.Surface2"));
        head.Children.Add(_message);
        var foot = new WrapPanel { Margin = new Thickness(14, 8, 10, 10) };
        foreach (var button in new[] { reset, export })
        {
            button.Margin = new Thickness(0, 0, 6, 6);
            foot.Children.Add(button);
        }

        var tabs = new Border { Child = _tabs, Margin = new Thickness(14, 4, 4, 0) };
        var side = new DockPanel();
        side.Children.Add(Ui.Docked(head, Dock.Top));
        side.Children.Add(Ui.Docked(foot, Dock.Bottom));
        side.Children.Add(tabs);
        _side.Child = side;
        _side.Use(Border.BorderBrushProperty, "Mat.Border");
        _side.Use(Border.BackgroundProperty, "Mat.NavBg");
    }

    private void BuildAssistant()
    {
        AutomationProperties.SetName(_wish, "Was soll sich ändern?");
        _stopAsking.IsVisible = false;
        _ask.Click += (_, _) => AskAssistant(_wish.Text ?? "");
        _stopAsking.Click += (_, _) => _asking?.Cancel();
        _wish.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                AskAssistant(_wish.Text ?? "");
            }
        };
        var ideas = new WrapPanel();
        foreach (var idea in new[] { "Wärmer", "Mehr Drama", "Himmel betonen", "Wie ein alter Film", "Heller und freundlicher", "Kühle Abendstimmung", "Schwarzweiß mit Kontrast" })
        {
            var button = new Button { Content = idea, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4), FontSize = MatTokens.Type.FsSm }.Themed("MatButton.Ghost");
            button.Click += (_, _) =>
            {
                _wish.Text = idea;
                AskAssistant(idea);
            };
            ideas.Children.Add(button);
        }

        _thinking.Children.Add(new Controls.Spinner { Width = 18, Height = 18 });
        _thinking.Children.Add(Ui.Text("Die KI schaut sich das Foto an … (ohne Grafikkarte bis zu einer Minute)", "MatText.Muted", MatTokens.Type.FsSm));
        var intro = Ui.Text("Sag in eigenen Worten, wie das Foto werden soll. Die KI sieht das Foto, wie es gerade entwickelt ist, und stellt die Regler – alles bleibt mit Strg+Z zurücknehmbar.",
            "MatText.Muted", MatTokens.Type.FsSm);
        intro.TextWrapping = TextWrapping.Wrap;
        _assistantTab.Content = Scroll(new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(0, 4, 6, 12),
            Children =
            {
                intro,
                _wish,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _ask, _stopAsking } },
                _thinking,
                _assistantMessage,
                Ui.Text("Ideen", "MatText.FieldLabel"),
                ideas,
            },
        });
    }

    private void BuildCropBar()
    {
        _ratio.ItemsSource = Ratios.Select(ratio => ratio.Text).ToList();
        _ratio.SelectedIndex = 0;
        AutomationProperties.SetName(_ratio, "Seitenverhältnis");
        AutomationProperties.SetName(_angle, "Ausrichten");
        _ratio.SelectionChanged += (_, _) =>
        {
            if (_stage.IsCropping && _ratio.SelectedIndex >= 0)
            {
                _stage.Crop.CentreRatio(Ratios[_ratio.SelectedIndex].Ratio is { } ratio ? ratio == 0 ? _stage.Crop.PhotoAspect : ratio : null);
            }
        };
        _angle.ValueChanged += (_, _) =>
        {
            _angleValue.Text = $"{_angle.Value.ToString("0.0", Formats.German)}°";
            if (_stage.IsCropping && Math.Abs(_angle.Value - _settings.Angle) > 0.01)
            {
                _settings = DevelopService.Validate(_settings with { Angle = _angle.Value });
                _ = RenderAsync();
            }
        };
        var straight = IconButton("restore", "Gerade (0°)");
        straight.Click += (_, _) => _angle.Value = 0;
        var cancel = Ui.Button("x", "Abbrechen");
        cancel.Click += (_, _) => EndCrop(apply: false);
        var done = Ui.Button("check", "Fertig", "MatButton.Primary");
        done.Click += (_, _) => EndCrop(apply: true);
        var wholeIcon = IconButton("x", "Ganzes Foto (kein Zuschnitt)");
        wholeIcon.Click += (_, _) =>
        {
            _ratio.SelectedIndex = 0;
            _stage.Crop.Ratio = null;
            _stage.Crop.Frame = new Rect(0, 0, 1, 1);
        };
        _angle.Width = 150;
        _cropBar.Child = new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { cancel, done } }, Dock.Right),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new MatIcon { Icon = "crop", Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
                        _ratio,
                        Spacer(8),
                        new MatIcon { Icon = "orientation", Size = 16, VerticalAlignment = VerticalAlignment.Center },
                        _angle,
                        _angleValue,
                        straight,
                        wholeIcon,
                    },
                },
            },
        };
        _cropBar.Use(Border.BackgroundProperty, "Mat.Surface2");

    }

    /// <summary>Shows or hides the panel "Bearbeiten" and the filmstrip (both hidden: the photo only).</summary>
    internal void ShowPanels(bool panel, bool filmstrip)
    {
        _isPanelOpen = panel;
        _isFilmstripOpen = filmstrip;
        _side.IsVisible = panel;
        _filmstripHost.IsVisible = filmstrip;
        _panelToggle.IsChecked = panel;
        _filmstripToggle.IsChecked = filmstrip;
        if (panel && _tabs.SelectedItem == _looksTab && _looksStale)
        {
            _ = ShowLooksAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- photos

    private async Task ShowPhotoAsync(PhotoRecord photo)
    {
        if (_stage.IsCropping)
        {
            EndCrop(apply: true);
        }

        await FlushAsync();
        var version = ++_showVersion;
        _photo = CatalogService.Find(photo.Id) ?? photo;
        _settings = _saved = DevelopService.Get(photo.Id);
        _saveError = null;
        _history.Clear();
        _history.Add(_settings);
        _historyIndex = 0;
        _canMerge = false;
        _look = null;
        _looks.ShowActive(null);
        _looksStale = true;
        _beforeStamp = "-";
        _fullStamp = "";
        _panel.ImageAspect = Aspect(_photo, _settings);
        _panel.Settings = _settings;
        _panel.IsEnabled = LibraryService.CanWrite;
        _crop.IsEnabled = LibraryService.CanWrite;
        _assistantTab.IsVisible = AiService.CanDescribe && LibraryService.CanWrite;
        if (!_assistantTab.IsVisible && _tabs.SelectedItem == _assistantTab)
        {
            _tabs.SelectedItem = _editTab;
        }

        _name.Text = _photo.FileName;
        _detail.Text = $"{_photo.TakenDate.ToString("dd.MM.yyyy HH:mm", Formats.German)} · {_photo.AlbumPath}";
        ShowMarks();
        ShowSaveState();
        _isSelecting = true;
        _filmstrip.SelectedItem = _photos.FirstOrDefault(each => each.Id == photo.Id);
        if (_filmstrip.SelectedItem is not null)
        {
            _filmstrip.ScrollIntoView(_filmstrip.SelectedItem);
        }

        _isSelecting = false;

        // the preview of the cache comes first; the develop of the original follows
        _status.Text = "Lädt …";
        _status.IsVisible = true;
        _stage.SetPhotoSize(PhotoSizeOf(_photo, _settings));
        _stage.Source = PhotoImages.Cached(_photo);
        var preview = await PhotoImages.PreviewAsync(_photo, CancellationToken.None);
        if (version == _showVersion && preview is not null)
        {
            _stage.Source = preview;
            _status.IsVisible = false;
        }

        if (version == _showVersion)
        {
            await RenderAsync();
            if (_isPanelOpen && _tabs.SelectedItem == _looksTab)
            {
                await ShowLooksAsync();
            }
        }
    }

    private void ShowMarks()
    {
        if (_photo is null)
        {
            return;
        }

        _rating.Rating = _photo.Marks.Rating;
        _flag.Flag = _photo.Marks.Flag;
        _label.Label = _photo.Marks.Label;
        _rating.IsEnabled = _flag.IsEnabled = _label.IsEnabled = LibraryService.CanWrite;
    }

    /// <summary>Where the development is: saved in the XMP file beside the photo (in MatPhoto on the server), being saved, or not saved.</summary>
    private void ShowSaveState()
    {
        var file = _photo is null ? "der XMP-Datei" : $"{_photo.FileName}.xmp";
        var inMatPhoto = LibraryService.Current?.Kind == LibraryKind.MatPhoto;
        string icon, text, state, tip;
        if (!LibraryService.CanWrite)
        {
            (icon, text, state) = ("lock", "Nur lesen", "Info");
            tip = "Diese Bibliothek ist schreibgeschützt: du kannst das Foto ansehen, aber nicht entwickeln.";
        }
        else if (_saveError is not null)
        {
            (icon, text, state) = ("alert", "Nicht gespeichert", "Danger");
            tip = $"Die Entwicklung konnte nicht gespeichert werden: {_saveError}";
        }
        else if (_isSaving || _settings != _saved)
        {
            (icon, text, state) = ("refresh", "Speichert …", "Info");
            tip = "Die Entwicklung wird in einem Moment gespeichert.";
        }
        else
        {
            (icon, text, state) = ("check", "Gespeichert", "Success");
            tip = inMatPhoto
                ? "Gespeichert in MatPhoto – in der XMP-Datei neben dem Foto auf dem Server. Das Original bleibt unverändert; MatPhoto zeigt das Foto entwickelt."
                : $"Gespeichert in {file} neben dem Foto. Das Original bleibt unverändert – Lightroom, MatPhoto und deine anderen Computer sehen die Entwicklung.";
        }

        _saveIcon.Icon = icon;
        _saveText.Text = text;
        _saveChip.Use(Border.BackgroundProperty, $"Mat.{state}Bg");
        _saveIcon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _saveText.Use(TextBlock.ForegroundProperty, $"Mat.{state}Text");
        ToolTip.SetTip(_saveChip, tip + "\nEin entwickeltes Bild machen „Exportieren“ und „Kopie speichern“.");
    }

    // ---------------------------------------------------------------------------------------------------------------- changes

    /// <summary>A change of the settings: shown at once, written a moment later. Steps of one slider within a moment are one step of the history.</summary>
    private void OnChanged(DevelopSettings settings, bool immediate = false, bool keepsLook = false)
    {
        if (_photo is null)
        {
            return;
        }

        var geometryBefore = _settings;
        _settings = DevelopService.Validate(settings);
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }

        if (!immediate && _canMerge && _sinceChange.ElapsedMilliseconds < 800 && _history.Count > 1)
        {
            _history[^1] = _settings;
        }
        else
        {
            _history.Add(_settings);
        }

        _historyIndex = _history.Count - 1;
        _canMerge = !immediate;
        _sinceChange.Restart();
        if (!keepsLook && _look is not null)
        {
            _look = null;
            _looks.ShowActive(null);
        }

        _panel.ImageAspect = Aspect(_photo, _settings);
        if (!SameGeometry(geometryBefore, _settings))
        {
            _stage.SetPhotoSize(PhotoSizeOf(_photo, _settings));
            _looksStale = true;
        }

        _ = RenderAsync();
        _saveTimer.Stop();
        if (immediate)
        {
            _ = FlushAsync();
        }
        else
        {
            _saveTimer.Start();
        }

        ShowSaveState();
    }

    /// <summary>A change of a button or a key: a step of its own, saved at once, shown in the panel.</summary>
    private void ChangeNow(DevelopSettings settings)
    {
        if (!LibraryService.CanWrite)
        {
            return;
        }

        OnChanged(settings, immediate: true);
        _panel.Settings = _settings;
    }

    private void Turn(int quarters) => ChangeNow(_settings with { Rotation = (_settings.Rotation + quarters + 4) % 4 });

    private void PutOnLook(LookChoice choice)
    {
        if (!LibraryService.CanWrite)
        {
            return;
        }

        if (_look is null)
        {
            _lookBase = _settings;
        }

        _look = choice;
        OnChanged(LookService.Apply(_lookBase, choice.Settings, 1), immediate: true, keepsLook: true);
        _panel.Settings = _settings;
        _looks.ShowActive(choice);
    }

    private void StrengthOfLook(double strength)
    {
        if (_look is null)
        {
            return;
        }

        OnChanged(LookService.Apply(_lookBase, _look.Settings, strength), keepsLook: true);
        _panel.Settings = _settings;
    }

    private void Undo(int delta)
    {
        var index = _historyIndex + delta;
        if (index < 0 || index >= _history.Count || _photo is null)
        {
            return;
        }

        var before = _settings;
        _historyIndex = index;
        _settings = _history[index];
        _canMerge = false;
        _look = null;
        _looks.ShowActive(null);
        _panel.Settings = _settings;
        if (!SameGeometry(before, _settings))
        {
            _stage.SetPhotoSize(PhotoSizeOf(_photo, _settings));
            _looksStale = true;
        }

        _ = RenderAsync();
        _saveTimer.Stop();
        _saveTimer.Start();
        ShowSaveState();
    }

    // ---------------------------------------------------------------------------------------------------------------- rendering

    /// <summary>Develops the photo with the current settings; while one develop runs the next waits, and only the newest settings are developed.</summary>
    private async Task RenderAsync()
    {
        if (_photo is not { } photo)
        {
            return;
        }

        if (_isRendering)
        {
            _renderPending = true;
            return;
        }

        _isRendering = true;
        var done = new TaskCompletionSource();
        Rendering = done.Task;
        try
        {
            do
            {
                _renderPending = false;
                var settings = Shown();
                var result = await DevelopService.RenderAsync(photo, settings);
                if (!ReferenceEquals(photo, _photo))
                {
                    result.Image.Dispose();
                    break;
                }

                var bitmap = PhotoImages.ToBitmap(result.Image);
                result.Image.Dispose();
                _stage.Source = bitmap;
                _fullStamp = "";
                _histogram.Show(result.Histogram);
                _status.IsVisible = false;
                if (_stage.IsComparing && !_stage.IsCropping)
                {
                    await RenderBeforeAsync(photo);
                }

                ScheduleFull();
            }
            while (_renderPending);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException)
        {
            Log.Warning($"Develop of {photo.Path}: {exception.Message}");
            _status.Text = $"Das Foto kann nicht gelesen werden: {exception.Message}";
            _status.IsVisible = true;
        }
        finally
        {
            _isRendering = false;
            done.TrySetResult();
        }
    }

    /// <summary>What the stage shows: the photo before its development while \ is held, the whole photo while cropping, else the development.</summary>
    private DevelopSettings Shown()
    {
        if (_isHoldingBefore)
        {
            return _settings.WithToneOf(DevelopSettings.Default) with { };
        }

        return _stage.IsCropping ? _settings with { CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 } : _settings;
    }

    /// <summary>The photo without its tone on the same crop and turn (comparing); developed again only when the crop or turn changed.</summary>
    private async Task RenderBeforeAsync(PhotoRecord photo)
    {
        var before = _settings.WithToneOf(DevelopSettings.Default);
        var stamp = before.Stamp();
        if (stamp == _beforeStamp && _stage.BeforeSource is not null)
        {
            return;
        }

        var result = await DevelopService.RenderAsync(photo, before);
        if (!ReferenceEquals(photo, _photo))
        {
            result.Image.Dispose();
            return;
        }

        _stage.BeforeSource = PhotoImages.ToBitmap(result.Image);
        result.Image.Dispose();
        _beforeStamp = stamp;
    }

    private void OnZoomChanged()
    {
        _zoomText.Content = _stage.IsFitted ? "Einpassen" : $"{Math.Round(_stage.Scale * 100):0} %";
        ScheduleFull();
    }

    /// <summary>Zoomed in further than the preview has pixels: the photo is developed at its full size a moment later.</summary>
    private void ScheduleFull()
    {
        _fullTimer.Stop();
        if (_photo is null || _stage.IsFitted || _stage.IsCropping || _isHoldingBefore || _stage.Source is not Avalonia.Media.Imaging.Bitmap shown)
        {
            return;
        }

        var needed = _stage.PictureRect.Width;
        if (shown.PixelSize.Width >= needed * 0.95 || _fullStamp == _settings.Stamp() + "|" + _photo.Id)
        {
            return;
        }

        _fullTimer.Start();
    }

    private async Task RenderFullAsync()
    {
        if (_photo is not { } photo || _isRendering || _stage.IsFitted)
        {
            return;
        }

        var settings = _settings;
        try
        {
            var result = await DevelopService.RenderFullAsync(photo, settings);
            if (!ReferenceEquals(photo, _photo) || settings != _settings || _stage.IsFitted || _isRendering)
            {
                result.Image.Dispose();
                return;
            }

            _stage.Source = PhotoImages.ToBitmap(result.Image);
            result.Image.Dispose();
            _fullStamp = settings.Stamp() + "|" + photo.Id;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException or OutOfMemoryException)
        {
            Log.Warning($"Full size develop of {photo.Path}: {exception.Message}");
        }
    }

    private async Task ShowLooksAsync()
    {
        if (_photo is not { } photo)
        {
            return;
        }

        _looksStale = false;
        var shown = _looks.ShowAsync(photo, _settings);
        LooksShown = shown;
        await shown;
    }

    // ---------------------------------------------------------------------------------------------------------------- crop

    /// <summary>Lays the crop frame on the whole photo (R, "Zuschneiden …").</summary>
    internal void StartCrop()
    {
        if (_photo is null || _stage.IsCropping || !LibraryService.CanWrite)
        {
            return;
        }

        _beforeCrop = _settings;
        _compare.IsChecked = false;
        var full = _settings with { CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 };
        var size = PhotoSizeOf(_photo, full);
        _stage.Crop.PhotoAspect = size.Height > 0 ? size.Width / size.Height : 1.5;
        _stage.Crop.Ratio = null;
        _stage.Crop.Frame = new Rect(_settings.CropLeft, _settings.CropTop, _settings.CropRight - _settings.CropLeft, _settings.CropBottom - _settings.CropTop);
        _ratio.SelectedIndex = 0;
        _angle.Value = _settings.Angle;
        _angleValue.Text = $"{_settings.Angle.ToString("0.0", Formats.German)}°";
        _stage.IsCropping = true;
        _stage.SetPhotoSize(size);
        _cropBar.IsVisible = true;
        _bottom.IsVisible = false;
        _ = RenderAsync();
    }

    /// <summary>Takes the frame (Fertig, Enter) or leaves the crop as it was (Abbrechen, Esc).</summary>
    internal void EndCrop(bool apply)
    {
        if (!_stage.IsCropping || _photo is null)
        {
            return;
        }

        var frame = _stage.Crop.Frame;
        _stage.IsCropping = false;
        _cropBar.IsVisible = false;
        _bottom.IsVisible = true;
        var cropped = apply
            ? _settings with { CropLeft = frame.Left, CropTop = frame.Top, CropRight = frame.Right, CropBottom = frame.Bottom }
            : _beforeCrop;
        _settings = _beforeCrop;
        if (cropped != _beforeCrop)
        {
            ChangeNow(cropped);
        }
        else
        {
            _stage.SetPhotoSize(PhotoSizeOf(_photo, _settings));
            _ = RenderAsync();
        }

        Focus();
    }

    // ---------------------------------------------------------------------------------------------------------------- assistant, copy, marks

    private void AskAssistant(string wish)
    {
        if (_photo is not { } photo || _asking is not null || wish.Trim().Length == 0)
        {
            return;
        }

        Asking = AskAssistantAsync(photo, wish);
    }

    private async Task AskAssistantAsync(PhotoRecord photo, string wish)
    {
        _asking = new CancellationTokenSource();
        _assistantMessage.Hide();
        _ask.IsEnabled = false;
        _stopAsking.IsVisible = _thinking.IsVisible = true;
        try
        {
            var adjustment = await AiService.AdjustAsync(photo, _settings, wish, _asking.Token);
            if (ReferenceEquals(photo, _photo))
            {
                ChangeNow(_settings.WithToneOf(adjustment.Settings));
                _assistantMessage.Show((adjustment.Note.Length > 0 ? adjustment.Note + "\n" : "") + string.Join(" · ", adjustment.Changes), InfoSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            _assistantMessage.Show("Abgebrochen.", InfoSeverity.Info);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or System.Text.Json.JsonException or Core.Imaging.ImageDecodeException)
        {
            _assistantMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _asking.Dispose();
            _asking = null;
            _ask.IsEnabled = true;
            _stopAsking.IsVisible = _thinking.IsVisible = false;
        }
    }

    private async Task SaveCopyAsync()
    {
        if (_photo is not { } photo)
        {
            return;
        }

        await FlushAsync();
        _message.Show("Die Kopie wird gerechnet …", InfoSeverity.Info);
        try
        {
            var copy = await ExportService.SaveCopyAsync(photo.Id);
            _message.Show($"„{copy.FileName}“ liegt jetzt im Album neben dem Original.", InfoSeverity.Success);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException)
        {
            _message.Show($"Die Kopie konnte nicht gespeichert werden: {exception.Message}", InfoSeverity.Error);
        }
    }

    private async Task MarkAsync(Func<IReadOnlyCollection<long>, Task> change)
    {
        if (_photo is not { } photo || !LibraryService.CanWrite)
        {
            return;
        }

        try
        {
            await change([photo.Id]);
            _photo = CatalogService.Find(photo.Id) ?? photo;
            ShowMarks();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Step(int delta)
    {
        if (_photo is null || _photos.Count == 0)
        {
            return;
        }

        var index = _photos.ToList().FindIndex(each => each.Id == _photo.Id);
        var next = Math.Clamp(index + delta, 0, _photos.Count - 1);
        if (next != index)
        {
            _ = ShowPhotoAsync(_photos[next]);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- keys

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_stage.IsCropping)
        {
            if (e.Key is Key.Escape or Key.Enter or Key.Return)
            {
                e.Handled = true;
                EndCrop(apply: e.Key != Key.Escape);
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Left when e.Source is not Slider:
                e.Handled = true;
                Step(-1);
                return;
            case Key.Right when e.Source is not Slider:
                e.Handled = true;
                Step(1);
                return;
            case Key.OemBackslash or Key.Oem5 when !_isHoldingBefore:
                e.Handled = true;
                _isHoldingBefore = true;
                _ = RenderAsync();
                return;
            case Key.Z when command:
                e.Handled = true;
                Undo(shift ? 1 : -1);
                return;
            case Key.Y when command:
                e.Handled = true;
                Undo(1);
                return;
            case Key.OemOpenBrackets when command:
                e.Handled = true;
                Turn(-1);
                return;
            case Key.OemCloseBrackets when command:
                e.Handled = true;
                Turn(1);
                return;
            case Key.D0 when command:
                e.Handled = true;
                _stage.Fit();
                return;
        }

        if (command)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Z:
                e.Handled = true;
                _stage.ToggleZoom();
                return;
            case Key.OemPlus or Key.Add:
                e.Handled = true;
                _stage.ZoomBy(1.25);
                return;
            case Key.OemMinus or Key.Subtract:
                e.Handled = true;
                _stage.ZoomBy(1 / 1.25);
                return;
            case Key.Y:
                e.Handled = true;
                _compare.IsChecked = _compare.IsChecked != true;
                return;
            case Key.R:
                e.Handled = true;
                StartCrop();
                return;
            case Key.E:
                e.Handled = true;
                ShowPanels(!_isPanelOpen, _isFilmstripOpen);
                return;
            case Key.F:
                e.Handled = true;
                var showing = _isPanelOpen || _isFilmstripOpen;
                ShowPanels(!showing, !showing);
                return;
        }

        Func<IReadOnlyCollection<long>, Task>? change = e.Key switch
        {
            >= Key.D0 and <= Key.D5 => ids => CatalogService.SetRatingAsync(ids, e.Key - Key.D0),
            Key.D6 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Red),
            Key.D7 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Yellow),
            Key.D8 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Green),
            Key.D9 => ids => CatalogService.SetLabelAsync(ids, ColorLabel.Blue),
            Key.P => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Pick),
            Key.X => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.Reject),
            Key.U => ids => CatalogService.SetFlagAsync(ids, PhotoFlag.None),
            _ => null,
        };
        if (change is not null)
        {
            e.Handled = true;
            _ = MarkAsync(change);
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.OemBackslash or Key.Oem5 && _isHoldingBefore)
        {
            e.Handled = true;
            _isHoldingBefore = false;
            _ = RenderAsync();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private static bool SameGeometry(DevelopSettings a, DevelopSettings b) =>
        a.Rotation == b.Rotation && a.FlipHorizontal == b.FlipHorizontal && a.Angle == b.Angle && a.CropLeft == b.CropLeft && a.CropTop == b.CropTop
        && a.CropRight == b.CropRight && a.CropBottom == b.CropBottom;

    private static double Aspect(PhotoRecord photo, DevelopSettings settings)
    {
        if (photo.Width <= 0 || photo.Height <= 0)
        {
            return 1.5;
        }

        var aspect = (double)photo.Width / photo.Height;
        return settings.Rotation % 2 == 1 ? 1 / aspect : aspect;
    }

    /// <summary>The size of the photo as developed at full resolution (turned and cropped) – what 100 % shows pixel for pixel.</summary>
    private static Size PhotoSizeOf(PhotoRecord photo, DevelopSettings settings)
    {
        double width = photo.Width > 0 ? photo.Width : 3000;
        double height = photo.Height > 0 ? photo.Height : 2000;
        if (settings.Rotation % 2 == 1)
        {
            (width, height) = (height, width);
        }

        return new Size(Math.Max(1, width * (settings.CropRight - settings.CropLeft)), Math.Max(1, height * (settings.CropBottom - settings.CropTop)));
    }

    private static Button IconButton(string icon, string tip)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 18 }, Padding = new Thickness(8, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }

    private static ToggleButton IconToggle(string icon, string tip)
    {
        var toggle = new ToggleButton { Content = new MatIcon { Icon = icon, Size = 18 }, Padding = new Thickness(8, 6) };
        ToolTip.SetTip(toggle, tip);
        AutomationProperties.SetName(toggle, tip);
        return toggle;
    }

    private static Control Separator()
    {
        var line = new Border { Width = 1, Height = 22, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        line.Use(Border.BackgroundProperty, "Mat.Border");
        return line;
    }

    private static Control Spacer(double width) => new Border { Width = width };

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(0, 0, 10, 0),
    };

    /// <summary>A photo in the filmstrip.</summary>
    private sealed class FilmstripTile : Border
    {
        private readonly PhotoRecord _photo;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        private CancellationTokenSource? _loading;

        public FilmstripTile(PhotoRecord photo)
        {
            _photo = photo;
            Width = 64;
            Height = 64;
            CornerRadius = new CornerRadius(6);
            ClipToBounds = true;
            Child = _image;
            this.Use(BackgroundProperty, "Mat.Surface2");
            AutomationProperties.SetName(this, photo.FileName);
            ToolTip.SetTip(this, photo.FileName);
        }

        protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _image.Source = PhotoImages.Cached(_photo);
            if (_image.Source is not null)
            {
                return;
            }

            var loading = _loading = new CancellationTokenSource();
            try
            {
                var bitmap = await PhotoImages.ThumbnailAsync(_photo, loading.Token);
                if (!loading.IsCancellationRequested)
                {
                    _image.Source = bitmap;
                }
            }
            catch (OperationCanceledException)
            {
                // scrolled away
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _loading?.Cancel();
            base.OnDetachedFromVisualTree(e);
        }
    }
}
