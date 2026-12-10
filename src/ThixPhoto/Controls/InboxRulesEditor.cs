using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixPhoto.Core.Business;
using ThixPhoto.Core.Files;
using ThixPhoto.Core.Models;

namespace ThixPhoto.Controls;

/// <summary>
/// The rules of the inbox of a library (MatPhoto's docs/INBOX-RULES.md, step 3): a card per rule – Name, Wenn (Art, Quelle, Kamera, Seitenverhältnis, Zeitraum),
/// Dann, an –, in order (the first that fits wins), "Regel hinzufügen", "Zurück zum Standard". It only edits; the form saves (<see cref="Rules"/>, <see cref="IsChanged"/>).
/// </summary>
public sealed class InboxRulesEditor : UserControl
{
    private readonly StackPanel _cards = new() { Spacing = 12 };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add = Ui.Button("plus", "Regel hinzufügen");
    private readonly Button _reset = Ui.Button("undo", "Zurück zum Standard");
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
        AutomationProperties.SetName(_model, "Bildmodell auf diesem Computer");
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
                    Children = { _model, new TextBlock { Text = "Bildmodell auf diesem Computer", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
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
            : "Jede Regel sagt wenn und dann; die erste, die zu einer Datei passt, gewinnt. Vorgeschlagene Dateien warten beim Import in „Aufräumen?“; "
              + "eine Regel, die ablehnt oder verwirft, handelt von selbst. Die Regeln gehören der Bibliothek: Jeder Computer und MatPhoto entscheiden gleich."
              + (set.Custom ? "" : " Diese Bibliothek hat noch keine eigenen Regeln: Bildschirmfotos werden vorgeschlagen.")
              + (_canChange ? "" : " Hier kannst du sie nur ansehen.");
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
            ? "Die KI wurde von einem Administrator deaktiviert (Richtlinie DisableAi)."
            : "Nur damit wirken „Ähnlich wie abgelehnte Fotos“ und „Inhalt“: Ein Bildmodell (SigLIP 2 von Google) sieht sich die Fotos eines Imports an, kein Foto verlässt den Computer."
              + (ImageModelService.ModelsThere ? "" : $" Beim ersten Einschalten lädt ThixPhoto es ({ThixPhoto.Core.Imaging.ImageModels.DownloadMegabytes} MB).");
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
        var progress = new Progress<WorkProgress>(step => _modelText.Text = $"Lädt das Bildmodell … {step.Done / 1024} von {step.Total / 1024} MB");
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
            _cards.Children.Add(Ui.Text("Keine Regeln: Der Import schlägt nichts vor.", "MatText.Muted"));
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
        private readonly TextBox _name = new() { MaxLength = InboxRules.MaxText, Watermark = "z. B. Kassenzettel (leer: die Bedingungen sagen es)", MinWidth = 320 };
        private readonly Dictionary<string, CheckBox> _kinds = InboxRules.Kinds.ToDictionary(kind => kind, kind => new CheckBox { Content = InboxRules.KindName(kind), Margin = new Thickness(0, 0, 14, 4) });
        private readonly TextBox _sources = new() { Watermark = "WhatsApp, Download", MinWidth = 260 };
        private readonly TextBox _cameras = new() { Watermark = "iPhone, Nokia", MinWidth = 260 };
        private readonly Dictionary<string, CheckBox> _aspects = InboxRules.Aspects.ToDictionary(aspect => aspect, aspect => new CheckBox { Content = InboxRules.AspectName(aspect), Margin = new Thickness(0, 0, 14, 4) });
        private readonly CalendarDatePicker _from = new() { Width = 170, Watermark = "Aufgenommen ab" };
        private readonly CalendarDatePicker _to = new() { Width = 170, Watermark = "Aufgenommen bis" };
        private readonly ComboBox _similar = new() { MinWidth = 260, ItemsSource = new[] { "Nein", "Locker (ungefähr ähnlich)", "Normal", "Streng (fast gleich)" } };
        private readonly TextBox _contents = new() { Watermark = "Zähler, Heizung, Typenschild", MinWidth = 260 };
        private readonly ComboBox _then = new() { MinWidth = 320, ItemsSource = new[] { InboxRuleAction.Suggest, InboxRuleAction.Reject, InboxRuleAction.Discard }.Select(InboxRules.ActionText).ToList() };
        private readonly CheckBox _enabled = new() { Content = "Regel an" };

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
            AutomationProperties.SetName(_name, $"Name von Regel {number}");
            AutomationProperties.SetName(_sources, $"Quelle von Regel {number}");
            AutomationProperties.SetName(_cameras, $"Kamera von Regel {number}");
            AutomationProperties.SetName(_then, $"Dann bei Regel {number}");
            var editable = _owner._canChange;
            AutomationProperties.SetName(_similar, $"Ähnlich wie abgelehnte Fotos bei Regel {number}");
            AutomationProperties.SetName(_contents, $"Inhalt von Regel {number}");
            foreach (var control in new Control[] { _name, _sources, _cameras, _from, _to, _then, _enabled, _similar, _contents }.Concat(_kinds.Values).Concat(_aspects.Values))
            {
                control.IsEnabled = editable;
            }

            var up = new Button { Content = new MatIcon { Icon = "chevron-up", Size = 14 }, IsVisible = editable && index > 0 }.Themed("MatButton.Icon");
            var remove = new Button { Content = new MatIcon { Icon = "trash", Size = 14 }, IsVisible = editable }.Themed("MatButton.Icon");
            AutomationProperties.SetName(up, $"Regel {number} nach oben");
            AutomationProperties.SetName(remove, $"Regel {number} entfernen");
            ToolTip.SetTip(up, "Nach oben");
            ToolTip.SetTip(remove, "Entfernen");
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
                    new TextBlock { Text = $"Regel {number}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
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
                    Part("WENN"),
                    Labeled("Art", kinds),
                    new WrapPanel
                    {
                        Children =
                        {
                            Labeled("Quelle (Wörter des Ordners, mit Kommas)", _sources),
                            Labeled("Kamera (Wörter des Modells, mit Kommas)", _cameras),
                        },
                    },
                    Labeled("Seitenverhältnis", aspects),
                    new WrapPanel { Children = { Labeled("Aufgenommen ab", _from), Labeled("Aufgenommen bis", _to) } },
                    new WrapPanel
                    {
                        Children =
                        {
                            Labeled("Ähnlich wie abgelehnte Fotos (Bildmodell)", _similar),
                            Labeled("Inhalt (Bildmodell, Wörter mit Kommas)", _contents),
                        },
                    },
                    Part("DANN"),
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
