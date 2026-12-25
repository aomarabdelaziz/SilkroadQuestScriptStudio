using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using JmxVsro.SroUi.Wpf;
using JmxVsro.SroUi.Wpf.Controls;
using Microsoft.Win32;
using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Syntax;
using QuestScript.Quests;
using QuestScript.Reference;
using QuestScript.Scripts;
using QuestScriptStudio.Views;

namespace QuestScriptStudio.Shell;

/// <summary>
/// The studio window: header with the file state, the nav bar with the menus and the editor tabs,
/// the quest list on the left, the selected quest's form / Lua / bytecode on the right.
/// </summary>
internal sealed class MainWindow : Window
{
    private enum Tab { Form, Lua, Bytecode }

    private readonly StudioSettings _settings;
    private readonly Workspace _ws = new();
    private readonly ListBox _list;
    private readonly TextBox _search = Ui.Input("Search quests…");
    private readonly TextBlock _listCount = Ui.T("", "caps");
    private readonly ContentControl _editor = new();
    private readonly Dictionary<Tab, Button> _tabs = [];
    private readonly TextBlock _fileText = Ui.T("—", "sysvalue");
    private readonly TextBlock _questsText = Ui.T("0", "sysvalue");
    private readonly TextBlock _listText = Ui.T("—", "sysvalue");
    private readonly Border _refDot = Ui.StatusDot();
    private readonly TextBlock _refText = Ui.T("NONE", "sysvalue");
    private readonly Border _changedDot = Ui.StatusDot();
    private readonly TextBlock _changedText = Ui.T("NO", "sysvalue");
    private readonly TextBlock _hint = Ui.T("", "caps");
    private readonly TextBlock _status = Ui.T("Open a quest script: File → Open (Ctrl+O)", "small", "muted");
    private readonly TextBlock _statusRight = Ui.T("", "small", "muted");
    private readonly ContextMenu _recentMenu = new();
    private List<ChunkItem> _items = [];
    private Tab _tab = Tab.Form;
    private ChunkItem? _selected;
    private SourceView? _sourceView;
    private bool _closeConfirmed;

    public Dialogs DialogLayer { get; } = new();
    public Toasts ToastLayer { get; } = new();

    public MainWindow(StudioSettings settings, string? openArg)
    {
        _settings = settings;
        SroWpf.Style(this);
        Title = "Quest Script Studio";
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/QuestScriptStudio;component/Assets/QuestScriptStudio.ico"));
        Width = Math.Max(1100, settings.Width);
        Height = Math.Max(700, settings.Height);
        MinWidth = 980;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (settings.Maximized)
            WindowState = WindowState.Maximized;

        _list = new ListBox
        {
            Style = (Style)Application.Current.FindResource("Rows"),
            ItemContainerStyle = (Style)Application.Current.FindResource("RowItem"),
            ItemTemplate = ChunkItem.Template(),
        };
        _list.SelectionChanged += (_, _) => Select(_list.SelectedItem as ChunkItem);
        _search.TextChanged += (_, _) => FillList();

        DockPanel page = new();
        page.Children.Add(Header());
        page.Children.Add(NavBar());
        page.Children.Add(StatusBar());
        page.Children.Add(Body());
        Content = new Grid
        {
            Children =
            {
                new SroBorder { Background = Palette.Brush(Palette.Bg), Overlay = Palette.PageGlow, Noise = true, Child = page },
                DialogLayer,
                ToastLayer,
            },
        };
        PreviewKeyDown += OnWindowKey;
        Closing += OnClosing;
        SelectTab(Tab.Form);
        ShowEmpty();
        UpdateHeader();

        bool opened = false;
        ContentRendered += (_, _) =>
        {
            if (opened)
                return;
            opened = true;
            if (settings.ReferenceFolder != null && ReferenceData.LooksLikeReferenceFolder(settings.ReferenceFolder))
                _ = LoadReference(settings.ReferenceFolder, quiet: true);
            string? path = openArg ?? settings.LastFile;
            if (path != null && (File.Exists(path) || (openArg != null && Directory.Exists(path))))
                Open(path);
        };
    }

    // ---------- layout ----------

    private UIElement Header()
    {
        StackPanel title = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.T("Quest Script Studio", "h1"),
                Ui.T("SILKROAD GAME SERVER QUEST SCRIPTS", "h1small").With(t => t.Margin = new Thickness(0, 3, 0, 0)),
            },
        };
        StackPanel chips = Ui.Row(8,
            Chip("FILE", null, _fileText),
            Chip("QUESTS", null, _questsText),
            Chip("QUEST LIST", null, _listText),
            Chip("REFERENCE", _refDot, _refText),
            Chip("UNSAVED", _changedDot, _changedText));
        chips.VerticalAlignment = VerticalAlignment.Center;
        chips.HorizontalAlignment = HorizontalAlignment.Right;
        Grid grid = Ui.Grid("Auto,*");
        grid.Children.Add(title);
        grid.Children.Add(chips.At(0, 1));
        return new StackPanel
        {
            Children =
            {
                new Border
                {
                    Padding = new Thickness(20, 10, 20, 10), Background = Palette.Vertical("#0f0e0c", "#070707"),
                    BorderBrush = Brushes.Black, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid,
                },
                Ui.GoldRule(),
            },
        }.Docked(Dock.Top);
    }

    private static Border Chip(string label, Border? dot, TextBlock value)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal };
        if (dot != null)
            row.Children.Add(dot);
        row.Children.Add(Ui.T(label, "syslabel").With(t => t.Margin = new Thickness(0, 0, 8, 0)));
        row.Children.Add(value);
        return Ui.SysItem(row);
    }

    private UIElement NavBar()
    {
        ContextMenu fileMenu = Menu(
            ("Open script…", OpenFileAsk, "Ctrl+O"),
            ("Open folder of .lua files…", OpenFolderAsk, null),
            ("Recent", null, null),
            ("-", null, null),
            ("Save", () => Save(null), "Ctrl+S"),
            ("Save as…", SaveAsAsk, "Ctrl+Shift+S"),
            ("Export every chunk as .lua…", ExportAsk, null),
            ("Export this chunk as .lua…", ExportChunkAsk, null),
            ("-", null, null),
            ("Open the file's folder", OpenFolderOfFile, null),
            ("Exit", Close, "Alt+F4"));
        Button file = Ui.Btn("File", "menu").WithMenu(fileMenu);
        var recent = (MenuItem)fileMenu.Items[2];
        fileMenu.Opened += (_, _) => FillRecent(recent);

        Button quest = Ui.Btn("Quest", "menu").WithMenu(Menu(
            ("New quest…", () => _ = NewQuestAsk(), "Ctrl+N"),
            ("Duplicate quest…", () => _ = DuplicateAsk(), "Ctrl+D"),
            ("Delete quest…", () => _ = DeleteAsk(), null),
            ("-", null, null),
            ("Register in the quest list", RegisterSelected, null),
            ("Remove from the quest list", UnregisterSelected, null)));
        Button settings = Ui.Btn("Settings", "menu").WithMenu(Menu(
            ("Reference data folder…", ChooseReferenceAsk, null),
            ("Forget the reference data", () =>
            {
                _ws.Ref = null;
                _settings.ReferenceFolder = null;
                _settings.Save();
                UpdateHeader();
                ShowEditor();
            }, null),
            ("-", null, null),
            ("About", () => _ = DialogLayer.Info("Quest Script Studio",
                "Reads the game server's quest scripts (Quest.sct, Event.sct and the other .sct files: Lua 5.1 bytecode, " +
                "or .lua sources), shows each quest as a form and writes it back.\n\n" +
                "Untouched quests are saved byte for byte as they were read; edited ones are compiled again. " +
                "Every decompiled chunk is checked: it must compile back to the same code, else it is kept as bytecode.\n\n" +
                "The server loads NAME.LUA when it exists next to NAME.sct, else NAME.sct."), null)));

        StackPanel left = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(file);
        left.Children.Add(quest.With(b => b.Margin = new Thickness(2, 0, 0, 0)));
        left.Children.Add(settings.With(b => b.Margin = new Thickness(2, 0, 0, 0)));
        left.Children.Add(new Border { Width = 1, Height = 22, Background = Palette.Brush("#3a352a"), Margin = new Thickness(10, 0, 10, 0) });
        foreach ((Tab tab, string text, string tip) in new[]
        {
            (Tab.Form, "Quest form", "Ctrl+1: the quest's calls as fields"),
            (Tab.Lua, "Lua source", "Ctrl+2: the chunk as Lua, edit and apply"),
            (Tab.Bytecode, "Bytecode", "Ctrl+3: what the server runs (luac -l)"),
        })
        {
            Tab t = tab;
            Button b = Ui.Btn(Ui.Upper(text), "modtab", () => SelectTab(t)).Tip(tip);
            b.Margin = new Thickness(0, 0, 8, 0);
            _tabs[tab] = b;
            left.Children.Add(b);
        }
        Grid bar = Ui.Grid("*,Auto");
        bar.Children.Add(left);
        bar.Children.Add(_hint.At(0, 1));
        return new Border
        {
            Padding = new Thickness(14, 6, 20, 6), Background = Palette.Vertical("#15130f", "#0a0908"),
            BorderBrush = Palette.Brush("#2a2620"), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar,
        }.Docked(Dock.Top);
    }

    private static ContextMenu Menu(params (string Text, Action? Click, string? Gesture)[] items)
    {
        ContextMenu m = new();
        foreach ((string text, Action? click, string? gesture) in items)
        {
            if (text == "-")
            {
                m.Items.Add(new Separator());
                continue;
            }
            MenuItem item = new() { Header = text, InputGestureText = gesture ?? "" };
            if (click != null)
                item.Click += (_, _) => click();
            m.Items.Add(item);
        }
        return m;
    }

    private void FillRecent(MenuItem recent)
    {
        recent.Items.Clear();
        foreach (string path in _settings.RecentFiles)
        {
            string p = path;
            var item = new MenuItem { Header = p };
            item.Click += (_, _) => _ = OpenAsk(p);
            recent.Items.Add(item);
        }
        recent.IsEnabled = recent.Items.Count > 0;
    }

    private UIElement StatusBar()
    {
        Grid grid = Ui.Grid("Auto,*,Auto");
        Border dot = Ui.StatusDot();
        Ui.SetDot(dot, true);
        dot.Margin = new Thickness(0, 0, 12, 0);
        grid.Children.Add(dot);
        grid.Children.Add(_status.At(0, 1).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        grid.Children.Add(_statusRight.At(0, 2));
        return new Border
        {
            Padding = new Thickness(16, 5, 16, 5), Background = Palette.Vertical("#12110e", "#090807"),
            BorderBrush = Palette.Brush("#2a2620"), BorderThickness = new Thickness(0, 1, 0, 0), Child = grid,
        }.Docked(Dock.Bottom);
    }

    private UIElement Body()
    {
        Grid head = Ui.Grid("*,Auto");
        head.Children.Add(_search);
        head.Margin = new Thickness(0, 0, 0, 6);
        DockPanel listPanel = new();
        listPanel.Children.Add(head.Docked(Dock.Top));
        listPanel.Children.Add(_listCount.Docked(Dock.Bottom).With(t => t.Margin = new Thickness(2, 6, 0, 0)));
        listPanel.Children.Add(_list);
        SroBorder card = Ui.Card("Quests", listPanel);
        card.Margin = new Thickness(12, 12, 0, 12);

        Grid body = Ui.Grid($"{Math.Clamp(_settings.ListWidth, 220, 600).ToString(System.Globalization.CultureInfo.InvariantCulture)},6,*");
        body.Children.Add(card);
        var splitter = new GridSplitter { Style = (Style)Application.Current.FindResource("Splitter"), Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        splitter.DragCompleted += (_, _) => _settings.ListWidth = body.ColumnDefinitions[0].ActualWidth;
        body.Children.Add(splitter.At(0, 1));
        body.Children.Add(_editor.At(0, 2));
        return body;
    }

    // ---------- files ----------

    private async Task<bool> ConfirmDiscard()
    {
        if (!_ws.Modified && _sourceView?.HasPendingEdits != true)
            return true;
        int r = await DialogLayer.Run("Unsaved changes",
            Ui.P($"{Path.GetFileName(_ws.File?.Path)} has changes that are not saved."),
            ["Save", "!Discard", "Cancel"], defaultButton: 0, cancelButton: 2);
        if (r == 0)
            return Save(null);
        return r == 1;
    }

    private void OpenFileAsk()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a quest script",
            Filter = "Quest scripts (*.sct;*.lua)|*.sct;*.lua|Bytecode (*.sct)|*.sct|Lua source (*.lua)|*.lua|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(_ws.File?.Path ?? _settings.LastFile ?? "") ?? "",
        };
        if (dlg.ShowDialog(this) == true)
            _ = OpenAsk(dlg.FileName);
    }

    private void OpenFolderAsk()
    {
        var dlg = new OpenFolderDialog { Title = "A folder of .lua files (one chunk each, as luac combines them)" };
        if (dlg.ShowDialog(this) == true)
            _ = OpenAsk(dlg.FolderName);
    }

    private async Task OpenAsk(string path)
    {
        if (await ConfirmDiscard())
            Open(path);
    }

    private void Open(string path)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _ws.Open(path);
            _sourceView = null;
            _selected = null;
            if (!_ws.NeedsPath)
            {
                _settings.AddRecent(Path.GetFullPath(path));
                _settings.Save();
            }
            _items = _ws.File!.Chunks.Select(c => new ChunkItem(c, _ws)).ToList();
            FillList();
            if (_list.Items.Count > 0)
                _list.SelectedIndex = 0;
            else
                ShowEmpty();
            SetStatus($"Opened {path}");
            if (_ws.Warning != null)
                ToastLayer.Show(_ws.Warning, true);
            if (_ws.NeedsPath)
                ToastLayer.Show("Made from the folder's .lua files: Save asks where to write the .sct");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ChunkFormatException or LuaSyntaxException)
        {
            ToastLayer.Show($"Cannot open {Path.GetFileName(path)}: {e.Message}", true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            UpdateHeader();
        }
    }

    private bool ApplyPendingSource()
    {
        if (_sourceView?.HasPendingEdits != true)
            return true;
        _sourceView.Apply();
        if (_sourceView.HasPendingEdits)
        {
            ToastLayer.Show("The Lua tab has edits that do not compile: fix or revert them first", true);
            return false;
        }
        return true;
    }

    private bool Save(string? path)
    {
        if (_ws.File == null)
            return false;
        if (!ApplyPendingSource())
            return false;
        if (path == null && _ws.NeedsPath)
        {
            SaveAsAsk();
            return !_ws.NeedsPath;
        }
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            string message = _ws.Save(path);
            if (path != null)
            {
                _settings.AddRecent(_ws.File.Path);
                _settings.Save();
            }
            ToastLayer.Show(message);
            SetStatus(message);
            foreach (ChunkItem i in _items)
                i.Update();
            return true;
        }
        catch (ScriptCompileException e)
        {
            ToastLayer.Show(e.Message, true);
            ChunkItem? item = _items.FirstOrDefault(i => i.Chunk == e.Chunk);
            if (item != null)
            {
                _search.Text = "";
                _list.SelectedItem = item;
                SelectTab(Tab.Lua);
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ToastLayer.Show("Not saved: " + e.Message, true);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
            UpdateHeader();
        }
    }

    private void SaveAsAsk()
    {
        if (_ws.File == null)
            return;
        bool single = _ws.File.Chunks.Count == 1;
        var dlg = new SaveFileDialog
        {
            Title = "Save the script",
            FileName = Path.GetFileName(_ws.File.Path),
            InitialDirectory = Path.GetDirectoryName(_ws.File.Path) ?? "",
            Filter = single ? "Bytecode (*.sct)|*.sct|Lua source (*.lua)|*.lua" : "Bytecode (*.sct)|*.sct",
            FilterIndex = single && _ws.File.Format == ScriptFormat.Source ? 2 : 1,
        };
        if (dlg.ShowDialog(this) == true)
            Save(dlg.FileName);
    }

    private void ExportAsk()
    {
        if (_ws.File == null || !ApplyPendingSource())
            return;
        var dlg = new OpenFolderDialog { Title = "Folder for the .lua files (one per chunk)" };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _ws.File.ExportSources(dlg.FolderName);
            int failed = _ws.File.Chunks.Count(c => !c.CanEdit);
            ToastLayer.Show($"Exported {_ws.File.Chunks.Count} .lua file(s) to {dlg.FolderName}" + (failed > 0 ? $" ({failed} kept as bytecode listings)" : ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ToastLayer.Show("Not exported: " + e.Message, true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private void ExportChunkAsk()
    {
        if (_selected == null || !ApplyPendingSource())
            return;
        var dlg = new SaveFileDialog { Title = "Save the chunk as Lua", FileName = _selected.Chunk.FileName, Filter = "Lua source (*.lua)|*.lua" };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            File.WriteAllBytes(dlg.FileName, Chunk.Latin1.GetBytes(_selected.Chunk.Source));
            ToastLayer.Show("Saved " + dlg.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ToastLayer.Show("Not saved: " + e.Message, true);
        }
    }

    private void OpenFolderOfFile()
    {
        if (_ws.File != null && Path.GetDirectoryName(_ws.File.Path) is string dir && Directory.Exists(dir))
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_ws.File.Path}\"");
    }

    // ---------- reference data ----------

    private void ChooseReferenceAsk()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "The reference text folder (CharacterData.txt, ItemData.txt, TextQuest_*.txt …)",
            InitialDirectory = _settings.ReferenceFolder ?? "",
        };
        if (dlg.ShowDialog(this) != true)
            return;
        if (!ReferenceData.LooksLikeReferenceFolder(dlg.FolderName))
        {
            ToastLayer.Show("No CharacterData.txt in that folder: choose the game's textdata folder (server_dep\\silkroad\\textdata)", true);
            return;
        }
        _ = LoadReference(dlg.FolderName, quiet: false);
    }

    private async Task LoadReference(string folder, bool quiet)
    {
        _refText.Text = "LOADING";
        Ui.SetDot(_refDot, null);
        try
        {
            ReferenceData data = await Task.Run(() => ReferenceData.Load(folder));
            _ws.Ref = data;
            _settings.ReferenceFolder = folder;
            _settings.Save();
            foreach (ChunkItem i in _items)
                i.Update();
            if (!quiet)
                ToastLayer.Show($"Reference data: {data.Npcs.Count} NPCs, {data.Monsters.Count} monsters, {data.Items.Count} items, {data.Texts.Count} texts");
            ShowEditor();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ToastLayer.Show("Reference data not read: " + e.Message, true);
        }
        UpdateHeader();
    }

    // ---------- list ----------

    private void FillList()
    {
        string q = _search.Text.Trim();
        List<ChunkItem> shown = q.Length == 0 ? _items : _items.Where(i => i.Matches(q)).ToList();
        ChunkItem? keep = _selected;
        _list.ItemsSource = shown;
        if (keep != null && shown.Contains(keep))
        {
            _list.SelectedItem = keep;
            _list.ScrollIntoView(keep);
        }
        _listCount.Text = q.Length == 0 ? $"{_items.Count} CHUNKS" : $"{shown.Count} OF {_items.Count}";
    }

    private void Select(ChunkItem? item)
    {
        if (item == null || item == _selected)
            return;
        if (_sourceView?.HasPendingEdits == true)
        {
            _sourceView.Apply();
            if (_sourceView.HasPendingEdits)
            {
                ToastLayer.Show("The Lua tab has edits that do not compile: fix or revert them first", true);
                _list.SelectedItem = _selected;
                return;
            }
        }
        _selected = item;
        ShowEditor();
    }

    // ---------- editor ----------

    private void SelectTab(Tab tab)
    {
        if (_tab != tab && !ApplyPendingSource())
            return;
        _tab = tab;
        foreach ((Tab t, Button b) in _tabs)
            Ui.SetOn(b, t == tab);
        Ui.SetText(_hint, tab switch
        {
            Tab.Form => "EDIT THE QUEST'S CALLS",
            Tab.Lua => "CTRL+ENTER APPLIES THE SOURCE",
            _ => "LUAC -L LISTING",
        });
        ShowEditor();
    }

    private void ShowEmpty()
    {
        _editor.Content = new Border
        {
            Margin = new Thickness(12),
            Child = Ui.Card("Quest Script Studio", Ui.P(
                "Open the game server's Quest.sct (Script\\VIETNAM) with File → Open, or a .lua file, or a folder of .lua files.\n\n" +
                "Each quest is listed on the left. The form shows its start conditions, NPCs, missions, menu texts and rewards; " +
                "the Lua tab shows the same quest as source. Both can be edited, and Save writes the .sct back.\n\n" +
                "For NPC, monster and item names, set the reference text folder in Settings.", "muted")),
        };
    }

    private void ShowEditor()
    {
        _sourceView = null;
        if (_selected == null)
        {
            if (_ws.File == null)
                ShowEmpty();
            else
                _editor.Content = null;
            return;
        }
        ChunkSession session = _ws.Session(_selected.Chunk);
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            UIElement view = _tab switch
            {
                Tab.Form => new QuestForm(session, _ws, ToastLayer, OnEdited, _ => { _selected?.Update(); FillList(); }),
                Tab.Lua => _sourceView = new SourceView(session, OnEdited),
                _ => new BytecodeView(session),
            };
            _editor.Content = new Border { Margin = new Thickness(6, 12, 12, 12), Child = Ui.Card(_selected.Name, view) };
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        SetStatus($"{_selected.Chunk.FileName}" + (_selected.Chunk.CanEdit ? "" : " — kept as bytecode: " + _selected.Chunk.DecompileError));
    }

    private void OnEdited()
    {
        _selected?.Update();
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        ScriptFile? f = _ws.File;
        _fileText.Text = f == null ? "—" : Path.GetFileName(f.Path) + (_ws.NeedsPath ? " (new)" : "");
        _questsText.Text = f == null ? "0" : f.Chunks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _listText.Text = _ws.List == null ? "—" : $"{_ws.List.Entries.Count}{(_ws.ListChanged ? " •" : "")}";
        if (_ws.Ref != null)
        {
            _refText.Text = "LOADED";
            Ui.SetDot(_refDot, true);
        }
        else if (_refText.Text != "LOADING")
        {
            _refText.Text = "NONE";
            Ui.SetDot(_refDot, false);
        }
        _statusRight.Text = f == null ? "" : f.Format == ScriptFormat.Bytecode
            ? $"Lua 5.1 bytecode · size_t {f.SizeT}{(f.Combined || f.Chunks.Count > 1 ? " · luac combined" : "")} · {f.Chunks.Count} chunk(s)"
            : "Lua source";
        bool modified = _ws.Modified;
        _changedText.Text = modified ? "YES" : "NO";
        Ui.SetDot(_changedDot, modified ? null : true);
        Title = "Quest Script Studio" + (f == null ? "" : " — " + Path.GetFileName(f.Path) + (modified ? " •" : ""));
    }

    private void SetStatus(string text) => _status.Text = text;

    // ---------- quests ----------

    private IEnumerable<string> ExistingNames() => _items.Select(i => i.Name).Concat(_items.SelectMany(i => i.Chunk.FunctionNames));

    private async Task NewQuestAsk()
    {
        if (_ws.File == null)
        {
            ToastLayer.Show("Open a quest script first (the new quest is added to it)", true);
            return;
        }
        TextBox code = Ui.Input("QNO_...", field: true);
        code.Text = "QNO_";
        SuggestBox npc = new("NPC_", t => _ws.Ref == null ? [] : Filter(_ws.Ref.Npcs, t));
        SuggestBox mob = new("MOB_", t => _ws.Ref == null ? [] : Filter(_ws.Ref.Monsters, t));
        TextBox min = Ui.Input(field: true), upper = Ui.Input(field: true), kills = Ui.Input(field: true), exp = Ui.Input(field: true), gold = Ui.Input(field: true);
        min.Text = "1";
        upper.Text = "10";
        kills.Text = "10";
        exp.Text = "100";
        gold.Text = "100";
        bool register = _ws.List != null;
        CheckBox reg = new() { Content = "Register it in " + (_ws.ListFile != null ? Path.GetFileName(_ws.ListFile.Path) : "the quest list"), IsChecked = register, IsEnabled = register };
        var body = new StackPanel
        {
            Children =
            {
                Ui.P("A quest as the original ones are made: one NPC gives and completes it, a kill mission, the menu texts, a reward. Everything can be changed in the form afterwards.", "muted"),
                Ui.Kv(
                [
                    ("Code name", code),
                    ("NPC", npc),
                    ("Monster", mob),
                    ("Min level", min),
                    ("Upper level", upper),
                    ("Kill count", kills),
                    ("EXP", exp),
                    ("Gold", gold),
                ], 110).With(g => g.Margin = new Thickness(0, 12, 0, 10)),
                reg,
            },
        };
        while (true)
        {
            if (await DialogLayer.Run("New quest", body, ["Create", "Cancel"], cancelButton: 1, focus: code, width: 560) != 0)
                return;
            string name = code.Text.Trim();
            string? error = CheckNewName(name);
            bool numbers = TryNumber(min, out double minLevel) & TryNumber(upper, out double upperLevel) & TryNumber(kills, out double killCount)
                & TryNumber(exp, out double expValue) & TryNumber(gold, out double goldValue);
            if (error == null && !numbers)
                error = "the levels, kill count, EXP and gold are numbers";
            if (error != null)
            {
                ToastLayer.Show(error, true);
                continue;
            }
            QuestDefinition q = QuestTemplate.Create(new NewQuestOptions(name, npc.Box.Text.Trim(), mob.Box.Text.Trim(), (int)minLevel, (int)upperLevel)
            {
                KillCount = (int)killCount,
                Exp = expValue,
                Gold = goldValue,
            });
            AddQuestChunk(QuestTemplate.FileNameOf(name), QuestTemplate.Source(q), name, reg.IsChecked == true);
            ToastLayer.Show($"{name} added. Its text keys (SN_{name}, SN_TALK_{name}_..) and the refquest entry come from the reference data.");
            return;
        }
    }

    private static bool TryNumber(TextBox box, out double value) =>
        double.TryParse(box.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

    private static IEnumerable<Suggestion> Filter(List<RefEntry> list, string text) =>
        list.Where(e => text.Length == 0 || e.CodeName.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Take(200).Select(e => new Suggestion(e.CodeName, e.Name));

    private string? CheckNewName(string name)
    {
        if (!LuaDecompilerNames.IsName(name))
            return $"'{name}' is not a Lua name (letters, digits and _, not starting with a digit)";
        if (ExistingNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"{name} exists already";
        return null;
    }

    private void AddQuestChunk(string fileName, string source, string function, bool register)
    {
        ScriptChunk chunk = _ws.File!.AddChunk(fileName, source);
        if (register)
            _ws.AddToList(chunk, function);
        var item = new ChunkItem(chunk, _ws);
        _items.Add(item);
        _search.Text = "";
        FillList();
        _list.SelectedItem = item;
        _list.ScrollIntoView(item);
        SelectTab(Tab.Form);
        UpdateHeader();
    }

    private async Task DuplicateAsk()
    {
        if (_selected == null || !ApplyPendingSource())
            return;
        if (!_selected.Chunk.CanEdit)
        {
            ToastLayer.Show("This chunk is kept as bytecode and cannot be copied as Lua", true);
            return;
        }
        string old = _selected.Name;
        TextBox code = Ui.Input(field: true);
        code.Text = old + "_COPY";
        var body = new StackPanel
        {
            Children =
            {
                Ui.P($"A copy of {old}: every '{old}' in its source (the function, LuaGetQuestID, the text keys) is replaced by the new name.", "muted"),
                Ui.Kv([("New code name", code)], 130).With(g => g.Margin = new Thickness(0, 12, 0, 0)),
            },
        };
        while (true)
        {
            if (await DialogLayer.Run("Duplicate quest", body, ["Duplicate", "Cancel"], cancelButton: 1, focus: code, width: 560) != 0)
                return;
            string name = code.Text.Trim();
            if (CheckNewName(name) is string error)
            {
                ToastLayer.Show(error, true);
                continue;
            }
            string source = _selected.Chunk.Source.Replace(old, name, StringComparison.Ordinal);
            AddQuestChunk(QuestTemplate.FileNameOf(name), source, name, _ws.IsListed(_selected.Chunk) == true);
            return;
        }
    }

    private async Task DeleteAsk()
    {
        if (_selected == null)
            return;
        ChunkItem item = _selected;
        bool listed = _ws.IsListed(item.Chunk) == true;
        if (!await DialogLayer.Confirm("Delete quest",
                $"Remove {item.Name} ({item.Chunk.FileName}) from {Path.GetFileName(_ws.File!.Path)}" +
                (listed ? $" and from {Path.GetFileName(_ws.ListFile!.Path)}" : "") + "? The files change when you save.", "Delete", danger: true))
            return;
        _ws.File.RemoveChunk(item.Chunk);
        _ws.RemoveFromList(item.Chunk);
        _ws.Forget(item.Chunk);
        int index = _items.IndexOf(item);
        _items.Remove(item);
        _selected = null;
        _sourceView = null;
        FillList();
        if (_list.Items.Count > 0)
            _list.SelectedIndex = Math.Min(index, _list.Items.Count - 1);
        else
            ShowEditor();
        UpdateHeader();
    }

    private void RegisterSelected()
    {
        if (_selected == null)
            return;
        if (_ws.List == null)
        {
            ToastLayer.Show("No quest list (QuestList.sct / EventList.sct) next to this file", true);
            return;
        }
        string function = _ws.Session(_selected.Chunk).Doc?.Quest?.CodeName ?? _selected.Name;
        _ws.AddToList(_selected.Chunk, function);
        _selected.Update();
        UpdateHeader();
        ShowEditor();
    }

    private void UnregisterSelected()
    {
        if (_selected == null || _ws.List == null)
            return;
        _ws.RemoveFromList(_selected.Chunk);
        _selected.Update();
        UpdateHeader();
        ShowEditor();
    }

    // ---------- keys / closing ----------

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (DialogLayer.IsOpen)
            return;
        ModifierKeys mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool handled = true;
        if (mods == ModifierKeys.Control && key == Key.O)
            OpenFileAsk();
        else if (mods == ModifierKeys.Control && key == Key.S)
            Save(null);
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S)
            SaveAsAsk();
        else if (mods == ModifierKeys.Control && key == Key.N)
            _ = NewQuestAsk();
        else if (mods == ModifierKeys.Control && key == Key.D)
            _ = DuplicateAsk();
        else if (mods == ModifierKeys.Control && key == Key.F)
        {
            _search.Focus();
            _search.SelectAll();
        }
        else if (mods == ModifierKeys.Control && key is Key.D1 or Key.D2 or Key.D3)
            SelectTab(key == Key.D1 ? Tab.Form : key == Key.D2 ? Tab.Lua : Tab.Bytecode);
        else
            handled = false;
        e.Handled = handled;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _settings.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            _settings.Width = Width;
            _settings.Height = Height;
        }
        _settings.Save();
        if (_closeConfirmed || (!_ws.Modified && _sourceView?.HasPendingEdits != true))
            return;
        e.Cancel = true;
        if (await ConfirmDiscard())
        {
            _closeConfirmed = true;
            Close();
        }
    }
}

/// <summary>A row of the quest list.</summary>
internal sealed class ChunkItem(ScriptChunk chunk, Workspace ws) : INotifyPropertyChanged
{
    public ScriptChunk Chunk { get; } = chunk;
    public string Name => Workspace.DisplayName(Chunk);
    public string File => Chunk.FileName;
    public string Badge => (Chunk.Modified ? "● " : "") + (ws.IsListed(Chunk) == false ? "⚠" : "") + (Chunk.CanEdit ? "" : "⛔");
    public string Description => ws.Ref?.Describe("SN_" + Name) ?? "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Badge)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(File)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
    }

    public bool Matches(string q) =>
        Name.Contains(q, StringComparison.OrdinalIgnoreCase) || File.Contains(q, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(q, StringComparison.OrdinalIgnoreCase);

    public static DataTemplate Template()
    {
        var root = new FrameworkElementFactory(typeof(DockPanel));
        root.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 4, 8, 4));

        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Name)));
        name.SetValue(TextBlock.ForegroundProperty, Palette.Brush(Palette.Value));
        name.SetValue(TextBlock.FontSizeProperty, 13.0);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var desc = new FrameworkElementFactory(typeof(TextBlock));
        desc.SetBinding(TextBlock.TextProperty, new Binding(nameof(Description)));
        desc.SetValue(TextBlock.ForegroundProperty, Palette.Brush(Palette.Muted));
        desc.SetValue(TextBlock.FontSizeProperty, 11.5);
        desc.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var hideEmpty = new Style(typeof(TextBlock));
        var empty = new DataTrigger { Binding = new Binding(nameof(Description)), Value = "" };
        empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        hideEmpty.Triggers.Add(empty);
        desc.SetValue(FrameworkElement.StyleProperty, hideEmpty);
        stack.AppendChild(name);
        stack.AppendChild(desc);

        var badge = new FrameworkElementFactory(typeof(TextBlock));
        badge.SetBinding(TextBlock.TextProperty, new Binding(nameof(Badge)));
        badge.SetValue(TextBlock.ForegroundProperty, Palette.Brush(Palette.Warn));
        badge.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        badge.SetValue(DockPanel.DockProperty, Dock.Right);
        badge.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        root.AppendChild(badge);
        root.AppendChild(stack);
        root.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(File)));
        return new DataTemplate(typeof(ChunkItem)) { VisualTree = root };
    }
}
