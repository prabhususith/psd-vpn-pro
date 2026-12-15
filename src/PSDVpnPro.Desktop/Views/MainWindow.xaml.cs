using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using PSDVpnPro.Core.Models;
using PSDVpnPro.Desktop.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PSDVpnPro.Desktop.Views;

/// <summary>Interaction logic for MainWindow.xaml.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Drawing.Icon _trayIcon;
    private bool _isExplicitExit;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        _trayIcon = CreateProgrammaticTrayIcon();
        _notifyIcon = BuildNotifyIcon();
    }

    private void OnOpenPreferences(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var win = new PreferencesWindow(app) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _viewModel.ReloadPreferencesFromStore();
            _viewModel.StatusBarMessage = "Preferences saved.";
        }
    }

    private void OnOpenThemeStudio(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var win = new ThemeStudioWindow(app, themeId => _viewModel.ApplyThemeById(themeId)) { Owner = this };
        win.ShowDialog();
    }

    private void OnOpenProfileEditor(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var win = new ProfileEditorWindow(app, async profile =>
        {
            await _viewModel.ConnectWithImportedProfileAsync(profile);
        }) { Owner = this };
        win.ShowDialog();
    }

    private void OnOpenAbout(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var win = new AboutWindow(app.PathResolver) { Owner = this };
        win.ShowDialog();
    }

    private void OnSetExperienceMode(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item &&
            item.Tag is string tag &&
            Enum.TryParse<ExperienceMode>(tag, out ExperienceMode mode))
        {
            _viewModel.SelectedExperienceMode = mode;
        }
    }

    private void OnFocusSecurityTab(object sender, RoutedEventArgs e)
    {
        WorkspaceTabs.SelectedItem = SecurityTab;
    }

    private void OnFocusMultiHopTab(object sender, RoutedEventArgs e)
    {
        if (MultiHopTab.Visibility == Visibility.Visible)
        {
            WorkspaceTabs.SelectedItem = MultiHopTab;
        }
        else
        {
            _viewModel.StatusBarMessage = "Switch Experience Mode to Recommended or Advanced to use Multi-Hop.";
        }
    }

    private void OnFocusAdvancedTab(object sender, RoutedEventArgs e)
    {
        if (AdvancedTab.Visibility == Visibility.Visible)
        {
            WorkspaceTabs.SelectedItem = AdvancedTab;
        }
        else
        {
            _viewModel.StatusBarMessage = "Switch Experience Mode to Advanced to access the Firewall Rules Inspector.";
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExplicitExit)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            _notifyIcon.ShowBalloonTip(
                2000,
                "PSD VPN Pro",
                "PSD VPN Pro is running in the background.",
                Forms.ToolTipIcon.Info);
            return;
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
        base.OnClosing(e);
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        ExitApplicationExplicitly();
    }

    private void ExitApplicationExplicitly()
    {
        _isExplicitExit = true;
        Close();
        System.Windows.Application.Current?.Shutdown();
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    private Forms.NotifyIcon BuildNotifyIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open PSD VPN Pro", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Connect Fastest", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_viewModel.ConnectFastestCommand.CanExecute(null))
            {
                _viewModel.ConnectFastestCommand.Execute(null);
            }
        }));
        menu.Items.Add("Disconnect", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_viewModel.DisconnectCommand.CanExecute(null))
            {
                _viewModel.DisconnectCommand.Execute(null);
            }
        }));
        menu.Items.Add("Toggle Kill Switch", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_viewModel.ToggleKillSwitchCommand.CanExecute(null))
            {
                _viewModel.ToggleKillSwitchCommand.Execute(null);
            }
        }));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit PSD VPN Pro", null, (_, _) => Dispatcher.Invoke(ExitApplicationExplicitly));

        var notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "PSD VPN Pro",
            ContextMenuStrip = menu,
            Visible = true
        };
        notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        return notifyIcon;
    }

    private static Drawing.Icon CreateProgrammaticTrayIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            using var bgBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 16, 42, 76));
            using var accentPen = new Drawing.Pen(Drawing.Color.FromArgb(255, 56, 189, 248), 2.2f);
            using var coreBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 56, 189, 248));

            var shieldPoints = new[]
            {
                new Drawing.PointF(16, 2),
                new Drawing.PointF(28, 7),
                new Drawing.PointF(27, 17),
                new Drawing.PointF(16, 30),
                new Drawing.PointF(5, 17),
                new Drawing.PointF(4, 7)
            };

            g.FillPolygon(bgBrush, shieldPoints);
            g.DrawPolygon(accentPen, shieldPoints);
            g.FillEllipse(coreBrush, 11, 11, 10, 10);
        }

        IntPtr hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
