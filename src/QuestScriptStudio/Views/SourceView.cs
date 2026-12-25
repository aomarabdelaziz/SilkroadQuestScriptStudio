using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using JmxVsro.SroUi.Wpf;
using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Compiler;
using QuestScript.Lua.Syntax;
using QuestScriptStudio.Shell;

namespace QuestScriptStudio.Views;

/// <summary>
/// The Lua source of a chunk. Typed changes are applied with Apply (Ctrl+Enter): the source must
/// parse and compile, then the form shows it.
/// </summary>
internal sealed class SourceView : DockPanel
{
    private readonly ChunkSession _session;
    private readonly Action _applied;
    private readonly TextBox _code;
    private readonly TextBlock _state = Ui.T("", "small");
    private readonly Button _apply;
    private readonly Button _revert;

    public SourceView(ChunkSession session, Action applied)
    {
        _session = session;
        _applied = applied;
        _code = new TextBox { Style = (Style)Application.Current.FindResource("Code"), Text = session.Chunk.Source };
        _code.IsReadOnly = !session.Chunk.CanEdit;
        _code.TextChanged += (_, _) => UpdateState();
        _code.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Apply();
                e.Handled = true;
            }
        };
        _apply = Ui.Btn("Apply", "primary", Apply).Tip("Ctrl+Enter: use this source (it must compile)");
        _revert = Ui.Btn("Revert", "sro", () => _code.Text = _session.Chunk.Source).Tip("Back to the chunk's current source");
        _revert.Margin = new Thickness(8, 0, 0, 0);
        Grid bar = Ui.Grid("Auto,Auto,*");
        bar.Children.Add(_apply);
        bar.Children.Add(_revert.At(0, 1));
        bar.Children.Add(_state.At(0, 2).With(t => { t.Margin = new Thickness(14, 0, 0, 0); t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        bar.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(bar.Docked(Dock.Top));
        Children.Add(_code);
        Margin = new Thickness(14, 10, 14, 14);
        UpdateState();
        _code.Loaded += (_, _) =>
        {
            _code.CaretIndex = 0;
            _code.ScrollToHome();
        };
    }

    public bool HasPendingEdits => _code.Text != _session.Chunk.Source;

    private void UpdateState()
    {
        bool pending = HasPendingEdits;
        _apply.IsEnabled = pending && _session.Chunk.CanEdit;
        _revert.IsEnabled = pending;
        if (!_session.Chunk.CanEdit)
            Set("read only: kept as bytecode", "bad");
        else if (pending)
            Set("edited: Apply (Ctrl+Enter) to use it", "gold");
        else if (_session.Chunk.Modified)
            Set("changed since the file was opened: compiled when the file is saved", "gold");
        else if (_session.Chunk.Verified)
            Set("✓ decompiled from the bytecode and checked: it compiles back to the same code", "good");
        else
            Set("as read from the file", "muted");
    }

    private void Set(string text, string kind)
    {
        _state.Text = text;
        _state.Foreground = Palette.Brush(kind switch { "bad" => Palette.Bad, "good" => Palette.Good, "gold" => Palette.Gold, _ => Palette.Muted });
    }

    public void Apply()
    {
        if (!HasPendingEdits || !_session.Chunk.CanEdit)
            return;
        string? error = _session.ApplySource(_code.Text, out int line);
        if (error != null)
        {
            Set(error, "bad");
            if (line > 0)
                GoToLine(line);
            return;
        }
        UpdateState();
        _applied();
    }

    private void GoToLine(int line)
    {
        int index = line - 1 < _code.LineCount ? _code.GetCharacterIndexFromLineIndex(Math.Max(0, line - 1)) : _code.Text.Length;
        _code.Focus();
        _code.CaretIndex = index;
        _code.ScrollToLine(Math.Max(0, line - 1));
        int length = _code.GetLineLength(Math.Max(0, Math.Min(line - 1, _code.LineCount - 1)));
        _code.Select(index, Math.Max(0, length));
    }
}

/// <summary>The chunk's bytecode as luac -l lists it (what the server runs).</summary>
internal sealed class BytecodeView : DockPanel
{
    public BytecodeView(ChunkSession session)
    {
        string text;
        try
        {
            Proto p = session.Chunk.Compile();
            text = (session.Chunk.Modified ? "-- compiled from the edited source\n" : "-- as read from the file\n") + Disassembler.List(p);
        }
        catch (Exception e) when (e is LuaSyntaxException or LuaCompileException)
        {
            text = "-- the source does not compile: " + e.Message;
        }
        var code = new TextBox { Style = (Style)Application.Current.FindResource("Code"), Text = text, IsReadOnly = true };
        Children.Add(code);
        Margin = new Thickness(14, 10, 14, 14);
    }
}
