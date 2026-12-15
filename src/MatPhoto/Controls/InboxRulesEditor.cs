using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Controls;

/// <summary>
/// The rules of the inbox of a library (MatPhoto's docs/INBOX-RULES.md, step 3): a card per rule – Name, Wenn (Art, Quelle, Kamera, Seitenverhältnis, Zeitraum),
/// Dann, an –, in order (the first that fits wins), "Regel hinzufügen", "Zurück zum Standard". It only edits; the form saves (<see cref="Rules"/>, <see cref="IsChanged"/>).
/// </summary>
public sealed class InboxRulesEditor : UserControl
{
    private readonly StackPanel _cards = new() { Spacing = 12 };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add = Ui.Button("plus", T("Regel hinzufügen", "Add rule"));
    private readonly Button _reset = Ui.Button("undo", T("Zurück zum Standard", "Back to the default"));
    private readonly ToggleSwitch _model = new() { OnContent = "", OffContent = "" };
    private readonly TextBlock _modelText = new() { TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private bool _loadingModel;
    private readonly List<RuleFields> _rules = [];
    private string _loaded = "";
    private bool _custom;
    private bool _toDefault;
    private bool _canChange;

    public InboxRulesEditor()
    {
        _note.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _add.Click += (_, _) =>
        {
            _toDefault = false;
            _rules.Add(new RuleFields(this, new InboxRule { Kinds = ["screenshots"] }));
            Rebuild();
        };
        _reset.Click += (_, _) =>
        {
            _rules.Clear();
            _rules.AddRange(InboxRules.Default.Select(rule => new RuleFields(this, rule)));
            _toDefault = true;
            Rebuild();
        };
        AutomationProperties.SetName(_model, T("Bildmodell auf diesem Computer", "Image model on this computer"));
        _modelText.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _model.IsCheckedChanged += async (_, _) => await SwitchModelAsync();
        ShowModel();
        var model = Ui.Card(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children = { _model, new TextBlock { Text = T("Bildmodell auf diesem Computer", "Image model on this computer"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
                },
                _modelText,
            },
        }, new Thickness(16, 12));
        Content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _note,
                model,
                _cards,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _add, _reset } },
            },
        };
    }

    /// <summary>Shows the rules of a library (<paramref name="set"/> null: not known here – the note says why).</summary>
    public void Show(InboxRuleSet? set, string? whyUnknown = null)
    {
        _rules.Clear();
        _toDefault = false;
        _canChange = set?.CanChange == true;
        _custom = set?.Custom == true;
        if (set is not null)
        {
            _rules.AddRange(set.Rules.Select(rule => new RuleFields(this, rule)));
        }

        _loaded = set is null ? "" : InboxRules.ToJson(set.Rules);
        _note.Text = set is null ? whyUnknown ?? ""
            : T("Jede Regel sagt wenn und dann; die erste, die zu einer Datei passt, gewinnt. Vorgeschlagene Dateien warten beim Import in „Aufräumen?“; "
                  + "eine Regel, die ablehnt oder verwirft, handelt von selbst. Die Regeln gehören der Bibliothek: Jeder Computer und MatPhoto entscheiden gleich.",
                  "Each rule says if and then; the first one that fits a file wins. Suggested files wait in “Clean up?” when you import; "
                  + "a rule that rejects or discards acts by itself. The rules belong to the library: every computer and MatPhoto decide the same way.")
              + (set.Custom ? "" : T(" Diese Bibliothek hat noch keine eigenen Regeln: Bildschirmfotos werden vorgeschlagen.", " This library has no rules of its own yet: screenshots are suggested."))
              + (_canChange ? "" : T(" Hier kannst du sie nur ansehen.", " You can only view them here."));
        Rebuild();
    }

    /// <summary>The rules as the fields say (null: back to the default, "Zurück zum Standard" chosen).</summary>
    public IReadOnlyList<InboxRule>? Rules => _toDefault ? null : [.. _rules.Select(rule => rule.Read())];

    /// <summary>Something was changed that the library does not have yet.</summary>
    public bool IsChanged => _canChange && (_toDefault ? _custom : InboxRules.ToJson(Rules!) != _loaded);

    internal ToggleSwitch ModelSwitch => _model;

    /// <summary>The switch of the image model (step 4): on this computer, downloaded at the first switch.</summary>
    private void ShowModel()
    {
        _loadingModel = true;
        _model.IsChecked = ImageModelService.IsEnabled;
        _model.IsEnabled = !AccessPolicy.IsAiDisabled;
        _modelText.Text = AccessPolicy.IsAiDisabled
            ? T("Die KI wurde von einem Administrator deaktiviert (Richtlinie DisableAi).", "AI was turned off by an administrator (policy DisableAi).")
            : T("Nur damit wirken „Ähnlich wie abgelehnte Fotos“ und „Inhalt“: Ein Bildmodell (SigLIP 2 von Google) sieht sich die Fotos eines Imports an, kein Foto verlässt den Computer.",
                "Only with it do “Similar to rejected photos” and “Content” work: an image model (SigLIP 2 by Google) looks at the photos of an import, no photo leaves the computer.")
              + (ImageModelService.ModelsThere ? "" : F(" Beim ersten Einschalten lädt MatPhoto es ({0} MB).", " MatPhoto downloads it when you first turn it on ({0} MB).", MatPhoto.Core.Imaging.ImageModels.DownloadMegabytes));
        _loadingModel = false;
    }

    private async Task SwitchModelAsync()
    {
        if (_loadingModel)
        {
            return;
        }

        var on = _model.IsChecked == true;
        _model.IsEnabled = false;
        var progress = new Progress<WorkProgress>(step => _modelText.Text = F("Lädt das Bildmodell … {0} von {1} MB", "Downloading the image model … {0} of {1} MB", step.Done / 1024, step.Total / 1024));
        try
        {
            await ImageModelService.SetEnabledAsync(on, progress);
        }
        catch (BusinessException exception)
        {
            _modelText.Text = exception.Message;
            _loadingModel = true;
            _model.IsChecked = false;
            _loadingModel = false;
            _model.IsEnabled = true;
            return;
        }

        ShowModel();
    }

    /// <summary>The cards of the rules (the UI tests fill them).</summary>
    internal IReadOnlyList<RuleFields> RuleCards => _rules;

    internal Button AddButton => _add;

    private void Rebuild()
    {
        _cards.Children.Clear();
        for (var index = 0; index < _rules.Count; index++)
        {
            _cards.Children.Add(_rules[index].Card(index));
        }

        if (_rules.Count == 0)
        {
            _cards.Children.Add(Ui.Text(T("Keine Regeln: Der Import schlägt nichts vor.", "No rules: the import suggests nothing."), "MatText.Muted"));
        }

        _add.IsVisible = _reset.IsVisible = _canChange;
        _add.IsEnabled = _rules.Count < InboxRules.MaxRules;
    }

    private void Move(RuleFields rule, int by)
    {
        var index = _rules.IndexOf(rule);
        var to = index + by;
        if (index < 0 || to < 0 || to >= _rules.Count)
        {
            return;
        }

        (_rules[index], _rules[to]) = (_rules[to], _rules[index]);
        _toDefault = false;
        Rebuild();
    }

    private void Remove(RuleFields rule)
    {
        _rules.Remove(rule);
        _toDefault = false;
        Rebuild();
    }

    /// <summary>The fields of one rule.</summary>
    internal sealed class RuleFields
    {
        private readonly InboxRulesEditor _owner;
        private readonly TextBox _name = new() { MaxLength = InboxRules.MaxText, Watermark = T("z. B. Kassenzettel (leer: die Bedingungen sagen es)", "e.g. Receipts (empty: the conditions say it)"), MinWidth = 320 };
        private readonly Dictionary<string, CheckBox> _kinds = InboxRules.Kinds.ToDictionary(kind => kind, kind => new CheckBox { Content = InboxRules.KindName(kind), Margin = new Thickness(0, 0, 14, 4) });
        private readonly TextBox _sources = new() { Watermark = "WhatsApp, Download", MinWidth = 260 };
        private readonly TextBox _cameras = new() { Watermark = "iPhone, Nokia", MinWidth = 260 };
        private readonly Dictionary<string, CheckBox> _aspects = InboxRules.Aspects.ToDictionary(aspect => aspect, aspect => new CheckBox { Content = InboxRules.AspectName(aspect), Margin = new Thickness(0, 0, 14, 4) });
        private readonly CalendarDatePicker _from = new() { Width = 170, Watermark = T("Aufgenommen ab", "Taken from") };
        private readonly CalendarDatePicker _to = new() { Width = 170, Watermark = T("Aufgenommen bis", "Taken until") };
        private readonly ComboBox _similar = new()
        {
            MinWidth = 260,
            ItemsSource = new[] { T("Nein", "No"), T("Locker (ungefähr ähnlich)", "Loose (roughly similar)"), T("Normal", "Normal"), T("Streng (fast gleich)", "Strict (almost the same)") },
        };
        private readonly TextBox _contents = new() { Watermark = T("Zähler, Heizung, Typenschild", "Meter, heating, rating plate"), MinWidth = 260 };
        private readonly ComboBox _then = new() { MinWidth = 320, ItemsSource = new[] { InboxRuleAction.Suggest, InboxRuleAction.Reject, InboxRuleAction.Discard }.Select(InboxRules.ActionText).ToList() };
        private readonly CheckBox _enabled = new() { Content = T("Regel an", "Rule on") };

        public RuleFields(InboxRulesEditor owner, InboxRule rule)
        {
            _owner = owner;
            _name.Text = rule.Name;
            foreach (var (kind, box) in _kinds)
            {
                box.IsChecked = rule.Kinds.Contains(kind);
            }

            _sources.Text = string.Join(", ", rule.Sources);
            _cameras.Text = string.Join(", ", rule.Cameras);
            foreach (var (aspect, box) in _aspects)
            {
                box.IsChecked = rule.Aspects.Contains(aspect);
            }

            _from.SelectedDate = rule.From?.ToDateTime(TimeOnly.MinValue);
            _to.SelectedDate = rule.To?.ToDateTime(TimeOnly.MinValue);
            _then.SelectedIndex = (int)rule.Then;
            _similar.SelectedIndex = rule.Similar is { } similar ? Array.IndexOf(InboxRules.SimilarKinds, similar) + 1 : 0;
            _contents.Text = string.Join(", ", rule.Contents);
            _enabled.IsChecked = rule.Enabled;
        }

        public TextBox Name => _name;

        public TextBox Sources => _sources;

        public CheckBox KindBox(string kind) => _kinds[kind];

        public CheckBox AspectBox(string aspect) => _aspects[aspect];

        public ComboBox Then => _then;

        public ComboBox Similar => _similar;

        public TextBox Contents => _contents;

        public InboxRule Read() => new()
        {
            Name = (_name.Text ?? "").Trim(),
            Enabled = _enabled.IsChecked == true,
            Kinds = [.. _kinds.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key)],
            Sources = Words(_sources.Text),
            Cameras = Words(_cameras.Text),
            Aspects = [.. _aspects.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key)],
            From = _from.SelectedDate is { } from ? DateOnly.FromDateTime(from) : null,
            To = _to.SelectedDate is { } to ? DateOnly.FromDateTime(to) : null,
            Then = (InboxRuleAction)Math.Max(0, _then.SelectedIndex),
            Similar = _similar.SelectedIndex > 0 ? InboxRules.SimilarKinds[_similar.SelectedIndex - 1] : null,
            Contents = Words(_contents.Text),
        };

        private static IReadOnlyList<string> Words(string? text) =>
            [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

        public Control Card(int index)
        {
            Loose(_name, _sources, _cameras, _from, _to, _then, _enabled, _similar, _contents);
            foreach (var box in _kinds.Values.Concat(_aspects.Values))
            {
                Loose(box);
            }

            var number = index + 1;
            AutomationProperties.SetName(_name, F("Name von Regel {0}", "Name of rule {0}", number));
            AutomationProperties.SetName(_sources, F("Quelle von Regel {0}", "Source of rule {0}", number));
            AutomationProperties.SetName(_cameras, F("Kamera von Regel {0}", "Camera of rule {0}", number));
            AutomationProperties.SetName(_then, F("Dann bei Regel {0}", "Then of rule {0}", number));
            var editable = _owner._canChange;
            AutomationProperties.SetName(_similar, F("Ähnlich wie abgelehnte Fotos bei Regel {0}", "Similar to rejected photos in rule {0}", number));
            AutomationProperties.SetName(_contents, F("Inhalt von Regel {0}", "Content of rule {0}", number));
            foreach (var control in new Control[] { _name, _sources, _cameras, _from, _to, _then, _enabled, _similar, _contents }.Concat(_kinds.Values).Concat(_aspects.Values))
            {
                control.IsEnabled = editable;
            }

            var up = new Button { Content = new MatIcon { Icon = "chevron-up", Size = 14 }, IsVisible = editable && index > 0 }.Themed("MatButton.Icon");
            var remove = new Button { Content = new MatIcon { Icon = "trash", Size = 14 }, IsVisible = editable }.Themed("MatButton.Icon");
            AutomationProperties.SetName(up, F("Regel {0} nach oben", "Move rule {0} up", number));
            AutomationProperties.SetName(remove, F("Regel {0} entfernen", "Remove rule {0}", number));
            ToolTip.SetTip(up, T("Nach oben", "Move up"));
            ToolTip.SetTip(remove, T("Entfernen", "Remove"));
            up.Click += (_, _) => _owner.Move(this, -1);
            remove.Click += (_, _) => _owner.Remove(this);

            var head = new DockPanel { LastChildFill = false };
            head.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { up, remove } }, Dock.Right));
            head.Children.Add(Ui.Docked(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new MatIcon { Icon = "sparkles", Size = 16, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = F("Regel {0}", "Rule {0}", number), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                },
            }, Dock.Left));

            var kinds = new WrapPanel();
            foreach (var box in _kinds.Values)
            {
                kinds.Children.Add(box);
            }

            var aspects = new WrapPanel();
            foreach (var box in _aspects.Values)
            {
                aspects.Children.Add(box);
            }

            return Ui.Card(new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    head,
                    Labeled("Name", _name),
                    Part(T("WENN", "IF")),
                    Labeled(T("Art", "Kind"), kinds),
                    new WrapPanel
                    {
                        Children =
                        {
                            Labeled(T("Quelle (Wörter des Ordners, mit Kommas)", "Source (words of the folder, separated by commas)"), _sources),
                            Labeled(T("Kamera (Wörter des Modells, mit Kommas)", "Camera (words of the model, separated by commas)"), _cameras),
                        },
                    },
                    Labeled(T("Seitenverhältnis", "Aspect ratio"), aspects),
                    new WrapPanel { Children = { Labeled(T("Aufgenommen ab", "Taken from"), _from), Labeled(T("Aufgenommen bis", "Taken until"), _to) } },
                    new WrapPanel
                    {
                        Children =
                        {
                            Labeled(T("Ähnlich wie abgelehnte Fotos (Bildmodell)", "Similar to rejected photos (image model)"), _similar),
                            Labeled(T("Inhalt (Bildmodell, Wörter mit Kommas)", "Content (image model, words separated by commas)"), _contents),
                        },
                    },
                    Part(T("DANN", "THEN")),
                    _then,
                    _enabled,
                },
            }, new Thickness(16, 12));
        }

        private static TextBlock Part(string text) => new TextBlock { Text = text, FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, LetterSpacing = 1 }.Themed("MatText.Muted");

        private static Control Labeled(string label, Control field) => new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 0, 14, 4),
            Children = { new TextBlock { Text = label, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"), field },
        };

        /// <summary>The fields are built once and placed again in every card (each rebuild).</summary>
        private static void Loose(params Control[] controls)
        {
            foreach (var control in controls)
            {
                if (control.Parent is Panel panel)
                {
                    panel.Children.Remove(control);
                }
            }
        }
    }
}
