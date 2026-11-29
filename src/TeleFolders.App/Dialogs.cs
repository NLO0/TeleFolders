using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

/// <summary>Two small dark dialogs built in code: chat picker (forward) and a one-line prompt (link).</summary>
public static class Dialogs
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B));
    private static readonly Brush Field = new SolidColorBrush(Color.FromRgb(0x24, 0x2F, 0x3D));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xE8, 0xEE, 0xF4));

    private static Window Create(Window owner, string title, double w, double h) => new()
    {
        Owner = owner,
        Title = title,
        Width = w,
        Height = h,
        Background = Back,
        Foreground = Text,
        FontFamily = new FontFamily("Segoe UI"),
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
        ResizeMode = ResizeMode.NoResize,
    };

    /// <summary>Returns the id of the chosen chat or 0.</summary>
    public static long PickChat(Window owner, IReadOnlyList<ChatSnapshot> chats, string title)
    {
        var win = Create(owner, title, 380, 520);
        var filter = new TextBox { Background = Field, Foreground = Text, CaretBrush = Text, BorderThickness = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(10) };
        var list = new ListBox
        {
            Background = Back,
            Foreground = Text,
            BorderThickness = new Thickness(0),
            DisplayMemberPath = nameof(ChatSnapshot.Title),
            ItemsSource = chats.ToList(),
            Margin = new Thickness(4, 0, 4, 8),
        };
        long result = 0;
        void Accept()
        {
            if (list.SelectedItem is ChatSnapshot c)
            {
                result = c.Id;
                win.DialogResult = true;
            }
        }
        filter.TextChanged += (_, _) =>
        {
            var q = filter.Text.Trim();
            list.ItemsSource = chats.Where(c => q.Length == 0 || c.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        };
        list.MouseDoubleClick += (_, _) => Accept();
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
            else if (e.Key == Key.Escape) { win.DialogResult = false; e.Handled = true; }
            else if (e.Key == Key.Down && list.Items.Count > 0) { list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1); e.Handled = true; }
            else if (e.Key == Key.Up && list.Items.Count > 0) { list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0); e.Handled = true; }
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(list, 1);
        grid.Children.Add(filter);
        grid.Children.Add(list);
        win.Content = grid;
        win.Loaded += (_, _) => filter.Focus();
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        win.ShowDialog();
        return result;
    }

    /// <summary>Returns the entered text or null when cancelled.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial = "")
    {
        var win = Create(owner, title, 420, 170);
        var box = new TextBox { Text = initial, Background = Field, Foreground = Text, CaretBrush = Text, BorderThickness = new Thickness(0), Padding = new Thickness(10, 8, 10, 8) };
        var ok = new Button { Content = "OK", Width = 90, Padding = new Thickness(0, 6, 0, 6), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Отмена", Width = 90, Padding = new Thickness(0, 6, 0, 6), IsCancel = true };
        ok.Click += (_, _) => win.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        win.Content = panel;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
