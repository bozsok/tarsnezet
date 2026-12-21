using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class ActiveViewerView : UserControl
{
    private TarsnezetEngine? engine;
    private WriteableBitmap? videoBitmap;
    private int imagePixelWidth;
    private int imagePixelHeight;
    private string renderedMonitorsKey = "";
    private bool isFullScreen;
    private System.Windows.Threading.DispatcherTimer? fullScreenHintTimer;

    public event Action? FullScreenToggleRequested;

    public ActiveViewerView()
    {
        InitializeComponent();
    }

    public void SetFullScreenMode(bool active)
    {
        isFullScreen = active;
        ControlBar.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        FullScreenTopBar.Visibility = Visibility.Collapsed;
        fullScreenHintTimer?.Stop();
        if (active)
        {
            FullScreenHintPill.Visibility = Visibility.Visible;
            fullScreenHintTimer ??= CreateHintTimer();
            fullScreenHintTimer.Start();
        }
        else
        {
            FullScreenHintPill.Visibility = Visibility.Collapsed;
        }
    }

    private System.Windows.Threading.DispatcherTimer CreateHintTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            FullScreenHintPill.Visibility = Visibility.Collapsed;
        };
        return timer;
    }

    internal void Bind(TarsnezetEngine target)
    {
        engine = target;
        engine.Viewer.VideoFrameReady += OnVideoFrameReady;
        engine.Viewer.SnapshotFrameReady += OnSnapshotFrameReady;
        engine.Viewer.FrameCleared += OnFrameCleared;
    }

    public void Refresh()
    {
        if (engine is null)
            return;
        var viewer = engine.Viewer;

        // Monitorválasztó gombok (csak ha több mint 1 engedélyezett monitor van)
        var monitors = viewer.Monitors;
        var hasMultipleMonitors = monitors.Count > 1;
        MonitorBar.Visibility = hasMultipleMonitors ? Visibility.Visible : Visibility.Collapsed;
        FullScreenMonitorBar.Visibility = hasMultipleMonitors ? Visibility.Visible : Visibility.Collapsed;
        var key = string.Join(",", monitors) + "|" + viewer.SelectedMonitor + "|" + viewer.SelectingMonitor;
        if (renderedMonitorsKey != key)
        {
            renderedMonitorsKey = key;
            MonitorButtonsPanel.Children.Clear();
            FullScreenMonitorButtonsPanel.Children.Clear();
            foreach (var number in monitors)
            {
                var selected = number == viewer.SelectedMonitor;
                var style = (Style)FindResource(selected ? "PrimaryButton" : "SecondaryButton");
                var captureNumber = number;

                var btn = new Button
                {
                    Content = $"{number}. monitor",
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(12, 5, 12, 5),
                    IsEnabled = !viewer.SelectingMonitor,
                    Style = style,
                    FontSize = 12.5,
                };
                btn.Click += async (_, _) => await viewer.SelectMonitorAsync(captureNumber);
                MonitorButtonsPanel.Children.Add(btn);

                var fsBtn = new Button
                {
                    Content = $"{number}. monitor",
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(12, 5, 12, 5),
                    IsEnabled = !viewer.SelectingMonitor,
                    Style = style,
                    FontSize = 12,
                };
                fsBtn.Click += async (_, _) => await viewer.SelectMonitorAsync(captureNumber);
                FullScreenMonitorButtonsPanel.Children.Add(fsBtn);
            }
        }

        // Átviteli mód
        TransportText.Text = engine.PreviewTransport ?? "";
        TransportBadge.Visibility = string.IsNullOrEmpty(TransportText.Text) ? Visibility.Collapsed : Visibility.Visible;

        // Élesebb kép (csak állóképes vészmódban látható, H.264-nél soha)
        SharpCheckBox.Visibility = viewer.ShowSharpOption ? Visibility.Visible : Visibility.Collapsed;
        SharpCheckBox.IsEnabled = !viewer.InteractiveLiveMode;
        if (SharpCheckBox.IsChecked != viewer.SharpEnabled)
            SharpCheckBox.IsChecked = viewer.SharpEnabled;

        LiveModeBadge.Visibility = viewer.InteractiveLiveMode ? Visibility.Visible : Visibility.Collapsed;

        // Egérkezelés gomb (ablakos és teljes képernyős sávban is)
        var mouseVisibility = viewer.MouseState == ViewerMouseState.Unavailable ? Visibility.Collapsed : Visibility.Visible;
        var mouseContent = viewer.MouseState switch
        {
            ViewerMouseState.Pending => "Egérkérés visszavonása",
            ViewerMouseState.Granted => "Egérkezelés kikapcsolása",
            _ => "Egérkezelés átvétele",
        };
        var mouseStyle = (Style)FindResource(viewer.MouseState == ViewerMouseState.Granted ? "PrimaryButton" : "SecondaryButton");
        MouseButton.Visibility = mouseVisibility;
        MouseButton.Content = mouseContent;
        MouseButton.Style = mouseStyle;
        FullScreenMouseButton.Visibility = mouseVisibility;
        FullScreenMouseButton.Content = mouseContent;
        FullScreenMouseButton.Style = mouseStyle;

        // Státusz üzenet (pl. Monitorváltás…, Újrapróbálkozás…)
        StatusText.Text = viewer.SourceStatus;
        StatusText.Visibility = string.IsNullOrEmpty(viewer.SourceStatus) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnVideoFrameReady(byte[] pixels, int width, int height)
    {
        if (videoBitmap is null || videoBitmap.PixelWidth != width || videoBitmap.PixelHeight != height)
        {
            videoBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            VideoImage.Source = videoBitmap;
        }
        imagePixelWidth = width;
        imagePixelHeight = height;
        videoBitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
    }

    private void OnSnapshotFrameReady(byte[] imageBytes, int width, int height)
    {
        using var ms = new MemoryStream(imageBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        videoBitmap = null;
        imagePixelWidth = width;
        imagePixelHeight = height;
        VideoImage.Source = bmp;
    }

    private void OnFrameCleared()
    {
        videoBitmap = null;
        imagePixelWidth = 0;
        imagePixelHeight = 0;
        VideoImage.Source = null;
    }

    private bool TryMapPointer(Point viewportPoint, bool clamp, out int normX, out int normY)
    {
        normX = 0;
        normY = 0;
        if (imagePixelWidth < 2 || imagePixelHeight < 2)
            return false;
        var vw = Viewport.ActualWidth;
        var vh = Viewport.ActualHeight;
        if (vw < 2 || vh < 2)
            return false;

        var scale = Math.Min(vw / imagePixelWidth, vh / imagePixelHeight);
        var width = imagePixelWidth * scale;
        var height = imagePixelHeight * scale;
        if (width < 2 || height < 2)
            return false;

        var left = (vw - width) / 2.0;
        var top = (vh - height) / 2.0;
        var right = left + width;
        var bottom = top + height;

        var x = viewportPoint.X;
        var y = viewportPoint.Y;
        var inside = x >= left && x < right && y >= top && y < bottom;
        if (!inside)
        {
            if (!clamp)
                return false;
            x = Math.Min(right - 1, Math.Max(left, x));
            y = Math.Min(bottom - 1, Math.Max(top, y));
        }

        normX = (int)Math.Round(10000.0 * (x - left) / (width - 1));
        normY = (int)Math.Round(10000.0 * (y - top) / (height - 1));
        return true;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(Viewport);
        if (isFullScreen)
        {
            if (pos.Y <= 14)
            {
                FullScreenHintPill.Visibility = Visibility.Collapsed;
                FullScreenTopBar.Visibility = Visibility.Visible;
            }
            else if (pos.Y > 64 && !FullScreenTopBar.IsMouseOver && FullScreenTopBar.Visibility == Visibility.Visible)
            {
                FullScreenTopBar.Visibility = Visibility.Collapsed;
            }
            if (FullScreenTopBar.Visibility == Visibility.Visible && FullScreenTopBar.IsMouseOver)
                return;
        }
        if (engine is null || engine.Viewer.MouseState != ViewerMouseState.Granted)
            return;
        if (TryMapPointer(pos, clamp: engine.Viewer.IsDragging, out var x, out var y))
            engine.Viewer.OnPointerMove(x, y);
    }

    private async void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (engine is null || engine.Viewer.MouseState != ViewerMouseState.Granted)
            return;
        if (!TryMapPointer(e.GetPosition(Viewport), clamp: false, out var x, out var y))
            return;
        Viewport.CaptureMouse();
        await engine.Viewer.OnLeftDownAsync(x, y);
    }

    private async void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (engine is null)
            return;
        var inside = TryMapPointer(e.GetPosition(Viewport), clamp: true, out var x, out var y);
        if (Viewport.IsMouseCaptured)
            Viewport.ReleaseMouseCapture();
        await engine.Viewer.OnLeftUpAsync(x, y, inside);
    }

    private async void Viewport_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (engine is null || engine.Viewer.MouseState != ViewerMouseState.Granted)
            return;
        if (TryMapPointer(e.GetPosition(Viewport), clamp: false, out var x, out var y))
            await engine.Viewer.OnRightClickAsync(x, y);
    }

    private async void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (isFullScreen && FullScreenTopBar.Visibility == Visibility.Visible && FullScreenTopBar.IsMouseOver)
        {
            e.Handled = true;
            return;
        }
        if (engine is null || engine.Viewer.MouseState != ViewerMouseState.Granted)
            return;
        if (TryMapPointer(e.GetPosition(Viewport), clamp: false, out var x, out var y))
            await engine.Viewer.OnWheelAsync(x, y, e.Delta);
    }

    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        engine?.Viewer.OnMouseCaptureLost();
    }

    private void SharpCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        engine?.Viewer.SetSharp(SharpCheckBox.IsChecked == true);
    }

    private void FullScreenTopBar_ConsumeMouse(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private async void MouseButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        MouseButton.IsEnabled = false;
        FullScreenMouseButton.IsEnabled = false;
        try { await engine.Viewer.ToggleMouseControlAsync(); }
        finally
        {
            MouseButton.IsEnabled = true;
            FullScreenMouseButton.IsEnabled = true;
        }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        await engine.Viewer.StopAsync("A megtekintés befejeződött.");
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e) =>
        FullScreenToggleRequested?.Invoke();
}
