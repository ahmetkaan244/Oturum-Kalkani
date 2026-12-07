using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace OturumKalkani.UI.Services;

/// <summary>
/// Sistem tepsisi (bildirim alanı) simgesi.
/// Pencere kapatıldığında uygulama kapanmaz; sağ tık menüsünde "Oturum Kalkanı'nı Aç",
/// "Servis Durumu" ve "Çıkış" seçenekleri bulunur.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _statusItem;
    private readonly Action _openAction;
    private readonly Action _exitAction;
    private readonly Action _galleryAction;
    private System.Drawing.Icon? _icon;
    private bool _disposed;

    public TrayIconService(Action openAction, Action exitAction, Action galleryAction)
    {
        _openAction = openAction;
        _exitAction = exitAction;
        _galleryAction = galleryAction;

        _statusItem = new WinForms.ToolStripMenuItem("Servis Durumu: okunuyor…")
        {
            Enabled = false
        };

        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Oturum Kalkanı'nı Ac");
        openItem.Click += (_, _) => _openAction();

        var galleryItem = new WinForms.ToolStripMenuItem("Yakalananlar");
        galleryItem.Click += (_, _) => _galleryAction();

        var exitItem = new WinForms.ToolStripMenuItem("Cikis");
        exitItem.Click += (_, _) => _exitAction();

        menu.Items.Add(openItem);
        menu.Items.Add(galleryItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "Oturum Kalkanı",
            Visible = true,
            ContextMenuStrip = menu
        };

        var icon = LoadIcon();
        if (icon is not null)
        {
            _icon = icon;
            _notifyIcon.Icon = icon;
        }

        _notifyIcon.DoubleClick += (_, _) => _openAction();
        _notifyIcon.BalloonTipClicked += (_, _) => _openAction();
    }

    /// <summary>Tepsi simgesi gerçekten görünüyor mu?</summary>
    public bool IsVisible => !_disposed && _notifyIcon.Visible;

    /// <summary>Durum metnini günceller (menüdeki "Servis Durumu" satırı).</summary>
    public void UpdateStatus(string status)
    {
        if (_disposed)
        {
            return;
        }

        _statusItem.Text = $"Servis Durumu: {status}";
        _notifyIcon.Text = $"Oturum Kalkanı — {status}";
    }

    /// <summary>Balon bildirimi gösterir.</summary>
    public void ShowBalloon(string title, string message, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, message, icon);
        }
        catch
        {
            // Bildirim alanı yoksa yoksay.
        }
    }

    private static System.Drawing.Icon? LoadIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/shield.ico"));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new System.Drawing.Icon(stream);
            }
        }
        catch
        {
            // Gömülü simge yoksa aşağıdaki dosyaya düş.
        }

        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "shield.ico");
            if (File.Exists(path))
            {
                return new System.Drawing.Icon(path);
            }
        }
        catch
        {
            // Yoksay.
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon?.Dispose();
    }
}
