using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed partial class InternetTestWindow
{
    private static readonly Color CanvasColor = Color.FromArgb(241, 244, 248);
    private static readonly Color CardColor = Color.White;
    private static readonly Color InsetColor = Color.FromArgb(246, 248, 251);
    private static readonly Color BorderColor = Color.FromArgb(203, 213, 225);
    private static readonly Color TextColor = Color.FromArgb(15, 23, 42);
    private static readonly Color SecondaryText = Color.FromArgb(71, 85, 105);
    private static readonly Color Accent = Color.FromArgb(0, 103, 184);
    private static readonly Color ConnectedText = Color.FromArgb(21, 105, 55);
    private static readonly Color ConnectedFill = Color.FromArgb(220, 252, 231);

    private readonly Panel homeViewport = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Label presenceBadge = new Badge();
    private readonly Label serverBadge = new Badge();
    private readonly Label loggingBadge = new Badge();
    private readonly Label transportBadge = new Badge();
    private readonly Label serverAddress = Detail();
    private readonly Label secureBadge = new Badge();
    private readonly Label identityBadge = new Badge();
    private readonly Label pairingBadge = new Badge();
    private readonly Label encryptionValue = Detail();
    private readonly Label codecValue = new() { AutoSize = true };
    private readonly Label peerDetails = Detail();
    private readonly Label streamBadge = new Badge();
    private readonly Label videoBadge = new Badge();
    private readonly Label footerServer = Detail();
    private readonly Label footerPeer = Detail();
    private readonly Label footerSecure = Detail();
    private readonly TableLayoutPanel footer = new() { Dock = DockStyle.Fill, AutoSize = true, BackColor = Color.White };
    private readonly Label displayCount = new() { AutoSize = true };
    private readonly Label displayLayout = Detail();
    private readonly Label displayLatency = new() { AutoSize = true, Text = "—" };
    private readonly TableLayoutPanel displaySection = new()
    {
        AutoSize = true, ColumnCount = 1, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 9),
    };
    private readonly TableLayoutPanel displayRows = new()
    {
        AutoSize = true, ColumnCount = 1, Dock = DockStyle.Top, Margin = Padding.Empty,
    };
    private MonitorSummary[] peerDisplays = Array.Empty<MonitorSummary>();
    private string? renderedDisplays;
    private int? preferredMonitor;
    private readonly Label requestHint = new()
    {
        Text = "ⓘ   Készenlétben. A megtekintési kérés jóváhagyása a másik gépen történik.",
        AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 2, 0, 5),
        BackColor = Color.FromArgb(226, 239, 249), ForeColor = Color.FromArgb(20, 64, 105),
    };
    private readonly ToolTip peerNameTip = new();

    private void BuildHomePage()
    {
        var peerCard = new CardPanel();
        var systemCard = new CardPanel();
        var intro = new CardPanel { Padding = new Padding(16, 13, 16, 13) };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 3, Padding = new Padding(18, 22, 18, 12),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(intro, 0, 0);
        grid.SetColumnSpan(intro, 2);
        grid.Controls.Add(peerCard, 0, 1);
        grid.Controls.Add(systemCard, 1, 1);
        homeViewport.Controls.Add(grid);

        var introName = Label($"Társnézet v{PreviewVersion}");
        introName.Font = new Font(Font.FontFamily, 13F, FontStyle.Bold);
        var introText = Detail("Két társított számítógép közötti, jóváhagyáshoz kötött képernyőmegosztás és egérkezelés.");
        var introDescription = Column(Row(introName, identityBadge), introText);
        var introHeader = Header(new MonitorGlyph { Size = new Size(42, 42) }, introDescription, transportBadge);
        introDescription.Dock = DockStyle.Fill;
        introDescription.Margin = new Padding(10, 0, 6, 0);
        intro.Controls.Add(introHeader, 0, 0);

        var stacked = false;
        void LayoutDashboard()
        {
            var narrow = ClientSize.Width < 730 * DeviceDpi / 96;
            var reserved = (narrow ? 168 : 375) * DeviceDpi / 96;
            introText.MaximumSize = new Size(Math.Max(180, ClientSize.Width - reserved), 0);
            if (narrow == stacked)
                return;
            stacked = narrow;
            grid.SuspendLayout();
            grid.ColumnStyles[0].Width = narrow ? 100 : 58;
            grid.ColumnStyles[1].Width = narrow ? 0 : 42;
            if (narrow)
            {
                introHeader.SetRow(transportBadge, 1);
                introHeader.SetColumn(transportBadge, 1);
                introHeader.SetColumnSpan(transportBadge, 2);
                grid.SetRow(systemCard, 2);
                grid.SetColumn(systemCard, 0);
            }
            else
            {
                introHeader.SetColumnSpan(transportBadge, 1);
                introHeader.SetColumn(transportBadge, 2);
                introHeader.SetRow(transportBadge, 0);
                grid.SetColumn(systemCard, 1);
                grid.SetRow(systemCard, 1);
            }
            grid.ResumeLayout();
        }
        ClientSizeChanged += (_, _) => LayoutDashboard();
        LayoutDashboard();

        connection.Font = new Font(Font.FontFamily, 14F, FontStyle.Bold);
        connection.AutoEllipsis = true;
        connection.AutoSize = true;
        connection.TextAlign = ContentAlignment.MiddleLeft;
        connection.Anchor = AnchorStyles.Left;
        connection.Margin = new Padding(0, 0, 8, 0);
        connection.TabStop = false;
        var peerDescription = Column(Row(connection, presenceBadge), peerDetails);
        peerDescription.Dock = DockStyle.Fill;
        peerDescription.Margin = new Padding(10, 0, 6, 0);
        var peerHeader = Header(new MonitorGlyph(), peerDescription, pairingBadge);
        peerHeader.BackColor = InsetColor;
        peerHeader.Padding = new Padding(10);
        peerCard.Controls.Add(peerHeader, 0, 0);

        home.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        home.Padding = new Padding(0, 12, 0, 0);
        pairPanel.AutoSize = approvalPanel.AutoSize = true;
        pairPanel.Padding = approvalPanel.Padding = new Padding(10);
        pairPanel.BackColor = approvalPanel.BackColor = InsetColor;
        approvalPanel.Visible = false;
        status.ForeColor = SecondaryText;
        status.Visible = status.Text.Length > 0;
        status.Margin = peerFailure.Margin = new Padding(0, 4, 0, 8);
        foreach (var item in new Control[]
        {
            approvalPanel, pairPanel, displaySection, Row(stopShare, blockMouse), mouseStatus, status, peerFailure, copyDiagnostic,
            requestHint, view, startPairing, configureServer,
        })
            AddRow(home, item);
        foreach (var button in new[] { view, startPairing, configureServer })
        {
            StylePrimaryButton(button);
            button.AutoSize = false;
            button.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);
            button.Height = 50;
            button.Dock = DockStyle.Top;
            button.Margin = new Padding(0, 7, 0, 0);
        }
        peerCard.Controls.Add(home, 0, 1);
        BuildDisplaySection();

        var systemTitle = Label("Rendszerállapot");
        systemTitle.Font = new Font(Font.FontFamily, 12F, FontStyle.Bold);
        var systemHeader = Header(new DesignGlyph("\uE72E"), systemTitle, secureBadge);
        systemHeader.BackColor = InsetColor;
        systemHeader.Padding = new Padding(9);
        systemHeader.Margin = new Padding(0, 0, 0, 16);
        AddRow(systemCard, systemHeader);
        AddRow(systemCard, StatusRow("Jelzőszerver", Column(serverBadge, serverAddress), "\uE968"));
        AddRow(systemCard, StatusRow("Hálózati titkosítás", encryptionValue, "\uE8D7"));
        AddRow(systemCard, StatusRow("Helyi naplózás", loggingBadge, "\uE9D5"));
        AddRow(systemCard, StatusRow("Társítási tanúsítvány", Detail("—"), "\uE73E"));
        var band = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(11), Margin = new Padding(0, 15, 0, 12), BackColor = InsetColor };
        AddRow(band, StatusRow("Hálózati sávszélesség kapacitás", Detail("—"), "\uE9D9"));
        var meter = new Panel { Height = 9, Dock = DockStyle.Top, BackColor = BorderColor, Margin = new Padding(4, 2, 4, 9), AccessibleName = "Sávszélesség: nincs mérés" };
        RoundControl(meter, 5);
        AddRow(band, meter);
        AddRow(band, Detail("Helyi hálózat   —"));
        AddRow(systemCard, band);
        var direct = StatusRow("Közvetlen P2P állapot", Detail("—"), "\uEA18");
        direct.Margin = new Padding(0, 8, 0, 0);
        AddRow(systemCard, direct);
        Disposed += (_, _) => peerNameTip.Dispose();
    }

    private void BuildDisplaySection()
    {
        var stats = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 2, 0, 12),
        };
        for (var index = 0; index < 3; index++)
            stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
        stats.Controls.Add(DisplayStat("Kijelzők", displayCount, displayLayout), 0, 0);
        stats.Controls.Add(DisplayStat("Késleltetés", displayLatency, Detail("Ping / RTT")), 1, 0);
        stats.Controls.Add(DisplayStat("Kódoló", codecValue, Detail("Képátvitel")), 2, 0);
        AddRow(displaySection, stats);
        var title = Label("Elérhető monitorok a célgépen");
        title.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);
        var pickerHeader = StatusRow("Elérhető monitorok a célgépen", Detail("Válassz kezdő kijelzőt"));
        pickerHeader.Padding = Padding.Empty;
        pickerHeader.BackColor = CardColor;
        pickerHeader.Controls[0].Dispose();
        pickerHeader.Controls.Add(title, 0, 0);
        AddRow(displaySection, pickerHeader);
        AddRow(displaySection, displayRows);
    }

    private Control DisplayStat(string caption, Label value, Label detail)
    {
        var tile = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill, BackColor = InsetColor,
            Padding = new Padding(8, 7, 8, 7), Margin = new Padding(0, 0, 5, 0),
        };
        var title = Label(caption);
        title.ForeColor = SecondaryText;
        value.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);
        value.Margin = new Padding(3, 2, 3, 2);
        AddRow(tile, title);
        AddRow(tile, value);
        AddRow(tile, detail);
        return tile;
    }

    private static MonitorSummary[] LocalDisplays() => Screen.AllScreens
        .Select(screen => new MonitorSummary
        {
            number = int.TryParse(LocalScreenShare.MonitorNumber(screen), out var number) ? number : 0,
            width = screen.Bounds.Width, height = screen.Bounds.Height, primary = screen.Primary,
        })
        .Where(display => display.number > 0).Take(16).ToArray();

    private string PreferStartingMonitor(string opening)
    {
        if (preferredMonitor is not { } preferred)
            return opening;
        var parts = opening.Split(' ');
        var number = preferred.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (parts.Length <= 3 || parts[0] != "ALLOWED" || !parts.Skip(2).Contains(number) || parts[2] == number)
            return opening;
        return $"ALLOWED {parts[1]} {number} {string.Join(" ", parts.Skip(2).Where(item => item != number))}";
    }

    private void RenderPeerDisplays()
    {
        displaySection.Visible = completeApproval is null && !Sharing && (peer is not null || !pairingOpen);
        var signature = string.Join(";", peerDisplays.Select(screen =>
            $"{screen.number},{screen.width},{screen.height},{screen.primary}"));
        if (renderedDisplays == signature)
            return;
        renderedDisplays = signature;
        var primary = peerDisplays.FirstOrDefault(display => display.primary) ?? peerDisplays.FirstOrDefault();
        if (!peerDisplays.Any(display => display.number == preferredMonitor))
            preferredMonitor = null;
        var portrait = peerDisplays.Count(display => display.height > display.width);
        var landscape = peerDisplays.Count(display => display.width > display.height);
        var square = peerDisplays.Length - portrait - landscape;
        displayCount.Text = peerDisplays.Length == 0 ? "—" : $"{peerDisplays.Length} kijelző";
        displayLayout.Text = peerDisplays.Length == 0 ? "—" : string.Join(" · ", new[]
        {
            landscape > 0 ? $"{landscape} fekvő" : "", portrait > 0 ? $"{portrait} álló" : "",
            square > 0 ? $"{square} négyzetes" : "",
        }.Where(part => part.Length > 0));
        displayRows.SuspendLayout();
        foreach (var child in displayRows.Controls.Cast<Control>().ToArray())
            child.Dispose();
        displayRows.RowCount = 0;
        displayRows.RowStyles.Clear();
        foreach (var screen in peerDisplays)
        {
            var choice = new MonitorChoice(screen) { Checked = screen.number == (preferredMonitor ?? primary?.number) };
            choice.CheckedChanged += (_, _) =>
            {
                if (choice.Checked)
                    preferredMonitor = screen.number;
            };
            AddRow(displayRows, choice);
        }
        if (peerDisplays.Length == 0)
            AddRow(displayRows, StatusRow("Kijelzőadatok", Detail("—")));
        displayRows.ResumeLayout();
    }

    private void UpdateHomeIndicators()
    {
        var peerName = PeerDisplayName ?? "Nincs társított gép";
        if (connection.Text != peerName)
        {
            connection.Text = peerName;
            peerNameTip.SetToolTip(connection, peerName);
        }
        presenceBadge.Visible = peer is not null;
        SetBadge(presenceBadge, online ? "Elérhető" : "Nem elérhető", online);
        pairingBadge.Visible = peer is not null;
        SetBadge(pairingBadge, "Aktív társítás", false);
        peerDetails.Visible = peer is not null;
        peerDetails.Text = "Host: —   ·   Windows: —";
        requestHint.Visible = !Sharing && completeApproval is null && outgoing is null;
        requestHint.Text = peer is null ? "ⓘ   A megtekintéshez előbb társíts egy számítógépet."
            : online ? "ⓘ   Készenlétben. A megtekintési kérés jóváhagyása a másik gépen történik."
            : "ⓘ   A társ elérhetővé válása után küldhetsz megtekintési kérést.";
        RenderPeerDisplays();

        var serverReachable = client is not null && refresh.Enabled && !signalingFailed;
        var https = client?.Endpoint.StartsWith("https:", StringComparison.OrdinalIgnoreCase) == true;
        SetBadge(serverBadge, serverReachable ? "Kapcsolódva"
            : client is not null && !signalingFailed && !refresh.Enabled ? "Csatlakozás…" : "Nincs kapcsolat", serverReachable);
        SetBadge(loggingBadge, diagnostics.Enabled ? "Bekapcsolva" : "Kikapcsolva", diagnostics.Enabled);
        SetBadge(transportBadge, $"Hálózati protokoll   {(client is null ? "—" : https ? "HTTPS" : "Helyi HTTP")}", false);
        SetBadge(identityBadge, serverReachable ? "Hitelesített" : "—", serverReachable);
        SetBadge(secureBadge, https && serverReachable ? "Biztonságos kapcsolat" : "—", https && serverReachable);
        serverAddress.Text = client is null ? "—" : new Uri(client.Endpoint).Authority;
        encryptionValue.Text = relay is not null && Sharing ? "AES-GCM" : "—";
        codecValue.Text = videoStarted && Sharing ? "H.264" : "—";
        SetBadge(streamBadge, Sharing ? "Élő adatfolyam" : "Készenlét", false);
        SetBadge(videoBadge, previewFrameSize is { } size ? $"{size.Width} × {size.Height} · — FPS" : "— × —  ·  — FPS", false);
        footerServer.Text = serverReachable ? $"●  Jelzőszerver: Kapcsolódva ({serverAddress.Text})" : "●  Jelzőszerver: Nincs kapcsolat";
        footerServer.ForeColor = serverReachable ? ConnectedText : SecondaryText;
        footerPeer.Text = $"Társított gép: {PeerDisplayName ?? "—"}";
        footerSecure.Text = https && serverReachable ? "Védett csatorna (HTTPS)" : "Védett csatorna: —";
    }

    private static void SetBadge(Label label, string text, bool positive)
    {
        label.Text = text;
        label.ForeColor = positive ? ConnectedText : SecondaryText;
        label.BackColor = positive ? ConnectedFill : InsetColor;
    }

    private static TableLayoutPanel Header(Control icon, Control title, Control badge)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.Controls.Add(icon, 0, 0);
        table.Controls.Add(title, 1, 0);
        table.Controls.Add(badge, 2, 0);
        return table;
    }

    private static TableLayoutPanel StatusRow(string title, Control badge, string? symbol = null)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(8, 5, 6, 5), BackColor = InsetColor,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var label = Label(title);
        label.Anchor = AnchorStyles.Left;
        if (symbol is null)
            table.Controls.Add(label, 0, 0);
        else
        {
            var left = Row(new DesignGlyph(symbol), label);
            left.Margin = Padding.Empty;
            left.Anchor = AnchorStyles.Left;
            table.Controls.Add(left, 0, 0);
        }
        table.Controls.Add(badge, 1, 0);
        return table;
    }

    private static Label Detail(string text = "") => new()
    {
        Text = text, AutoSize = true, ForeColor = SecondaryText, Margin = new Padding(3, 2, 3, 2),
    };

    private static TableLayoutPanel Column(params Control[] children)
    {
        var column = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        foreach (var child in children)
            AddRow(column, child);
        return column;
    }

    private TableLayoutPanel BuildFooter()
    {
        footer.ColumnCount = 2;
        footer.Padding = new Padding(13, 4, 13, 4);
        footer.Margin = Padding.Empty;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = Row(footerServer, Detail("│"), footerPeer);
        var right = Row(Detail("Hálózati késleltetés: —"), Detail("│"), footerSecure);
        right.Anchor = AnchorStyles.Right;
        footer.RowCount = 2;
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.Controls.Add(left, 0, 0);
        footer.Controls.Add(right, 1, 0);
        var compact = false;
        ClientSizeChanged += (_, _) =>
        {
            var narrow = ClientSize.Width < 850 * DeviceDpi / 96;
            if (narrow == compact)
                return;
            compact = narrow;
            footer.SuspendLayout();
            footer.SetColumnSpan(left, narrow ? 2 : 1);
            if (narrow)
            {
                footer.SetRow(right, 1);
                footer.SetColumn(right, 0);
                footer.SetColumnSpan(right, 2);
            }
            else
            {
                footer.SetColumnSpan(right, 1);
                footer.SetColumn(right, 1);
                footer.SetRow(right, 0);
            }
            footer.ResumeLayout();
        };
        return footer;
    }

    private static void AddRow(TableLayoutPanel table, Control child)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(child, 0, row);
    }

    private static void StyleQuietButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = BorderColor;
        button.BackColor = CardColor;
        button.Padding = new Padding(7, 3, 7, 3);
    }

    private static void StylePrimaryButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 90, 158);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 78, 140);
        button.ForeColor = Color.White;
        button.Padding = new Padding(10, 4, 10, 4);
        void PaintState() => button.BackColor = button.Enabled ? Accent : BorderColor;
        button.EnabledChanged += (_, _) => PaintState();
        RoundControl(button, 8);
        PaintState();
    }

    private static void RoundControl(Control control, int radius)
    {
        void UpdateRegion()
        {
            if (control.ClientSize.Width < 2 || control.ClientSize.Height < 2)
                return;
            using var shape = RoundedRectangle(control.ClientRectangle, radius * control.DeviceDpi / 96);
            var previous = control.Region;
            control.Region = new Region(shape);
            previous?.Dispose();
        }
        control.SizeChanged += (_, _) => UpdateRegion();
        UpdateRegion();
    }

    private sealed class CardPanel : TableLayoutPanel
    {
        public CardPanel()
        {
            BackColor = CardColor;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ColumnCount = 1;
            Dock = DockStyle.Fill;
            Margin = new Padding(6);
            Padding = new Padding(16);
            ResizeRedraw = true;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(CanvasColor);
            if (ClientSize.Width < 2 || ClientSize.Height < 2)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = RoundedRectangle(new Rectangle(0, 0, Width - 1, Height - 1), 12 * DeviceDpi / 96);
            using var fill = new SolidBrush(CardColor);
            using var border = new Pen(BorderColor);
            e.Graphics.FillPath(fill, shape);
            e.Graphics.DrawPath(border, shape);
        }
    }

    private sealed class Badge : Label
    {
        public Badge()
        {
            AutoSize = true;
            Anchor = AnchorStyles.Right;
            Padding = new Padding(8, 3, 8, 3);
            Margin = new Padding(3, 1, 3, 1);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? CanvasColor);
            if (ClientSize.Width < 2 || ClientSize.Height < 2)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = RoundedRectangle(ClientRectangle, Height / 2);
            using var fill = new SolidBrush(BackColor);
            e.Graphics.FillPath(fill, shape);
        }
    }

    private sealed class MonitorGlyph : Control
    {
        public MonitorGlyph()
        {
            Size = new Size(34, 34);
            Margin = Padding.Empty;
            Anchor = AnchorStyles.Left;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width < 2 || ClientSize.Height < 2)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var tile = RoundedRectangle(ClientRectangle, Width / 4);
            using var fill = new SolidBrush(Accent);
            using var outline = new Pen(Color.White, Math.Max(1.5F, Width / 18F));
            e.Graphics.FillPath(fill, tile);
            e.Graphics.DrawRectangle(outline, Width * .25F, Height * .25F, Width * .50F, Height * .36F);
            e.Graphics.DrawLine(outline, Width * .50F, Height * .61F, Width * .50F, Height * .74F);
            e.Graphics.DrawLine(outline, Width * .38F, Height * .74F, Width * .62F, Height * .74F);
        }
    }

    private sealed class DesignGlyph : Label
    {
        public DesignGlyph(string symbol)
        {
            Text = symbol;
            Font = new Font("Segoe MDL2 Assets", 13F);
            ForeColor = Accent;
            Size = new Size(26, 26);
            TextAlign = ContentAlignment.MiddleCenter;
            Anchor = AnchorStyles.Left;
        }
    }

    private sealed class MonitorChoice : RadioButton
    {
        private readonly MonitorSummary screen;

        public MonitorChoice(MonitorSummary screen)
        {
            this.screen = screen;
            Text = $"{screen.number}. kijelző";
            AccessibleName = $"{Text}, {screen.width} × {screen.height}" + (screen.primary ? ", elsődleges" : "");
            Dock = DockStyle.Top;
            AutoSize = false;
            Height = 64;
            Margin = new Padding(0, 1, 0, 7);
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            CheckedChanged += (_, _) => Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 8 || Height < 8)
                return;
            var scale = DeviceDpi / 96F;
            int Px(float value) => (int)Math.Round(value * scale);
            e.Graphics.Clear(CardColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = RoundedRectangle(new Rectangle(1, 1, Width - 3, Height - 3), Px(8));
            using var fill = new SolidBrush(InsetColor);
            using var border = new Pen(Checked ? Accent : BorderColor, Checked ? Px(2) : 1);
            e.Graphics.FillPath(fill, shape);
            e.Graphics.DrawPath(border, shape);
            var circle = new Rectangle(Px(14), (Height - Px(18)) / 2, Px(18), Px(18));
            using var circleFill = new SolidBrush(Checked ? Accent : CardColor);
            e.Graphics.FillEllipse(circleFill, circle);
            e.Graphics.DrawEllipse(border, circle);
            if (Checked)
            {
                circle.Inflate(-Px(5), -Px(5));
                e.Graphics.FillEllipse(Brushes.White, circle);
            }
            using var bold = new Font(Font, FontStyle.Bold);
            var title = $"{Text} ({(screen.primary ? "Főképernyő" : "Másodlagos")})";
            var titleBox = new Rectangle(Px(46), Px(11), Math.Max(0, Width - Px(88)), Px(20));
            TextRenderer.DrawText(e.Graphics, title, bold, titleBox, TextColor,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            var titleWidth = TextRenderer.MeasureText(e.Graphics, title, bold, Size.Empty, TextFormatFlags.NoPadding).Width;
            var badgeLeft = titleBox.Left + titleWidth + Px(10);
            if (screen.primary && badgeLeft + Px(88) < titleBox.Right)
            {
                var badge = new Rectangle(badgeLeft, Px(12), Px(85), Px(18));
                using var pill = RoundedRectangle(badge, Px(4));
                using var blue = new SolidBrush(Color.FromArgb(219, 234, 254));
                e.Graphics.FillPath(blue, pill);
                using var labelFont = new Font(Font.FontFamily, 8F, FontStyle.Bold);
                TextRenderer.DrawText(e.Graphics, "ELSŐDLEGES", labelFont, badge, Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            var orientation = screen.height > screen.width ? "Álló" : screen.height == screen.width ? "Négyzetes" : "Fekvő";
            var divisor = Gcd(screen.width, screen.height);
            var spec = $"{screen.width} × {screen.height} @ — Hz  ·  {screen.width / divisor}:{screen.height / divisor}  ·  {orientation}  ·  —";
            TextRenderer.DrawText(e.Graphics, spec, Font,
                new Rectangle(Px(46), Px(33), Math.Max(0, Width - Px(88)), Px(18)), SecondaryText,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            using var icon = new Pen(Checked ? Accent : SecondaryText, Px(2));
            var x = Width - Px(31);
            var y = (Height - Px(13)) / 2;
            e.Graphics.DrawRectangle(icon, x, y, Px(17), Px(12));
            e.Graphics.DrawLine(icon, x + Px(8), y + Px(12), x + Px(8), y + Px(16));
            e.Graphics.DrawLine(icon, x + Px(4), y + Px(16), x + Px(12), y + Px(16));
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(Px(5), Px(5), Width - Px(10), Height - Px(10)));
        }

        private static int Gcd(int left, int right)
        {
            while (right != 0)
                (left, right) = (right, left % right);
            return Math.Max(1, left);
        }
    }

    private sealed class ViewRequestButton : Button
    {
        private bool hovered;
        private bool held;

        public ViewRequestButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            MouseEnter += (_, _) => { hovered = true; Invalidate(); };
            MouseLeave += (_, _) => { hovered = held = false; Invalidate(); };
            MouseDown += (_, args) => { if (args.Button == MouseButtons.Left) { held = true; Invalidate(); } };
            MouseUp += (_, _) => { held = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2)
                return;
            e.Graphics.Clear(CardColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var scale = DeviceDpi / 96F;
            var ink = Enabled ? Color.White : SecondaryText;
            var fill = !Enabled ? BorderColor : held ? Color.FromArgb(0, 78, 140)
                : hovered ? Color.FromArgb(0, 90, 158) : Accent;
            using var path = RoundedRectangle(new Rectangle(0, 0, Width - 1, Height - 1), (int)(10 * scale));
            using var brush = new SolidBrush(fill);
            using var line = new Pen(ink, Math.Max(1.3F, 1.8F * scale));
            e.Graphics.FillPath(brush, path);

            var textWidth = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink, TextFormatFlags.NoPrefix |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            var y = Height / 2F;
            var x = (Width - textWidth) / 2F - 15 * scale;
            using var inkBrush = new SolidBrush(ink);
            e.Graphics.FillEllipse(inkBrush, x - scale, y - scale, 2 * scale, 2 * scale);
            e.Graphics.DrawArc(line, x - 7 * scale, y - 6 * scale, 14 * scale, 12 * scale, 140, 80);
            e.Graphics.DrawArc(line, x - 7 * scale, y - 6 * scale, 14 * scale, 12 * scale, -40, 80);
            x = (Width + textWidth) / 2F + 11 * scale;
            e.Graphics.DrawLine(line, x, y, x + 11 * scale, y);
            e.Graphics.DrawLine(line, x + 7 * scale, y - 4 * scale, x + 11 * scale, y);
            e.Graphics.DrawLine(line, x + 7 * scale, y + 4 * scale, x + 11 * scale, y);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(5, 5, Width - 10, Height - 10));
        }
    }

    private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = Math.Max(1, Math.Min(2 * radius, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
