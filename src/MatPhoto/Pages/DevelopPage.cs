using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Dialogs;

namespace MatPhoto.Pages;

/// <summary>
/// The photo view (viewer and editor in one, like Luminar's and Fotos'): the photo as large as the window allows – zoomed with the wheel, a double click or Z,
/// moved by dragging –, a slim bar above it with undo, turning, mirroring and cropping on the photo, comparing before | after and where the development is
/// saved, a slim bar below with the marks and the zoom, the filmstrip of the view (it can go), and the panel "Bearbeiten" at the right (it can go too: then it is
/// a viewer) with "Verbessern" – the few sliders most photos need, and a row of looks below the photo in place of the filmstrip –, all tools in groups, the looks
/// and the AI assistant. Every change shows at once and is written to the XMP file beside the photo a moment later
/// (non-destructive: the original stays as it is; Exportieren and "Kopie speichern" make developed pictures); what happens shows over the photo as well, also
/// without the panel. Cropping is a mode of its own: only the crop bar works, nothing is saved before "Fertig", and leaving the view or the photo drops it.
/// Keys: ← → photos, V or \ before while held, Y compare, Z zoom, + − zoom, R crop (in it: Enter Fertig, Esc Abbrechen, X Hoch/Quer), E panel, F photo only,
/// Ctrl/Cmd+Z/Y undo/redo, Ctrl/Cmd+← → (or [ ]) turn, 0–5, P, X, U, 6–9 marks, Esc back.
/// </summary>
public sealed class DevelopPage : UserControl
{
    private static readonly (string Text, double? Ratio)[] Ratios =
    [
        (T("Frei", "Free"), null),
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
    private readonly StackPanel _filmstripGroup = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly EnhancePanel _enhance = new();
    private readonly DevelopPanel _panel = new(withGeometry: true);
    private readonly LookGallery _looks = new();
    private readonly LookStrip _lookStrip = new() { Margin = new Thickness(12, 0, 12, 8) };
    private readonly TabControl _tabs = new() { Padding = new Thickness(0, 8, 0, 0) };
    private readonly TabItem _enhanceTab = new() { Header = T("Verbessern", "Improve") };
    private readonly TabItem _editTab = new() { Header = T("Bearbeiten", "Edit") };
    private readonly TabItem _looksTab = new() { Header = "Looks" };
    private readonly TabItem _assistantTab = new() { Header = T("Assistent", "Assistant") };
    private readonly Button _previous = IconButton("chevron-left", T("Vorheriges Foto (←)", "Previous photo (←)"));
    private readonly Button _next = IconButton("chevron-right", T("Nächstes Foto (→)", "Next photo (→)"));
    private readonly Button _undo = IconButton("undo", F("Rückgängig ({0}+Z)", "Undo ({0}+Z)", Ui.CommandKey.Name));
    private readonly Button _redo = IconButton("redo", F("Wiederholen ({0}+Y)", "Redo ({0}+Y)", Ui.CommandKey.Name));
    private readonly Button _rotateLeft = IconButton(Ui.TurnIcon(right: false, 18), F("Nach links drehen ({0}+←)", "Rotate left ({0}+←)", Ui.CommandKey.Name));
    private readonly Button _rotateRight = IconButton(Ui.TurnIcon(right: true, 18), F("Nach rechts drehen ({0}+→)", "Rotate right ({0}+→)", Ui.CommandKey.Name));
    private readonly ToggleButton _flip = IconToggle("columns", T("Spiegeln", "Flip"));
    private readonly Button _crop = IconButton("crop", T("Zuschneiden und ausrichten am Foto (R)", "Crop and straighten on the photo (R)"));
    private readonly ToggleButton _compare = IconToggle("split-cells", T("Vergleichen (Y): vorher | nachher – nur vorher, solange V gedrückt ist", "Compare (Y): before | after – only before while V is held"));
    private readonly Button _copy = Ui.Button("save-as", T("Kopie speichern", "Save a copy"));
    private readonly Button _openInMatPhoto = IconButton("external", T("In MatPhoto öffnen", "Open in MatPhoto"));
    private readonly Button _openInMatPixel = IconButton("palette", T("In MatPixel öffnen", "Open in MatPixel"));
    private readonly StackPanel _openInGroup = new() { Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false };
    private readonly ToggleButton _panelToggle = new() { Content = new IconLabel { Icon = "sliders", Text = T("Bearbeiten", "Edit") } };
    private readonly ToggleButton _filmstripToggle = IconToggle("footer", T("Filmstreifen zeigen oder ausblenden", "Show or hide the filmstrip"));
    private readonly Button _zoomText = new() { MinWidth = 86 };
    private readonly Border _saveChip = new() { Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _saveIcon = new() { Size = 14 };
    private readonly TextBlock _saveText = new() { FontSize = MatTokens.Type.FsSm };
    private readonly Border _side = new() { Width = 340, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly Button _reset = Ui.Button("restore", T("Zurücksetzen", "Reset"));
    private readonly Button _export = Ui.Button("export", T("Exportieren …", "Export …"));
    private readonly Button _savePreset = Ui.Button("save", T("Als Vorgabe speichern …", "Save as preset …"));
    private readonly TextBlock _saveWhere = new() { FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.Wrap };
    private readonly Border _toast = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 14, 16, 0), Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), MaxWidth = 560 };
    private readonly MatIcon _toastIcon = new() { Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
    private readonly TextBlock _toastText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _fullLoading = new() { IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 14, 14), Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    private readonly Border _cropBar = new() { IsVisible = false, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 6, 12, 6) };
    private readonly DockPanel _bottom = new() { Margin = new Thickness(14, 6, 12, 6) };
    private readonly ComboBox _ratio = new() { MinWidth = 110 };
    private readonly Button _swapRatio = new() { Content = T("Hoch/Quer", "Portrait/Landscape"), Padding = new Thickness(10, 6) };
    private readonly Slider _angle = new() { Minimum = -45, Maximum = 45, Width = 150, SmallChange = 0.1, LargeChange = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _angleValue = new() { MinWidth = 44, VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
    private readonly TextBox _wish = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76, Watermark = T("Was soll sich ändern? Zum Beispiel: wärmer und etwas dramatischer", "What should change? For example: warmer and a bit more dramatic") };
    private readonly Button _ask = Ui.Button("sparkles", T("Anwenden", "Apply"), "MatButton.Primary");
    private readonly Button _stopAsking = Ui.Button("x", T("Abbrechen", "Cancel"));
    private readonly StackPanel _thinking = new() { Orientation = Orientation.Horizontal, Spacing = 10, IsVisible = false };
    private readonly InfoBar _assistantMessage = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _fullTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _looksTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _toastTimer = new();
    private readonly Stopwatch _sinceChange = Stopwatch.StartNew();
    private readonly List<DevelopSettings> _history = [];
    private IReadOnlyList<PhotoRecord> _photos = [];
    private PhotoRecord? _photo;

    /// <summary>The library the photo shown belongs to: photo ids are the library's own, so nothing is ever written while another library is open.</summary>
    private Guid? _photoLibrary;

    private Size? _pixelSize;
    private DevelopSettings _settings = DevelopSettings.Default;
    private DevelopSettings _saved = DevelopSettings.Default;
    private DevelopSettings _lookBase = DevelopSettings.Default;
    private DevelopSettings? _beforeSettings;
    private LookChoice? _look;
    private DevelopedPicture? _full;

    /// <summary>The newest preview while the stage keeps the sharp full size of older settings: it shows once that full size is no longer wanted.</summary>
    private DevelopedPicture? _preview;

    /// <summary>The settings whose full size could not be developed (not tried again until they change).</summary>
    private DevelopSettings? _fullFailed;
    private MainWindow? _main;
    private string? _mergeKey;
    private string? _saveError;
    private double _cropAngle;
    private bool _isCropPortrait;
    private int _previewWidth;
    private int _historyIndex = -1;

    /// <summary>Counts the photos asked for (a newer one drops the loading of an older one).</summary>
    private int _loadVersion;

    /// <summary>
    /// Counts the photos shown: it changes in the same step as <see cref="_photo"/>, so a develop, a mark or an answer of the assistant that started on one photo
    /// is never taken for another.
    /// </summary>
    private int _showVersion;
    private bool _isRendering;
    private bool _renderPending;
    private bool _isRenderingFull;
    private bool _fullPending;

    /// <summary>The settings the full-size develop under way is for (null: none).</summary>
    private DevelopSettings? _fullDeveloping;

    /// <summary>Cancels the full-size develop under way once its photo or settings are no longer shown: the newest settings need not wait for it.</summary>
    private CancellationTokenSource _fullCancel = new();
    private bool _isSelecting;
    private bool _isSaving;

    /// <summary>
    /// The save under way (completed: none). Saves run one after the other: the next one waits for it, so what it writes is reckoned from what was really
    /// written last, and a change back to the saved value made meanwhile (an undo) is written after it.
    /// </summary>
    private Task _saving = Task.CompletedTask;
    private bool _isCopying;
    private bool _isShowingFlip;
    private bool _looksStale = true;
    private bool _lookStripStale = true;
    private bool _isHoldingBefore;
    private bool _toastIsSaveError;

    /// <summary>
    /// Why the development the view started from may be incomplete – the library could not confirm it (MatPhoto offline or unable to read it, a read that
    /// failed) and the index stands in; null: confirmed. Meanwhile no preset is made of it (<see cref="ConfirmAsync"/> reads it again).
    /// </summary>
    private string? _doubt;
    private bool _isConfirming;
    private bool _toastIsDoubt;

    /// <summary>The view was left while cropping: the stage still has the crop picture and develops the photo again when it is shown again.</summary>
    private bool _renderOnReturn;
    private CancellationTokenSource? _asking;

    public DevelopPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _status.Themed("MatText.Muted");
        _detail.Themed("MatText.Muted");
        AutomationProperties.SetName(_stage, T("Foto", "Photo"));
        AutomationProperties.SetName(_filmstrip, T("Filmstreifen", "Filmstrip"));
        AutomationProperties.SetName(_panelToggle, T("Bearbeiten", "Edit"));
        ToolTip.SetTip(_panelToggle, T("Werkzeuge, Looks und Assistent zeigen oder ausblenden (E) – ausgeblendet ist es ein reiner Betrachter", "Show or hide tools, looks and assistant (E) – hidden, it is just a viewer"));

        Content = BuildLayout();
        Focusable = true;

        _enhance.Changed += (_, change) => OnPanelChanged(_enhance, change);
        _panel.Changed += (_, change) => OnPanelChanged(_panel, change);
        _panel.CropRequested += (_, _) => StartCrop();
        _looks.Chosen += (_, choice) => PutOnLook(choice);
        _lookStrip.Chosen += (_, choice) =>
        {
            if (choice.Key == LookStrip.OriginalKey)
            {
                ResetTone();
            }
            else
            {
                PutOnLook(choice);
            }
        };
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
        _tabs.SelectionChanged += (_, _) => ShowPanels(_isPanelOpen, _isFilmstripOpen);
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
        _looksTimer.Tick += (_, _) =>
        {
            _looksTimer.Stop();
            _ = ShowLooksAsync();
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toast.IsVisible = false;
        };
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) =>
        {
            _main = Ui.MainOf(this);
            _main?.SetPhotoOnly(!_isPanelOpen && !_isFilmstripOpen);

            // back from a form opened over a crop that was dropped: the photo as it is saved again, not the crop picture (a photo opened anew renders anyway)
            Dispatcher.UIThread.Post(() =>
            {
                if (_renderOnReturn && TopLevel.GetTopLevel(this) is not null)
                {
                    _renderOnReturn = false;
                    _ = RenderAsync();
                }
            });
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _main?.SetPhotoOnly(false);
            _main = null;
            _ = LeaveAsync();
        };

        // a preset saved from here ("Als Vorgabe speichern …"), in the presets page or by MatCloud shows among the looks
        Ui.WhileShown(this, () => PresetService.Changed += OnPresetsChanged, () => PresetService.Changed -= OnPresetsChanged, LooksChanged);

        // a development the library could not confirm is read again when the library changed or is back
        Ui.WhileShown(this, () =>
        {
            LibraryService.Changed += OnLibraryChanged;
            LibraryService.StatusChanged += OnLibraryStatus;
        }, () =>
        {
            LibraryService.Changed -= OnLibraryChanged;
            LibraryService.StatusChanged -= OnLibraryStatus;
        }, () => { });
        ShowPanels(_isPanelOpen, _isFilmstripOpen);
        ShowSaveState();
        ShowEditing();
    }

    public PhotoRecord? Photo => _photo;

    public DevelopSettings Settings => _settings;

    /// <summary>The crop frame is on the photo (Esc leaves it instead of the view).</summary>
    public bool IsCropping => _stage.IsCropping;

    internal EnhancePanel Enhance => _enhance;

    internal DevelopPanel Panel => _panel;

    internal LookGallery Looks => _looks;

    /// <summary>The looks below the photo ("Verbessern").</summary>
    internal LookStrip LookStrip => _lookStrip;

    internal PhotoStage Stage => _stage;

    internal ListBox Filmstrip => _filmstrip;

    internal TabControl Tabs => _tabs;

    internal TabItem EnhanceTab => _enhanceTab;

    internal TabItem EditTab => _editTab;

    internal TabItem LooksTab => _looksTab;

    internal TabItem AssistantTab => _assistantTab;

    internal TextBox Wish => _wish;

    internal Button Ask => _ask;

    internal ToggleButton CompareToggle => _compare;

    internal ToggleButton MirrorToggle => _flip;

    internal ToggleButton PanelToggle => _panelToggle;

    internal Button UndoButton => _undo;

    internal Button RotateRightButton => _rotateRight;

    internal Button CopyButton => _copy;

    internal Button ResetButton => _reset;

    internal Button ExportButton => _export;

    /// <summary>"Als Vorgabe speichern …" below the looks.</summary>
    internal Button SavePresetButton => _savePreset;

    /// <summary>The straightening of the crop bar.</summary>
    internal Slider CropAngle => _angle;

    internal ComboBox CropRatio => _ratio;

    internal Button SwapRatio => _swapRatio;

    /// <summary>The crop bar (its buttons: Abbrechen, Fertig, Ganzes Foto …).</summary>
    internal Border CropBar => _cropBar;

    /// <summary>The text of the save state (tests).</summary>
    internal string SaveState => _saveText.Text ?? "";

    /// <summary>What the view says over the photo (null: nothing).</summary>
    internal string? Feedback => _toast.IsVisible ? _toastText.Text : null;

    /// <summary>Says over the photo what the window did meanwhile (an album dragged in the menu went elsewhere, or why not).</summary>
    internal void ShowMessage(string message, InfoSeverity severity) => Toast(message, severity);

    /// <summary>What the stage says instead of the photo ("Lädt …", a read error; null: nothing).</summary>
    internal string? Status => _status.IsVisible ? _status.Text : null;

    /// <summary>The stage shows the photo developed at its full size with the current settings.</summary>
    internal bool ShowsFullSize => _full is { } full && full.Settings == _settings && ReferenceEquals(_stage.Source, full.Bitmap);

    /// <summary>"Volle Auflösung wird gerechnet …" shows.</summary>
    internal bool IsLoadingFullSize => _fullLoading.IsVisible;

    /// <summary>The photo the picture on the stage was developed from (tests).</summary>
    internal long? DevelopedId { get; private set; }

    /// <summary>A change of the photo is being written (also the one the view writes when it leaves, e.g. with its window).</summary>
    internal bool IsSaving => !_saving.IsCompleted;

    /// <summary>The last showing of a photo (tests wait for it).</summary>
    internal Task Showing { get; private set; } = Task.CompletedTask;

    /// <summary>The last develop task (tests wait for it).</summary>
    internal Task Rendering { get; private set; } = Task.CompletedTask;

    /// <summary>The last develop at full size (tests wait for it).</summary>
    internal Task FullRendering { get; private set; } = Task.CompletedTask;

    /// <summary>The last computing of the looks (tests wait for it).</summary>
    internal Task LooksShown { get; private set; } = Task.CompletedTask;

    /// <summary>The last question to the assistant (tests wait for it).</summary>
    internal Task Asking { get; private set; } = Task.CompletedTask;

    /// <summary>Develops the photo for the stage in place of <see cref="DevelopService.RenderAsync"/> (tests: a develop that waits or fails).</summary>
    internal static Func<PhotoRecord, DevelopSettings, Task<DevelopResult>>? DevelopForTests { get; set; }

    /// <summary>Develops the photo at its full size in place of <see cref="DevelopService.RenderFullAsync"/> (tests: a develop that waits or fails).</summary>
    internal static Func<PhotoRecord, DevelopSettings, CancellationToken, Task<DevelopResult>>? DevelopFullForTests { get; set; }

    /// <summary>The photo shown belongs to the library that is open (after a switch of the library nothing of it is developed or written).</summary>
    private bool IsOwnLibrary => _photoLibrary is not null && LibraryService.Current?.Id == _photoLibrary;

    private bool IsLooksShown => _photo is not null && _isPanelOpen && _tabs.SelectedItem == _looksTab;

    /// <summary>"Verbessern" is open: its looks take the place of the filmstrip.</summary>
    private bool IsEnhanceOpen => _isPanelOpen && _tabs.SelectedItem == _enhanceTab;

    private bool IsAssistantShown => _isPanelOpen && _tabs.SelectedItem == _assistantTab;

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
            Showing = ShowPhotoAsync(photo);
        }

        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Waits until the changes are written to the XMP file of the photo – of the library the photo belongs to, never of another one. A save under way is waited
    /// for first; what a save brings back (saved, an error) counts only for the photo it was for.
    /// </summary>
    public async Task FlushAsync()
    {
        _saveTimer.Stop();
        while (!_saving.IsCompleted)
        {
            await _saving;
        }

        if (_photo is not { } photo || _settings == _saved || !LibraryService.CanWrite || !IsOwnLibrary)
        {
            ShowSaveState();
            return;
        }

        // the photo, its version and what was written last are taken in one step, after the save before: nothing of this save lands on another photo
        var settings = _settings;
        var from = _saved;
        var version = _showVersion;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saving = done.Task;
        _isSaving = true;
        ShowSaveState();
        try
        {
            // only what the view changed since the last save goes onto what the library has now: values the index does not know yet stay
            await DevelopService.SaveAsync(photo.Id, settings, from);
            if (version == _showVersion)
            {
                _saved = settings;
                _saveError = null;
                if (_toastIsSaveError)
                {
                    HideToast();
                }
            }
        }
        catch (BusinessException exception)
        {
            if (version == _showVersion)
            {
                _saveError = exception.Message;
                Toast(exception.Message, InfoSeverity.Error, isSaveError: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            if (version == _showVersion)
            {
                _saveError = exception.Message;
                Toast(F("Die Entwicklung konnte nicht gespeichert werden: {0}", "The development could not be saved: {0}", exception.Message), InfoSeverity.Error, isSaveError: true);
            }
        }
        finally
        {
            _isSaving = false;
            ShowSaveState();
            done.TrySetResult();
        }
    }

    /// <summary>The view is left (another page, another library): a crop not taken is dropped, a question to the assistant is cancelled, the changes are written.</summary>
    public async Task LeaveAsync()
    {
        _renderOnReturn |= _stage.IsCropping;
        EndCrop(apply: false, render: false);
        _asking?.Cancel();
        _fullTimer.Stop();
        _looksTimer.Stop();
        await FlushAsync();
    }

    // ---------------------------------------------------------------------------------------------------------------- layout

    private Control BuildLayout()
    {
        // the bar above: back, photos, name | undo, redo | turn, mirror, crop | compare | saved | panel
        var back = IconButton("back", T("Zurück zum Raster (Esc)", "Back to the grid (Esc)"));
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        _undo.Click += (_, _) => Undo(-1);
        _redo.Click += (_, _) => Undo(1);
        _rotateLeft.Click += (_, _) => Turn(-1);
        _rotateRight.Click += (_, _) => Turn(1);
        _flip.IsCheckedChanged += (_, _) =>
        {
            if (!_isShowingFlip && (_flip.IsChecked == true) != _settings.FlipHorizontal && !_stage.IsCropping)
            {
                ChangeNow(_settings.Mirrored());
            }

            ShowFlip();
        };
        _crop.Click += (_, _) => StartCrop();
        _copy.Click += async (_, _) => await SaveCopyAsync();
        _openInMatPhoto.Click += (_, _) =>
        {
            if (_photo is { } photo && IsOwnLibrary && CatalogService.WebUrl(photo) is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _openInMatPixel.Click += async (_, _) => await OpenInMatPixelAsync();
        _openInGroup.Children.Add(_openInMatPixel);
        _openInGroup.Children.Add(_openInMatPhoto);
        _openInGroup.Children.Add(Separator());
        _saveChip.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _saveIcon, _saveText } };
        AutomationProperties.SetName(_saveChip, T("Gespeichert", "Saved"));

        var top = new DockPanel { Margin = new Thickness(10, 8, 12, 8) };
        top.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { back, _previous, _next } }, Dock.Left));
        top.Children.Add(Ui.Docked(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _undo, _redo, Separator(), _rotateLeft, _rotateRight, _flip, _crop, Separator(), _compare, Separator(), _openInGroup, _saveChip, Spacer(4), _panelToggle },
        }, Dock.Right));
        top.Children.Add(new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _name, _detail } });

        // the stage: the photo with what the view says over it
        var stageFrame = new Border { Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true };
        stageFrame.Use(Border.BackgroundProperty, "Mat.Bg2");
        BuildCropBar();
        BuildToast();
        stageFrame.Child = new Panel { Children = { _stage, _status, _fullLoading, _toast } };

        // the bar below: marks | filmstrip, zoom
        var zoomOut = IconButton("zoom-out", T("Verkleinern (−)", "Zoom out (−)"));
        var zoomIn = IconButton("zoom-in", T("Vergrößern (+)", "Zoom in (+)"));
        zoomOut.Click += (_, _) => _stage.ZoomBy(1 / 1.25);
        zoomIn.Click += (_, _) => _stage.ZoomBy(1.25);
        _zoomText.Themed("MatButton.Ghost");
        ToolTip.SetTip(_zoomText, T("Einpassen oder 100 % (Z, Doppelklick aufs Foto)", "Fit or 100% (Z, double-click the photo)"));
        AutomationProperties.SetName(_zoomText, "Zoom");
        _zoomText.Click += (_, _) => _stage.ToggleZoom();
        _filmstripGroup.Children.Add(_filmstripToggle);
        _filmstripGroup.Children.Add(Separator());
        var bottom = _bottom;
        bottom.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _filmstripGroup, zoomOut, _zoomText, zoomIn } }, Dock.Right));
        bottom.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { _rating, _flag, _label } });

        _filmstrip.Themed("MatList");
        _filmstrip.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        _filmstrip.ItemTemplate = new FuncDataTemplate<PhotoRecord>((photo, _) => photo is null ? new Panel() : new FilmstripTile(photo), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_filmstrip, ScrollBarVisibility.Disabled);
        _filmstrip.SelectionChanged += (_, _) =>
        {
            // the filmstrip holds ids of the library of the photo shown: after a switch of the library they are another library's
            if (!_isSelecting && _filmstrip.SelectedItem is PhotoRecord photo && photo.Id != _photo?.Id && IsOwnLibrary)
            {
                Showing = ShowPhotoAsync(photo);
            }
        };
        _filmstripHost.Child = _filmstrip;

        var left = new DockPanel();
        left.Children.Add(Ui.Docked(_filmstripHost, Dock.Bottom));
        left.Children.Add(Ui.Docked(_lookStrip, Dock.Bottom));
        left.Children.Add(Ui.Docked(_bottom, Dock.Bottom));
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
        ToolTip.SetTip(_reset, T("Die ganze Entwicklung zurücksetzen (Zuschnitt und Drehung bleiben)", "Reset the whole development (crop and rotation stay)"));
        _reset.Click += (_, _) => ResetTone();
        _export.Click += async (_, _) =>
        {
            await FlushAsync();
            if (_photo is not null && Ui.WindowOf(this) is { } window)
            {
                await ExportDialog.ShowAsync(window, [_photo.Id]);
            }
        };

        var hint = Ui.Text(T("Nicht-destruktiv: Das Original bleibt, wie es ist. Jede Änderung steht sofort in der XMP-Datei neben dem Foto – der MatPhoto-Server und MatPhoto auf deinen anderen Computern sehen sie. Ein entwickeltes Bild machen „Exportieren“ und „Kopie speichern“.",
                "Non-destructive: the original stays as it is. Every change goes straight into the XMP file beside the photo – the MatPhoto server and MatPhoto on your other computers see it. “Export” and “Save a copy” make a developed picture."),
            "MatText.Muted", MatTokens.Type.FsSm);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(6, 12, 6, 16);
        _enhanceTab.Content = Scroll(_enhance);
        _editTab.Content = Scroll(new StackPanel { Children = { _panel, hint } });

        _savePreset.Margin = new Thickness(0, 4, 0, 12);
        _savePreset.Click += (_, _) =>
        {
            // never a preset of a development the library could not confirm: it may lack values, and applying it would write 0 over them
            if (_doubt is null)
            {
                Ui.MainOf(this)?.ShowDevelopPresetForm(null, _settings.ToneOnly());
            }
        };
        ShowPresetState();
        _looks.Footer = _savePreset;
        _looksTab.Content = _looks;

        BuildAssistant();
        _tabs.Items.Add(_enhanceTab);
        _tabs.Items.Add(_editTab);
        _tabs.Items.Add(_looksTab);
        _tabs.Items.Add(_assistantTab);

        // the space a tab leaves for the next one is of no use behind the last: without it the four names stand in one line
        _assistantTab.Margin = new Thickness(0, 0, -20, 0);
        _tabs.SelectedItem = _enhanceTab;

        // where it is saved, in words – not only in the tool tip of the chip
        _saveWhere.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var head = new StackPanel { Spacing = 8, Margin = new Thickness(14, 12, 10, 0) };
        head.Children.Add(new Border { Child = _histogram, CornerRadius = new CornerRadius(8), ClipToBounds = true }.Use(Border.BackgroundProperty, "Mat.Surface2"));
        head.Children.Add(_saveWhere);
        // "Kopie speichern" makes another photo – down here with Exportieren, not beside the chip that says the development is saved
        ToolTip.SetTip(_copy, T("Das entwickelte Foto als JPEG neben das Original ins Album legen – für Programme, die die Entwicklung nicht lesen", "Put the developed photo as a JPEG beside the original into the album – for programs that do not read the development"));
        var foot = new WrapPanel { Margin = new Thickness(14, 8, 10, 10) };
        foreach (var button in new[] { _reset, _copy, _export })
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
        AutomationProperties.SetName(_wish, T("Was soll sich ändern?", "What should change?"));
        _stopAsking.IsVisible = false;
        _ask.Click += (_, _) => AskAssistant(_wish.Text ?? "");
        _stopAsking.Click += (_, _) => _asking?.Cancel();

        // Enter asks, Shift+Enter makes a new line: in the tunnel, before the text box takes Enter for a new line
        _wish.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                AskAssistant(_wish.Text ?? "");
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var ideas = new WrapPanel();
        foreach (var idea in new[] { T("Wärmer", "Warmer"), T("Mehr Drama", "More drama"), T("Himmel betonen", "Bring out the sky"), T("Wie ein alter Film", "Like an old film"), T("Heller und freundlicher", "Brighter and friendlier"), T("Kühle Abendstimmung", "Cool evening mood"), T("Schwarzweiß mit Kontrast", "Black & white with contrast") })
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
        _thinking.Children.Add(Ui.Text(T("Die KI schaut sich das Foto an … (ohne Grafikkarte bis zu einer Minute)", "The AI is looking at the photo … (up to a minute without a graphics card)"), "MatText.Muted", MatTokens.Type.FsSm));
        var intro = Ui.Text(T("Sag in eigenen Worten, wie das Foto werden soll (Enter fragt, Umschalt+Enter macht eine neue Zeile). Die KI sieht das Foto, wie es gerade entwickelt ist, und stellt die Regler – was du inzwischen änderst, bleibt; alles ist mit Strg+Z zurücknehmbar.",
                "Say in your own words how the photo should look (Enter asks, Shift+Enter starts a new line). The AI sees the photo as it is developed now and sets the sliders – what you change meanwhile stays; Ctrl+Z undoes everything."),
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
                Ui.Text(T("Ideen", "Ideas"), "MatText.FieldLabel"),
                ideas,
            },
        });
    }

    private void BuildCropBar()
    {
        _ratio.ItemsSource = Ratios.Select(ratio => ratio.Text).ToList();
        _ratio.SelectedIndex = 0;
        AutomationProperties.SetName(_ratio, T("Seitenverhältnis", "Aspect ratio"));
        AutomationProperties.SetName(_angle, T("Ausrichten", "Straighten"));
        _ratio.SelectionChanged += (_, _) => ApplyRatio();
        _swapRatio.Themed("MatButton.Ghost");
        ToolTip.SetTip(_swapRatio, T("Das Seitenverhältnis drehen: hoch statt quer und zurück (X)", "Turn the aspect ratio: portrait instead of landscape and back (X)"));
        AutomationProperties.SetName(_swapRatio, T("Hoch/Quer", "Portrait/Landscape"));
        _swapRatio.Click += (_, _) => SwapCropRatio();
        _angle.ValueChanged += (_, _) =>
        {
            _angleValue.Text = $"{_angle.Value.ToString("0.0", Formats.Culture)}°";
            if (_stage.IsCropping && Math.Abs(_angle.Value - _cropAngle) > 0.001)
            {
                // the straightening is part of the crop: kept apart from the settings until "Fertig"
                _cropAngle = _angle.Value;
                _ = RenderAsync();
            }
        };
        var straight = new Button { Content = "0°", Padding = new Thickness(8, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(straight, T("Gerade (0°)", "Straight (0°)"));
        AutomationProperties.SetName(straight, T("Gerade (0°)", "Straight (0°)"));
        straight.Click += (_, _) => _angle.Value = 0;
        var whole = new Button { Content = T("Ganzes Foto", "Whole photo"), Padding = new Thickness(10, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(whole, T("Kein Zuschnitt: der Rahmen über das ganze Foto", "No crop: the frame over the whole photo"));
        AutomationProperties.SetName(whole, T("Ganzes Foto (kein Zuschnitt)", "Whole photo (no crop)"));
        whole.Click += (_, _) =>
        {
            _ratio.SelectedIndex = 0;
            _stage.Crop.Ratio = null;
            _stage.Crop.Frame = new Rect(0, 0, 1, 1);
        };
        var cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancel.Click += (_, _) => EndCrop(apply: false);
        var done = Ui.Button("check", T("Fertig", "Done"), "MatButton.Primary");
        done.Click += (_, _) => EndCrop(apply: true);
        ToolTip.SetTip(cancel, T("Den Zuschnitt lassen, wie er war (Esc)", "Leave the crop as it was (Esc)"));
        ToolTip.SetTip(done, T("Den Rahmen und das Ausrichten übernehmen (Enter)", "Take the frame and the straightening (Enter)"));
        // the shape and the straightening wrap into two lines when the photo view is narrow; Abbrechen and Fertig stay at the right
        _cropBar.Child = new DockPanel
        {
            Children =
            {
                Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { cancel, done } }, Dock.Right),
                new WrapPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Margin = new Thickness(0, 2, 16, 2),
                            Children =
                            {
                                new MatIcon { Icon = "crop", Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
                                _ratio,
                                _swapRatio,
                                whole,
                            },
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Margin = new Thickness(0, 2, 0, 2),
                            Children =
                            {
                                new MatIcon { Icon = "ruler", Size = 16, VerticalAlignment = VerticalAlignment.Center },
                                _angle,
                                _angleValue,
                                straight,
                            },
                        },
                    },
                },
            },
        };
        _cropBar.Use(Border.BackgroundProperty, "Mat.Surface2");
    }

    /// <summary>What the view says over the photo – with or without the panel: saved a copy, an error, the assistant done.</summary>
    private void BuildToast()
    {
        _toast.Use(Border.BackgroundProperty, "Mat.Surface");
        _toast.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
        _toastText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _toast.Child = new DockPanel { Children = { Ui.Docked(_toastIcon, Dock.Left), _toastText } };
        _toast.PointerPressed += (_, _) => HideToast();
        ToolTip.SetTip(_toast, T("Klicken zum Schließen", "Click to close"));

        var loading = Ui.Text(T("Volle Auflösung wird gerechnet …", "Rendering full resolution …"), null, MatTokens.Type.FsSm);
        loading.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _fullLoading.Use(Border.BackgroundProperty, "Mat.Surface");
        _fullLoading.Use(Border.BorderBrushProperty, "Mat.Border");
        _fullLoading.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new Controls.Spinner { Width = 14, Height = 14 }, loading } };
    }

    /// <summary>
    /// Shows or hides the panel "Bearbeiten" and the filmstrip (both hidden: the photo only, and the menu of the app folds for the moment). While "Verbessern" is
    /// open its looks stand where the filmstrip is, and the foot of the panel has only what that simple page needs.
    /// </summary>
    internal void ShowPanels(bool panel, bool filmstrip)
    {
        _isPanelOpen = panel;
        _isFilmstripOpen = filmstrip;
        _side.IsVisible = panel;
        var enhance = IsEnhanceOpen;
        var filmstripReturns = filmstrip && !enhance && !_filmstripHost.IsVisible;
        _lookStrip.IsVisible = enhance;
        _filmstripGroup.IsVisible = !enhance;
        _filmstripHost.IsVisible = filmstrip && !enhance;
        _copy.IsVisible = !enhance;
        // the plain look by its name: a cleared theme keeps the colours of the one before
        _export.Theme = enhance ? Ui.Theme("MatButton.Primary") : Application.Current!.FindResource(typeof(Button)) as ControlTheme;
        _panelToggle.IsChecked = panel;
        _filmstripToggle.IsChecked = filmstrip;
        _main?.SetPhotoOnly(!panel && !filmstrip);
        if (filmstripReturns)
        {
            // photos were changed while it was away
            Dispatcher.UIThread.Post(ScrollFilmstrip, DispatcherPriority.Loaded);
        }

        _ = ShowLooksAsync();
    }

    // ---------------------------------------------------------------------------------------------------------------- photos

    private async Task ShowPhotoAsync(PhotoRecord photo)
    {
        // another photo: a crop that was not taken and a question about the photo before are dropped, its changes are written
        var load = ++_loadVersion;
        var library = LibraryService.Current?.Id;
        EndCrop(apply: false, render: false);
        _asking?.Cancel();
        await FlushAsync();
        if (load != _loadVersion)
        {
            return;
        }

        var record = CatalogService.Find(photo.Id) ?? photo;
        if (record.Kind == MediaKind.Video)
        {
            // a video of the filmstrip: the video view takes this place (the same list), what was changed here is written
            if (Ui.MainOf(this) is { } main && IsOwnLibrary)
            {
                main.ShowItem(record.Id, _photos, replace: true);
            }

            return;
        }

        // (MatPhoto is asked for the photo: the index takes its answer, so the record is found again; what the library cannot confirm now comes from the index)
        var reading = await DevelopService.ReadAsync(record.Id);
        var settings = reading.Settings;
        record = CatalogService.Find(photo.Id) ?? record;

        // the photo before is shown until here (reading the development of this one can take a moment): what was changed on it meanwhile is written too, and a
        // save of it still under way ends first – a change back to the saved value meanwhile (an undo) is written after it
        while (load == _loadVersion && (_settings != _saved || !_saving.IsCompleted) && IsOwnLibrary && LibraryService.CanWrite)
        {
            var pending = _settings;
            await FlushAsync();
            if (_settings == pending && _saved != pending)
            {
                // not written: the error says so over the photo
                break;
            }
        }

        if (load != _loadVersion || LibraryService.Current?.Id != library)
        {
            return;
        }

        // a crop or a question started on the photo before meanwhile is dropped; then the photo shown changes in one step with what tells it apart
        EndCrop(apply: false, render: false);
        _asking?.Cancel();
        _photo = record;
        _showVersion++;
        _photoLibrary = library;
        _renderOnReturn = false;
        _pixelSize = null;
        _settings = _saved = settings;
        _doubt = reading.Doubt;
        _saveError = null;
        _history.Clear();
        _history.Add(_settings);
        _historyIndex = 0;
        _mergeKey = null;
        _look = null;
        _looks.ShowActive(null);
        _looksStale = _lookStripStale = true;
        _lookStrip.Clear();
        _beforeSettings = null;
        _stage.ShowBefore(null);
        _histogram.Show(null);
        DevelopedId = null;
        _full = null;
        _preview = null;
        _fullFailed = null;
        _previewWidth = 0;
        _fullTimer.Stop();
        CancelOutdatedFull(photoChanged: true);
        _fullLoading.IsVisible = false;
        _assistantMessage.Hide();
        ShowSettings();
        _assistantTab.IsVisible = AiService.CanDescribe && LibraryService.CanWrite;
        if (!_assistantTab.IsVisible && _tabs.SelectedItem == _assistantTab)
        {
            _tabs.SelectedItem = _editTab;
        }

        _name.Text = record.FileName;
        _detail.Text = $"{record.TakenDate.ToString("g", Formats.Culture)} · {record.AlbumPath}";
        ShowFlip();
        ShowMarks();
        ShowSaveState();
        ShowEditing();
        ShowPresetState();
        ShowOpenIn();
        if (_doubt is not null)
        {
            ToastDoubt();
        }
        else if (_toastIsDoubt)
        {
            HideToast();
        }

        _isSelecting = true;
        _filmstrip.SelectedItem = _photos.FirstOrDefault(each => each.Id == record.Id);
        ScrollFilmstrip();
        _isSelecting = false;

        // the preview of the cache comes first; the size of the original's pixels and its develop follow
        _status.Text = T("Lädt …", "Loading …");
        _status.IsVisible = true;
        _stage.Show(PhotoImages.Cached(record), PhotoSizeOf(_settings), fit: true);
        var preview = await PhotoImages.PreviewAsync(record, CancellationToken.None);
        if (load == _loadVersion && preview is not null && DevelopedId is null && !_stage.IsCropping)
        {
            _stage.Show(preview, PhotoSizeOf(_settings));
            _status.IsVisible = false;
        }

        if (load != _loadVersion)
        {
            return;
        }

        var pixelSize = await PixelSizeAsync(record);
        if (load != _loadVersion)
        {
            return;
        }

        // the true shape of the photo: the develop shows it, and a crop started meanwhile measures its ratio in it (FollowPhotoShape)
        _pixelSize = pixelSize;
        await RenderAsync();
        if (load == _loadVersion)
        {
            await ShowLooksAsync();
        }
    }

    /// <summary>The photo shown is in sight in the filmstrip.</summary>
    private void ScrollFilmstrip()
    {
        if (_filmstripHost.IsVisible && _filmstrip.SelectedItem is { } photo)
        {
            _filmstrip.ScrollIntoView(photo);
        }
    }

    /// <summary>The size of the original's pixels, upright (null: it cannot be read – the index's size is taken).</summary>
    private static async Task<Size?> PixelSizeAsync(PhotoRecord photo)
    {
        try
        {
            var (width, height) = await ThumbnailService.GetPixelSizeAsync(photo);
            return width > 0 && height > 0 ? new Size(width, height) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException)
        {
            Log.Warning($"Size of {photo.Path}: {exception.Message}");
            return null;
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

    /// <summary>
    /// Where the development is – in words, not only in the tool tip: saved in the XMP file beside the photo (in MatPhoto on the server) with the original
    /// unchanged, being saved, or not saved.
    /// </summary>
    private void ShowSaveState()
    {
        var file = _photo is null ? T("der XMP-Datei", "the XMP file") : $"{_photo.FileName}.xmp";
        var inMatPhoto = LibraryService.Current?.Kind == LibraryKind.MatPhoto;
        var where = inMatPhoto
            ? T("Automatisch gespeichert in MatPhoto (in der XMP-Datei neben dem Foto auf dem Server). Das Original bleibt unverändert.",
                "Saved automatically in MatPhoto (in the XMP file beside the photo on the server). The original stays unchanged.")
            : F("Automatisch gespeichert in „{0}“ neben dem Foto. Das Original bleibt unverändert.", "Saved automatically in “{0}” beside the photo. The original stays unchanged.", file);
        string icon, text, state, tip;
        if (!LibraryService.CanWrite)
        {
            (icon, text, state) = ("lock", T("Nur lesen", "Read only"), "Info");
            tip = T("Diese Bibliothek ist schreibgeschützt: du kannst das Foto ansehen, aber nicht entwickeln, drehen, zuschneiden, mit einem Look versehen oder als Kopie speichern.",
                "This library is read only: you can view the photo, but not develop, rotate, crop, give it a look or save a copy.");
            where = T("Nur lesen: Diese Bibliothek ist schreibgeschützt.", "Read only: this library is write-protected.");
        }
        else if (_saveError is not null)
        {
            (icon, text, state) = ("alert", T("Nicht gespeichert", "Not saved"), "Danger");
            tip = F("Die Entwicklung konnte nicht gespeichert werden: {0}", "The development could not be saved: {0}", _saveError);
        }
        else if (_isSaving || _settings != _saved)
        {
            (icon, text, state) = ("refresh", T("Speichert …", "Saving …"), "Info");
            tip = T("Die Entwicklung wird in einem Moment gespeichert.", "The development will be saved in a moment.");
        }
        else
        {
            (icon, text, state) = ("check", T("Gespeichert · Original unverändert", "Saved · original unchanged"), "Success");
            tip = inMatPhoto
                ? T("Gespeichert in MatPhoto – in der XMP-Datei neben dem Foto auf dem Server. Das Original bleibt unverändert; MatPhoto und deine anderen Computer zeigen das Foto entwickelt.",
                    "Saved in MatPhoto – in the XMP file beside the photo on the server. The original stays unchanged; MatPhoto and your other computers show the photo developed.")
                : F("Gespeichert in {0} neben dem Foto. Das Original bleibt unverändert – der MatPhoto-Server und MatPhoto auf deinen anderen Computern sehen die Entwicklung.",
                    "Saved in {0} beside the photo. The original stays unchanged – the MatPhoto server and MatPhoto on your other computers see the development.", file);
        }

        _saveIcon.Icon = icon;
        _saveText.Text = text;
        _saveWhere.Text = where;
        _saveChip.Use(Border.BackgroundProperty, $"Mat.{state}Bg");
        _saveIcon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _saveText.Use(TextBlock.ForegroundProperty, $"Mat.{state}Text");
        ToolTip.SetTip(_saveChip, tip + T("\nEin entwickeltes Bild machen „Exportieren“ und „Kopie speichern“.", "\n“Export” and “Save a copy” make a developed picture."));
    }

    /// <summary>
    /// What can be used now: a library without write access only shows (every control that would change something rests); while the crop frame is on the photo
    /// only the crop bar and leaving work.
    /// </summary>
    private void ShowEditing()
    {
        var canWrite = LibraryService.CanWrite && _photo is not null && IsOwnLibrary;
        var cropping = _stage.IsCropping;
        _side.IsEnabled = !cropping;
        _enhance.IsEnabled = _panel.IsEnabled = canWrite;
        _looks.CanApply = canWrite;
        _lookStrip.IsEnabled = canWrite && !cropping;
        _reset.IsEnabled = canWrite;
        _copy.IsEnabled = canWrite && !cropping && !_isCopying && _photo?.Kind == MediaKind.Photo;
        _rotateLeft.IsEnabled = _rotateRight.IsEnabled = _flip.IsEnabled = _crop.IsEnabled = _openInMatPixel.IsEnabled = canWrite && !cropping;
        _undo.IsEnabled = canWrite && !cropping && _historyIndex > 0;
        _redo.IsEnabled = canWrite && !cropping && _historyIndex < _history.Count - 1;
        _compare.IsEnabled = !cropping;
        _previous.IsEnabled = _next.IsEnabled = _filmstripHost.IsEnabled = !cropping;
    }

    /// <summary>
    /// "In MatPixel öffnen" shows in a library that can be changed (the copy goes there), "In MatPhoto öffnen" only for a photo of a MatPhoto library (the business layer
    /// gives it an address there).
    /// </summary>
    private void ShowOpenIn()
    {
        _openInMatPixel.IsVisible = IsOwnLibrary && MatPixelService.CanOpen(_photo);
        _openInMatPhoto.IsVisible = _photo is { } photo && IsOwnLibrary && CatalogService.WebUrl(photo) is not null;
        _openInGroup.IsVisible = _openInMatPixel.IsVisible || _openInMatPhoto.IsVisible;
    }

    internal Button OpenInMatPixelButton => _openInMatPixel;

    internal Button OpenInMatPhotoButton => _openInMatPhoto;

    /// <summary>"In MatPhoto öffnen" is in the bar.</summary>
    internal bool IsOpenInMatPhotoShown => _openInMatPhoto.IsVisible;

    /// <summary>The mirror button says whether the photo is mirrored.</summary>
    private void ShowFlip()
    {
        _isShowingFlip = true;
        _flip.IsChecked = _settings.FlipHorizontal;
        _isShowingFlip = false;
    }

    private void Toast(string message, InfoSeverity severity, bool isSaveError = false)
    {
        var (state, icon) = severity switch
        {
            InfoSeverity.Success => ("Success", "check-circle"),
            InfoSeverity.Warning => ("Warning", "alert"),
            InfoSeverity.Error => ("Danger", "x-circle"),
            _ => ("Info", "info"),
        };
        _toastIcon.Icon = icon;
        _toastIcon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _toastText.Text = message;
        _toast.IsVisible = true;
        _toastIsSaveError = isSaveError;
        _toastIsDoubt = false;
        _toastTimer.Stop();

        // a note of work in progress stays until the result replaces it; a result goes after a moment, an error after a longer one
        if (severity != InfoSeverity.Info || !message.EndsWith('…'))
        {
            _toastTimer.Interval = TimeSpan.FromSeconds(severity is InfoSeverity.Error or InfoSeverity.Warning ? 10 : 4);
            _toastTimer.Start();
        }
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        _toast.IsVisible = false;
        _toastIsSaveError = false;
        _toastIsDoubt = false;
    }

    /// <summary>Says over the photo that its development may be incomplete (<see cref="_doubt"/>) and why no preset is made of it now.</summary>
    private void ToastDoubt()
    {
        Toast(F("{0} „Als Vorgabe speichern“ geht, sobald sie vollständig gelesen ist.", "{0} “Save as preset” works once it has been read completely.", _doubt), InfoSeverity.Warning);
        _toastIsDoubt = true;
    }

    /// <summary>"Als Vorgabe speichern …" rests while the development the view started from is not confirmed.</summary>
    private void ShowPresetState()
    {
        _savePreset.IsEnabled = _doubt is null;
        ToolTip.SetTip(_savePreset, _doubt is null
            ? T("Die Entwicklung dieses Fotos als eigene Vorgabe speichern (ohne Zuschnitt) – sie steht dann bei den Looks und in der MatCloud",
                "Save the development of this photo as your own preset (without the crop) – it then appears with the looks and in MatCloud")
            : F("{0} Als Vorgabe geht sie, sobald sie vollständig gelesen ist.", "{0} It can become a preset once it has been read completely.", _doubt));
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => Ui.Post(() => _ = ConfirmAsync());

    private void OnLibraryStatus(object? sender, LibraryStatus status)
    {
        if (status.State == LibraryState.Ready)
        {
            Ui.Post(() => _ = ConfirmAsync());
        }
    }

    /// <summary>
    /// Reads a development the library could not confirm again (the library changed, MatPhoto is back). Once the library confirms it while nothing waits to be
    /// saved, the view takes it – when the person changed nothing yet (it may hold values the index did not know), or when it is what the view shows anyway –
    /// and "Als Vorgabe speichern" works again. A view that changed a development the library confirms differently stays as it is until the photo is opened
    /// again: its steps were reckoned from what the index had.
    /// </summary>
    private async Task ConfirmAsync()
    {
        if (_doubt is null || _isConfirming || _photo is not { } photo || !IsOwnLibrary || _stage.IsCropping)
        {
            return;
        }

        _isConfirming = true;
        try
        {
            var version = _showVersion;
            var reading = await DevelopService.ReadAsync(photo.Id);
            if (!reading.IsConfirmed || version != _showVersion || _doubt is null || _stage.IsCropping || _settings != _saved || !_saving.IsCompleted
                || (_history.Count > 1 && reading.Settings != _saved))
            {
                return;
            }

            _doubt = null;
            ShowPresetState();
            if (_toastIsDoubt)
            {
                HideToast();
            }

            if (reading.Settings != _settings)
            {
                _settings = _saved = reading.Settings;
                _history.Clear();
                _history.Add(_settings);
                _historyIndex = 0;
                _mergeKey = null;
                ShowSettings();
                ShowFlip();
                ShowSaveState();
                ShowEditing();
                LooksChanged();
                await RenderAsync();
            }
        }
        finally
        {
            _isConfirming = false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- changes

    /// <summary>The settings of the photo in both panels, and the look they are in the row below the photo.</summary>
    private void ShowSettings()
    {
        _enhance.Settings = _settings;
        _panel.Settings = _settings;
        _lookStrip.ShowActive(_look, _settings);
    }

    /// <summary>
    /// A change in "Verbessern" or "Bearbeiten" shows in the other one too – and in the panel it came from, unless a slider is being dragged there (it stays under
    /// the pointer).
    /// </summary>
    private void OnPanelChanged(SliderPanel panel, DevelopChange change)
    {
        OnChanged(change.Settings, immediate: change.Slider is null, mergeKey: change.Slider);
        if (change.Slider is null)
        {
            ShowSettings();
            return;
        }

        SliderPanel other = panel == _enhance ? _panel : _enhance;
        other.Settings = _settings;
        _lookStrip.ShowActive(_look, _settings);
    }

    /// <summary>"Zurücksetzen": the photo without its development (crop and turn stay).</summary>
    private void ResetTone() => ChangeNow(_settings.WithToneOf(DevelopSettings.Default));

    /// <summary>
    /// A change of the settings: shown at once, written a moment later (<paramref name="immediate"/>: at once). Consecutive steps of the same slider
    /// (<paramref name="mergeKey"/>) within a moment are one step of the history; a button, a switch or another slider is a step of its own.
    /// </summary>
    private void OnChanged(DevelopSettings settings, bool immediate = false, bool keepsLook = false, string? mergeKey = null)
    {
        if (_photo is null || !IsOwnLibrary || !LibraryService.CanWrite)
        {
            return;
        }

        var before = _settings;
        _settings = DevelopService.Validate(settings);
        if (_settings == before)
        {
            return;
        }

        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }

        if (!immediate && mergeKey is not null && mergeKey == _mergeKey && _sinceChange.ElapsedMilliseconds < 800 && _history.Count > 1)
        {
            _history[^1] = _settings;
        }
        else
        {
            _history.Add(_settings);
        }

        _historyIndex = _history.Count - 1;
        _mergeKey = immediate ? null : mergeKey;
        _sinceChange.Restart();
        if (!keepsLook && _look is not null)
        {
            _look = null;
            _looks.ShowActive(null);
        }

        if (!SameGeometry(before, _settings))
        {
            LooksChanged();
        }

        ShowFlip();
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
        ShowEditing();
    }

    /// <summary>A change of a button or a key: a step of its own, saved at once, shown in the panel.</summary>
    private void ChangeNow(DevelopSettings settings)
    {
        if (!LibraryService.CanWrite)
        {
            return;
        }

        OnChanged(settings, immediate: true);
        ShowSettings();
    }

    /// <summary>Turns the photo as it is seen; the crop stays on the same part of it.</summary>
    private void Turn(int quarters)
    {
        if (!_stage.IsCropping)
        {
            ChangeNow(_settings.Turned(quarters));
        }
    }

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
        ShowSettings();
        _looks.ShowActive(choice);
    }

    private void StrengthOfLook(double strength)
    {
        if (_look is null)
        {
            return;
        }

        OnChanged(LookService.Apply(_lookBase, _look.Settings, strength), keepsLook: true, mergeKey: "look-strength");
        ShowSettings();
    }

    private void Undo(int delta)
    {
        var index = _historyIndex + delta;
        if (index < 0 || index >= _history.Count || _photo is null || _stage.IsCropping || !IsOwnLibrary)
        {
            return;
        }

        var before = _settings;
        _historyIndex = index;
        _settings = _history[index];
        _mergeKey = null;
        _look = null;
        _looks.ShowActive(null);
        ShowSettings();
        if (!SameGeometry(before, _settings))
        {
            LooksChanged();
        }

        ShowFlip();
        _ = RenderAsync();
        _saveTimer.Stop();
        _saveTimer.Start();
        ShowSaveState();
        ShowEditing();
    }

    // ---------------------------------------------------------------------------------------------------------------- rendering

    /// <summary>
    /// Develops the photo shown with the current settings; while one develop runs the next waits, and only the newest settings are developed – also of a photo
    /// shown meanwhile, also when the photo before could not be read. The picture comes with its size, so the stage never stretches an older picture to a new
    /// shape.
    /// </summary>
    private async Task RenderAsync()
    {
        _fullTimer.Stop();
        CancelOutdatedFull();
        if (_photo is null || !IsOwnLibrary)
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
                if (_photo is not { } photo || !IsOwnLibrary)
                {
                    break;
                }

                // the photo and its version are taken in one step: whatever comes back counts only while this photo is shown
                var version = _showVersion;
                try
                {
                    if (!await DevelopShownAsync(photo, version))
                    {
                        // the photo changed while this develop ran: the one shown now is developed next
                        _renderPending = true;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                                      or Core.Imaging.ImageDecodeException)
                {
                    Log.Warning($"Develop of {photo.Path}: {exception.Message}");
                    if (version != _showVersion)
                    {
                        // the photo before could not be read: nothing of it shows over the photo shown now, which is developed next
                        _renderPending = true;
                        continue;
                    }

                    _status.Text = F("Das Foto kann nicht gelesen werden: {0}", "The photo cannot be read: {0}", exception.Message);
                    _status.IsVisible = true;
                    break;
                }
            }
            while (_renderPending);
        }
        finally
        {
            _isRendering = false;
            done.TrySetResult();
        }
    }

    /// <summary>Develops what the stage shows of the photo once (false: another photo is shown meanwhile – nothing of this develop shows).</summary>
    private async Task<bool> DevelopShownAsync(PhotoRecord photo, int version)
    {
        var settings = Shown();
        var cropView = _stage.IsCropping;
        var isOtherView = cropView || _isHoldingBefore;
        var result = await DevelopAsync(photo, settings);
        if (version != _showVersion)
        {
            result.Image.Dispose();
            return false;
        }

        if (!isOtherView)
        {
            _previewWidth = result.Image.Width;
        }

        var bitmap = PhotoImages.ToBitmap(result.Image);
        result.Image.Dispose();
        if (!isOtherView && KeepsFullPicture(settings, bitmap.PixelSize.Width))
        {
            // the sharp full size of older settings stays while the full size of these is developed; this preview shows when that is no longer wanted
            _preview = new DevelopedPicture(bitmap, settings);
        }
        else
        {
            _preview = null;
            _stage.Show(bitmap, PhotoSizeOf(settings), cropFrame: cropView);
            if (cropView)
            {
                FollowPhotoShape();
            }
            else if (_beforeSettings is { } before && !SameGeometry(before, settings))
            {
                // the picture before the development of another crop or turn never stands beside this one
                _beforeSettings = null;
                _stage.ShowBefore(null);
            }
        }

        _histogram.Show(result.Histogram);
        DevelopedId = photo.Id;
        _status.IsVisible = false;
        if (_stage.IsComparing && !_stage.IsCropping)
        {
            await RenderBeforeAsync(photo, version, settings);
        }

        ScheduleFull();
        return true;
    }

    /// <summary>Develops the photo at the size of the stage (tests can put a develop that waits or fails in its place).</summary>
    private static Task<DevelopResult> DevelopAsync(PhotoRecord photo, DevelopSettings settings) =>
        DevelopForTests?.Invoke(photo, settings) ?? DevelopService.RenderAsync(photo, settings);

    /// <summary>Develops the photo at its full size (tests can put a develop that waits or fails in its place).</summary>
    private static Task<DevelopResult> DevelopFullAsync(PhotoRecord photo, DevelopSettings settings, CancellationToken cancellationToken) =>
        DevelopFullForTests?.Invoke(photo, settings, cancellationToken) ?? DevelopService.RenderFullAsync(photo, settings, cancellationToken);

    /// <summary>
    /// Zoomed in past the pixels of the preview, a change keeps the sharp picture of the full size (of the same crop and turn) until the full size of the new
    /// settings is there – "Volle Auflösung wird gerechnet …" says so; the before view and the crop frame always show the preview.
    /// </summary>
    private bool KeepsFullPicture(DevelopSettings settings, int previewWidth)
    {
        if (_stage.IsFitted || _full is not { } full || !SameGeometry(full.Settings, settings) || _fullFailed == settings
            || previewWidth >= _stage.PictureRect.Width * _stage.DeviceScale * 0.95)
        {
            return false;
        }

        if (!ReferenceEquals(_stage.Source, full.Bitmap))
        {
            _stage.Show(full.Bitmap, PhotoSizeOf(full.Settings));
        }

        return true;
    }

    /// <summary>
    /// The full size of older settings stays on the stage only while the full size of the current ones is coming: zoomed out, or when that full size cannot be
    /// developed, the newest preview takes its place – the stage never keeps an older development.
    /// </summary>
    private void ShowPreviewInsteadOfOldFull()
    {
        if (_full is not { } full || full.Settings == _settings || !ReferenceEquals(_stage.Source, full.Bitmap) || WantsFull())
        {
            return;
        }

        if (_preview is { } preview && preview.Settings == _settings)
        {
            _stage.Show(preview.Bitmap, PhotoSizeOf(preview.Settings));
        }
        else
        {
            _ = RenderAsync();
        }
    }

    /// <summary>What the stage shows: the whole photo (with the straightening of the crop bar) while cropping, the photo before its development while V or \ is held, else the development.</summary>
    private DevelopSettings Shown()
    {
        if (_stage.IsCropping)
        {
            return _settings with { Angle = _cropAngle, CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 };
        }

        return _isHoldingBefore ? _settings.WithToneOf(DevelopSettings.Default) : _settings;
    }

    /// <summary>
    /// The photo without its tone on the crop and turn of the picture just shown (comparing) – never of other settings than the stage has; developed again only
    /// when the crop or turn changed.
    /// </summary>
    private async Task RenderBeforeAsync(PhotoRecord photo, int version, DevelopSettings shown)
    {
        var before = shown.WithToneOf(DevelopSettings.Default);
        if (before == _beforeSettings && _stage.BeforeSource is not null)
        {
            return;
        }

        var result = await DevelopAsync(photo, before);
        if (version != _showVersion)
        {
            result.Image.Dispose();
            return;
        }

        _stage.ShowBefore(PhotoImages.ToBitmap(result.Image));
        result.Image.Dispose();
        _beforeSettings = before;
    }

    private void OnZoomChanged()
    {
        _zoomText.Content = _stage.IsFitted ? T("Einpassen", "Fit") : F("{0:0} %", "{0:0}%", Math.Round(_stage.PixelScale * 100));

        // zoomed in again: the full size of these settings, when it is there already, comes back at once
        if (!_stage.IsFitted && !_stage.IsCropping && !_isHoldingBefore && _full is { } full && full.Settings == _settings
            && !ReferenceEquals(_stage.Source, full.Bitmap))
        {
            _stage.Show(full.Bitmap, PhotoSizeOf(full.Settings));
        }

        ScheduleFull();
        ShowPreviewInsteadOfOldFull();
    }

    /// <summary>
    /// The full size of the current settings is wanted: zoomed in further than the preview has pixels of the screen, not shown yet, and not failed for these
    /// settings.
    /// </summary>
    private bool WantsFull() =>
        _photo is not null && IsOwnLibrary && !_stage.IsFitted && !_stage.IsCropping && !_isHoldingBefore && _full?.Settings != _settings && _fullFailed != _settings
        && _previewWidth > 0 && _previewWidth < _stage.PictureRect.Width * _stage.DeviceScale * 0.95;

    /// <summary>Zoomed in further than the preview has pixels: the photo is developed at its full size a moment later (one at a time, the newest settings win).</summary>
    private void ScheduleFull()
    {
        _fullTimer.Stop();
        var wanted = WantsFull();
        _fullLoading.IsVisible = wanted;
        if (wanted)
        {
            _fullTimer.Start();
        }
    }

    private async Task RenderFullAsync()
    {
        if (_isRenderingFull)
        {
            _fullPending = true;
            return;
        }

        _isRenderingFull = true;
        var done = new TaskCompletionSource();
        FullRendering = done.Task;
        PhotoRecord? photo = null;
        DevelopSettings? settings = null;
        var version = 0;
        try
        {
            do
            {
                _fullPending = false;
                if (_photo is not { } shown || !WantsFull())
                {
                    break;
                }

                photo = shown;
                version = _showVersion;
                settings = _settings;
                _fullDeveloping = settings;
                DevelopResult result;
                try
                {
                    result = await DevelopFullAsync(photo, settings, _fullCancel.Token);
                }
                catch (OperationCanceledException)
                {
                    // the settings or the photo changed meanwhile: the newest are developed next when they are still wanted
                    continue;
                }
                finally
                {
                    _fullDeveloping = null;
                }

                if (version != _showVersion || settings != _settings)
                {
                    result.Image.Dispose();
                    continue;
                }

                // the full size of the settings of now: kept for zooming in again also when the stage should not show it now (zoomed out, cropping, the before view)
                var bitmap = PhotoImages.ToBitmap(result.Image);
                result.Image.Dispose();
                var wanted = WantsFull();
                _full = new DevelopedPicture(bitmap, settings);
                if (wanted)
                {
                    _stage.Show(bitmap, PhotoSizeOf(settings));
                }

                _fullLoading.IsVisible = false;
            }
            while (_fullPending);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException or OutOfMemoryException)
        {
            // the sharp picture cannot be had for these settings: the preview of them shows (not tried again until they change); newer settings asked for
            // meanwhile are developed next
            Log.Warning($"Full size develop of {photo?.Path}: {exception.Message}");
            if (version == _showVersion)
            {
                _fullFailed = settings;
            }

            ScheduleFull();
            ShowPreviewInsteadOfOldFull();
        }
        finally
        {
            _isRenderingFull = false;
            done.TrySetResult();
        }
    }

    /// <summary>A full-size develop of settings that are no longer the current ones, or of the photo before, is cancelled.</summary>
    private void CancelOutdatedFull(bool photoChanged = false)
    {
        if (_fullDeveloping is not { } developing || (!photoChanged && developing == _settings))
        {
            return;
        }

        // not disposed: the develop under way may still look at its token
        _fullCancel.Cancel();
        _fullCancel = new CancellationTokenSource();
        _fullDeveloping = null;
    }

    /// <summary>Draws the looks that show – the gallery of their tab or the row below the photo – unless they are drawn already.</summary>
    private async Task ShowLooksAsync()
    {
        if (_photo is not { } photo || !IsOwnLibrary)
        {
            return;
        }

        if (IsLooksShown && _looksStale)
        {
            _looksStale = false;
            LooksShown = _looks.ShowAsync(photo, _settings);
        }
        else if (IsEnhanceOpen && _lookStripStale)
        {
            _lookStripStale = false;
            LooksShown = _lookStrip.ShowAsync(photo, _settings);
        }

        await LooksShown;
    }

    /// <summary>The looks need drawing again (another turn or crop, the own presets changed): a moment later when they show, else when their tab opens.</summary>
    private void LooksChanged()
    {
        _looksStale = _lookStripStale = true;
        if (IsLooksShown || IsEnhanceOpen)
        {
            _looksTimer.Stop();
            _looksTimer.Start();
        }
    }

    private void OnPresetsChanged(object? sender, EventArgs e) => Ui.Post(LooksChanged);

    // ---------------------------------------------------------------------------------------------------------------- crop

    /// <summary>
    /// Lays the crop frame on the whole photo (R, "Zuschneiden …"). Until "Fertig" nothing is saved – the frame and the straightening of the crop bar are kept
    /// apart from the settings –, and everything else that would change the development or the photo rests.
    /// </summary>
    internal void StartCrop()
    {
        if (_photo is null || _stage.IsCropping || !LibraryService.CanWrite || !IsOwnLibrary)
        {
            return;
        }

        _fullTimer.Stop();
        _fullLoading.IsVisible = false;
        _compare.IsChecked = false;

        // the frame goes on the whole photo, never on the picture before the development (V held when the crop started; V does nothing while cropping)
        _isHoldingBefore = false;
        _cropAngle = _settings.Angle;
        var whole = PhotoSizeOf(_settings with { CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 });
        _stage.Crop.PhotoAspect = whole.Width / whole.Height;
        _stage.Crop.Ratio = null;
        _stage.Crop.Frame = new Rect(_settings.CropLeft, _settings.CropTop, _settings.CropRight - _settings.CropLeft, _settings.CropBottom - _settings.CropTop);
        _isCropPortrait = _stage.Crop.PhotoAspect < 1;
        _ratio.SelectedIndex = 0;
        _swapRatio.IsEnabled = false;
        _angle.Value = _settings.Angle;
        _angleValue.Text = $"{_settings.Angle.ToString("0.0", Formats.Culture)}°";
        _stage.IsCropping = true;
        _cropBar.IsVisible = true;
        _bottom.IsVisible = false;
        ShowEditing();
        _ = RenderAsync();
    }

    /// <summary>
    /// Takes the frame and the straightening (Fertig, Enter) or leaves the crop as it was (Abbrechen, Esc, leaving the view or the photo – then without
    /// <paramref name="render"/>ing the photo again).
    /// </summary>
    internal void EndCrop(bool apply, bool render = true)
    {
        if (!_stage.IsCropping)
        {
            return;
        }

        var frame = _stage.Crop.Frame;
        _stage.IsCropping = false;
        _cropBar.IsVisible = false;
        _bottom.IsVisible = true;
        ShowEditing();
        var cropped = DevelopService.Validate(_settings with
        {
            Angle = _cropAngle,
            CropLeft = frame.Left,
            CropTop = frame.Top,
            CropRight = frame.Right,
            CropBottom = frame.Bottom,
        });
        if (apply && cropped != _settings)
        {
            ChangeNow(cropped);
        }
        else if (render)
        {
            _ = RenderAsync();
        }

        if (TopLevel.GetTopLevel(this) is not null)
        {
            Focus();
        }
    }

    /// <summary>
    /// The crop frame measures its ratio in the shape of the whole photo the stage shows: when that turns out other than it was when the crop started (the size of
    /// the original's pixels came later, the index knew it wrongly), the ratio follows – a chosen ratio is laid on again, and Hoch/Quer turns with the photo.
    /// </summary>
    private void FollowPhotoShape()
    {
        var shape = _stage.PhotoSize.Width / _stage.PhotoSize.Height;
        var before = _stage.Crop.PhotoAspect;
        if (!_stage.IsCropping || !double.IsFinite(shape) || shape <= 0 || Math.Abs(shape / before - 1) < 1e-6)
        {
            return;
        }

        _stage.Crop.PhotoAspect = shape;
        if (shape < 1 != before < 1)
        {
            _isCropPortrait = !_isCropPortrait;
        }

        if (_ratio.SelectedIndex > 0)
        {
            ApplyRatio();
        }
    }

    /// <summary>The aspect ratio chosen in the crop bar, upright or across as "Hoch/Quer" says.</summary>
    private void ApplyRatio()
    {
        if (!_stage.IsCropping || _ratio.SelectedIndex < 0)
        {
            return;
        }

        var chosen = Ratios[_ratio.SelectedIndex].Ratio;
        _swapRatio.IsEnabled = chosen is { } fixedRatio && fixedRatio != 1;
        double? ratio = chosen switch
        {
            null => null,
            0 => _stage.Crop.PhotoAspect,
            var value => value,
        };
        if (ratio is { } shape && Math.Abs(shape - 1) > 0.001 && shape > 1 == _isCropPortrait)
        {
            ratio = 1 / shape;
        }

        _stage.Crop.CentreRatio(ratio);
    }

    /// <summary>"Hoch/Quer" (X): the aspect ratio stands upright instead of across, and back.</summary>
    private void SwapCropRatio()
    {
        if (!_stage.IsCropping || !_swapRatio.IsEnabled)
        {
            return;
        }

        _isCropPortrait = !_isCropPortrait;
        ApplyRatio();
    }

    // ---------------------------------------------------------------------------------------------------------------- assistant, copy, marks

    private void AskAssistant(string wish)
    {
        if (_photo is not { } photo || _asking is not null || wish.Trim().Length == 0 || _stage.IsCropping || !IsOwnLibrary)
        {
            return;
        }

        Asking = AskAssistantAsync(photo, wish);
    }

    /// <summary>
    /// Asks the assistant about the photo as it is developed now. The answer comes late: it puts only the sliders the model changed on the settings the photo has
    /// then (what was changed meanwhile, a star too, stays). It counts only while the view still shows that photo of that library; leaving cancels the question.
    /// </summary>
    private async Task AskAssistantAsync(PhotoRecord photo, string wish)
    {
        var asking = _asking = new CancellationTokenSource();
        var version = _showVersion;
        var library = _photoLibrary;
        _assistantMessage.Hide();
        _ask.IsEnabled = false;
        _stopAsking.IsVisible = _thinking.IsVisible = true;
        bool StillShown() => !asking.IsCancellationRequested && version == _showVersion && library == LibraryService.Current?.Id && TopLevel.GetTopLevel(this) is not null;
        try
        {
            var adjustment = await AiService.AdjustAsync(photo, _settings, wish, asking.Token);
            if (!StillShown())
            {
                return;
            }

            ChangeNow(AiService.ApplyAdjustment(_settings, adjustment));
            var text = (adjustment.Note.Length > 0 ? adjustment.Note + "\n" : "") + string.Join(" · ", adjustment.Changes);
            _assistantMessage.Show(text, InfoSeverity.Success);
            if (!IsAssistantShown)
            {
                Toast(F("Der Assistent hat das Foto bearbeitet: {0}", "The assistant edited the photo: {0}", string.Join(" · ", adjustment.Changes)), InfoSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            if (version == _showVersion)
            {
                _assistantMessage.Show(T("Abgebrochen.", "Canceled."), InfoSeverity.Info);
            }
        }
        catch (Exception exception) when (exception is BusinessException or IOException or System.Text.Json.JsonException or Core.Imaging.ImageDecodeException
                                              or HttpRequestException)
        {
            if (StillShown())
            {
                _assistantMessage.Show(exception.Message, InfoSeverity.Error);
                if (!IsAssistantShown)
                {
                    Toast(F("Der Assistent konnte nicht helfen: {0}", "The assistant could not help: {0}", exception.Message), InfoSeverity.Error);
                }
            }
        }
        finally
        {
            asking.Dispose();
            if (ReferenceEquals(_asking, asking))
            {
                _asking = null;
                _ask.IsEnabled = true;
                _stopAsking.IsVisible = _thinking.IsVisible = false;
            }
        }
    }

    /// <summary>"Kopie speichern": one copy at a time; it shows in the filmstrip beside the original, and over the photo where it is.</summary>
    private async Task SaveCopyAsync()
    {
        if (_photo is not { } photo || _isCopying || !LibraryService.CanWrite || !IsOwnLibrary || _stage.IsCropping)
        {
            return;
        }

        _isCopying = true;
        ShowEditing();
        try
        {
            await FlushAsync();
            Toast(T("Die Kopie wird gerechnet …", "Rendering the copy …"), InfoSeverity.Info);
            var copy = await ExportService.SaveCopyAsync(photo.Id);
            Toast(F("„{0}“ liegt jetzt im Album neben dem Original.", "“{0}” is now in the album beside the original.", copy.FileName), InfoSeverity.Success);
            ShowInFilmstrip(copy, photo.Id);
        }
        catch (Exception exception) when (exception is BusinessException or IOException or UnauthorizedAccessException or Core.Platform.StorageException
                                              or Core.Imaging.ImageDecodeException)
        {
            Toast(F("Die Kopie konnte nicht gespeichert werden: {0}", "The copy could not be saved: {0}", exception.Message), InfoSeverity.Error);
        }
        finally
        {
            _isCopying = false;
            ShowEditing();
        }
    }

    /// <summary>A copy that is new or changed in the filmstrip: at its place, else beside its original.</summary>
    private void ShowInFilmstrip(PhotoRecord copy, long? original)
    {
        var photos = _photos.ToList();
        var known = photos.FindIndex(each => each.Id == copy.Id);
        var beside = photos.FindIndex(each => each.Id == original);
        if (!IsOwnLibrary || (known < 0 && beside < 0))
        {
            return;
        }

        if (known >= 0)
        {
            photos[known] = copy;
        }
        else
        {
            photos.Insert(beside + 1, copy);
        }

        _photos = photos;
        _isSelecting = true;
        _filmstrip.ItemsSource = _photos;
        _filmstrip.SelectedItem = _photos.FirstOrDefault(each => each.Id == _photo?.Id);
        _isSelecting = false;
    }

    /// <summary>The photo as it is developed now, in MatPixel: what the view changed is written first.</summary>
    private async Task OpenInMatPixelAsync()
    {
        if (_photo is not { } photo || !IsOwnLibrary || _photoLibrary is not { } library || _stage.IsCropping || Ui.MainOf(this) is not { } main)
        {
            return;
        }

        await FlushAsync();
        if (_saveError is null)
        {
            await main.OpenInMatPixelAsync(library, [photo.Id]);
        }
    }

    /// <summary>A copy came back from MatPixel: it shows in the filmstrip, and anew when it is the photo shown.</summary>
    internal void ShowCopy(MatPixelCopy taken)
    {
        if (!IsOwnLibrary || CatalogService.Find(taken.PhotoId) is not { } copy)
        {
            return;
        }

        ShowInFilmstrip(copy, taken.OriginalId);
        if (_photo?.Id == copy.Id && !_stage.IsCropping)
        {
            Showing = ShowPhotoAsync(copy);
        }
    }

    private async Task MarkAsync(Func<IReadOnlyCollection<long>, Task> change)
    {
        if (_photo is not { } photo || !LibraryService.CanWrite || !IsOwnLibrary)
        {
            return;
        }

        var version = _showVersion;
        try
        {
            await change([photo.Id]);

            // still the same photo shown (the record is new, the photo is the same – its development and a question to the assistant go on)
            if (version == _showVersion && _photo?.Id == photo.Id)
            {
                _photo = CatalogService.Find(photo.Id) ?? photo;
                ShowMarks();
            }
        }
        catch (BusinessException exception)
        {
            Toast(exception.Message, InfoSeverity.Error);
        }
    }

    private void Step(int delta)
    {
        // the photos of the filmstrip are the library's of the photo shown: after a switch of the library there is no next one
        if (_photo is null || _photos.Count == 0 || _stage.IsCropping || !IsOwnLibrary)
        {
            return;
        }

        var index = _photos.ToList().FindIndex(each => each.Id == _photo.Id);
        var next = Math.Clamp(index + delta, 0, _photos.Count - 1);
        if (next != index)
        {
            Showing = ShowPhotoAsync(_photos[next]);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- keys

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // a text box keeps its keys; Alt and AltGr (Ctrl+Alt) type characters on many keyboards – AltGr+ß is a backslash – and are never a shortcut here
        if (e.Source is TextBox || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_stage.IsCropping)
        {
            OnCropKey(e, command);
            return;
        }

        switch (e.Key)
        {
            case Key.Left when command:
                e.Handled = true;
                Turn(-1);
                return;
            case Key.Right when command:
                e.Handled = true;
                Turn(1);
                return;
            case Key.Left when e.Source is not Slider:
                e.Handled = true;
                Step(-1);
                return;
            case Key.Right when e.Source is not Slider:
                e.Handled = true;
                Step(1);
                return;
            case Key.OemBackslash or Key.Oem5 or Key.V when !command:
                e.Handled = true;
                if (!_isHoldingBefore)
                {
                    _isHoldingBefore = true;
                    _ = RenderAsync();
                }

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

    /// <summary>The keys of the crop: Enter Fertig, Esc Abbrechen, X Hoch/Quer – Enter on a button reached with Tab does that button instead.</summary>
    private void OnCropKey(KeyEventArgs e, bool command)
    {
        switch (e.Key)
        {
            case Key.Enter when e.Source is Button { IsFocused: true } button && button.Classes.Contains(":focus-visible"):
                return;
            case Key.Enter or Key.Escape:
                e.Handled = true;
                EndCrop(apply: e.Key == Key.Enter);
                return;
            case Key.X when !command:
                e.Handled = true;
                SwapCropRatio();
                return;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.OemBackslash or Key.Oem5 or Key.V && _isHoldingBefore)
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

    /// <summary>
    /// The size of the photo as developed at full resolution (turned and cropped) – what 100 % shows pixel for pixel and what the ratio of a crop is measured in:
    /// from the original's pixels, else from the index.
    /// </summary>
    private Size PhotoSizeOf(DevelopSettings settings)
    {
        var (width, height) = _pixelSize is { } pixels ? (pixels.Width, pixels.Height)
            : _photo is { Width: > 0, Height: > 0 } photo ? ((double)photo.Width, (double)photo.Height)
            : (3000.0, 2000.0);
        if (settings.Rotation % 2 == 1)
        {
            (width, height) = (height, width);
        }

        return new Size(Math.Max(1, width * (settings.CropRight - settings.CropLeft)), Math.Max(1, height * (settings.CropBottom - settings.CropTop)));
    }

    private static Button IconButton(string icon, string tip) => IconButton(new MatIcon { Icon = icon, Size = 18 }, tip);

    private static Button IconButton(Control icon, string tip)
    {
        var button = new Button { Content = icon, Padding = new Thickness(8, 6) }.Themed("MatButton.Ghost");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }

    private static ToggleButton IconToggle(string icon, string tip)
    {
        // quiet while off, the accent while on (the plain toggle is grey while off and looks pressed)
        var toggle = new ToggleButton { Content = new MatIcon { Icon = icon, Size = 18 } }.Themed("MatRibbon.Toggle");
        toggle.Padding = new Thickness(8, 6);
        toggle.MinHeight = 34;
        toggle.HorizontalContentAlignment = HorizontalAlignment.Center;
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

    /// <summary>The photo developed (at its full size, or as a preview), with the settings it was developed with.</summary>
    private sealed record DevelopedPicture(Bitmap Bitmap, DevelopSettings Settings);
}
