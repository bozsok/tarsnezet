using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class LogsView : UserControl
{
    private TarsnezetEngine? engine;
    private Action? goBack;
    private bool archived;
    private bool showingServer;
    private bool updatingChecks;
    private int viewRevision;

    public LogsView()
    {
        InitializeComponent();
    }

    internal void Bind(TarsnezetEngine target, Action onBack)
    {
        engine = target;
        goBack = onBack;
    }

    public void OpenCurrentLog()
    {
        archived = false;
        showingServer = false;
        SyncCheckBoxes();
        UpdateToolbarState();
        ReadLocal();
    }

    private void SyncCheckBoxes()
    {
        if (engine is null)
            return;
        updatingChecks = true;
        LocalLoggingCheckBox.IsChecked = engine.Diagnostics.Enabled;
        ServerUploadCheckBox.IsChecked = engine.Diagnostics.ServerEnabled;
        ServerUploadCheckBox.IsEnabled = engine.Diagnostics.Enabled;
        updatingChecks = false;
    }

    private void UpdateToolbarState()
    {
        LocalLogButton.Background = !showingServer ? (Brush)FindResource("SurfaceBrush") : Brushes.Transparent;
        LocalLogButton.Foreground = (Brush)FindResource(!showingServer ? "AccentBrush" : "TextSecondaryBrush");
        ServerLogButton.Background = showingServer ? (Brush)FindResource("SurfaceBrush") : Brushes.Transparent;
        ServerLogButton.Foreground = (Brush)FindResource(showingServer ? "AccentBrush" : "TextSecondaryBrush");
        ArchiveButton.Content = archived ? "Aktuális napló" : "Naplóarchívum";
        ClearViewButton.IsEnabled = !archived;
        TerminalCaption.Text = showingServer
            ? (archived ? "Szerveres naplóarchívum" : "Szervernapló")
            : (archived ? "diagnostics.log (archívum)" : "diagnostics.log");
    }

    private void ReadLocal()
    {
        if (engine is null)
            return;
        showingServer = false;
        UpdateToolbarState();
        viewRevision++;

        var log = engine.Diagnostics;
        var text = log.ReadEntries(archived);
        if (!archived && log.LatestSessionFailure is { } failure)
            text = "Legutóbbi képátviteli hiba" + Environment.NewLine + failure + Environment.NewLine + Environment.NewLine + text;

        LogTextBox.Text = text;
        if (archived)
        {
            StatusText.Text = log.LocalError ?? (text.Length == 0 ? "A helyi archívum üres." : "Helyi naplóarchívum");
            return;
        }
        if (!log.Enabled && log.LocalError is null)
        {
            StatusText.Text = "A folyamatos helyi naplózás ki van kapcsolva.";
            return;
        }
        StatusText.Text = log.LocalError ?? log.ServerStatus ?? (text.Length == 0 ? "A helyi napló üres." : "Helyi napló");
    }

    private async void ReadServerAsync()
    {
        if (engine is null)
            return;
        showingServer = true;
        UpdateToolbarState();
        var revision = ++viewRevision;
        ServerLogButton.IsEnabled = false;
        try
        {
            var result = await engine.ReadServerLogsAsync(archived);
            if (revision != viewRevision)
                return;
            if (result.Ok)
                LogTextBox.Text = result.Content;
            StatusText.Text = result.Status;
        }
        finally
        {
            ServerLogButton.IsEnabled = true;
        }
    }

    private void LoggingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingChecks || engine is null)
            return;
        var local = LocalLoggingCheckBox.IsChecked == true;
        var upload = local && ServerUploadCheckBox.IsChecked == true;
        engine.Diagnostics.Configure(local, upload);
        SyncCheckBoxes();
        ReadLocal();
    }

    private void LocalLogButton_Click(object sender, RoutedEventArgs e) => ReadLocal();

    private void ServerLogButton_Click(object sender, RoutedEventArgs e) => ReadServerAsync();

    private void ArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        archived = !archived;
        if (showingServer)
            ReadServerAsync();
        else
            ReadLocal();
    }

    private void ClearViewButton_Click(object sender, RoutedEventArgs e)
    {
        if (engine is null)
            return;
        engine.ClearDiagnosticsView();
        ReadLocal();
        StatusText.Text = "A nézet kiürült. A következő bejegyzések már megjelennek.";
    }

    private void SaveLogButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Naplófájl (*.log)|*.log|Szövegfájl (*.txt)|*.txt",
            FileName = $"tarsnezet-{DateTime.Now:yyyyMMdd-HHmm}.log",
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            File.WriteAllText(dialog.FileName, LogTextBox.Text);
            StatusText.Text = "A napló mentve.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "A napló mentése nem sikerült.";
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => goBack?.Invoke();
}
