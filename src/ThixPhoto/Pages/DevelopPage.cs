using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MatDesktop;
using ThixPhoto.Controls;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Infrastructure;
using ThixPhoto.Core.Models;
using ThixPhoto.Dialogs;

namespace ThixPhoto.Pages;

/// <summary>
/// The develop view (Lightroom's Develop, Fotos' Bearbeiten): the photo large, the filmstrip of the view below it, at the right the histogram and the sliders. Every
/// change shows at once and is written to the XMP file of the photo a moment later (non-destructive: the original stays as it is). Keys: ← → the previous and next
/// photo, \ shows the photo before the development while held, Ctrl/Cmd+Z and +Y undo and redo, 0–5, P, X, U and 6–9 as in the grid, Esc back.
/// </summary>
public sealed class DevelopPage : UserControl
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _detail = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _beforeBadge = new() { Text = "Vorher", Margin = new Thickness(14), Padding = new Thickness(10, 4), IsVisible = false };
    private readonly RatingStars _rating = new(18);
    private readonly FlagButtons _flag = new();
    private readonly LabelPicker _label = new();
    private readonly ListBox _filmstrip = new() { Height = 104 };
    private readonly HistogramView _histogram = new();
    private readonly DevelopPanel _panel = new(withGeometry: true);
    private readonly ComboBox _preset = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Vorgabe anwenden …" };
    private readonly ToggleButton _before = new() { Content = new IconLabel { Icon = "eye", Text = "Vorher" } };
    private readonly InfoBar _message = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly List<DevelopSettings> _history = [];
    private IReadOnlyList<PhotoRecord> _photos = [];
    private PhotoRecord? _photo;
    private DevelopSettings _settings = DevelopSettings.Default;
    private DevelopSettings _saved = DevelopSettings.Default;
    private int _historyIndex = -1;
    private bool _isRendering;
    private bool _renderPending;
    private bool _isSelecting;
    private int _showVersion;

    public DevelopPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _status.Themed("MatText.Muted");
        _detail.Themed("MatText.Muted");
        _beforeBadge.Use(TextBlock.BackgroundProperty, "Mat.Overlay");
        _beforeBadge.Foreground = Brushes.White;
        _beforeBadge.HorizontalAlignment = HorizontalAlignment.Left;
        _beforeBadge.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(_image, "Foto");
        AutomationProperties.SetName(_filmstrip, "Filmstreifen");
        AutomationProperties.SetName(_preset, "Vorgabe anwenden");
        ToolTip.SetTip(_before, "Vorher zeigen (\\)");

        var back = Ui.Button("back", "Zurück");
        ToolTip.SetTip(back, "Zurück zum Raster (Esc)");
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        var previous = new Button { Content = new MatIcon { Icon = "chevron-left", Size = 18 } }.Themed("MatButton.Icon");
        var next = new Button { Content = new MatIcon { Icon = "chevron-right", Size = 18 } }.Themed("MatButton.Icon");
        AutomationProperties.SetName(previous, "Vorheriges Foto");
        AutomationProperties.SetName(next, "Nächstes Foto");
        previous.Click += (_, _) => Step(-1);
        next.Click += (_, _) => Step(1);
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center, Children = { _rating, _flag, _label } };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(20, 12, 20, 10) };
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { back, previous, next } });
        top.Children.Add(Ui.Cell(new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _name, _detail } }, 0, 1));
        marks.Margin = new Thickness(20, 10, 20, 0);
        marks.HorizontalAlignment = HorizontalAlignment.Center;

        var stage = new Border { Margin = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(12), ClipToBounds = true };
        stage.Use(Border.BackgroundProperty, "Mat.Bg2");
        stage.Child = new Panel { Children = { new Border { Child = _image, Padding = new Thickness(16) }, _status, _beforeBadge } };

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
        var filmstrip = new Border { Child = _filmstrip, Margin = new Thickness(20, 8, 20, 14) };

        var left = new DockPanel();
        left.Children.Add(Ui.Docked(top, Dock.Top));
        left.Children.Add(Ui.Docked(filmstrip, Dock.Bottom));
        left.Children.Add(Ui.Docked(marks, Dock.Bottom));
        left.Children.Add(stage);

        _panel.Changed += (_, settings) => OnChanged(settings);
        _before.IsCheckedChanged += (_, _) => _ = RenderAsync();
        _rating.Changed += (_, rating) => _ = MarkAsync(ids => CatalogService.SetRatingAsync(ids, rating));
        _flag.Changed += (_, flag) => _ = MarkAsync(ids => CatalogService.SetFlagAsync(ids, flag));
        _label.Changed += (_, label) => _ = MarkAsync(ids => CatalogService.SetLabelAsync(ids, label));
        _preset.SelectionChanged += (_, _) =>
        {
            if (_isSelecting || _preset.SelectedIndex < 0)
            {
                return;
            }

            var preset = PresetService.ListDevelop()[_preset.SelectedIndex];
            OnChanged(_settings.WithToneOf(preset.Settings), immediate: true);
            _panel.Settings = _settings;
            Dispatcher.UIThread.Post(() =>
            {
                _isSelecting = true;
                _preset.SelectedIndex = -1;
                _isSelecting = false;
            });
        };
        var savePreset = Ui.Button("save", "Als Vorgabe …");
        ToolTip.SetTip(savePreset, "Die Entwicklung dieses Fotos als Vorgabe speichern (ohne Zuschnitt)");
        savePreset.Click += (_, _) => Ui.MainOf(this)?.ShowDevelopPresetForm(null, _settings.ToneOnly());
        var reset = Ui.Button("restore", "Zurücksetzen");
        reset.Click += (_, _) =>
        {
            OnChanged(DevelopSettings.Default, immediate: true);
            _panel.Settings = _settings;
        };
        var export = Ui.Button("export", "Exportieren …");
        export.Click += async (_, _) =>
        {
            await FlushAsync();
            if (_photo is not null && Ui.WindowOf(this) is { } window)
            {
                await ExportDialog.ShowAsync(window, [_photo.Id]);
            }
        };

        var side = new StackPanel { Spacing = 10, Margin = new Thickness(18, 16, 14, 20) };
        side.Children.Add(new Border { Child = _histogram, CornerRadius = new CornerRadius(8), ClipToBounds = true }.Use(Border.BackgroundProperty, "Mat.Surface2"));
        side.Children.Add(_message);
        side.Children.Add(new WrapPanel { Children = { Spaced(_before), Spaced(reset), Spaced(export) } });
        side.Children.Add(new DockPanel { Children = { Ui.Docked(savePreset, Dock.Right), _preset } });
        savePreset.Margin = new Thickness(8, 0, 0, 0);
        side.Children.Add(_panel);
        var sideHost = new Border { Width = 340, BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { Content = side, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        sideHost.Use(Border.BorderBrushProperty, "Mat.Border");
        sideHost.Use(Border.BackgroundProperty, "Mat.NavBg");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(left);
        grid.Children.Add(Ui.Cell(sideHost, 0, 1));
        Content = grid;
        Focusable = true;

        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await FlushAsync();
        };
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DetachedFromVisualTree += async (_, _) => await FlushAsync();
    }

    public PhotoRecord? Photo => _photo;

    public DevelopSettings Settings => _settings;

    internal DevelopPanel Panel => _panel;

    internal ListBox Filmstrip => _filmstrip;

    /// <summary>The last develop task (tests wait for it).</summary>
    internal Task Rendering { get; private set; } = Task.CompletedTask;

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
            return;
        }

        var settings = _settings;
        try
        {
            await DevelopService.SaveAsync(photo.Id, settings);
            _saved = settings;
            _message.Hide();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Core.Platform.StorageException)
        {
            _message.Show($"Die Entwicklung konnte nicht gespeichert werden: {exception.Message}", InfoSeverity.Error);
        }
    }

    private async Task ShowPhotoAsync(PhotoRecord photo)
    {
        await FlushAsync();
        var version = ++_showVersion;
        _photo = CatalogService.Find(photo.Id) ?? photo;
        _settings = _saved = DevelopService.Get(photo.Id);
        _history.Clear();
        _history.Add(_settings);
        _historyIndex = 0;
        _panel.ImageAspect = Aspect(_photo, _settings);
        _panel.Settings = _settings;
        _panel.IsEnabled = LibraryService.CanWrite;
        _name.Text = _photo.FileName;
        _detail.Text = $"{_photo.TakenDate.ToString("dd.MM.yyyy HH:mm", Formats.German)} · {_photo.AlbumPath}";
        ShowMarks();
        _isSelecting = true;
        _filmstrip.SelectedItem = _photos.FirstOrDefault(each => each.Id == photo.Id);
        if (_filmstrip.SelectedItem is not null)
        {
            _filmstrip.ScrollIntoView(_filmstrip.SelectedItem);
        }

        _isSelecting = false;
        _preset.ItemsSource = PresetService.ListDevelop().Select(preset => preset.Group.Length > 0 ? $"{preset.Group} › {preset.Name}" : preset.Name).ToList();

        // the preview of the cache comes first; the develop of the original follows
        _status.Text = "Lädt …";
        _status.IsVisible = true;
        _image.Source = PhotoImages.Cached(_photo);
        var preview = await PhotoImages.PreviewAsync(_photo, CancellationToken.None);
        if (version == _showVersion && preview is not null)
        {
            _image.Source = preview;
            _status.IsVisible = false;
        }

        if (version == _showVersion)
        {
            await RenderAsync();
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

    private void OnChanged(DevelopSettings settings, bool immediate = false)
    {
        if (_photo is null)
        {
            return;
        }

        _settings = DevelopService.Validate(settings);
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }

        _history.Add(_settings);
        _historyIndex = _history.Count - 1;
        _panel.ImageAspect = Aspect(_photo, _settings);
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
    }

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
                var settings = _before.IsChecked == true ? DevelopSettings.Default : _settings;
                var result = await DevelopService.RenderAsync(photo, settings);
                if (!ReferenceEquals(photo, _photo))
                {
                    result.Image.Dispose();
                    break;
                }

                var bitmap = PhotoImages.ToBitmap(result.Image);
                result.Image.Dispose();
                _image.Source = bitmap;
                _histogram.Show(result.Histogram);
                _status.IsVisible = false;
                _beforeBadge.IsVisible = _before.IsChecked == true;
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

    private void Undo(int delta)
    {
        var index = _historyIndex + delta;
        if (index < 0 || index >= _history.Count)
        {
            return;
        }

        _historyIndex = index;
        _settings = _history[index];
        _panel.Settings = _settings;
        _ = RenderAsync();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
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
            case Key.OemBackslash or Key.Oem5 when _before.IsChecked != true:
                e.Handled = true;
                _before.IsChecked = true;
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
                OnChanged(_settings with { Rotation = (_settings.Rotation + 3) % 4 }, immediate: true);
                _panel.Settings = _settings;
                return;
            case Key.OemCloseBrackets when command:
                e.Handled = true;
                OnChanged(_settings with { Rotation = (_settings.Rotation + 1) % 4 }, immediate: true);
                _panel.Settings = _settings;
                return;
        }

        if (command)
        {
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
        if (e.Key is Key.OemBackslash or Key.Oem5 && _before.IsChecked == true)
        {
            e.Handled = true;
            _before.IsChecked = false;
        }
    }

    private static double Aspect(PhotoRecord photo, DevelopSettings settings)
    {
        if (photo.Width <= 0 || photo.Height <= 0)
        {
            return 1.5;
        }

        var aspect = (double)photo.Width / photo.Height;
        return settings.Rotation % 2 == 1 ? 1 / aspect : aspect;
    }

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 8, 8);
        return control;
    }

    /// <summary>A photo in the filmstrip.</summary>
    private sealed class FilmstripTile : Border
    {
        private readonly PhotoRecord _photo;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        private CancellationTokenSource? _loading;

        public FilmstripTile(PhotoRecord photo)
        {
            _photo = photo;
            Width = 84;
            Height = 84;
            CornerRadius = new CornerRadius(8);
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
