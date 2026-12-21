using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class SettingsView : UserControl
{
    private TarsnezetEngine? engine;
    private Action? openLogs;
    private Action? navigateHomeAfterConnect;
    private Func<Task<string>>? checkUpdates;
    private bool initializedFields;
    private bool updatingCheckBox;
    private bool updatingSelectors;
    private string? loadedAliasPeer;
    private string renderedPeersKey = "";

    public SettingsView()
    {
        InitializeComponent();
        VersionInfoText.Text = $"Telepített verzió: v{TarsnezetEngine.PreviewVersion}";
    }

    internal void Bind(TarsnezetEngine target, Action showLogs, Action onConnected, Func<Task<string>> onCheckUpdates)
    {
        engine = target;
        openLogs = showLogs;
        navigateHomeAfterConnect = onConnected;
        checkUpdates = onCheckUpdates;
    }

    public void Refresh()
    {
        if (engine is null)
            return;

        if (!initializedFields)
        {
            ServerAddressInput.Text = engine.ServerAddress;
            MachineNameInput.Text = engine.MachineName;
            initializedFields = true;
        }

        var canEditConnection = !engine.IsConnected && !engine.IsBusy;
        ServerAddressInput.IsEnabled = canEditConnection;
        MachineNameInput.IsEnabled = canEditConnection;
        InviteKeyInput.IsEnabled = canEditConnection;

        ConnectButton.IsEnabled = !engine.IsBusy;
        ConnectButton.Content = engine.IsConnected ? "Bontás a központtal" : "Csatlakozás a központhoz";
        ConnectButton.Style = (Style)FindResource(engine.IsConnected ? "SecondaryButton" : "PrimaryButton");

        PairingStateBadge.Visibility = engine.HasPeer ? Visibility.Visible : Visibility.Collapsed;
        PeerAliasSection.Visibility = engine.HasPeer ? Visibility.Visible : Visibility.Collapsed;

        var multiPeers = engine.Peers.Count > 1;
        AliasPeerSelector.Visibility = multiPeers ? Visibility.Visible : Visibility.Collapsed;
        ForgetPeerSelector.Visibility = multiPeers ? Visibility.Visible : Visibility.Collapsed;

        var peersKey = string.Join(";", engine.Peers.Select(p => $"{p.Id}|{p.DisplayName}"));
        if (renderedPeersKey != peersKey)
        {
            renderedPeersKey = peersKey;
            updatingSelectors = true;
            var prevAliasId = AliasPeerSelector.SelectedValue as string;
            var prevForgetId = ForgetPeerSelector.SelectedValue as string;
            var list = engine.Peers.ToList();
            AliasPeerSelector.ItemsSource = list;
            ForgetPeerSelector.ItemsSource = list;
            AliasPeerSelector.SelectedValue = list.Any(p => p.Id == prevAliasId) ? prevAliasId : list.FirstOrDefault()?.Id;
            ForgetPeerSelector.SelectedValue = list.Any(p => p.Id == prevForgetId) ? prevForgetId : list.FirstOrDefault()?.Id;
            updatingSelectors = false;
        }

        var selectedAliasPeer = SelectedAliasPeer();
        var currentPeerKey = selectedAliasPeer?.Id;
        if (loadedAliasPeer != currentPeerKey)
        {
            loadedAliasPeer = currentPeerKey;
            PeerAliasInput.Text = selectedAliasPeer?.Alias ?? "";
        }

        ForgetPeerButton.IsEnabled = engine.CanForgetPeer;

        updatingCheckBox = true;
        CursorVisibleCheckBox.IsChecked = engine.CursorVisibleInSnapshot;
        MinimizeToTrayCheckBox.IsChecked = engine.MinimizeToTray;
        StartWithWindowsCheckBox.IsChecked = WindowsStartup.IsEnabled();
        updatingCheckBox = false;

        RefreshQualityButtons(engine.VideoQuality);

        if (!string.IsNullOrWhiteSpace(engine.StatusText))
        {
            FeedbackText.Text = engine.StatusText;
            FeedbackText.Visibility = Visibility.Visible;
        }
    }

    private void RefreshQualityButtons(VideoQuality current)
    {
        StyleQualityButton(QualitySaverButton, current == VideoQuality.Saver);
        StyleQualityButton(QualityNormalButton, current == VideoQuality.Normal);
        StyleQualityButton(QualitySharpButton, current == VideoQuality.Sharp);
        QualityHintText.Text = current switch
        {
            VideoQuality.Saver => "Mobilnetre és lassabb kapcsolatra ajánlott (1500 kbit/s H.265 · 2500 kbit/s H.264).",
            VideoQuality.Sharp => "Maximális élesség apró szövegekhez gyors neten (4500 kbit/s H.265 · 7000 kbit/s H.264).",
            _ => "Kiegyensúlyozott képminőség és adatforgalom (2800 kbit/s H.265 · 4500 kbit/s H.264).",
        };
    }

    private void StyleQualityButton(Button button, bool active)
    {
        button.Background = active ? (Brush)FindResource("AccentSubtleBrush") : Brushes.Transparent;
        button.Foreground = (Brush)FindResource(active ? "AccentTextBrush" : "TextSecondaryBrush");
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        var wasConnected = engine.IsConnected;
        var ok = await engine.ConnectOrDisconnectAsync(ServerAddressInput.Text, MachineNameInput.Text, InviteKeyInput.Password);
        if (ok && !wasConnected)
        {
            InviteKeyInput.Clear();
            navigateHomeAfterConnect?.Invoke();
        }
    }

    private void CursorVisibleCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingCheckBox || engine is null)
            return;
        engine.SetCursorVisible(CursorVisibleCheckBox.IsChecked == true);
    }

    private void QualitySaverButton_Click(object sender, RoutedEventArgs e) => engine?.SetVideoQuality(VideoQuality.Saver);

    private void QualityNormalButton_Click(object sender, RoutedEventArgs e) => engine?.SetVideoQuality(VideoQuality.Normal);

    private void QualitySharpButton_Click(object sender, RoutedEventArgs e) => engine?.SetVideoQuality(VideoQuality.Sharp);

    private void MinimizeToTrayCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingCheckBox || engine is null)
            return;
        engine.SetMinimizeToTray(MinimizeToTrayCheckBox.IsChecked == true);
    }

    private void StartWithWindowsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingCheckBox)
            return;
        var enable = StartWithWindowsCheckBox.IsChecked == true;
        if (!WindowsStartup.SetEnabled(enable))
        {
            updatingCheckBox = true;
            StartWithWindowsCheckBox.IsChecked = WindowsStartup.IsEnabled();
            updatingCheckBox = false;
            FeedbackText.Text = "A Windows automatikus indítás beállítása nem sikerült.";
            FeedbackText.Visibility = Visibility.Visible;
        }
        else
        {
            FeedbackText.Text = enable
                ? "A Társnézet a következő bejelentkezéskor a tálcára minimalizálva elindul."
                : "Az automatikus Windows-indítás kikapcsolva.";
            FeedbackText.Visibility = Visibility.Visible;
        }
    }

    private void OpenTaskbarSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private PeerState? SelectedAliasPeer() =>
        engine is null ? null
        : engine.Peers.FirstOrDefault(p => p.Id == AliasPeerSelector.SelectedValue as string) ?? engine.ActivePeer;

    private PeerState? SelectedForgetPeer() =>
        engine is null ? null
        : engine.Peers.FirstOrDefault(p => p.Id == ForgetPeerSelector.SelectedValue as string) ?? engine.ActivePeer;

    private void AliasPeerSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSelectors || engine is null)
            return;
        var selected = SelectedAliasPeer();
        loadedAliasPeer = selected?.Id;
        PeerAliasInput.Text = selected?.Alias ?? "";
    }

    private void SaveAliasButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        var selected = SelectedAliasPeer();
        var message = engine.SavePeerAlias(PeerAliasInput.Text, selected?.Id);
        if (!string.IsNullOrEmpty(message))
        {
            FeedbackText.Text = message;
            FeedbackText.Visibility = Visibility.Visible;
        }
    }

    private async void ForgetPeerButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        var selected = SelectedForgetPeer();
        var name = selected?.DisplayName ?? engine.PeerDisplayName ?? "társított gép";
        var confirm = new ApprovalModalWindow(
            "Társítás törlése",
            $"Biztosan törlöd a társítást a következő géppel: {name}? A folytatáshoz később újra kell párosítani a két gépet.",
            "Társítás törlése",
            isDanger: true);
        if (confirm.ShowDialog() == true)
            await engine.ForgetPeerAsync(selected?.Id);
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e) => openLogs?.Invoke();

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (checkUpdates is null)
            return;
        CheckUpdateButton.IsEnabled = false;
        try
        {
            var result = await checkUpdates();
            FeedbackText.Text = result;
            FeedbackText.Visibility = Visibility.Visible;
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }
}
