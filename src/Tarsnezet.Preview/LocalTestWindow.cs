using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class LocalTestWindow : Form
{
    private static readonly TimeSpan requestTimeout = TimeSpan.FromSeconds(40);
    private readonly string profile;
    private readonly string peer;
    private readonly string internetDataDirectory;
    private readonly LocalPairing pairing;
    private readonly Timer refresh = new() { Interval = 1500 };
    private readonly Label availability = new() { AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(480, 0) };
    private readonly Label ownCode = new() { AutoSize = true, Text = "Párosítókód még nincs." };
    private readonly TextBox enteredCode = new() { Width = 84, MaxLength = 6, AccessibleName = "A másik ablak párosítókódja" };
    private readonly Button generate = new() { AutoSize = true, Text = "Kód létrehozása" };
    private readonly Button pair = new() { AutoSize = true, Text = "Társítás" };
    private readonly Button connect = new() { AutoSize = true, Text = "Kapcsolat kezdeményezése" };
    private readonly Button forget = new() { AutoSize = true, Text = "Társítás törlése" };
    private readonly Button stopShare = new() { AutoSize = true, Text = "Megosztás leállítása", Visible = false };
    private readonly ToolStripMenuItem stopShareMenu = new("Megosztás leállítása");
    private readonly SharedPreview viewer;
    private readonly Icon onlineIcon = CreateStatusIcon(Color.FromArgb(38, 161, 85));
    private readonly Icon offlineIcon = CreateStatusIcon(Color.FromArgb(110, 117, 126));
    private readonly NotifyIcon tray = new();
    private LocalChannel? channel;
    private PreviewWindow? preview;
    private InternetTestWindow? internet;
    private LocalScreenShare? share;
    private bool online;
    private bool checking;
    private bool outgoing;
    private bool incoming;
    private bool exiting;

    public LocalTestWindow(string profile, string peer, string dataDirectory)
    {
        this.profile = profile;
        this.peer = peer;
        pairing = new LocalPairing(dataDirectory);
        internetDataDirectory = Path.Combine(Path.GetDirectoryName(dataDirectory)!, "InternetesProba", profile);
        viewer = new SharedPreview(request => LocalChannel.SendAsync(Address(peer), request, TimeSpan.FromSeconds(4)),
            message => { status.Text = message; UpdateControls(); });

        Text = $"Társnézet – Helyi próba ({profile})";
        ClientSize = new Size(520, 350);
        MinimumSize = new Size(505, 370);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, AutoScroll = true };
        AddRow(layout, new Label { AutoSize = true, Text = $"Ez a(z) {profile} próbaablak. A társa a(z) {peer} ablak." });
        AddRow(layout, availability);
        AddRow(layout, Row(Button("Másik próbaablak megnyitása", OpenPeer),
            Button("Helyi monitorpróba", ShowPreview), Button("Internetes próba", ShowInternetProbe)));
        AddRow(layout, Row(generate, ownCode));
        AddRow(layout, Row(new Label { AutoSize = true, Text = "A társ kódja" }, enteredCode, pair));
        AddRow(layout, Row(connect, forget, stopShare));
        AddRow(layout, status);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(viewer, 0, layout.RowCount++);
        Controls.Add(layout);

        generate.Click += (_, _) =>
        {
            pairing.IssueCode();
            status.Text = "Írd be ezt a kódot a másik próbaablakban.";
            UpdateControls();
        };
        pair.Click += async (_, _) => await SendPairingAsync();
        connect.Click += async (_, _) => await SendRequestAsync("VIEW");
        stopShare.Click += (_, _) => StopShare();
        stopShareMenu.Click += (_, _) => StopShare();
        forget.Click += async (_, _) =>
        {
            try
            {
                pairing.Forget();
                share = null;
                await viewer.StopAsync("A társítás megszűnt, a megtekintés leállt.");
                status.Text = "A helyi társítás törölve.";
                UpdateControls();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = "A helyi társítás nem törölhető.";
            }
        };
        enteredCode.TextChanged += (_, _) => UpdateControls();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Megnyitás", null, (_, _) => OpenWindow());
        menu.Items.Add(stopShareMenu);
        menu.Items.Add("Kilépés", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => OpenWindow();

        refresh.Tick += async (_, _) => await RefreshPeerAsync();
        Load += async (_, _) =>
        {
            tray.Visible = true;
            try
            {
                channel = new LocalChannel(Address(profile), ReceiveAsync);
                refresh.Start();
                await RefreshPeerAsync();
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                status.Text = "A helyi kapcsolatot nem sikerült elindítani.";
            }
        };
        FormClosing += (_, args) =>
        {
            if (!exiting && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                Hide();
            }
            else
            {
                exiting = true;
            }
        };
        FormClosed += (_, _) =>
        {
            refresh.Dispose();
            channel?.Dispose();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            onlineIcon.Dispose();
            offlineIcon.Dispose();
        };

        UpdateControls();
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        row.Controls.AddRange(controls);
        return row;
    }

    private static void AddRow(TableLayoutPanel layout, Control control)
    {
        var row = layout.RowCount++;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(control, 0, row);
    }

    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }

    private void OpenPeer()
    {
        try
        {
            using var process = Process.Start(Application.ExecutablePath, peer == "B" ? "--helyi-proba --teszt-tars" : "--helyi-proba");
        }
        catch (Win32Exception)
        {
            status.Text = "A másik próbaablakot nem sikerült megnyitni.";
        }
    }

    private void OpenWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ShowPreview()
    {
        if (preview is null || preview.IsDisposed)
            preview = new PreviewWindow();
        preview.Show(this);
        preview.Activate();
    }

    private void ShowInternetProbe()
    {
        if (internet is null || internet.IsDisposed)
            internet = new InternetTestWindow(internetDataDirectory);
        internet.Show(this);
        internet.Activate();
    }

    private async Task RefreshPeerAsync()
    {
        if (checking || exiting)
            return;
        checking = true;
        try
        {
            online = await LocalChannel.SendAsync(Address(peer), "PING", TimeSpan.FromSeconds(1)) == "PONG";
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            online = false;
        }
        finally
        {
            checking = false;
            if (!exiting)
            {
                if (share is not null && (!pairing.IsPaired || !online || share.Expired))
                    StopShare();
                if (viewer.Active && !pairing.IsPaired)
                    await viewer.StopAsync("A társítás megszűnt, a megtekintés leállt.");
                UpdateControls();
            }
        }
    }

    private async Task SendPairingAsync()
    {
        if (!IsValidCode(enteredCode.Text))
            return;
        await SendRequestAsync("PAIR " + enteredCode.Text);
    }

    private async Task SendRequestAsync(string request)
    {
        outgoing = true;
        status.Text = "A másik ablak jóváhagyására vár.";
        UpdateControls();
        try
        {
            var response = await LocalChannel.SendAsync(Address(peer), request, requestTimeout);
            if (request == "VIEW" && viewer.Start(response))
            {
                status.Text = "Élő kép a társ ablakából.";
                if (WindowState == FormWindowState.Normal)
                    ClientSize = new Size(Math.Max(ClientSize.Width, 960), Math.Max(ClientSize.Height, 680));
                return;
            }
            status.Text = response switch
            {
                "PAIRED" => "A helyi társítás sikerült.",
                "DENIED" => "A társ elutasította a kérést.",
                "EXPIRED" => "A jóváhagyási kérés lejárt.",
                "INVALID" => "A kód hibás, lejárt vagy már felhasználták.",
                "BUSY" => "A társ ablakában már folyamatban van egy kérés.",
                "UNPAIRED" => "A megtekintési kéréshez előbb társítani kell az ablakokat.",
                _ => "A helyi kérés nem teljesült.",
            };
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            status.Text = "A helyi kapcsolat megszakadt, vagy a kérés lejárt.";
        }
        finally
        {
            outgoing = false;
            if (!exiting)
                UpdateControls();
        }
    }

    private Task<string> ReceiveAsync(string request)
    {
        if (request == "PING")
            return Task.FromResult("PONG");

        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    reply.TrySetResult(exiting ? "ERROR" : HandleRequest(request));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    status.Text = "A helyi kérés feldolgozása nem sikerült.";
                    reply.TrySetResult("ERROR");
                }
            }));
        }
        catch (InvalidOperationException)
        {
            reply.TrySetResult("ERROR");
        }
        return reply.Task;
    }

    private string HandleRequest(string request)
    {
        if (request.StartsWith("FRAME ", StringComparison.Ordinal) || request.StartsWith("END ", StringComparison.Ordinal))
        {
            var parts = request.Split(' ');
            var active = share;
            if (parts.Length < 2 || active is null || parts[1] != active.Id || active.Expired || !pairing.IsPaired)
                return "ENDED";
            if (parts[0] == "END")
            {
                StopShare();
                return "ENDED";
            }
            return parts.Length == 4 ? active.GetFrame(parts[2], parts[3] == "1") : "ERROR";
        }
        return ApproveRequest(request);
    }

    private string ApproveRequest(string request)
    {
        if (incoming || outgoing || share is not null || viewer.Active)
            return "BUSY";

        var isPairing = request.StartsWith("PAIR ", StringComparison.Ordinal);
        if (isPairing)
        {
            if (pairing.IsPaired)
                return "PAIRED";
            if (!pairing.TryUseCode(request.Substring(5)))
                return "INVALID";
        }
        else if (request != "VIEW" || !pairing.IsPaired)
        {
            return "UNPAIRED";
        }

        var question = isPairing
            ? $"A(z) {peer} próbaablak társítást kér."
            : $"A(z) {peer} próbaablak szeretné megtekinteni a képernyődet.";
        incoming = true;
        UpdateControls();
        try
        {
            OpenWindow();
            var monitors = isPairing ? null : Screen.AllScreens.OrderBy(LocalScreenShare.MonitorNumber, StringComparer.Ordinal).ToArray();
            using var dialog = new ApprovalDialog(question, monitors);
            var result = dialog.ShowDialog(this);
            if (result != DialogResult.Yes)
            {
                status.Text = result == DialogResult.Abort ? "A beérkező kérés lejárt." : "A beérkező kérést elutasítottad.";
                return result == DialogResult.Abort ? "EXPIRED" : "DENIED";
            }
            if (isPairing)
            {
                pairing.MarkPaired();
                status.Text = "A helyi társítás sikerült.";
                return "PAIRED";
            }
            if (!pairing.IsPaired)
                return "UNPAIRED";

            share = new LocalScreenShare(dialog.ApprovedScreens);
            status.Text = "A monitor megosztása aktív a másik próbaablak felé.";
            return share.StartResponse;
        }
        finally
        {
            incoming = false;
            UpdateControls();
        }
    }

    private void StopShare()
    {
        share = null;
        status.Text = "A megosztás befejeződött.";
        UpdateControls();
    }

    private void UpdateControls()
    {
        var paired = pairing.IsPaired;
        var code = pairing.CurrentCode;
        var ready = !incoming && !outgoing;
        ownCode.Text = !paired && code is not null ? $"Kód: {code} · 3 percig érvényes" : "Párosítókód nincs.";
        generate.Enabled = ready && !paired;
        enteredCode.Enabled = ready && !paired;
        pair.Enabled = ready && !paired && online && IsValidCode(enteredCode.Text);
        connect.Enabled = ready && paired && online && share is null && !viewer.Active;
        forget.Enabled = ready && paired;
        availability.Text = paired
            ? $"Társítva: {peer} · " + (online ? "Elérhető" : "Nem elérhető")
            : online ? $"A(z) {peer} próbaablak fut. Társítás szükséges." : "A másik próbaablak nem fut.";
        availability.ForeColor = online && paired ? Color.FromArgb(15, 105, 43) : SystemColors.ControlText;
        stopShare.Visible = share is not null;
        stopShareMenu.Visible = share is not null;
        tray.Icon = online && paired ? onlineIcon : offlineIcon;
        tray.Text = $"Társnézet {profile} · " + (online && paired ? "A társ elérhető" : "Nincs elérhető társ");
    }

    private static bool IsValidCode(string input)
    {
        if (input.Length != 6)
            return false;
        foreach (var character in input)
        {
            if (character is < '0' or > '9')
                return false;
        }
        return true;
    }

    private static string Address(string profile) => "Tarsnezet.HelyiProba." + profile;

    private static bool IsConnectionError(Exception error) =>
        error is TimeoutException or IOException or ObjectDisposedException or UnauthorizedAccessException;

    internal static Icon CreateStatusIcon(Color color)
    {
        using var bitmap = new Bitmap(16, 16);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        using var brush = new SolidBrush(color);
        graphics.FillRectangle(brush, 0, 1, 16, 12);
        graphics.FillRectangle(brush, 5, 13, 6, 2);
        using var mark = new Pen(Color.White, 2);
        if (color.G > color.R + 40)
            graphics.DrawLines(mark, new[] { new Point(4, 7), new Point(7, 10), new Point(12, 4) });
        else
            graphics.DrawLine(mark, 4, 7, 12, 7);
        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
