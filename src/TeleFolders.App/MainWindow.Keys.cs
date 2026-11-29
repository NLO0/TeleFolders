using System.Windows.Input;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

public partial class MainWindow
{
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_session is not null && _auth == AuthState.Ready && HandleHotkey(e))
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private bool HandleHotkey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (ViewerOpen) return HandleViewerKey(key);

        // Esc: one step back towards "All chats".
        if (key == Key.Escape && mods == ModifierKeys.None)
            return GoBack();

        // Alt+1..6 — type tabs; Alt+R — mark everything shown as read (folder ∩ tab).
        if (mods == ModifierKeys.Alt)
        {
            if (key >= Key.D1 && key <= Key.D6) { SelectTab(key - Key.D1); return true; }
            if (key >= Key.NumPad1 && key <= Key.NumPad6) { SelectTab(key - Key.NumPad1); return true; }
            if (key == Key.R)
            {
                ReadChats(_session!.Store.Query(_list, _tab));
                return true;
            }
            return false;
        }

        // Ctrl+1..9 — folders; Ctrl+Tab / Ctrl+Shift+Tab — next / previous folder;
        // Ctrl+Up / Ctrl+Down — previous / next chat; Ctrl+F — search.
        if (mods == ModifierKeys.Control)
        {
            if (key >= Key.D1 && key <= Key.D9) { SelectFolder(key - Key.D1); return true; }
            if (key >= Key.NumPad1 && key <= Key.NumPad9) { SelectFolder(key - Key.NumPad1); return true; }
            if (key == Key.Tab) { StepFolder(+1); return true; }
            if (key == Key.Up) { StepChat(-1); return true; }
            if (key == Key.Down) { StepChat(+1); return true; }
            if (key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); return true; }
            return false;
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Tab)
        {
            StepFolder(-1);
            return true;
        }
        return false;
    }

    /// <summary>Esc: search → reply/edit → open chat → type tab → folder. Returns true if a step was made.</summary>
    private bool GoBack()
    {
        if (SearchActive)
        {
            SearchBox.Clear();
            return true;
        }
        if (EndComposerMode()) return true;
        if (_openChatId != 0)
        {
            CloseChat();
            return true;
        }
        if (_tab != ChatTab.All)
        {
            SelectTab(0);
            return true;
        }
        if (_list != ChatListKey.Main)
        {
            var main = _folders.FirstOrDefault(f => f.Key == ChatListKey.Main);
            if (main is not null) FolderList.SelectedItem = main;
            return true;
        }
        return false;
    }

    private void StepFolder(int delta)
    {
        if (_folders.Count == 0) return;
        var i = Math.Max(0, FolderList.SelectedIndex);
        SelectFolder((i + delta + _folders.Count) % _folders.Count);
    }

    private void StepChat(int delta)
    {
        if (_chats.Count == 0) return;
        var i = ChatList.SelectedIndex;
        var next = i < 0 ? (delta > 0 ? 0 : _chats.Count - 1) : Math.Clamp(i + delta, 0, _chats.Count - 1);
        ChatList.SelectedIndex = next;
        ChatList.ScrollIntoView(ChatList.SelectedItem);
    }
}
