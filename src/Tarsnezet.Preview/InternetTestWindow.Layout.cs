using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed partial class InternetTestWindow
{
    private enum Page { Main, Settings, Diagnostics }

    private readonly Panel pageHost = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel home = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty,
    };
    private readonly FlowLayoutPanel settings = Section();
    private readonly FlowLayoutPanel pairPanel = Section();
    private readonly FlowLayoutPanel approvalPanel = Section();
    private readonly Button homeTab = new() { Text = "Főoldal", AutoSize = true };
    private readonly Button settingsButton = new() { Text = "Beállítások", AutoSize = true };
    private readonly Button backButton = new() { Text = "Vissza", AutoSize = true };
    private readonly Label pageTitle = new() { AutoSize = true };
    private readonly Label settingsStatus = new() { AutoSize = true, MaximumSize = new Size(450, 0) };
    private readonly Button startPairing = new() { Text = "Társítás", AutoSize = true };
    private readonly Button configureServer = new() { Text = "Kapcsolat beállítása", AutoSize = true };
    private readonly CheckBox cursorSetting = new() { Text = "Egérmutató megjelenítése állóképes módban", AutoSize = true, Checked = true };
    private readonly FlowLayoutPanel aliasSection = Section();
    private readonly TextBox aliasInput = new() { Width = 300, MaxLength = 100, AccessibleName = "A társ megjelenített neve" };
    private string? peerAlias;
    private string? PeerDisplayName => peerAlias ?? peer;
    private readonly NotifyIcon tray = new();
    private readonly Icon availableIcon = LocalTestWindow.CreateStatusIcon(Color.FromArgb(25, 151, 82));
    private readonly Icon idleIcon = LocalTestWindow.CreateStatusIcon(Color.FromArgb(106, 117, 137));
    private Page page;
    private bool pairingOpen;
    private Action<bool>? completeApproval;
    private static string PreviewVersion =>
        typeof(InternetTestWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private void BuildLayout()
    {
        BackColor = CanvasColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10F);
        pageTitle.Font = new Font(Font.FontFamily, 11F, FontStyle.Bold);
        pageTitle.Anchor = AnchorStyles.Left;
        pageTitle.Margin = new Padding(8, 0, 0, 0);
        pageTitle.Text = $"Társnézet v{PreviewVersion} (x64)";

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 3,
            BackColor = Color.White, Margin = Padding.Empty, Padding = new Padding(8, 5, 12, 5),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var brand = Row(new MonitorGlyph { Size = new Size(26, 26), Margin = new Padding(8, 4, 0, 4) },
            pageTitle, streamBadge);
        brand.Anchor = AnchorStyles.Left;
        header.Controls.Add(brand, 0, 0);
        var tabs = Row(homeTab, settingsButton);
        tabs.Anchor = AnchorStyles.None;
        tabs.BackColor = InsetColor;
        tabs.Padding = new Padding(3);
        tabs.Margin = new Padding(0, 2, 0, 2);
        RoundControl(tabs, 9);
        foreach (var tab in new[] { homeTab, settingsButton })
        {
            tab.FlatStyle = FlatStyle.Flat;
            tab.FlatAppearance.BorderSize = 0;
            tab.FlatAppearance.MouseOverBackColor = CardColor;
            tab.Padding = new Padding(14, 4, 14, 4);
            tab.Margin = new Padding(1);
            RoundControl(tab, 6);
        }
        header.Controls.Add(tabs, 1, 0);
        StyleQuietButton(backButton);
        var actions = Row(backButton, videoBadge, BuildCaptionButtons());
        actions.Anchor = AnchorStyles.Right;
        header.Controls.Add(actions, 2, 0);
        var compactIndicators = Row();
        compactIndicators.Anchor = AnchorStyles.None;
        compactIndicators.Visible = false;
        header.Controls.Add(compactIndicators, 0, 2);
        header.SetColumnSpan(compactIndicators, 3);
        AddCaptionDrag(header, brand, pageTitle, streamBadge, brand.Controls[0]);
        var compactHeader = false;
        ClientSizeChanged += (_, _) =>
        {
            var compact = ClientSize.Width < 675 * DeviceDpi / 96;
            if (compact == compactHeader)
                return;
            compactHeader = compact;
            header.SuspendLayout();
            if (compact)
            {
                compactIndicators.Controls.AddRange(new Control[] { streamBadge, videoBadge });
                compactIndicators.Visible = true;
                header.SetRow(tabs, 1);
                header.SetColumn(tabs, 0);
                header.SetColumnSpan(tabs, 3);
            }
            else
            {
                brand.Controls.Add(streamBadge);
                actions.Controls.Add(videoBadge);
                actions.Controls.SetChildIndex(videoBadge, 1);
                compactIndicators.Visible = false;
                header.SetColumnSpan(tabs, 1);
                header.SetColumn(tabs, 1);
                header.SetRow(tabs, 0);
            }
            header.ResumeLayout();
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(pageHost, 0, 1);
        layout.Controls.Add(BuildFooter(), 0, 2);
        Controls.Add(layout);

        settings.Dock = DockStyle.Fill;
        settings.Padding = new Padding(28, 22, 28, 22);
        settings.AutoScroll = true;
        pairPanel.Controls.Add(Row(issue, code));
        pairPanel.Controls.Add(Row(Label("A társ kódja"), input, pair));
        BuildHomePage();
        var logs = new Button { Text = "Napló", AutoSize = true };
        var saveAlias = new Button { Text = "Név mentése", AutoSize = true };
        saveAlias.Click += (_, _) => SavePeerAlias();
        aliasSection.AutoSize = true;
        aliasSection.Controls.Add(Label("A társ megjelenített neve"));
        aliasSection.Controls.Add(Row(aliasInput, saveAlias));
        settings.Controls.AddRange(new Control[]
        {
            Label("Jelzőszerver címe"), address, Label("Gép neve"), name,
            Label("Belépési kulcs az első csatlakozáshoz"), invite,
            Row(register, forget), aliasSection, settingsStatus, cursorSetting, logs,
        });
        pageHost.Controls.AddRange(new Control[] { homeViewport, settings, picture });
        homeTab.Click += (_, _) =>
        {
            page = Page.Main;
            ShowCurrentPage();
        };
        settingsButton.Click += (_, _) => OpenSettings();
        configureServer.Click += (_, _) => OpenSettings();
        startPairing.Click += (_, _) =>
        {
            pairingOpen = !pairingOpen;
            UpdateLayoutState();
            if (pairingOpen)
                input.Focus();
        };
        backButton.Click += (_, _) =>
        {
            page = page == Page.Diagnostics ? Page.Settings : Page.Main;
            ShowCurrentPage();
        };
        logs.Click += (_, _) => ShowDiagnostics();
        cursorSetting.CheckedChanged += (_, _) =>
        {
            picture.SetCursorVisible(cursorSetting.Checked);
            try
            {
                var file = System.IO.Path.Combine(dataDirectory, "hide-cursor");
                if (cursorSetting.Checked)
                    System.IO.File.Delete(file);
                else
                {
                    System.IO.Directory.CreateDirectory(dataDirectory);
                    System.IO.File.WriteAllText(file, "");
                }
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                status.Text = "Az egérmutató beállítása nem menthető.";
            }
        };
        status.TextChanged += (_, _) =>
        {
            settingsStatus.Text = status.Text;
            status.Visible = status.Text.Length != 0;
        };

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Társnézet megnyitása", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add("Kilépés", null, (_, _) => Close());
        tray.ContextMenuStrip = trayMenu;
        tray.Icon = idleIcon;
        tray.DoubleClick += (_, _) => RestoreWindow();
        Shown += (_, _) => tray.Visible = Owner is null;
    }

    private void OpenSettings()
    {
        page = Page.Settings;
        ShowCurrentPage();
    }

    private void ShowCurrentPage()
    {
        homeViewport.Visible = page == Page.Main && !picture.Active;
        picture.Visible = page == Page.Main && picture.Active;
        settings.Visible = page == Page.Settings;
        if (diagnosticsPanel is not null)
            diagnosticsPanel.Visible = page == Page.Diagnostics;
        backButton.Visible = page == Page.Diagnostics;
        footer.Visible = page == Page.Main && !picture.Active;
        SetNavigationTab(homeTab, page == Page.Main);
        SetNavigationTab(settingsButton, page != Page.Main);
        UpdateHomeIndicators();
    }

    private void UpdateLayoutState()
    {
        var accepting = completeApproval is not null;
        homeTab.Enabled = settingsButton.Enabled = !accepting;
        view.Visible = peer is not null && !Sharing && !accepting;
        startPairing.Visible = client is not null && peer is null && !accepting;
        configureServer.Visible = client is null && !busy && !accepting;
        pairPanel.Visible = pairingOpen && client is not null && peer is null && !accepting;
        approvalPanel.Visible = accepting;
        forget.Visible = peer is not null;
        aliasSection.Visible = peer is not null;
        UpdateHomeIndicators();
        tray.Icon = online && peer is not null ? availableIcon : idleIcon;
        tray.Text = online && peer is not null ? "Társnézet · a társ elérhető" : "Társnézet";
    }

    private void SetPeer(string? name, string? identity)
    {
        var changed = (identity ?? name) != (peerIdentity ?? peer);
        peer = name;
        peerIdentity = identity;
        if (!changed)
        {
            UpdateWindowTitle();
            return;
        }
        peerDisplays = Array.Empty<MonitorSummary>();
        preferredMonitor = null;
        pairingOpen = false;
        peerAlias = null;
        try
        {
            if (AliasPath() is { } file && File.Exists(file))
                peerAlias = File.ReadAllText(file).Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "A társ megjelenített neve nem olvasható.";
        }
        if (string.IsNullOrEmpty(peerAlias))
            peerAlias = null;
        aliasInput.Text = peerAlias ?? "";
        UpdateWindowTitle();
    }

    private static void SetNavigationTab(Button tab, bool active)
    {
        tab.BackColor = active ? Color.White : InsetColor;
        tab.ForeColor = active ? Accent : SecondaryText;
        tab.AccessibleDescription = active ? "Kiválasztott nézet" : "";
    }

    private string? AliasPath()
    {
        if (client is null || peer is null)
            return null;
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(client.Endpoint + "\n" + (peerIdentity ?? peer)));
        return Path.Combine(dataDirectory, "aliases", BitConverter.ToString(hash).Replace("-", "") + ".txt");
    }

    private void SavePeerAlias()
    {
        if (AliasPath() is not { } file)
            return;
        var alias = aliasInput.Text.Trim();
        try
        {
            if (alias.Length == 0)
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, alias);
            }
            peerAlias = alias.Length == 0 ? null : alias;
            aliasInput.Text = alias;
            settingsStatus.Text = alias.Length == 0 ? "A társ eredeti neve látható." : "A társ megjelenített neve mentve.";
            UpdateWindowTitle();
            UpdateControls();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            settingsStatus.Text = "A társ megjelenített neve nem menthető.";
        }
    }

    private void UpdateWindowTitle() => Text = previewTransport is null ? WindowTitle
        : $"Társnézet – {PeerDisplayName ?? "Élő kép"} · {previewTransport}";

    private async Task<(bool Accepted, Screen[] Screens)> RequestApprovalAsync(
        string question, Screen[]? screens = null, bool singleMonitor = false)
    {
        if (completeApproval is not null)
            return (false, Array.Empty<Screen>());
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        completeApproval = accepted => decision.TrySetResult(accepted);
        var options = new List<CheckBox>();
        var accept = new Button { Text = "Elfogadás", AutoSize = true, Enabled = screens is null };
        var reject = new Button { Text = "Elutasítás", AutoSize = true };
        StylePrimaryButton(accept);
        StyleQuietButton(reject);
        accept.Click += (_, _) => completeApproval?.Invoke(true);
        reject.Click += (_, _) => completeApproval?.Invoke(false);
        approvalPanel.Controls.Add(Label(question));
        foreach (var screen in screens ?? Array.Empty<Screen>())
        {
            var option = new CheckBox
            {
                AutoSize = true, Text = $"{LocalScreenShare.MonitorNumber(screen)}. monitor · {screen.Bounds.Width} × {screen.Bounds.Height}",
                Tag = screen, BackColor = InsetColor, Padding = new Padding(9, 5, 9, 5),
                Margin = new Padding(0, 3, 0, 3),
            };
            options.Add(option);
            option.CheckedChanged += (_, _) =>
            {
                if (singleMonitor && option.Checked)
                    foreach (var other in options.Where(item => item != option))
                        other.Checked = false;
                accept.Enabled = options.Any(item => item.Checked);
            };
            approvalPanel.Controls.Add(option);
        }
        if (options.Count > 0)
            (options.FirstOrDefault(option => ((Screen)option.Tag).Primary) ?? options[0]).Checked = true;
        approvalPanel.Controls.Add(Row(accept, reject));
        page = Page.Main;
        ShowCurrentPage();
        UpdateLayoutState();
        var wasTopMost = TopMost;
        TopMost = true;
        RestoreWindow();
        reject.Focus();
        using var timeout = new Timer { Interval = 30_000 };
        timeout.Tick += (_, _) => decision.TrySetResult(false);
        timeout.Start();
        try
        {
            var accepted = await decision.Task;
            return (accepted, accepted ? options.Where(option => option.Checked).Select(option => (Screen)option.Tag).ToArray()
                : Array.Empty<Screen>());
        }
        finally
        {
            completeApproval = null;
            if (!closing)
            {
                TopMost = wasTopMost;
                foreach (var control in approvalPanel.Controls.Cast<Control>().ToArray())
                    control.Dispose();
                UpdateLayoutState();
            }
        }
    }

    private void RestoreWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    private void DisposeTray()
    {
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        availableIcon.Dispose();
        idleIcon.Dispose();
    }

    private static Label Label(string caption) => new() { Text = caption, AutoSize = true };

    private static FlowLayoutPanel Section() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false,
    };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }
}
