using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class HomeView : UserControl
{
    private TarsnezetEngine? engine;
    private Action? openSettings;
    private bool pairingOpen;
    private string? expandedPeerId;
    private int lastPeerCount;
    private string renderedDisplaysKey = "";
    private string renderedPeersKey = "";
    private static readonly System.Windows.Media.Imaging.BitmapImage PeerPcImage =
        new(new Uri("pack://application:,,,/UI/Assets/peer-pc.png", UriKind.Absolute));

    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateResponsiveColumns();
    }

    internal void Bind(TarsnezetEngine target, Action navigateToSettings)
    {
        engine = target;
        openSettings = navigateToSettings;
    }

    private void UpdateResponsiveColumns()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 820;
        if (narrow)
        {
            LeftColumn.Width = new GridLength(1, GridUnitType.Star);
            SpacerColumn.Width = new GridLength(0);
            RightColumn.Width = new GridLength(0);
            Grid.SetColumn(SystemCard, 0);
            Grid.SetRow(SystemCard, 1);
            SystemCard.Margin = new Thickness(0, 16, 0, 0);
        }
        else
        {
            LeftColumn.Width = new GridLength(58, GridUnitType.Star);
            SpacerColumn.Width = new GridLength(16);
            RightColumn.Width = new GridLength(42, GridUnitType.Star);
            Grid.SetColumn(SystemCard, 2);
            Grid.SetRow(SystemCard, 0);
            SystemCard.Margin = new Thickness(0);
        }
        if (engine is not null)
            Refresh();
    }

    public void Refresh()
    {
        if (engine is null)
            return;

        if (engine.Peers.Count > lastPeerCount && pairingOpen)
        {
            pairingOpen = false;
            PeerCodeInput.Clear();
        }
        lastPeerCount = engine.Peers.Count;

        if (expandedPeerId is not null && !engine.Peers.Any(p => p.Id == expandedPeerId))
            expandedPeerId = null;

        // Fejléc kártya jelvényei
        VerifiedBadge.Visibility = engine.IsServerReachable ? Visibility.Visible : Visibility.Collapsed;
        ProtocolBadge.Visibility = engine.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        ProtocolValueText.Text = engine.IsHttps ? "HTTPS" : "Helyi HTTP";

        // Kompakt társkártya-rács vs. részletes/megosztás/párosítás kártya
        var showCompactGrid = engine.HasPeer && !engine.Sharing && expandedPeerId is null;
        PeersWrapPanel.Visibility = showCompactGrid ? Visibility.Visible : Visibility.Collapsed;
        AddPeerButton.Visibility = showCompactGrid && engine.CanStartPairing && !pairingOpen
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (showCompactGrid)
            RenderPeerCards();

        var onlyPairingCard = showCompactGrid && pairingOpen;
        PeerCard.Visibility = (!showCompactGrid || pairingOpen) ? Visibility.Visible : Visibility.Collapsed;
        PeerCard.HorizontalAlignment = HorizontalAlignment.Stretch;
        PeerCard.Width = double.NaN;

        CompactPeerHeader.Visibility = Visibility.Collapsed;
        ExpandedPeerHeader.Visibility = onlyPairingCard ? Visibility.Collapsed : Visibility.Visible;
        CollapsePeerButton.Visibility = !onlyPairingCard && engine.HasPeer && !engine.Sharing && expandedPeerId is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

        var selectedPeer = (expandedPeerId is not null
            ? engine.Peers.FirstOrDefault(p => p.Id == expandedPeerId)
            : engine.ActivePeer);

        var peerName = selectedPeer?.DisplayName ?? "Nincs társított gép";
        PeerNameText.Text = peerName;
        CompactPeerNameText.Text = peerName;

        var hasSelectedPeer = selectedPeer is not null && !onlyPairingCard;
        PresenceBadge.Visibility = hasSelectedPeer ? Visibility.Visible : Visibility.Collapsed;
        ActivePairingBadge.Visibility = hasSelectedPeer ? Visibility.Visible : Visibility.Collapsed;
        if (selectedPeer is not null && !onlyPairingCard)
        {
            var badgeBg = (Brush)FindResource(selectedPeer.Online ? "SuccessFillBrush" : "BorderBrushSubtle");
            var dotFill = (Brush)FindResource(selectedPeer.Online ? "SuccessTextBrush" : "TextMutedBrush");
            var textFg = (Brush)FindResource(selectedPeer.Online ? "SuccessTextBrush" : "TextSecondaryBrush");
            var statusLabel = selectedPeer.Online ? "ELÉRHETŐ" : "NEM ELÉRHETŐ";

            PresenceBadge.Background = badgeBg;
            PresenceDot.Fill = dotFill;
            PresenceText.Foreground = textFg;
            PresenceText.Text = statusLabel;
        }

        PeerSubtitleText.Visibility = Visibility.Collapsed;
        if (!onlyPairingCard && selectedPeer is not null && !selectedPeer.Online && selectedPeer.HasCachedData)
        {
            PeerSubtitleText.Text = "Legutóbbi mentett kijelzőadatok";
            PeerSubtitleText.Visibility = Visibility.Visible;
        }

        // Statisztikai csempék (Kijelzők, Késleltetés, Kódoló) – csak kibontva, ha van valós/mentett adat
        var displays = selectedPeer?.Displays ?? Array.Empty<MonitorSummary>();
        var hasDisplays = displays.Length > 0;
        var hasLatency = engine.LastLatencyMs.HasValue;
        var codecText = engine.Sharing ? engine.ActiveOrKnownCodec : selectedPeer?.LastKnownCodec;
        var hasCodec = !string.IsNullOrEmpty(codecText);

        DisplaysStatTile.Visibility = hasDisplays ? Visibility.Visible : Visibility.Collapsed;
        if (hasDisplays)
        {
            var portrait = displays.Count(d => d.height > d.width);
            var landscape = displays.Count(d => d.width > d.height);
            var square = displays.Length - portrait - landscape;
            DisplaysCountText.Text = $"{displays.Length} kijelző";
            DisplaysLayoutText.Text = string.Join(" · ", new[]
            {
                landscape > 0 ? $"{landscape} fekvő" : "",
                portrait > 0 ? $"{portrait} álló" : "",
                square > 0 ? $"{square} négyzetes" : "",
            }.Where(part => part.Length > 0));
        }

        LatencyStatTile.Visibility = hasLatency ? Visibility.Visible : Visibility.Collapsed;
        if (hasLatency)
            LatencyValueText.Text = $"{engine.LastLatencyMs} ms";

        CodecStatTile.Visibility = hasCodec ? Visibility.Visible : Visibility.Collapsed;
        if (hasCodec)
            CodecValueText.Text = codecText ?? "";

        var showStats = !onlyPairingCard && selectedPeer is not null && !engine.Sharing && (hasDisplays || hasLatency || hasCodec);
        StatsGrid.Visibility = showStats ? Visibility.Visible : Visibility.Collapsed;

        // Elérhető monitorok a célgépen – csak kibontva
        MonitorsSection.Visibility = !onlyPairingCard && selectedPeer is not null && !engine.Sharing && hasDisplays
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenderDisplays(displays);

        // Párosítási panel
        PairingPanel.Visibility = pairingOpen && engine.CanStartPairing ? Visibility.Visible : Visibility.Collapsed;
        ClosePairingButton.Visibility = engine.HasPeer ? Visibility.Visible : Visibility.Collapsed;
        GenerateCodeButton.IsEnabled = engine.CanIssueOrPair;
        PeerCodeInput.IsEnabled = engine.CanIssueOrPair;
        GeneratedCodeText.Text = engine.PairingCode;
        GeneratedCodeBox.Visibility = !string.IsNullOrEmpty(engine.PairingCode) ? Visibility.Visible : Visibility.Collapsed;
        UpdatePairButtonEnabled();

        // Megosztás közbeni helyi vezérlők
        HostingControlsPanel.Visibility = engine.IsHosting ? Visibility.Visible : Visibility.Collapsed;
        RevokeMouseButton.Visibility = engine.RemoteMouseGranted ? Visibility.Visible : Visibility.Collapsed;
        if (engine.RemoteMouseGranted)
        {
            HostMouseStatusText.Text = "A társ egérkezelése jelenleg aktív.";
            HostMouseStatusText.Visibility = Visibility.Visible;
        }
        else if (engine.RemoteMousePending)
        {
            HostMouseStatusText.Text = $"{engine.PeerDisplayName} egérkezelést kér.";
            HostMouseStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            HostMouseStatusText.Visibility = Visibility.Collapsed;
        }

        // Útmutató sáv (csak kibontva / nincs társ esetén)
        HintBanner.Visibility = !onlyPairingCard && !showCompactGrid && !engine.Sharing && !engine.HasOutgoingRequest
            ? Visibility.Visible
            : Visibility.Collapsed;
        HintText.Text = !engine.IsConnected
            ? "A használathoz állítsd be a jelzőszerver címét a Beállításokban."
            : !engine.HasPeer
                ? "A képernyőmegosztáshoz előbb társíts egy számítógépet a hatjegyű kóddal."
                : selectedPeer?.Online == true
                    ? "Készenlétben – kattints a megtekintés kéréséhez. A kapcsolat a másik gépen megjelenő jóváhagyó ablak elfogadásával indul el."
                    : "A társ jelenleg nem elérhető. Amint online lesz, azonnal küldhetsz megtekintési kérést.";

        // Státusz / hiba
        StatusMessageText.Text = engine.StatusText;
        StatusMessageText.Visibility = !string.IsNullOrWhiteSpace(engine.StatusText) ? Visibility.Visible : Visibility.Collapsed;

        PeerFailureText.Text = engine.PeerFailureText ?? "";
        PeerFailureBanner.Visibility = !string.IsNullOrWhiteSpace(engine.PeerFailureText) ? Visibility.Visible : Visibility.Collapsed;

        CopyDiagnosticButton.Visibility = engine.CanCopyDiagnostic ? Visibility.Visible : Visibility.Collapsed;

        // Fő műveleti gombok
        RequestViewButton.Visibility = !onlyPairingCard && selectedPeer is not null && !engine.Sharing
            ? Visibility.Visible
            : Visibility.Collapsed;
        RequestViewButton.IsEnabled = selectedPeer is not null && engine.CanRequestViewFor(selectedPeer.Id);
        OpenPairingButton.Visibility = !engine.HasPeer && engine.CanStartPairing && !pairingOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfigureServerButton.Visibility = !engine.IsConnected && !engine.IsBusy ? Visibility.Visible : Visibility.Collapsed;

        // Rendszerállapot kártya (csak valós adatok!)
        SecureBadge.Visibility = engine.IsHttps && engine.IsServerReachable ? Visibility.Visible : Visibility.Collapsed;

        if (engine.IsServerReachable)
        {
            ServerStatusPill.Background = (Brush)FindResource("SuccessFillBrush");
            ServerStatusText.Foreground = (Brush)FindResource("SuccessTextBrush");
            ServerStatusDot.Fill = (Brush)FindResource("SuccessTextBrush");
            ServerStatusText.Text = "Kapcsolódva";
        }
        else if (engine.IsConnecting)
        {
            ServerStatusPill.Background = (Brush)FindResource("AccentSubtleBrush");
            ServerStatusText.Foreground = (Brush)FindResource("AccentTextBrush");
            ServerStatusDot.Fill = (Brush)FindResource("AccentBrush");
            ServerStatusText.Text = "Csatlakozás…";
        }
        else
        {
            ServerStatusPill.Background = (Brush)FindResource("BorderBrushSubtle");
            ServerStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            ServerStatusDot.Fill = (Brush)FindResource("TextMutedBrush");
            ServerStatusText.Text = "Nincs kapcsolat";
        }

        ServerAddressText.Text = engine.ServerHost ?? "";
        ServerAddressText.Visibility = !string.IsNullOrEmpty(engine.ServerHost) ? Visibility.Visible : Visibility.Collapsed;

        EncryptionRow.Visibility = engine.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        EncryptionValueText.Text = engine.IsDirectP2p
            ? "DTLS (Közvetlen P2P)"
            : engine.IsEncryptedRelay
                ? "AES-GCM (HTTPS)"
                : engine.IsHttps
                    ? "HTTPS (TLS)"
                    : "Helyi HTTP";

        if (engine.Diagnostics.Enabled)
        {
            LoggingStatusPill.Background = (Brush)FindResource("SuccessFillBrush");
            LoggingStatusText.Foreground = (Brush)FindResource("SuccessTextBrush");
            LoggingStatusText.Text = "Bekapcsolva";
        }
        else
        {
            LoggingStatusPill.Background = (Brush)FindResource("BorderBrushSubtle");
            LoggingStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            LoggingStatusText.Text = "Kikapcsolva";
        }

        VideoEngineText.Text = !engine.HasVideoRuntime
            ? "Állóképes mód"
            : engine.SupportsH265
                ? "H.265 / H.264 (GStreamer) kész"
                : "H.264 (GStreamer) kész";
        H265InfoButton.Visibility = engine.HasVideoRuntime && engine.VideoCapabilitiesProbed && !engine.SupportsH265
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RenderDisplays(MonitorSummary[] displays)
    {
        if (engine is null)
            return;
        var key = string.Join(";", displays.Select(d => $"{d.number},{d.width},{d.height},{d.primary}"));
        if (renderedDisplaysKey == key)
            return;
        renderedDisplaysKey = key;
        MonitorsListPanel.Children.Clear();

        foreach (var screen in displays)
        {
            var orientation = screen.height > screen.width ? "Álló" : screen.height == screen.width ? "Négyzetes" : "Fekvő";
            var gcd = Gcd(screen.width, screen.height);
            var ratio = $"{screen.width / gcd}:{screen.height / gcd}";

            var card = new Border
            {
                Background = (Brush)FindResource("InsetBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 8),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var iconBox = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(7),
                Background = (Brush)FindResource(screen.primary ? "AccentSubtleBrush" : "SurfaceBrush"),
                BorderBrush = (Brush)FindResource(screen.primary ? "AccentSubtleBrush" : "BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE7F4",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 16,
                    Foreground = (Brush)FindResource(screen.primary ? "AccentBrush" : "TextMutedBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            row.Children.Add(iconBox);

            var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = $"{screen.number}. kijelző ({(screen.primary ? "Főképernyő" : "Másodlagos")})",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (screen.primary)
            {
                titleRow.Children.Add(new Border
                {
                    Background = (Brush)FindResource("AccentSubtleBrush"),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "ELSŐDLEGES",
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = (Brush)FindResource("AccentTextBrush"),
                    },
                });
            }
            textCol.Children.Add(titleRow);
            textCol.Children.Add(new TextBlock
            {
                Text = $"{screen.width} × {screen.height}  ·  {ratio}  ·  {orientation}",
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                Margin = new Thickness(0, 2, 0, 0),
            });
            row.Children.Add(textCol);

            card.Child = row;
            MonitorsListPanel.Children.Add(card);
        }
    }

    private void UpdatePairButtonEnabled()
    {
        if (engine is null)
            return;
        var text = PeerCodeInput.Text.Trim();
        SubmitPairButton.IsEnabled = engine.CanIssueOrPair && text.Length == 6 && text.All(c => c is >= '0' and <= '9');
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Max(1, a);
    }

    private void RenderPeerCards()
    {
        if (engine is null)
            return;
        var key = string.Join(";", engine.Peers.Select(p => $"{p.Id}|{p.DisplayName}|{p.Online}|{engine.CanRequestViewFor(p.Id)}"));
        if (renderedPeersKey == key)
            return;
        renderedPeersKey = key;
        PeersWrapPanel.Children.Clear();

        foreach (var peer in engine.Peers)
        {
            var peerId = peer.Id;
            var card = new Border
            {
                Style = (Style)FindResource("CardBorder"),
                Width = 295,
                Margin = new Thickness(0, 0, 14, 14),
                VerticalAlignment = VerticalAlignment.Top,
            };

            var stack = new StackPanel();

            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var expandBtn = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(8, 5, 8, 5),
                ToolTip = "Részletek megjelenítése",
                Content = new TextBlock
                {
                    Text = "\uE740",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                },
            };
            DockPanel.SetDock(expandBtn, Dock.Right);
            expandBtn.Click += (_, _) =>
            {
                expandedPeerId = peerId;
                Refresh();
            };
            topBar.Children.Add(expandBtn);

            topBar.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)FindResource("InsetBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 10, 4),
                Child = new TextBlock
                {
                    Text = "Aktív társítás",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                },
            });
            stack.Children.Add(topBar);

            var img = new Image
            {
                Source = PeerPcImage,
                Width = 116,
                Height = 116,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 10),
                Stretch = Stretch.Uniform,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            stack.Children.Add(img);

            stack.Children.Add(new TextBlock
            {
                Text = peer.DisplayName,
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });

            var statusPill = new Border
            {
                Background = (Brush)FindResource(peer.Online ? "SuccessFillBrush" : "BorderBrushSubtle"),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 4, 11, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 16),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Shapes.Ellipse
                        {
                            Width = 7,
                            Height = 7,
                            Fill = (Brush)FindResource(peer.Online ? "SuccessTextBrush" : "TextMutedBrush"),
                            Margin = new Thickness(0, 0, 6, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = peer.Online ? "ELÉRHETŐ" : "NEM ELÉRHETŐ",
                            FontSize = 11.5,
                            FontWeight = FontWeights.Bold,
                            Foreground = (Brush)FindResource(peer.Online ? "SuccessTextBrush" : "TextSecondaryBrush"),
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
            };
            stack.Children.Add(statusPill);

            var viewBtn = new Button
            {
                Content = "Megtekintés kérése  →",
                Style = (Style)FindResource("PrimaryButton"),
                Height = 42,
                FontSize = 14,
                IsEnabled = engine.CanRequestViewFor(peerId),
            };
            viewBtn.Click += async (_, _) =>
            {
                if (engine is not null)
                    await engine.RequestViewAsync(peerId);
            };
            stack.Children.Add(viewBtn);

            card.Child = stack;
            PeersWrapPanel.Children.Add(card);
        }
    }

    private void TogglePeerExpand_Click(object sender, RoutedEventArgs e)
    {
        expandedPeerId = null;
        Refresh();
    }

    private void ClosePairingButton_Click(object sender, RoutedEventArgs e)
    {
        pairingOpen = false;
        Refresh();
    }

    private async void RequestViewButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is not null)
            await engine.RequestViewAsync(expandedPeerId);
    }

    private void OpenPairingButton_Click(object sender, RoutedEventArgs e)
    {
        pairingOpen = true;
        Refresh();
        PeerCodeInput.Focus();
    }

    private void ConfigureServerButton_Click(object sender, RoutedEventArgs e) => openSettings?.Invoke();

    private async void GenerateCodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is not null)
            await engine.GenerateCodeAsync();
    }

    private async void SubmitPairButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is not null)
            await engine.PairWithCodeAsync(PeerCodeInput.Text);
    }

    private void PeerCodeInput_TextChanged(object sender, TextChangedEventArgs e) => UpdatePairButtonEnabled();

    private void StopShareButton_Click(object sender, RoutedEventArgs e) => engine?.StopSharingByHost();

    private void RevokeMouseButton_Click(object sender, RoutedEventArgs e) => engine?.RevokeRemoteMouse();

    private void CopyDiagnosticButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        var report = engine.BuildDiagnosticReport();
        if (report.Length == 0)
            return;
        try { Clipboard.SetText(report); }
        catch (ExternalException) { }
    }

    private void H265InfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        var help = new H265HelpWindow(engine.SupportsH265Encoder, engine.SupportsH265Decoder)
        {
            Owner = Window.GetWindow(this),
        };
        help.ShowDialog();
    }
}
