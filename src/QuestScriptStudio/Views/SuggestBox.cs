using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using JmxVsro.SroUi.Wpf;

namespace QuestScriptStudio.Views;

/// <summary>One suggestion: the value put in the box and a description shown beside it.</summary>
internal sealed record Suggestion(string Value, string Detail);

/// <summary>
/// A text box with a list of suggestions under it, filtered by what is typed (code names of NPCs,
/// monsters and items, text keys, constants). Any text can be typed: the list only helps.
/// </summary>
internal sealed class SuggestBox : Grid
{
    private const int MaxShown = 120;
    private readonly Func<string, IEnumerable<Suggestion>> _source;
    private readonly Popup _popup;
    private readonly ListBox _list;
    private bool _quiet;

    public TextBox Box { get; }
    /// <summary>The text changed (typed or picked).</summary>
    public event Action<string>? TextChanged;

    public SuggestBox(string text, Func<string, IEnumerable<Suggestion>> source, bool mono = true)
    {
        _source = source;
        Box = Ui.Input();
        Box.Text = text;
        Box.Padding = new Thickness(6, 5, 24, 5);
        if (mono)
        {
            Box.FontFamily = Ui.MonoFont;
            Box.FontSize = 13;
        }
        Button arrow = new()
        {
            Width = 22,
            HorizontalAlignment = HorizontalAlignment.Right,
            Focusable = false,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Template = ArrowTemplate(),
        };
        arrow.Click += (_, _) =>
        {
            if (_popup!.IsOpen)
                _popup.IsOpen = false;
            else
            {
                Fill("");
                Box.Focus();
            }
        };
        Children.Add(Box);
        Children.Add(arrow);

        _list = new ListBox
        {
            Style = (Style)Application.Current.FindResource("Rows"),
            ItemContainerStyle = ItemStyle(),
            MaxHeight = 320,
            Focusable = false,
        };
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        _list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if ((e.OriginalSource as DependencyObject)?.FindParent<ListBoxItem>() is { DataContext: Suggestion s })
                Pick(s);
        };
        _popup = new Popup
        {
            PlacementTarget = Box,
            Placement = PlacementMode.Bottom,
            StaysOpen = true,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = Palette.Brush("#F2100f0c"),
                BorderBrush = Palette.Brush("#77736a"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(2),
                Child = _list,
            },
        };
        _popup.Opened += (_, _) =>
        {
            ((Border)_popup.Child).MinWidth = Math.Max(ActualWidth, 260);
            JmxVsro.SroUi.Wpf.Controls.Dialogs.SetKeepsEnter(Box, true);
        };
        _popup.Closed += (_, _) => JmxVsro.SroUi.Wpf.Controls.Dialogs.SetKeepsEnter(Box, false);

        Box.TextChanged += (_, _) =>
        {
            if (_quiet)
                return;
            TextChanged?.Invoke(Box.Text);
            if (Box.IsKeyboardFocused)
                Fill(Box.Text);
        };
        Box.PreviewKeyDown += OnKey;
        Box.LostKeyboardFocus += (_, _) => _popup.IsOpen = false;
    }

    /// <summary>Sets the text without raising <see cref="TextChanged"/>.</summary>
    public void SetText(string text)
    {
        _quiet = true;
        Box.Text = text;
        _quiet = false;
    }

    private void Fill(string text)
    {
        List<Suggestion> items = _source(text.Trim()).Take(MaxShown).ToList();
        _list.ItemsSource = items;
        _popup.IsOpen = items.Count > 0 && !(items.Count == 1 && items[0].Value == text);
    }

    private void Pick(Suggestion s)
    {
        Box.Text = s.Value;
        Box.CaretIndex = Box.Text.Length;
        _popup.IsOpen = false;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (!_popup.IsOpen)
                    Fill(Box.Text);
                else if (_list.Items.Count > 0)
                    _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when _popup.IsOpen:
                _list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter when _popup.IsOpen && (_list.SelectedItem ?? (_list.Items.Count > 0 ? _list.Items[0] : null)) is Suggestion first:
                Pick(first);
                e.Handled = true;
                break;
            case Key.Tab when _popup.IsOpen && _list.SelectedItem is Suggestion s:
                Pick(s);
                break;
            case Key.Escape when _popup.IsOpen:
                _popup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private static ControlTemplate ArrowTemplate()
    {
        var path = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        path.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M0,0 L8,0 L4,5 Z"));
        path.SetValue(System.Windows.Shapes.Shape.FillProperty, Palette.Brush(Palette.GoldDim));
        path.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        path.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.AppendChild(path);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static Style ItemStyle()
    {
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.FindResource("RowItem"));
        var template = new DataTemplate(typeof(Suggestion));
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        panel.SetValue(MarginProperty, new Thickness(6, 3, 6, 3));
        var value = new FrameworkElementFactory(typeof(TextBlock));
        value.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Suggestion.Value)));
        value.SetValue(TextBlock.FontFamilyProperty, Ui.MonoFont);
        value.SetValue(TextBlock.FontSizeProperty, 12.5);
        value.SetValue(TextBlock.ForegroundProperty, Palette.Brush(Palette.Value));
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Suggestion.Detail)));
        detail.SetValue(TextBlock.ForegroundProperty, Palette.Brush(Palette.Muted));
        detail.SetValue(TextBlock.FontSizeProperty, 12.0);
        detail.SetValue(TextBlock.MarginProperty, new Thickness(12, 0, 0, 0));
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        detail.SetValue(TextBlock.MaxWidthProperty, 420.0);
        panel.AppendChild(value);
        panel.AppendChild(detail);
        template.VisualTree = panel;
        style.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, template));
        style.Setters.Add(new Setter(FocusableProperty, false));
        return style;
    }
}

internal static class TreeExtensions
{
    public static T? FindParent<T>(this DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }
}
