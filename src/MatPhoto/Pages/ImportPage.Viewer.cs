using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Controls;
using MatPhoto.Core.Business;
using MatPhoto.Core.Models;

namespace MatPhoto.Pages;

/// <summary>
/// The viewer of the review: a photo of an album large (this computer's file, MatPhoto's preview) over the review, with its album and what becomes of it and the
/// same actions as its menu; ← → step through the photos of the review, Esc closes it. A double click on a photo (or "Groß ansehen") opens it.
/// </summary>
public sealed partial class ImportPage
{
    private readonly Border _viewer = new() { IsVisible = false, Focusable = true };
    private readonly Image _viewerImage = new() { Stretch = Stretch.Uniform };
    private readonly MatIcon _viewerPlaceholder = new() { Icon = "image", Size = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _viewerName = new() { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _viewerDetails = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StatePill _viewerState = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Button _viewerPrevious = ViewerButton("chevron-left", T("Vorheriges Foto (←)", "Previous photo (←)"));
    private readonly Button _viewerNext = ViewerButton("chevron-right", T("Nächstes Foto (→)", "Next photo (→)"));
    private readonly Button _viewerClose = ViewerButton("x", T("Schließen (Esc)", "Close (Esc)"));
    private readonly WrapPanel _viewerActions = new();
    private CancellationTokenSource? _viewerLoad;
    private string? _viewerKey;
    private bool _viewerBuilt;

    /// <summary>The file the viewer shows (its key), or null while it is closed.</summary>
    internal string? ViewerKey => _viewer.IsVisible ? _viewerKey : null;

    /// <summary>The picture of the viewer, once it is loaded (the UI tests wait for it).</summary>
    internal Task ViewerLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the viewer shows a picture (not its placeholder).</summary>
    internal bool ViewerShowsPicture => _viewerImage.Source is not null;

    /// <summary>Opens the viewer on a file of the albums of the review.</summary>
    internal void OpenViewer(string key)
    {
        if (_plan is null || ItemOf(key) is null)
        {
            return;
        }

        BuildViewer();
        _viewerKey = key;
        _viewer.IsVisible = true;
        _frame.SetFooter(new Panel()); // the viewer's own actions; "Importieren" of the review is back when it closes
        ShowViewerFile();
        _viewer.Focus();
    }

    internal void CloseViewer()
    {
        var shown = _viewer.IsVisible;
        HideViewer();
        if (shown && _plan is not null)
        {
            ShowReviewFooter();
        }
    }

    /// <summary>The viewer gone without a trace (the review is built again or left).</summary>
    private void HideViewer()
    {
        _viewerLoad?.Cancel();
        _viewer.IsVisible = false;
        _viewerKey = null;
        _viewerImage.Source = null;
    }

    /// <summary>The next (<paramref name="step"/> 1) or the one before (−1) in the order of the review.</summary>
    internal void StepViewer(int step)
    {
        var order = _groups.SelectMany(group => group.Items).Select(item => item.SourcePath).ToList();
        var index = _viewerKey is null ? -1 : order.IndexOf(_viewerKey);
        if (index < 0 || index + step < 0 || index + step >= order.Count)
        {
            return;
        }

        _viewerKey = order[index + step];
        ShowViewerFile();
    }

    /// <summary>The viewer follows an edit (a fate, a move): what becomes of its file, its album; closed when the file is no longer in an album.</summary>
    private void RefreshViewer()
    {
        if (!_viewer.IsVisible || _viewerKey is null)
        {
            return;
        }

        if (ItemOf(_viewerKey) is null)
        {
            CloseViewer();
            return;
        }

        ShowViewerState();
    }

    private (ImportGroup Group, ImportItem Item)? ItemOf(string key) =>
        _groups.Select(group => (Group: group, Item: group.Items.FirstOrDefault(item => item.SourcePath == key))).FirstOrDefault(pair => pair.Item is not null) is { Item: not null } found
            ? (found.Group, found.Item)
            : null;

    private void ShowViewerFile()
    {
        if (_plan is not { } plan || _viewerKey is not { } key || ItemOf(key) is not { } found)
        {
            CloseViewer();
            return;
        }

        ShowViewerState();
        _viewerLoad?.Cancel();
        var load = _viewerLoad = new CancellationTokenSource();
        _viewerImage.Source = null;
        _viewerPlaceholder.Icon = found.Item.Kind == MediaKind.Video ? "play" : "image";
        ViewerLoaded = LoadViewerAsync(plan, found.Item, load.Token);
    }

    private async Task LoadViewerAsync(ImportPlan plan, ImportItem item, CancellationToken cancellationToken)
    {
        try
        {
            var jpeg = await ImportService.PreviewAsync(plan, item, cancellationToken);
            if (jpeg is not null && !cancellationToken.IsCancellationRequested && await Task.Run(() => PhotoImages.Decode(jpeg), cancellationToken) is { } bitmap
                && !cancellationToken.IsCancellationRequested)
            {
                _viewerImage.Source = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // another file, or the viewer closed
        }
    }

    /// <summary>The name, the place in the review, the album, when and where, what becomes of it; the actions as the review allows them.</summary>
    private void ShowViewerState()
    {
        if (_viewerKey is not { } key || ItemOf(key) is not { } found || _plan is not { } plan)
        {
            return;
        }

        var (group, item) = found;
        var order = _groups.SelectMany(each => each.Items).Select(each => each.SourcePath).ToList();
        var index = order.IndexOf(key);
        _viewerName.Text = item.FileName;
        _viewerDetails.Text = string.Join(" · ", new[]
        {
            F("{0} von {1}", "{0} of {1}", Formats.Count(index + 1), Formats.Count(order.Count)),
            HeadingOf(group),
            item.TakenDate == default ? null : item.TakenDate.ToString("g", Formats.Culture),
            item.Place ?? item.Country,
            item.RuleReason.Length > 0 ? item.RuleReason : null,
        }.Where(part => !string.IsNullOrEmpty(part)));
        var fate = group.FateOf(item);
        _viewerState.IsVisible = fate != ImportFate.Import;
        switch (fate)
        {
            case ImportFate.Reject:
                _viewerState.Show(T("wird abgelehnt", "will be rejected"), "x-circle", Tone.Warning);
                break;
            case ImportFate.Discard:
                _viewerState.Show(T("wird verworfen", "will be discarded"), "trash", Tone.Danger);
                break;
            case ImportFate.Skip:
                _viewerState.Show(plan.CanSkip ? T("wird übersprungen", "will be skipped") : T("wird nicht importiert", "won’t be imported"), "minus", Tone.Muted);
                break;
        }

        AutomationProperties.SetHelpText(_viewerState, _viewerState.IsVisible ? _viewerState.Text : "");
        _viewerPrevious.IsEnabled = index > 0;
        _viewerNext.IsEnabled = index < order.Count - 1;

        _viewerActions.Children.Clear();
        var write = LibraryService.CanWrite;
        void Add(string icon, string text, Action act)
        {
            var button = Ui.Button(icon, text);
            button.Margin = new Thickness(0, 0, 8, 0);
            button.IsEnabled = write;
            button.Click += (_, _) =>
            {
                act();
                RefreshViewer();
            };
            _viewerActions.Children.Add(button);
        }

        Add("check", T("Importieren", "Import"), () => SetFates([key], ImportFate.Import, dismissed: true));
        Add("x-circle", T("Ablehnen", "Reject"), () => SetFates([key], ImportFate.Reject));
        Add("trash", T("Verwerfen", "Discard"), () => SetFates([key], ImportFate.Discard));
        if (plan.SkipsFiles)
        {
            Add("minus", T("Überspringen", "Skip"), () => SetFates([key], ImportFate.Skip));
        }

        if (plan.MovesFiles)
        {
            var move = Ui.Button("arrow-right", T("Verschieben nach …", "Move to …"));
            move.Margin = new Thickness(0, 0, 8, 0);
            move.IsEnabled = write;
            move.Click += (_, _) =>
            {
                var flyout = new MenuFlyout();
                foreach (var entry in MoveEntries([key]))
                {
                    flyout.Items.Add(entry);
                }

                flyout.ShowAt(move);
            };
            _viewerActions.Children.Add(move);
        }

        Add("undo", T("Wie das Album", "As the album"), () => AsTheAlbum([key]));
    }

    /// <summary>The viewer's frame, once: its head (name, details, state, close), the picture between ← and →, the actions below.</summary>
    private void BuildViewer()
    {
        if (_viewerBuilt)
        {
            return;
        }

        _viewerBuilt = true;
        _viewerDetails.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _viewerPlaceholder.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        _viewerPrevious.Click += (_, _) => StepViewer(-1);
        _viewerNext.Click += (_, _) => StepViewer(1);
        _viewerClose.Click += (_, _) => CloseViewer();
        var head = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 12),
            Children =
            {
                Ui.Docked(_viewerClose, Dock.Right),
                new StackPanel
                {
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Children = { _viewerName, _viewerState } },
                        _viewerDetails,
                    },
                },
            },
        };
        _viewerActions.Margin = new Thickness(0, 12, 0, 0);
        var picture = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { _viewerPrevious, new Panel { [Grid.ColumnProperty] = 1, Margin = new Thickness(12, 0), Children = { _viewerPlaceholder, _viewerImage } }, _viewerNext },
        };
        Grid.SetColumn(_viewerNext, 2);
        _viewerPrevious.VerticalAlignment = _viewerNext.VerticalAlignment = VerticalAlignment.Center;
        var body = new DockPanel();
        body.Children.Add(Ui.Docked(head, Dock.Top));
        body.Children.Add(Ui.Docked(_viewerActions, Dock.Bottom));
        body.Children.Add(picture);
        _viewer.Child = body;
        _viewer.Padding = new Thickness(0, 4, 0, 0);
        _viewer.Use(Border.BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_viewer, T("Foto groß", "Large photo"));
        _viewer.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape:
                    CloseViewer();
                    break;
                case Key.Left:
                    StepViewer(-1);
                    break;
                case Key.Right:
                    StepViewer(1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        };
    }

    private static Button ViewerButton(string icon, string tip)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 18 }, Padding = new Thickness(8) };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }
}
