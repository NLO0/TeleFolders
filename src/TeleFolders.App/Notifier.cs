namespace TeleFolders.Wpf;

/// <summary>Tray icon with balloon (toast) notifications.</summary>
public sealed class Notifier : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private long _chatId;

    public event Action<long>? NotificationClicked;
    public event Action? TrayClicked;

    public Notifier()
    {
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "TeleFolders",
            Visible = true,
        };
        _icon.BalloonTipClicked += (_, _) => NotificationClicked?.Invoke(_chatId);
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) TrayClicked?.Invoke();
        };
    }

    public void Show(long chatId, string title, string body)
    {
        if (body.Length == 0) return;
        _chatId = chatId;
        _icon.ShowBalloonTip(5000, Cut(title, 60), Cut(body, 250), System.Windows.Forms.ToolTipIcon.None);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
