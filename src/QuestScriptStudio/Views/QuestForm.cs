using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JmxVsro.SroUi.Wpf;
using JmxVsro.SroUi.Wpf.Controls;
using QuestScript.Lua.Syntax;
using QuestScript.Quests;
using QuestScriptStudio.Shell;

namespace QuestScriptStudio.Views;

/// <summary>
/// The quest of a chunk as a form: one card per script call, grouped as the server reads them
/// (conditions, NPCs, missions, menu texts, rewards, handlers, other Lua). Every edit goes into
/// the quest model and is written back into the chunk's source at once.
/// </summary>
internal sealed class QuestForm : ScrollViewer
{
    private static readonly (CommandCategory Category, string Title, string Hint)[] Sections =
    [
        (CommandCategory.Conditions, "Start conditions", "Who can take the quest: level, race, job, earlier quests, how often."),
        (CommandCategory.Npcs, "NPCs", "The NPCs that start, run and complete the quest."),
        (CommandCategory.Missions, "Missions", "What the player has to do. The missions are numbered and counted by themselves."),
        (CommandCategory.Menus, "Menu texts", "What the NPCs say at each step (text keys of TextQuest_*.txt)."),
        (CommandCategory.Rewards, "Rewards", "EXP, SP, gold and items given at completion."),
        (CommandCategory.Handlers, "Script handlers", "Lua functions called on quest events."),
        (CommandCategory.Other, "Other Lua statements", "Statements the form has no fields for; they are kept as written."),
    ];

    private readonly ChunkSession _session;
    private readonly Workspace _ws;
    private readonly Toasts _toasts;
    private readonly Action _changed;
    private readonly Action<string> _renamed;
    private QuestDefinition Quest => _session.Doc!.Quest!;

    /// <param name="changed">After every edit (the list and header show the modified state).</param>
    /// <param name="renamed">After the quest was renamed (the list shows the new name).</param>
    public QuestForm(ChunkSession session, Workspace ws, Toasts toasts, Action changed, Action<string> renamed)
    {
        _session = session;
        _ws = ws;
        _toasts = toasts;
        _changed = changed;
        _renamed = renamed;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Build();
    }

    private void Commit()
    {
        _session.FormChanged();
        _changed();
    }

    /// <summary>A change of the structure: commit and draw the form again where it was scrolled to.</summary>
    private void Restructure()
    {
        Commit();
        double offset = VerticalOffset;
        Build();
        Ui.Post(() => ScrollToVerticalOffset(offset));
    }

    private void Build()
    {
        var root = new StackPanel { Margin = new Thickness(18, 10, 18, 30), MaxWidth = 1180 };
        Content = root;
        if (!_session.Chunk.CanEdit)
        {
            root.Children.Add(Ui.Card("Kept as bytecode", Ui.P(
                "This chunk could not be turned into Lua that compiles back to the same code, so it is not edited. " +
                "It is saved exactly as it was read.\n\n" + _session.Chunk.DecompileError, "muted")));
            return;
        }
        QuestDocument? doc = _session.Doc;
        if (doc == null)
        {
            root.Children.Add(Ui.Card("Lua error", Ui.P("The source of this chunk does not parse: " + _session.ParseError +
                "\n\nFix it in the LUA tab.", "bad")));
            return;
        }
        if (doc.Quest == null)
        {
            string functions = string.Join(", ", doc.FunctionNames);
            root.Children.Add(Ui.Card("No quest in this chunk", Ui.P(
                "A quest is a function that sets QUESTID = LuaGetQuestID(\"...\"). This chunk has none" +
                (functions.Length > 0 ? $" (it defines {functions})" : "") + ".\n\n" +
                "Event scripts (Event.sct: SetEventOne, LuaInsertNpc ...) and other code are edited in the LUA tab; " +
                "they are compiled back to bytecode when the file is saved.", "muted")));
            return;
        }

        root.Children.Add(IdentityCard());
        foreach ((CommandCategory category, string title, string hint) in Sections)
            root.Children.Add(Section(category, title, hint));
    }

    // ---------- identity ----------

    private UIElement IdentityCard()
    {
        QuestDefinition q = Quest;
        TextBox code = Ui.Input(field: true);
        code.Text = q.CodeName;
        code.Width = 360;
        Button rename = Ui.Btn("Rename", "sro", () => Rename(code.Text.Trim()));
        code.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Rename(code.Text.Trim());
        };
        rename.Margin = new Thickness(8, 0, 0, 0);
        StackPanel codeRow = Ui.Row(0, code, rename);

        string title = _ws.Ref?.Describe("SN_" + q.CodeName) ?? "";
        bool? listed = _ws.IsListed(_session.Chunk);
        UIElement listState;
        if (listed == null)
            listState = Ui.T("no quest list next to this file", "muted", "small");
        else if (listed == true)
            listState = Ui.T("✓ registered in " + Path.GetFileName(_ws.ListFile!.Path), "good", "small");
        else
        {
            listState = Ui.Row(10,
                Ui.T("not in " + Path.GetFileName(_ws.ListFile!.Path) + ": the server does not load it", "bad", "small"),
                Ui.Btn("Register", "sro", () =>
                {
                    _ws.AddToList(_session.Chunk, Quest.CodeName);
                    _changed();
                    Restructure();
                }));
        }

        var rows = new List<(string, UIElement)>
        {
            ("Code name", codeRow.Tip("The quest's function and the code name LuaGetQuestID looks up in the quest reference data (refquest).")),
            ("File", Ui.T(_session.Chunk.FileName, "value", "mono")),
            ("Quest list", listState),
        };
        if (title.Length > 0)
            rows.Insert(1, ("Name", Ui.T(title, "gold")));
        return Ui.Card("Quest", Ui.Kv(rows, 120)).With(c => c.Margin = new Thickness(0, 0, 0, 6));
    }

    private void Rename(string name)
    {
        QuestDefinition q = Quest;
        if (name == q.CodeName)
            return;
        if (!LuaDecompilerNames.IsName(name))
        {
            _toasts.Show($"'{name}' is not a Lua name (letters, digits and _, not starting with a digit)", true);
            return;
        }
        string oldName = q.CodeName, oldFile = _session.Chunk.FileName;
        q.Rename(name);
        string newFile = oldFile;
        if (string.Equals(oldFile, QuestTemplate.FileNameOf(oldName), StringComparison.OrdinalIgnoreCase))
        {
            newFile = QuestTemplate.FileNameOf(name);
            _session.Chunk.ChunkName = "@" + newFile;
        }
        _ws.RenameInList(oldFile, newFile, oldName, name);
        Restructure();
        _renamed(name);
        _toasts.Show($"Renamed to {name}. The quest reference data must have a quest with this code name.");
    }

    // ---------- sections ----------

    private UIElement Section(CommandCategory category, string title, string hint)
    {
        var panel = new StackPanel();
        List<QuestStatement> statements = Quest.Statements.Where(s => SectionOf(s) == category).ToList();

        Button add = Ui.Btn("+ Add", "sro");
        add.Padding = new Thickness(10, 2, 10, 2);
        add.WithMenu(AddMenu(category));
        Grid head = Ui.Grid("*,Auto");
        head.Children.Add(Ui.Strip(title));
        head.Children.Add(add.At(0, 1).With(b => { b.Margin = new Thickness(10, 14, 0, 4); b.VerticalAlignment = VerticalAlignment.Bottom; }));
        panel.Children.Add(head);
        panel.Children.Add(Ui.T(hint, "hint").With(t => t.Margin = new Thickness(2, 0, 0, 8)));
        if (statements.Count == 0)
            panel.Children.Add(Ui.T("none", "muted", "small").With(t => t.Margin = new Thickness(4, 0, 0, 6)));
        foreach (QuestStatement s in statements)
            panel.Children.Add(s is CallCommand c ? CommandCard(c) : RawCard(s));
        return panel;
    }

    private static CommandCategory SectionOf(QuestStatement s) => s switch
    {
        QuestIdStatement => CommandCategory.Identity,
        CallCommand c => c.Spec.Category == CommandCategory.Identity ? CommandCategory.Conditions : c.Spec.Category,
        _ => CommandCategory.Other,
    };

    private ContextMenu AddMenu(CommandCategory category)
    {
        var menu = new ContextMenu();
        foreach (CommandSpec spec in CommandCatalog.All.Where(s => s.Category == category && s.Function != "LuaSetMissionDataSize"))
        {
            CommandSpec chosen = spec;
            var item = new MenuItem { Header = $"{spec.Title}   ·   {spec.Function}" };
            if (spec.Help.Length > 0)
                item.ToolTip = spec.Help;
            item.Click += (_, _) =>
            {
                Quest.Add(chosen);
                Restructure();
            };
            menu.Items.Add(item);
        }
        if (category == CommandCategory.Other || menu.Items.Count == 0)
        {
            var raw = new MenuItem { Header = "Lua statement" };
            raw.Click += (_, _) =>
            {
                Quest.Insert(new RawStatement(RawStatement.ParseStatement("NEW_VALUE = 0"), CommandCatalog.OtherOrder));
                Restructure();
            };
            menu.Items.Add(raw);
        }
        return menu;
    }

    // ---------- cards ----------

    private Border CardFrame(UIElement header, UIElement body) => new()
    {
        Background = Palette.KvCell,
        BorderBrush = Palette.Brush("#3a352a"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(2),
        Padding = new Thickness(12, 8, 12, 10),
        Margin = new Thickness(0, 0, 0, 8),
        Child = new StackPanel { Children = { header, body } },
    };

    private UIElement CardHeader(string title, string subtitle, QuestStatement s)
    {
        StackPanel left = Ui.Row(10, Ui.T(title, "gold").With(t => t.FontWeight = FontWeights.SemiBold), Ui.T(subtitle, "muted", "mono"));
        StackPanel buttons = Ui.Row(4,
            SmallButton("↑", "Move up", () => Move(s, -1)),
            SmallButton("↓", "Move down", () => Move(s, +1)),
            SmallButton("⧉", "Duplicate", () => Duplicate(s)),
            SmallButton("✕", "Remove", () =>
            {
                Quest.Remove(s);
                Restructure();
            }));
        Grid g = Ui.Grid("*,Auto");
        g.Children.Add(left);
        g.Children.Add(buttons.At(0, 1));
        g.Margin = new Thickness(0, 0, 0, 6);
        return g;
    }

    private static Button SmallButton(string text, string tip, Action click)
    {
        Button b = Ui.Btn(text, "seg", click).Tip(tip);
        b.Padding = new Thickness(7, 0, 7, 0);
        b.MinWidth = 26;
        b.Height = 24;
        return b;
    }

    // Moves the statement before / after the neighbour of the same section.
    private void Move(QuestStatement s, int direction)
    {
        List<QuestStatement> all = Quest.Statements;
        int i = all.IndexOf(s);
        CommandCategory section = SectionOf(s);
        for (int j = i + direction; j >= 0 && j < all.Count; j += direction)
        {
            if (SectionOf(all[j]) != section)
                continue;
            (all[i], all[j]) = (all[j], all[i]);
            Quest.SyncMissions();
            Restructure();
            return;
        }
    }

    private void Duplicate(QuestStatement s)
    {
        QuestStatement copy;
        if (s is CallCommand c)
        {
            CallCommand d = CallCommand.TryParse(Clone(c.ToStat())) ?? throw new InvalidOperationException("copy");
            copy = d;
        }
        else
            copy = new RawStatement(Clone(s.ToStat()), s.Order);
        Quest.Statements.Insert(Quest.Statements.IndexOf(s) + 1, copy);
        Quest.SyncMissions();
        Restructure();
    }

    private static Stat Clone(Stat s) => RawStatement.ParseStatement(LuaWriter.Write(new Block([s])));

    private UIElement CommandCard(CallCommand c)
    {
        string subtitle = c.Spec.Function;
        string title = c.Spec.Title;
        if (c.Spec.Category == CommandCategory.Missions && c.Values.TryGetValue("mission", out Expr? m) && m is NumberExpr n)
            title = $"Mission {n.Value + 1}: {title}";
        var body = new StackPanel();
        if (c.Spec.Help.Length > 0)
            body.Children.Add(Ui.T(c.Spec.Help, "hint").With(t => t.Margin = new Thickness(0, -4, 0, 6)));

        var fields = new WrapPanel();
        foreach (ParamSpec p in c.Spec.Params)
        {
            if (p.Kind is ParamKind.Count or ParamKind.Group or ParamKind.QuestId)
                continue;
            fields.Children.Add(Field(p, c));
        }
        if (fields.Children.Count > 0)
            body.Children.Add(fields);
        foreach (ParamSpec p in c.Spec.Params.Where(p => p.Kind == ParamKind.Group))
            body.Children.Add(GroupEditor(c, p));
        if (c.Extra.Count > 0)
            body.Children.Add(ExtraEditor(c));
        return CardFrame(CardHeader(title, subtitle, c), body);
    }

    private bool IsAutomatic(CallCommand c, ParamSpec p) =>
        (p.Key == "mission" && c.Spec.Category == CommandCategory.Missions)
        || (c.Spec.Function == "LuaSetMissionDataSize" && p.Key == "count");

    private UIElement Field(ParamSpec p, CallCommand c)
    {
        Expr value = c.Values.TryGetValue(p.Key, out Expr? v) ? v : Parser.ParseExpression(p.Default);
        FrameworkElement editor;
        if (IsAutomatic(c, p))
            editor = Ui.T(CallCommand.Show(value) + "   (automatic)", "value", "mono").With(t => t.Height = 29);
        else
        {
            editor = Editor(p, value, e =>
            {
                c.Values[p.Key] = e;
                Commit();
            });
        }
        double width = p.Kind == ParamKind.Text || p.Kind == ParamKind.Constant ? 300 : 150;
        return new StackPanel
        {
            Width = width,
            Margin = new Thickness(0, 0, 14, 4),
            Children = { Ui.T(Ui.Upper(p.Label), "fieldlabel").With(t => t.Margin = new Thickness(0, 2, 0, 4)), editor },
        }.Tip(p.Tip);
    }

    /// <summary>The editor of one value: a suggestion box for names and texts, a box for numbers.</summary>
    private FrameworkElement Editor(ParamSpec p, Expr value, Action<Expr> set)
    {
        string text = CallCommand.Show(value);
        Func<string, IEnumerable<Suggestion>>? source = SuggestionsFor(p);
        if (source == null)
        {
            TextBox box = Ui.Input(field: true);
            box.Text = text;
            box.TextChanged += (_, _) => TrySet(p, box.Text, box, set);
            box.LostKeyboardFocus += (_, _) => Validate(p, box);
            return box;
        }
        var suggest = new SuggestBox(text, source);
        TextBlock? preview = null;
        if (p.Kind == ParamKind.Text && p.Ref is RefKind.Npc or RefKind.Monster or RefKind.Item or RefKind.Text or RefKind.Quest && _ws.Ref != null)
        {
            preview = Ui.T("", "muted", "tiny");
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            preview.Margin = new Thickness(2, 2, 0, 0);
            UpdatePreview(preview, text);
        }
        suggest.TextChanged += t =>
        {
            TrySet(p, t, suggest.Box, set);
            if (preview != null)
                UpdatePreview(preview, t);
        };
        suggest.Box.LostKeyboardFocus += (_, _) => Validate(p, suggest.Box);
        return preview == null ? suggest : new StackPanel { Children = { suggest, preview } };
    }

    private void UpdatePreview(TextBlock preview, string key)
    {
        string d = _ws.Ref?.Describe(key) ?? "";
        preview.Text = d.Length > 0 ? d : (key.Length > 0 ? "not in the reference data" : "");
        preview.ToolTip = d.Length > 40 ? d : null;
    }

    private static void TrySet(ParamSpec p, string text, TextBox box, Action<Expr> set)
    {
        try
        {
            set(CallCommand.Read(p, text));
            box.ClearValue(BorderBrushProperty);
        }
        catch (FormatException)
        {
            box.BorderBrush = Palette.Brush(Palette.Bad);
        }
    }

    private void Validate(ParamSpec p, TextBox box)
    {
        try
        {
            CallCommand.Read(p, box.Text);
        }
        catch (FormatException e)
        {
            _toasts.Show($"{p.Label}: {e.Message}. The last valid value is kept.", true);
        }
    }

    private Func<string, IEnumerable<Suggestion>>? SuggestionsFor(ParamSpec p)
    {
        if (p.Kind == ParamKind.Constant)
        {
            List<Suggestion> list = _ws.Defs.WithPrefix(p.ConstantPrefix ?? "~")
                .Select(n => new Suggestion(n, _ws.Defs.Constants[n].ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .Concat(p.Suggestions.Select(s => new Suggestion(s, "")))
                .DistinctBy(s => s.Value).ToList();
            if (list.Count == 0 && p.Default.Length > 0 && char.IsLetter(p.Default[0]))
                list.Add(new Suggestion(p.Default, ""));
            return t => Filter(list, t);
        }
        if (p.Kind != ParamKind.Text)
            return null;
        switch (p.Ref)
        {
            case RefKind.MenuKey:
                return t => Filter(CommandCatalog.MenuStringKeys.Select(k => new Suggestion(k, "")), t);
            case RefKind.HandlerKey:
                return t => Filter(CommandCatalog.HandlerKeys.Select(k => new Suggestion(k, "")), t);
            case RefKind.Function:
                return t => Filter((_session.Doc?.FunctionNames ?? []).Select(f => new Suggestion(f, "")), t);
            case RefKind.Quest:
                return t => Filter((_ws.File?.Chunks ?? []).Select(c => new Suggestion(Workspace.DisplayName(c), _ws.Ref?.Describe("SN_" + Workspace.DisplayName(c)) ?? "")), t);
            case RefKind.Npc when _ws.Ref != null:
                return t => Filter(_ws.Ref.Npcs.Select(e => new Suggestion(e.CodeName, e.Name)), t);
            case RefKind.Monster when _ws.Ref != null:
                return t => Filter(_ws.Ref.Monsters.Select(e => new Suggestion(e.CodeName, e.Name)), t);
            case RefKind.Item when _ws.Ref != null:
                return t => Filter(_ws.Ref.Items.Select(e => new Suggestion(e.CodeName, e.Name)), t);
            case RefKind.Text when _ws.Ref != null:
                return t => t.Length < 4 ? [] : Filter(_ws.Ref.Texts.Select(e => new Suggestion(e.Key, e.Value)), t);
            default:
                return null;
        }
    }

    // Starts-with matches first, then the code names and descriptions that contain the text.
    private static IEnumerable<Suggestion> Filter(IEnumerable<Suggestion> all, string text)
    {
        if (text.Length == 0)
            return all;
        var starts = new List<Suggestion>();
        var contains = new List<Suggestion>();
        foreach (Suggestion s in all)
        {
            if (s.Value.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                starts.Add(s);
            else if (contains.Count < 200 && (s.Value.Contains(text, StringComparison.OrdinalIgnoreCase) || s.Detail.Contains(text, StringComparison.OrdinalIgnoreCase)))
                contains.Add(s);
            if (starts.Count >= 200)
                break;
        }
        return starts.Concat(contains);
    }

    // ---------- groups ----------

    private UIElement GroupEditor(CallCommand c, ParamSpec group)
    {
        List<Expr[]> rows = c.Rows(group.Key);
        var columns = string.Join(",", group.Columns.Select(col => col.Kind == ParamKind.Number ? "110" : "*")) + ",Auto";
        Grid grid = Ui.Grid(columns);
        int r = 0;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int k = 0; k < group.Columns.Length && rows.Count > 0; k++)
            grid.Children.Add(Ui.T(Ui.Upper(group.Columns[k].Label), "caps").At(0, k).With(t => t.Margin = new Thickness(0, 0, 10, 3)));
        foreach (Expr[] row in rows)
        {
            r++;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Expr[] current = row;
            for (int k = 0; k < group.Columns.Length && k < row.Length; k++)
            {
                int column = k;
                FrameworkElement editor = Editor(group.Columns[k], row[k], e =>
                {
                    current[column] = e;
                    Commit();
                });
                editor.Margin = new Thickness(0, 0, 10, 4);
                editor.Tip(group.Columns[k].Tip);
                grid.Children.Add(editor.At(r, k));
            }
            Button remove = SmallButton("✕", "Remove the row", () =>
            {
                rows.Remove(current);
                Restructure();
            });
            remove.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(remove.At(r, group.Columns.Length));
        }
        Button add = Ui.Btn("+ " + Singular(group.Label), "sro", () =>
        {
            rows.Add(group.Columns.Select(col => Parser.ParseExpression(col.Default)).ToArray());
            Restructure();
        });
        add.Padding = new Thickness(10, 1, 10, 1);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                Ui.T($"{Ui.Upper(group.Label)}  ·  {rows.Count}", "fieldlabel").With(t => t.Margin = new Thickness(0, 4, 0, 4)),
                grid,
                add,
            },
        };
    }

    // "Monster classes" → "monster class", "NPCs" → "NPC", "Texts" → "text".
    private static string Singular(string label)
    {
        string s = label;
        if (s.EndsWith("sses", StringComparison.Ordinal))
            s = s[..^2];
        else if (s.EndsWith('s') && !s.EndsWith("ss", StringComparison.Ordinal))
            s = s[..^1];
        return s.Length > 1 && char.IsLower(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
    }

    private UIElement ExtraEditor(CallCommand c)
    {
        TextBox box = Ui.Input(field: true);
        box.Text = string.Join(", ", c.Extra.Select(LuaWriter.WriteExpression));
        box.LostKeyboardFocus += (_, _) =>
        {
            try
            {
                Expr call = Parser.ParseExpression("f(" + box.Text + ")");
                c.Extra.Clear();
                c.Extra.AddRange(((CallExpr)call).Args);
                box.ClearValue(BorderBrushProperty);
                Commit();
            }
            catch (LuaSyntaxException e)
            {
                box.BorderBrush = Palette.Brush(Palette.Bad);
                _toasts.Show("Extra arguments: " + e.Reason, true);
            }
        };
        return new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                Ui.T("EXTRA ARGUMENTS", "fieldlabel").With(t => t.Margin = new Thickness(0, 4, 0, 4)),
                box.Tip("Arguments after the known ones, kept as written (Lua, separated by commas)."),
            },
        };
    }

    // ---------- raw Lua ----------

    private UIElement RawCard(QuestStatement s)
    {
        TextBox box = new() { Style = (Style)Application.Current.FindResource("Code"), MinHeight = 30, MaxHeight = 300 };
        box.Text = s.ToLua();
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        box.LostKeyboardFocus += (_, _) =>
        {
            if (s is not RawStatement raw || box.Text == raw.ToLua())
                return;
            try
            {
                Stat parsed = RawStatement.ParseStatement(box.Text);
                // A call the catalog knows becomes a command card.
                if (CallCommand.TryParse(parsed) is CallCommand c)
                {
                    Quest.Statements[Quest.Statements.IndexOf(raw)] = c;
                    Restructure();
                    return;
                }
                raw.Statement = parsed;
                box.ClearValue(BorderBrushProperty);
                Commit();
            }
            catch (LuaSyntaxException e)
            {
                box.BorderBrush = Palette.Brush(Palette.Bad);
                _toasts.Show("Lua statement: " + e.Message, true);
            }
        };
        string subtitle = s is RawStatement { Statement: CallStat { Call.Function: NameExpr fn } } ? fn.Name + " (arguments the form does not know)" : "Lua";
        return CardFrame(CardHeader("Statement", subtitle, s), box);
    }
}

/// <summary>Lua name check (the decompiler's).</summary>
internal static class LuaDecompilerNames
{
    public static bool IsName(string s) => QuestScript.Lua.Decompiler.LuaDecompiler.IsName(s);
}
