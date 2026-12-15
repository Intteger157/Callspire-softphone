using System;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Softphone;

internal static class WindowsTrayIcon
{
    public static void Attach(Window window, Action exit)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/icon.ico")).Stream;
        var icon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        var menu = new Forms.ContextMenuStrip();
        var trayIcon = new Forms.NotifyIcon { Icon = icon, Text = window.Title, ContextMenuStrip = menu };

        var restoreState = window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState != WindowState.Minimized)
                restoreState = window.WindowState;
        };

        void OpenWindow()
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = restoreState;
            if (!window.IsVisible)
                window.Show();
            window.Activate();
        }

        menu.Items.Add("Open Callspire", null, (_, _) => OpenWindow());
        menu.Items.Add("Exit", null, (_, _) => exit());
        trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                OpenWindow();
        };

        window.Closed += (_, _) =>
        {
            trayIcon.Dispose();
            menu.Dispose();
            icon.Dispose();
        };
        trayIcon.Visible = true;
    }
}
