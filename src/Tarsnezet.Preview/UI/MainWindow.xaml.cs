using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tarsnezet.Preview.Core;
using WinForms = System.Windows.Forms;

namespace Tarsnezet.Preview.UI;

public partial class MainWindow : Window
{
    private enum Page { Home, Settings, Logs, About }

    private readonly TarsnezetEngine engine;
    private readonly WinForms.NotifyIcon tray = new();
    private readonly System.Drawing.Icon availableIcon = LocalTestWindow.CreateStatusIcon(System.Drawing.Color.FromArgb(25, 151, 82));
    private readonly System.Drawing.Icon idleIcon = LocalTestWindow.CreateStatusIcon(System.Drawing.Color.FromArgb(106, 117, 137));

    private Page currentPage = Page.Home;
    private bool shutdownHandled;
    private bool shuttingDown;
    private bool forceExit;
    private bool trayTipShown;
    private bool showingErrorModal;
    private bool isFullScreen;
    private WindowStyle savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState savedWindowState = WindowState.Normal;
    private ResizeMode savedResizeMode = ResizeMode.CanResize;
    private AvailableUpdate? availableUpdate;
    private bool updatingApp;

    public MainWindow(string dataDirectory, bool startInTray = false)
    {
        InitializeComponent();

        LoadAppIcon();

        if (startInTray)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
        }

        engine = new TarsnezetEngine(dataDirectory, action =>
        {
            if (Dispatcher.HasShutdownStarted)
                return;
            if (Dispatcher.CheckAccess())
                action();
            else
                Dispatcher.BeginInvoke(action);
        });

        engine.StateChanged += RefreshAll;
        engine.SessionErrorOccurred += ShowSessionErrorModal;
        engine.ApprovalHandler = HandleApprovalAsync;

        HomePage.Bind(engine, () => NavigateTo(Page.Settings));
        ViewerPage.Bind(engine);
        ViewerPage.FullScreenToggleRequested += ToggleFullScreen;
        SettingsPage.Bind(engine, OpenLogs, () => NavigateTo(Page.Home), CheckForUpdatesManuallyAsync);
        LogsPage.Bind(engine, () => NavigateTo(Page.Settings));

        SetupTrayIcon();

        Loaded += async (_, _) =>
        {
            tray.Visible = true;
            if (startInTray)
                Hide();
            RefreshAll();
            await engine.StartAsync();
            _ = CheckForUpdatesSilentlyAsync();
        };

        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Activated += (_, _) => engine.Viewer.SetWindowFocused(true);
        Deactivated += (_, _) => engine.Viewer.SetWindowFocused(false);
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private void LoadAppIcon()
    {
        try
        {
            var location = typeof(MainWindow).Assembly.Location;
            using var associated = System.Drawing.Icon.ExtractAssociatedIcon(location);
            if (associated is not null)
            {
                Icon = Imaging.CreateBitmapSourceFromHIcon(
                    associated.Handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
            }
        }
        catch
        {
        }
    }

    private void SetupTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Társnézet megnyitása", null, (_, _) => Dispatcher.BeginInvoke(new Action(RestoreWindow)));
        menu.Items.Add("Kilépés", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication)));
        tray.ContextMenuStrip = menu;
        tray.Icon = idleIcon;
        tray.Text = "Társnézet";
        tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreWindow));
        tray.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
                Dispatcher.BeginInvoke(new Action(RestoreWindow));
        };
    }

    private void ExitApplication()
    {
        forceExit = true;
        Close();
    }

    private void RestoreWindow()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void ToggleFullScreen() => SetFullScreen(!isFullScreen);

    private void SetFullScreen(bool enable)
    {
        if (isFullScreen == enable)
            return;
        if (enable && (!engine.IsViewing || currentPage != Page.Home))
            return;
        isFullScreen = enable;
        if (enable)
        {
            savedWindowStyle = WindowStyle;
            savedWindowState = WindowState;
            savedResizeMode = ResizeMode;
            TopHeaderBar.Visibility = Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Collapsed;
            FooterBar.Visibility = Visibility.Collapsed;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            ViewerPage.SetFullScreenMode(true);
        }
        else
        {
            ViewerPage.SetFullScreenMode(false);
            TopHeaderBar.Visibility = Visibility.Visible;
            if (availableUpdate is not null)
                UpdateBanner.Visibility = Visibility.Visible;
            WindowStyle = savedWindowStyle;
            ResizeMode = savedResizeMode;
            WindowState = savedWindowState;
            RefreshAll();
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F11 && engine.IsViewing && currentPage == Page.Home)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape && isFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
        }
    }

    private void ShowSessionErrorModal(SessionDisconnectInfo info)
    {
        if (shuttingDown)
            return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (shuttingDown || showingErrorModal)
                return;
            showingErrorModal = true;
            try
            {
                if (isFullScreen)
                    SetFullScreen(false);
                var modal = new SessionErrorWindow(info);
                if (IsVisible && WindowState != WindowState.Minimized)
                {
                    modal.Owner = this;
                    modal.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                else
                {
                    modal.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    modal.Topmost = true;
                }
                modal.ShowDialog();
            }
            finally
            {
                showingErrorModal = false;
            }
        }));
    }

    private Task<ApprovalResult> HandleApprovalAsync(ApprovalRequest request)
    {
        var tcs = new TaskCompletionSource<ApprovalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (shuttingDown)
            {
                tcs.TrySetResult(new ApprovalResult { Accepted = false });
                return;
            }
            var modal = new ApprovalModalWindow(request);
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                modal.Owner = this;
                modal.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            modal.ShowDialog();
            tcs.TrySetResult(modal.GetResult());
        }));
        return tcs.Task;
    }

    private void NavigateTo(Page target)
    {
        currentPage = target;
        RefreshAll();
    }

    private void OpenLogs()
    {
        LogsPage.OpenCurrentLog();
        NavigateTo(Page.Logs);
    }

    private void RefreshAll()
    {
        var viewing = engine.IsViewing;
        if (isFullScreen && (!viewing || currentPage != Page.Home))
            SetFullScreen(false);

        // Nézetek láthatósága
        HomePage.Visibility = currentPage == Page.Home && !viewing ? Visibility.Visible : Visibility.Collapsed;
        ViewerPage.Visibility = currentPage == Page.Home && viewing ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = currentPage == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = currentPage == Page.Logs ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = currentPage == Page.About ? Visibility.Visible : Visibility.Collapsed;

        FooterBar.Visibility = isFullScreen || (viewing && currentPage == Page.Home) ? Visibility.Collapsed : Visibility.Visible;

        // Fülek állapota
        var homeActive = currentPage == Page.Home;
        HomeTabButton.Background = homeActive ? (Brush)FindResource("SurfaceBrush") : Brushes.Transparent;
        HomeTabButton.Foreground = (Brush)FindResource(homeActive ? "AccentBrush" : "TextSecondaryBrush");

        var settingsActive = currentPage is Page.Settings or Page.Logs;
        SettingsTabButton.Background = settingsActive ? (Brush)FindResource("SurfaceBrush") : Brushes.Transparent;
        SettingsTabButton.Foreground = (Brush)FindResource(settingsActive ? "AccentBrush" : "TextSecondaryBrush");

        var aboutActive = currentPage == Page.About;
        AboutTabButton.Background = aboutActive ? (Brush)FindResource("SurfaceBrush") : Brushes.Transparent;
        AboutTabButton.Foreground = (Brush)FindResource(aboutActive ? "AccentBrush" : "TextSecondaryBrush");

        HomeTabButton.IsEnabled = !engine.IsApprovalInProgress;
        SettingsTabButton.IsEnabled = !engine.IsApprovalInProgress;
        AboutTabButton.IsEnabled = !engine.IsApprovalInProgress;

        // Ablakcím
        Title = engine.PreviewTransport is null
            ? "Társnézet"
            : $"Társnézet – {engine.PeerDisplayName ?? "Élő kép"} · {engine.PreviewTransport}";

        // Fejléc állapotjelvény: csak aktív megosztáskor látható
        StreamStatusBadge.Visibility = engine.Sharing ? Visibility.Visible : Visibility.Collapsed;
        StreamStatusText.Text = engine.ActiveVideoCodec is { } codec
            ? $"ÉLŐ ADATFOLYAM · {codec}"
            : "ÉLŐ ADATFOLYAM";

        // Felbontás jelvény: CSAK aktív képnél látható!
        if (viewing && engine.PreviewFrameSize is { } size)
        {
            ResolutionText.Text = $"{size.Width} × {size.Height}";
            ResolutionBadge.Visibility = Visibility.Visible;
        }
        else
        {
            ResolutionBadge.Visibility = Visibility.Collapsed;
        }

        // Alsó állapotsáv
        if (engine.IsServerReachable)
        {
            FooterServerDot.Fill = (Brush)FindResource("SuccessTextBrush");
            FooterServerText.Text = $"Jelzőszerver: Kapcsolódva ({engine.ServerHost})";
        }
        else
        {
            FooterServerDot.Fill = (Brush)FindResource("TextMutedBrush");
            FooterServerText.Text = "Jelzőszerver: Nincs kapcsolat";
        }

        if (engine.HasPeer)
        {
            FooterPeerSeparator.Visibility = Visibility.Visible;
            FooterPeerText.Visibility = Visibility.Visible;
            var onlineCount = engine.Peers.Count(p => p.Online);
            FooterPeerText.Text = engine.Peers.Count > 1 && !engine.Sharing
                ? $"Társított gépek: {engine.Peers.Count} ({onlineCount} elérhető)"
                : $"Társított gép: {engine.PeerDisplayName}";
        }
        else
        {
            FooterPeerSeparator.Visibility = Visibility.Collapsed;
            FooterPeerText.Visibility = Visibility.Collapsed;
        }

        if (engine.LastLatencyMs is { } ms && engine.IsServerReachable)
        {
            FooterLatencyText.Text = $"Hálózati késleltetés: {ms} ms";
            FooterLatencyText.Visibility = Visibility.Visible;
        }
        else
        {
            FooterLatencyText.Visibility = Visibility.Collapsed;
        }

        FooterSecurePanel.Visibility = engine.IsHttps && engine.IsServerReachable ? Visibility.Visible : Visibility.Collapsed;

        // Tálcaikon
        var onlinePeers = engine.Peers.Count(p => p.Online);
        tray.Icon = onlinePeers > 0 ? availableIcon : idleIcon;
        tray.Text = onlinePeers > 1
            ? $"Társnézet · {onlinePeers} társ elérhető"
            : onlinePeers == 1
                ? "Társnézet · a társ elérhető"
                : "Társnézet";

        // Gyermek nézetek frissítése
        HomePage.Refresh();
        ViewerPage.Refresh();
        SettingsPage.Refresh();
    }

    private void HomeTabButton_Click(object sender, RoutedEventArgs e) => NavigateTo(Page.Home);

    private void SettingsTabButton_Click(object sender, RoutedEventArgs e) => NavigateTo(Page.Settings);

    private void AboutTabButton_Click(object sender, RoutedEventArgs e) => NavigateTo(Page.About);

    private async Task CheckForUpdatesSilentlyAsync()
    {
        if (string.IsNullOrWhiteSpace(engine.ServerAddress))
            return;
        try
        {
            var update = await AppUpdater.CheckForUpdateAsync(engine.ServerAddress, TarsnezetEngine.PreviewVersion);
            if (update is not null && !shuttingDown)
                ShowUpdateBanner(update);
        }
        catch
        {
        }
    }

    private async Task<string> CheckForUpdatesManuallyAsync()
    {
        if (string.IsNullOrWhiteSpace(engine.ServerAddress))
            return "Előbb add meg a jelzőszerver címét.";
        try
        {
            var update = await AppUpdater.CheckForUpdateAsync(engine.ServerAddress, TarsnezetEngine.PreviewVersion);
            if (update is null)
                return $"A Társnézet naprakész (v{TarsnezetEngine.PreviewVersion}).";
            ShowUpdateBanner(update);
            return $"Új verzió érhető el: v{update.Version}.";
        }
        catch
        {
            return "A frissítés ellenőrzése nem sikerült.";
        }
    }

    private void ShowUpdateBanner(AvailableUpdate update)
    {
        availableUpdate = update;
        UpdateBannerText.Text = $"Új Társnézet verzió érhető el (v{update.Version}).";
        InstallUpdateButton.IsEnabled = true;
        InstallUpdateButton.Content = "Frissítés most";
        DismissUpdateButton.IsEnabled = true;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (updatingApp || availableUpdate is not { } update)
            return;
        updatingApp = true;
        InstallUpdateButton.IsEnabled = false;
        DismissUpdateButton.IsEnabled = false;
        UpdateBannerText.Text = $"Frissítés letöltése (v{update.Version})…";
        try
        {
            var progress = new Progress<int>(percent =>
                UpdateBannerText.Text = $"Frissítés letöltése (v{update.Version})… {percent}%");
            var installerPath = await AppUpdater.DownloadAndVerifyAsync(update, progress);
            UpdateBannerText.Text = "Ellenőrzés sikeres, telepítő indítása…";
            await engine.PrepareShutdownAsync();
            shutdownHandled = true;
            AppUpdater.LaunchSilentInstaller(installerPath);
            Close();
        }
        catch (Exception error)
        {
            updatingApp = false;
            InstallUpdateButton.IsEnabled = true;
            DismissUpdateButton.IsEnabled = true;
            UpdateBannerText.Text = $"A frissítés nem sikerült: {error.Message}";
        }
    }

    private void DismissUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!forceExit && !updatingApp && !shutdownHandled && engine.MinimizeToTray)
        {
            e.Cancel = true;
            if (isFullScreen)
                SetFullScreen(false);
            ShowInTaskbar = false;
            Hide();
            if (!trayTipShown)
            {
                trayTipShown = true;
                tray.ShowBalloonTip(
                    3500,
                    "Társnézet",
                    "A program a háttérben tovább fut. A tálcaikonra kattintva bármikor megnyitható.",
                    WinForms.ToolTipIcon.Info);
            }
            return;
        }
        if (shutdownHandled || !engine.IsConnected)
            return;
        e.Cancel = true;
        if (shuttingDown)
            return;
        shuttingDown = true;
        try
        {
            await engine.PrepareShutdownAsync();
        }
        finally
        {
            shutdownHandled = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        shuttingDown = true;
        engine.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        availableIcon.Dispose();
        idleIcon.Dispose();
    }
}
