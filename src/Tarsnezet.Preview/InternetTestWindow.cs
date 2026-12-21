using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Tarsnezet.Preview;

internal sealed partial class InternetTestWindow : Form
{
    private enum RelayPhase { Runtime = 1, Handshake, OpenMonitor, StartVideo, Serve, VideoStream }

    private const string WindowTitle = "Társnézet";
    private readonly TextBox address = new() { Width = 430, AccessibleName = "A jelzőszerver címe" };
    private readonly TextBox name = new() { Width = 200, MaxLength = 30, AccessibleName = "A gép megjelenített neve" };
    private readonly TextBox invite = new() { Width = 200, MaxLength = 128, UseSystemPasswordChar = true };
    private readonly Button register = new() { Text = "Csatlakozás a központhoz", AutoSize = true };
    private readonly Button issue = new() { Text = "Kód létrehozása", AutoSize = true };
    private readonly Label code = new() { AutoSize = true };
    private readonly TextBox input = new() { MaxLength = 6, Width = 75, AccessibleName = "A társ hatjegyű kódja" };
    private readonly Button pair = new() { Text = "Társítás", AutoSize = true };
    private readonly Button view = new ViewRequestButton { Text = "Megtekintés kérése", AutoSize = true };
    private readonly Button forget = new() { Text = "Társítás törlése", AutoSize = true };
    private readonly Button stopShare = new() { Text = "Megosztás leállítása", AutoSize = true, Visible = false };
    private readonly Button blockMouse = new() { Text = "Egérkezelés visszavonása", AutoSize = true, Visible = false };
    private readonly Label mouseStatus = new() { AutoSize = true, Visible = false };
    private readonly RemoteMouse remoteMouse = new();
    private readonly Timer mouseWatchdog = new() { Interval = 150 };
    private bool mouseApproval;
    private string? capturedMonitor;
    private string? previewTransport;
    private Size? previewFrameSize;
    private readonly Button copyDiagnostic = new() { Text = "Hibajelentés másolása", AutoSize = true, Enabled = false };
    private readonly Label connection = new() { AutoSize = true, Text = "Nincs kapcsolat a központtal." };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(450, 0) };
    private readonly Label peerFailure = new() { AutoSize = true, MaximumSize = new Size(450, 0), Visible = false };
    private readonly Timer refresh = new() { Interval = 2500 };
    private readonly string dataDirectory;
    private readonly SharedPreview picture;
    private readonly DiagnosticLog diagnostics;
    private readonly string? h264Runtime = FindVideoRuntime();
    private CancellationTokenSource? videoLifetime;
    private CancellationTokenSource? relayVideoStop;
    private Task relayVideoWorker = Task.CompletedTask;
    private bool videoStarted;
    private DateTime lastVideoPing;
    private int postedVideoFrame;
    private (string Token, long Until)? videoMouseLease;
    private (string Token, long Until)? previousVideoMouseLease;
    private DiagnosticsPanel? diagnosticsPanel;
    private InternetSignaling? client;
    private DirectShareChannel? media;
    private HttpsShareChannel? relay;
    private bool Sharing => media is not null || relay is not null;
    private LocalScreenShare? sharedMonitors;
    private bool connectingPicture;
    private bool busy;
    private bool closing;
    private bool departureComplete;
    private bool signalingFailed;
    private string? peer;
    private string? peerIdentity;
    private bool online;
    private DateTime codeExpires;
    private string? outgoing;
    private string? answered;
    private string? lastDiagnostic;
    private string? peerFailureRecord;
    private bool readingPeerFailure;
    private DateTime nextPeerFailureRead;
    private DateTimeOffset peerFailureSince;

    public InternetTestWindow(string dataDirectory)
    {
        this.dataDirectory = dataDirectory;
        diagnostics = new DiagnosticLog(dataDirectory);
        peerFailureSince = diagnostics.StartedAt;
        diagnostics.FailureQueued += () => _ = diagnostics.UploadAsync(client);
        picture = new SharedPreview(SendPictureRequestAsync, message => StopMedia(message, relay?.UserStopped == true), diagnostics,
            sendMouse: SendMouseRequestAsync, readLive: ReadLivePictureAsync, compactToolbar: true, localStopping: MarkUserStop);
        Text = WindowTitle;
        var appIcon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(InternetTestWindow).Assembly.Location);
        if (appIcon is not null)
        {
            Icon = appIcon;
            Disposed += (_, _) => appIcon.Dispose();
        }
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(1120, 700);
        MinimumSize = new Size(550, 400);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        name.Text = Environment.MachineName;
        BuildLayout();

        register.Click += async (_, _) => await RegisterAsync();
        issue.Click += async (_, _) => await CommandAsync("code");
        pair.Click += async (_, _) => await CommandAsync("pair", new Dictionary<string, object> { ["code"] = input.Text });
        view.Click += async (_, _) => await RequestViewAsync();
        forget.Click += async (_, _) => await CommandAsync("forget");
        stopShare.Click += (_, _) =>
        {
            diagnostics.Write(DiagnosticEvent.LocalStop);
            MarkUserStop();
            StopMedia("A megosztás leállt.", orderly: true);
        };
        blockMouse.Click += (_, _) => { remoteMouse.Revoke(); UpdateMouseControls(); };
        mouseWatchdog.Tick += (_, _) => remoteMouse.ReleaseExpired();
        copyDiagnostic.Click += (_, _) =>
        {
            var report = BuildDiagnosticReport();
            if (report.Length == 0)
                return;
            try { Clipboard.SetText(report); }
            catch (ExternalException) { status.Text = "A vágólap jelenleg foglalt. Próbáld újra."; }
        };
        Shown += async (_, _) =>
        {
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            if (!busy && client is null && !string.IsNullOrWhiteSpace(address.Text))
                await RegisterAsync();
        };
        input.TextChanged += (_, _) => UpdateControls();
        refresh.Tick += async (_, _) =>
        {
            await PollAsync();
            if (!closing)
            {
                _ = diagnostics.UploadAsync(client);
                _ = ReadPeerFailureAsync();
            }
        };
        FormClosing += async (_, args) =>
        {
            if (departureComplete || args.CloseReason != CloseReason.UserClosing || client is not { } current)
                return;
            args.Cancel = true;
            if (closing)
                return;
            closing = true;
            refresh.Stop();
            completeApproval?.Invoke(false);
            remoteMouse.Revoke();
            MarkUserStop();
            try { await current.NotifyDepartureAsync(); }
            finally
            {
                departureComplete = true;
                if (!IsDisposed)
                    BeginInvoke(new Action(Close));
            }
        };
        FormClosed += (_, _) =>
        {
            closing = true;
            completeApproval?.Invoke(false);
            diagnostics.Write(DiagnosticEvent.AppClosed);
            diagnostics.EndSession();
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            refresh.Dispose();
            remoteMouse.Revoke();
            mouseWatchdog.Dispose();
            StopVideo();
            media?.Dispose();
            relay?.Dispose();
            client?.Dispose();
            DisposeTray();
        };
        try
        {
            var lastAddress = Path.Combine(dataDirectory, "server.txt");
            if (File.Exists(lastAddress))
                address.Text = File.ReadAllText(lastAddress);
            var lastName = Path.Combine(dataDirectory, "name.txt");
            if (File.Exists(lastName))
                name.Text = File.ReadAllText(lastName);
            cursorSetting.Checked = !File.Exists(Path.Combine(dataDirectory, "hide-cursor"));
            picture.SetCursorVisible(cursorSetting.Checked);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "A korábbi szervercím nem olvasható.";
        }
        ShowCurrentPage();
        UpdateControls();
    }

    private async Task RegisterAsync()
    {
        if (closing || busy)
            return;
        if (client is not null)
        {
            var previous = client;
            busy = true;
            refresh.Stop();
            MarkUserStop();
            StopMedia("A kapcsolat lezárult.", orderly: true);
            await previous.NotifyDepartureAsync();
            if (closing)
                return;
            previous.Dispose();
            client = null;
            busy = false;
            diagnostics.ResetServer();
            signalingFailed = false;
            SetPeer(null, null);
            ClearPeerFailure();
            online = false;
            outgoing = null;
            answered = null;
            code.Text = "";
            UpdateControls();
            return;
        }
        if (!InternetSignaling.TryEndpoint(address.Text.Trim(), out var endpoint) || string.IsNullOrWhiteSpace(name.Text))
        {
            status.Text = "Adj meg szervercímet és gépnevet. Külső szerverhez HTTPS-cím szükséges.";
            return;
        }

        busy = true;
        UpdateControls();
        try
        {
            var key = InternetSignaling.LoadIdentity(endpoint, dataDirectory);
            client = new InternetSignaling(endpoint, key);
            var result = await client.SendAsync("register", new Dictionary<string, object>
            {
                ["name"] = name.Text.Trim(), ["invite"] = invite.Text.Trim(),
                ["displays"] = LocalDisplays(),
            });
            if (closing)
                return;
            if (!result.ok)
            {
                diagnostics.Write(DiagnosticEvent.SignalingError, 6);
                status.Text = Explain(result.error);
                client.Dispose();
                client = null;
                return;
            }
            File.WriteAllText(Path.Combine(dataDirectory, "server.txt"), endpoint.AbsoluteUri);
            File.WriteAllText(Path.Combine(dataDirectory, "name.txt"), name.Text.Trim());
            invite.Clear();
            diagnostics.Write(DiagnosticEvent.Connected);
            status.Text = "";
            page = Page.Main;
            ShowCurrentPage();
            await ApplySnapshotAsync(result);
            if (!closing)
                refresh.Start();
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            diagnostics.Write(DiagnosticEvent.SignalingError, DiagnosticLog.ErrorCode(error));
            client?.Dispose();
            client = null;
            ReportFailure(error, "A csatlakozás nem sikerült.");
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateControls();
        }
    }

    private async Task CommandAsync(string action, Dictionary<string, object>? arguments = null)
    {
        if (busy || client is null)
            return;
        busy = true;
        UpdateControls();
        try
        {
            var result = await client.SendAsync(action, arguments);
            if (closing)
                return;
            if (!result.ok)
            {
                status.Text = Explain(result.error);
                return;
            }
            if (result.code is not null)
            {
                code.Text = result.code;
                codeExpires = DateTime.UtcNow.AddMinutes(3);
                status.Text = "A kód három percig használható.";
            }
            else if (result.request is not null)
            {
                outgoing = result.request;
                status.Text = "A társ válaszára vár.";
            }
            else if (action == "forget")
            {
                StopMedia("A társítás megszűnt.");
                diagnostics.ResetServer();
                SetPeer(null, null);
                ClearPeerFailure();
                online = false;
                outgoing = null;
                status.Text = "A társítás megszűnt.";
            }
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            ReportFailure(error, "A központ nem válaszolt.");
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateControls();
        }
    }

    private async Task PollAsync()
    {
        if (busy || closing || client is null)
            return;
        busy = true;
        try
        {
            var result = await client.SendAsync("poll", new Dictionary<string, object> { ["displays"] = LocalDisplays() });
            if (closing)
                return;
            if (result.ok)
            {
                if (signalingFailed)
                {
                    diagnostics.Write(DiagnosticEvent.SignalingRecovered);
                    signalingFailed = false;
                }
                await ApplySnapshotAsync(result);
            }
            else
            {
                if (!signalingFailed)
                    diagnostics.Write(DiagnosticEvent.SignalingError, 6);
                signalingFailed = true;
                online = false;
                status.Text = Explain(result.error);
            }
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            online = false;
            if (!signalingFailed)
                diagnostics.Write(DiagnosticEvent.SignalingError, DiagnosticLog.ErrorCode(error));
            signalingFailed = true;
            ReportFailure(error, "Újrapróbálkozás.");
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateControls();
        }
    }

    private async Task ApplySnapshotAsync(SignalResponse snapshot)
    {
        if ((peerIdentity ?? peer) != (snapshot.peer_id ?? snapshot.peer))
        {
            if (peer is not null)
                diagnostics.ResetServer();
            ClearPeerFailure();
        }
        SetPeer(snapshot.peer, snapshot.peer_id);
        online = snapshot.online;
        peerDisplays = online ? snapshot.peer_displays ?? Array.Empty<MonitorSummary>() : Array.Empty<MonitorSummary>();
        if (Sharing && (peer is null || media?.Closed == true ||
            (media is not null && !connectingPicture && sharedMonitors is not null &&
             (videoLifetime is null ? sharedMonitors.Expired : DateTime.UtcNow - lastVideoPing > TimeSpan.FromSeconds(8) ||
              (capturedMonitor is not null &&
               sharedMonitors.ApprovedBounds(capturedMonitor)?.Size != new Size(GStreamerVideo.Width, GStreamerVideo.Height))))))
            StopMedia("A képátvitel lezárult.");
        if (peer is not null || DateTime.UtcNow >= codeExpires)
            code.Text = "";
        var requests = snapshot.requests ?? Array.Empty<SignalRequest>();
        var own = requests.LastOrDefault(item => !item.incoming && (item.id == outgoing || item.status == "pending"));
        if (own is not null)
        {
            outgoing = own.status == "pending" ? own.id : null;
            if (own.status == "accepted" && own.kind == "pair")
                diagnostics.ResetServer();
            status.Text = own.status switch
            {
                "pending" => "A társ válaszára vár.",
                "accepted" when own.kind == "pair" => "A társítás sikerült.",
                "accepted" => "A társ jóváhagyta a megtekintést.",
                "denied" => "A társ elutasította a kérést.",
                _ => "A kérés lejárt.",
            };
            if (own.status == "accepted" && own.kind == "view" && (own.media || own.relay))
                _ = own.relay ? ConnectRelayAsync(own.id, null, own.sharp, own.retry, own.mouse, own.fast_mouse,
                        own.live_view, own.h264_https, own.h264_monitors)
                    : ConnectMediaAsync(own.id, null, own.h264);
        }
        else
        {
            outgoing = null;
        }

        var incoming = requests.FirstOrDefault(item => item.incoming && item.status == "pending");
        if (incoming is null || incoming.id == answered || client is null || completeApproval is not null || Sharing)
            return;
        if (incoming.kind == "pair")
            code.Text = "";
        else if (incoming.kind == "view" && !Sharing)
            BeginViewDiagnostics();
        var screens = incoming.kind == "view" ? Screen.AllScreens.OrderBy(LocalScreenShare.MonitorNumber).ToArray() : null;
        var multiVideo = incoming.h264_monitors_offered && incoming.h264_https_offered;
        var fullHd = screens?.Where(screen => multiVideo ? GStreamerVideo.SupportsSize(screen.Bounds.Size)
            : screen.Bounds.Size == GStreamerVideo.FullHd).ToArray();
        var useVideo = (incoming.h264_offered || incoming.h264_https_offered) && h264Runtime is not null && fullHd is { Length: > 0 };
        var decision = await RequestApprovalAsync(incoming.kind == "pair"
            ? $"{incoming.name} társítást kér."
            : useVideo && !multiVideo ? $"{PeerDisplayName ?? incoming.name} Full HD H.264-videót kér. Válassz egy monitort."
                : $"{PeerDisplayName ?? incoming.name} megtekintési kérést küldött. Válaszd ki ennek a gépnek a megosztandó monitorait.",
            useVideo ? fullHd : screens, singleMonitor: useVideo && !multiVideo);
        if (closing)
            return;
        var approved = decision.Accepted && screens is not null ? decision.Screens : null;
        var result = await client.SendAsync("decide", new Dictionary<string, object>
        {
            ["request"] = incoming.id, ["allow"] = decision.Accepted, ["media"] = approved is not null,
            ["relay"] = true, ["sharp"] = true, ["retry"] = true, ["mouse"] = true, ["fast_mouse"] = true,
            ["h264"] = useVideo, ["h264_https"] = useVideo && incoming.h264_https_offered,
            ["h264_monitors"] = useVideo && multiVideo,
        });
        answered = incoming.id;
        if (result.ok && decision.Accepted && incoming.kind == "pair")
            diagnostics.ResetServer();
        status.Text = result.ok ? decision.Accepted ? "A kérést elfogadtad." : "A kérést elutasítottad." : Explain(result.error);
        if (result.ok && approved is not null)
            _ = result.relay ? ConnectRelayAsync(incoming.id, approved, result.sharp, result.retry, result.mouse,
                    result.fast_mouse, result.live_view, result.h264_https, result.h264_monitors)
                : ConnectMediaAsync(incoming.id, approved, result.h264);
    }

    private async Task RequestViewAsync()
    {
        BeginViewDiagnostics();
        if (h264Runtime is not null)
        {
            try
            {
                GStreamerPipeline.Initialize(h264Runtime);
            }
            catch (Exception error) when (IsVideoStartupError(error))
            {
                diagnostics.StartSession(viewer: true, relay: true);
                ReportRelayFailure(RelayPhase.Runtime, error);
                return;
            }
        }
        await CommandAsync("view", new Dictionary<string, object>
        {
            ["relay"] = true, ["sharp"] = true, ["retry"] = true, ["mouse"] = true, ["fast_mouse"] = true,
            ["h264"] = h264Runtime is not null, ["h264_https"] = h264Runtime is not null,
            ["h264_monitors"] = h264Runtime is not null,
        });
    }

    private static bool IsVideoStartupError(Exception error) =>
        error is IOException or ExternalException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private async Task ConnectRelayAsync(string request, Screen[]? approved, bool allowSharp,
        bool allowRetry, bool offerMouse, bool fastMouse, bool liveView, bool useVideo, bool multiVideo)
    {
        if (client is null || Sharing || closing)
            return;
        var link = new HttpsShareChannel(client, request) { RetryEnabled = allowRetry, VideoMode = useVideo };
        diagnostics.StartSession(approved is null, relay: true);
        link.RecoveryChanged += cause =>
        {
            diagnostics.Write(cause.HasValue ? DiagnosticEvent.SignalingError : DiagnosticEvent.SignalingRecovered,
                cause.GetValueOrDefault());
            if (approved is null)
                picture.ShowRetry(cause.HasValue);
            else
                status.Text = cause.HasValue ? "Képátvitel újrapróbálása…" : "A jóváhagyott monitorok megosztása aktív.";
        };
        relay = link;
        if (approved is not null)
            sharedMonitors = new LocalScreenShare(approved);
        status.Text = "Közvetített képátvitel létrehozása…";
        UpdateControls();
        var phase = RelayPhase.Runtime;
        try
        {
            if (useVideo)
                PrepareVideo();
            phase = RelayPhase.Handshake;
            await link.OpenAsync();
            if (relay != link || closing)
                return;
            if (approved is null)
            {
                phase = RelayPhase.OpenMonitor;
                var opening = await link.SendAsync("OPEN");
                if (relay != link || closing)
                    return;
                if (multiVideo || !useVideo)
                    opening = PreferStartingMonitor(opening);
                StartPicture(opening, 1000, multiVideo ? "H.264 · HTTPS" : useVideo ? "H.264 · Full HD · HTTPS" : "közvetített kapcsolat",
                    allowSharp, offerMouse, fastMouse, liveView, videoStream: useVideo, useVideoHeartbeat: false,
                    switchMonitor: multiVideo ? (session, monitor) => SelectRelayMonitorAsync(link, session, monitor) : null);
                if (useVideo)
                {
                    phase = RelayPhase.StartVideo;
                    var parts = opening.Split(' ');
                    if (!await SelectRelayMonitorAsync(link, parts[1], multiVideo ? parts[2] : null))
                        throw new IOException("A megosztó nem indította el a Full HD videót.");
                    if (relay != link || closing)
                        return;
                    picture.SetMonitorSwitching(false);
                }
                diagnostics.Write(DiagnosticEvent.SessionReady);
                status.Text = useVideo ? "Full HD H.264-videó · HTTPS" : "Élő kép · közvetített kapcsolat";
            }
            else
            {
                phase = RelayPhase.Serve;
                status.Text = "A jóváhagyott monitorok megosztása aktív.";
                diagnostics.Write(DiagnosticEvent.SessionReady);
                if (fastMouse)
                {
                    mouseWatchdog.Start();
                    _ = ServeMouseAsync(link);
                }
                await link.ServeAsync(command => useVideo ? HandleHttpsVideoCommandAsync(link, command, multiVideo)
                    : Task.FromResult(CapturePicture(command, allowSharp, offerMouse && !fastMouse)));
            }
        }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException or FormatException or ExternalException
            or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (!closing && relay == link)
                ReportRelayFailure(phase, error);
        }
    }

    private void ReportRelayFailure(RelayPhase phase, Exception error)
    {
        if (error is RelayStoppedByPeerException)
        {
            StopMedia(sharedMonitors is null ? "A társ leállította a képernyőmegosztást."
                : "A társ befejezte a megtekintést.", orderly: true);
            return;
        }
        var step = RelayPhaseName(phase);
        var reason = error switch
        {
            DllNotFoundException => "Egy szükséges DLL vagy annak függősége hiányzik.",
            EntryPointNotFoundException => "A betöltött DLL nem tartalmazza a szükséges függvényt.",
            BadImageFormatException => "A betöltött DLL verziója vagy architektúrája nem megfelelő.",
            CryptographicException => "A munkamenet titkosítása hibát jelzett.",
            SignalingFailure or TimeoutException or VideoRuntimeFailure or DirectoryNotFoundException => error.Message,
            IOException when phase is RelayPhase.StartVideo or RelayPhase.VideoStream => error.Message,
            _ => $"{error.GetType().Name} (0x{error.HResult:X8})",
        };
        var detail = $"{step} · {reason}";
        diagnostics.SessionFailure(detail, error, (int)phase);
        StopMedia(detail);
        RememberDiagnostic(detail);
    }

    private static string RelayPhaseName(RelayPhase phase) => phase switch
    {
        RelayPhase.Runtime => "H.264 futtatókörnyezet betöltése",
        RelayPhase.Handshake => "Titkosított kapcsolat létrehozása",
        RelayPhase.OpenMonitor => "Megosztott monitor megnyitása",
        RelayPhase.StartVideo => "H.264-videó indítása",
        RelayPhase.Serve => "Közvetített megosztás",
        RelayPhase.VideoStream => "H.264 képátvitel",
        _ => "Képátvitel",
    };

    private void ClearPeerFailure()
    {
        peerFailure.Visible = false;
        peerFailure.Text = "";
        peerFailureRecord = null;
        UpdateDiagnosticButton();
        nextPeerFailureRead = DateTime.MinValue;
    }

    private void BeginViewDiagnostics()
    {
        peerFailureSince = DateTimeOffset.UtcNow;
        lastDiagnostic = null;
        ClearPeerFailure();
    }

    private void ClearDiagnosticsView()
    {
        BeginViewDiagnostics();
        diagnostics.ClearView(peerFailureSince);
    }

    private async Task ReadPeerFailureAsync()
    {
        var expectedPeer = peer;
        var server = client;
        if (server is null || expectedPeer is null || readingPeerFailure || DateTime.UtcNow < nextPeerFailureRead)
            return;
        readingPeerFailure = true;
        try
        {
            var result = await server.SendAsync("diagnostics_read");
            if (closing || client != server || peer != expectedPeer)
                return;
            if (!result.ok)
            {
                nextPeerFailureRead = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            var line = (result.peer_diagnostic_log ?? Array.Empty<string>())
                .Where(entry => entry.Contains(" SessionError ") &&
                    DiagnosticLog.TryReadTimestamp(entry, out var timestamp) && timestamp >= peerFailureSince)
                .OrderByDescending(entry => entry, StringComparer.Ordinal)
                .FirstOrDefault();
            if (line is null)
            {
                ClearPeerFailure();
                return;
            }
            var fields = line.Split(' ');
            if (fields.Length != 6 || !DiagnosticLog.TryReadTimestamp(line, out var when) ||
                !int.TryParse(fields[3], out var error) || !int.TryParse(fields[4], out var phase))
                return;
            var reason = error switch
            {
                1 => "időtúllépés vagy megszakítás",
                2 => "hálózati hiba",
                3 => "formátumhiba",
                4 => "képrögzítési vagy Windows-hiba",
                5 => "titkosítási hiba",
                7 => "lezárt vagy lejárt munkamenet",
                8 => "DLL-betöltési hiba",
                9 => "A Microsoft Visual C++ x64 futtatókörnyezet hiányzik vagy hibás",
                10 => "A Windows Media Foundation hiányzik vagy hibás",
                11 => "a védett kapcsolat kulcsát a jelzőszerver elutasította",
                >= 100 and <= 599 => $"HTTP {error}",
                _ => $"hibakód {error}",
            };
            peerFailure.Text = $"A társ legutóbbi képátviteli hibája ({when.ToLocalTime():MM.dd. HH:mm:ss})\r\n" +
                $"{RelayPhaseName((RelayPhase)phase)} · {reason}";
            peerFailureRecord = line;
            peerFailure.Visible = true;
            UpdateDiagnosticButton();
        }
        catch (Exception error) when (IsConnectionError(error) || error is ObjectDisposedException)
        {
            if (client == server && peer == expectedPeer)
                nextPeerFailureRead = DateTime.UtcNow.AddSeconds(5);
        }
        finally
        {
            readingPeerFailure = false;
        }
    }

    private async Task ConnectMediaAsync(string request, Screen[]? approved, bool useVideo)
    {
        var server = client;
        if (server is null || Sharing || closing)
            return;
        DirectShareChannel? link = null;
        diagnostics.StartSession(approved is null, relay: false);
        var stage = "WebRTC indítása";
        var role = approved is null ? "néző" : "megosztó";
        try
        {
            BlockingCollection<byte[]>? encoded = null;
            if (useVideo)
            {
                PrepareVideo();
                if (approved is null)
                    encoded = new BlockingCollection<byte[]>(12);
            }
            Action<byte[]>? receive = null;
            if (encoded is { } queue)
                receive = frame => { if (frame.Length <= 2 * 1024 * 1024) queue.TryAdd(frame); };
            link = new DirectShareChannel(approved is null ? null : command => HandlePictureRequestAsync(link!, command),
                useVideo, receive, server.LocalEndpoint);
            media = link;
            connectingPicture = true;
            if (approved is not null)
                sharedMonitors = new LocalScreenShare(approved);
            status.Text = "Közvetlen képátvitel létrehozása…";
            UpdateControls();

            if (approved is null)
            {
                stage = "WebRTC-ajánlat küldése";
                await PublishMediaDescriptionAsync(server, "media_offer", request, await link.CreateOfferAsync());
                stage = "válasz fogadása";
                link.SetAnswer(await WaitForDescriptionAsync(server, link, request, true));
            }
            else
            {
                stage = "WebRTC-ajánlat fogadása";
                var offer = await WaitForDescriptionAsync(server, link, request, false);
                stage = "válasz küldése";
                await PublishMediaDescriptionAsync(server, "media_answer", request, await link.CreateAnswerAsync(offer));
            }

            stage = "közvetlen adatcsatorna megnyitása";
            await link.WaitReadyAsync();
            if (media != link || closing)
                return;
            lastVideoPing = DateTime.UtcNow;
            if (approved is null)
            {
                stage = "jóváhagyott monitorok fogadása";
                var opening = await link.SendAsync("OPEN");
                if (media != link || closing)
                    return;
                StartPicture(opening, 180, useVideo ? "H.264 · Full HD" : "közvetlen kapcsolat",
                    offerMouse: useVideo, fastMouse: useVideo, videoStream: useVideo);
                if (encoded is not null)
                {
                    var token = videoLifetime!.Token;
                    _ = WatchVideoAsync(link, () => Task.Run(() => GStreamerVideo.Receive(encoded, pixels => PostVideoFrame(link, pixels), token)));
                    if (await link.SendAsync("VIDEO " + opening.Split(' ')[1]) != "VIDEO_OK")
                        throw new IOException("A megosztó nem indította el a Full HD videót.");
                }
            }
            diagnostics.Write(DiagnosticEvent.SessionReady);
            status.Text = useVideo ? "Full HD H.264 videókapcsolat." :
                approved is null ? "Élő kép · közvetlen kapcsolat" : "A jóváhagyott monitorok megosztása aktív.";
        }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException or ApplicationException or
            System.Net.Sockets.SocketException or DllNotFoundException or EntryPointNotFoundException)
        {
            if (!closing && media == link)
            {
                diagnostics.Write(DiagnosticEvent.SessionError, DiagnosticLog.ErrorCode(error));
                var message = error switch
                {
                    SignalingFailure or DirectShareFailure => error.Message,
                    System.Net.Sockets.SocketException socket => $"A WebRTC hálózati hibát jelzett ({socket.SocketErrorCode}).",
                    TimeoutException => "A közvetlen képátvitel kifutott az időből. Ehhez a hálózati pároshoz közvetítő szükséges.",
                    _ => useVideo ? $"A H.264-videó nem indult el. {error.Message}" : "A közvetlen képátvitel nem indult el.",
                };
                var diagnostic = $"Közvetlen képátvitel · {role} · {stage}\r\n{message}\r\n{link?.DiagnosticState ?? "A WebRTC nem indult el."}";
                StopMedia(message);
                RememberDiagnostic(diagnostic);
            }
        }
        finally
        {
            if (!closing && media == link)
            {
                connectingPicture = false;
                UpdateControls();
            }
        }
    }

    private static async Task PublishMediaDescriptionAsync(InternetSignaling server, string action, string request, string description)
    {
        var result = await server.SendAsync(action, new Dictionary<string, object> { ["request"] = request, ["sdp"] = description });
        if (!result.ok)
            throw new SignalingFailure(action, result.error == "action" ? "a szerverfrissítés hiányzik" : "a szerver elutasította a képátvitelt");
    }

    private static async Task<string> WaitForDescriptionAsync(InternetSignaling server, DirectShareChannel link, string request, bool answer)
    {
        var deadline = DateTime.UtcNow.AddSeconds(35);
        while (!link.Closed && DateTime.UtcNow < deadline)
        {
            var result = await server.SendAsync("media_poll", new Dictionary<string, object> { ["request"] = request });
            if (!result.ok)
                throw new SignalingFailure("media_poll", result.error == "action" ? "a szerverfrissítés hiányzik" : "a képátviteli kérés érvénytelen vagy lejárt");
            var description = answer ? result.answer : result.offer;
            if (!string.IsNullOrEmpty(description))
                return description!;
            await Task.Delay(800);
        }
        throw new TimeoutException();
    }

    private Task<string> SendPictureRequestAsync(string request) =>
        relay?.SendAsync(request) ?? media?.SendAsync(request) ?? Task.FromResult("ENDED");

    private Task<string> SendMouseRequestAsync(string request) =>
        relay?.SendInteractiveMouseAsync(request) ?? media?.SendAsync(request) ?? Task.FromResult("ENDED");

    private Task<string> ReadLivePictureAsync(string request) =>
        relay?.ReadLiveAsync(request) ?? Task.FromResult("ENDED");

    private async Task ServeMouseAsync(HttpsShareChannel link)
    {
        try { await link.ServeMouseAsync(command => videoLifetime is not null && !videoStarted ? "MOUSE DENIED"
                : CapturePicture(command, offerMouse: true), () => remoteMouse.Granted); }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException or FormatException or ExternalException)
        {
            if (!closing && relay == link)
            {
                if (error is RelayStoppedByPeerException)
                {
                    ReportRelayFailure(RelayPhase.Serve, error);
                    return;
                }
                remoteMouse.Revoke();
                UpdateMouseControls();
                status.Text = "Az egérkapcsolat megszakadt.";
            }
        }
    }

    private void StartPicture(string opening, int interval, string transport, bool allowSharp = false,
        bool offerMouse = false, bool fastMouse = false, bool liveView = false, bool videoStream = false,
        bool useVideoHeartbeat = true, Func<string, string, Task<bool>>? switchMonitor = null)
    {
        if (!picture.Start(opening, interval, allowSharp, offerMouse, fastMouse, liveView, videoStream, useVideoHeartbeat, switchMonitor))
            throw new IOException("A megosztás nem indult el.");
        if (picture.Active)
        {
            previewTransport = transport;
            ShowCurrentPage();
            UpdateWindowTitle();
        }
    }

    private string CapturePicture(string request, bool allowSharp = false, bool offerMouse = false)
    {
        var share = sharedMonitors;
        if (closing || share is null)
            return "ENDED";
        if (request == "OPEN")
            return share.StartResponse;
        var parts = request.Split(' ');
        if (offerMouse && parts.Length >= 3 && parts[0] == "MOUSE" && parts[1] == share.Id)
        {
            var wasPending = remoteMouse.Pending;
            var result = remoteMouse.Command(parts, capturedMonitor, capturedMonitor is null ? null : share.ApprovedBounds(capturedMonitor));
            if (remoteMouse.Pending && !wasPending)
                BeginInvoke(new Action(AskMousePermission));
            UpdateMouseControls();
            return result;
        }
        var sharp = allowSharp && parts.Length == 5 && parts[4] == "SHARP";
        var interactive = parts[0] == "LIVE";
        if ((parts.Length != 4 && !sharp) || (!interactive && parts[0] != "FRAME") || parts[1] != share.Id)
            return "ENDED";
        if (interactive && !remoteMouse.Granted)
            return "LIVE_WAIT";
        var frame = share.GetFrame(parts[2], parts[3] == "1", compact: true, sharp: sharp, interactive: interactive);
        if (interactive && frame == "ERROR")
            return "LIVE_WAIT";
        if (frame.StartsWith("IMAGE ", StringComparison.Ordinal))
        {
            if (capturedMonitor != parts[2])
                remoteMouse.Release();
            capturedMonitor = parts[2];
            diagnostics.Frame(0, 0);
        }
        else
        {
            remoteMouse.Release();
            capturedMonitor = null;
        }
        return frame;
    }

    private Task<string> HandlePictureRequestAsync(DirectShareChannel link, string request)
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (media != link)
                    {
                        result.TrySetResult("ENDED");
                        return;
                    }
                    var parts = request.Split(' ');
                    var reply = videoLifetime is null ? CapturePicture(request) : HandleVideoCommand(link, request, parts);
                    if (parts.Length == 2 && parts[0] == "END" && parts[1] == sharedMonitors?.Id)
                        StopMedia("A társ leállította a megtekintést.");
                    result.TrySetResult(reply);
                }
                catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
                {
                    diagnostics.Write(DiagnosticEvent.SessionError, 4);
                    StopMedia("A megosztott monitor képe jelenleg nem érhető el.");
                    result.TrySetResult("ENDED");
                }
            }));
        }
        catch (InvalidOperationException)
        {
            result.TrySetResult("ENDED");
        }
        return result.Task;
    }

    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs args)
    {
        if (args.Reason != Microsoft.Win32.SessionSwitchReason.SessionLock || closing || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (Sharing)
                {
                    diagnostics.Write(DiagnosticEvent.WindowsLocked);
                    StopMedia("A Windows zárolása leállította a megosztást.");
                }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void MarkUserStop()
    {
        if (relay is not null)
            relay.UserStopped = true;
    }

    private void StopMedia(string message, bool orderly = false)
    {
        if (orderly)
            BeginViewDiagnostics();
        else if (Sharing)
            RememberDiagnostic(message);
        diagnostics.EndSession();
        var link = media;
        var relayLink = relay;
        media = null;
        relay = null;
        StopVideo();
        sharedMonitors = null;
        capturedMonitor = null;
        remoteMouse.Revoke();
        mouseWatchdog.Stop();
        UpdateMouseControls();
        connectingPicture = false;
        previewTransport = null;
        previewFrameSize = null;
        picture.Reset();
        link?.Dispose();
        relayLink?.Dispose();
        status.Text = message;
        if (!closing)
        {
            ShowCurrentPage();
            UpdateWindowTitle();
            UpdateControls();
        }
    }

    private static string? FindVideoRuntime()
    {
        var path = Environment.GetEnvironmentVariable("TARSNEZET_GSTREAMER");
        var portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gstreamer");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, "bin", "gstreamer-1.0-0.dll")))
            return path;
        return File.Exists(Path.Combine(portable, "bin", "gstreamer-1.0-0.dll")) ? portable : null;
    }

    private void PrepareVideo()
    {
        if (h264Runtime is null)
            throw new IOException("A GStreamer futtatókörnyezet nem érhető el.");
        GStreamerPipeline.Initialize(h264Runtime);
        videoLifetime = new CancellationTokenSource();
    }

    private async Task<string> HandleHttpsVideoCommandAsync(HttpsShareChannel link, string command, bool multiple)
    {
        var share = sharedMonitors;
        if (share is null)
            return "ENDED";
        if (command == "OPEN")
            return share.StartResponse;
        var parts = command.Split(' ');
        if (parts.Length != (multiple ? 3 : 2) || parts[0] != "VIDEO" || parts[1] != share.Id)
            return "ENDED";
        var monitor = multiple ? parts[2] : share.StartResponse.Split(' ')[2];
        var bounds = share.ApprovedBounds(monitor);
        if (bounds is null || !GStreamerVideo.SupportsSize(bounds.Value.Size))
            return "VIDEO_UNAVAILABLE";
        var handle = GStreamerVideo.MonitorHandle(bounds.Value);
        videoStarted = false;
        capturedMonitor = null;
        remoteMouse.Release();
        await StopRelayStreamAsync();
        if (relay != link || videoLifetime is null)
            return "ENDED";
        var after = link.SentVideoSequence;
        var size = bounds.Value.Size;
        capturedMonitor = monitor;
        videoStarted = true;
        StartRelayStream(link, (_, token) => HttpsH264Video.SendAsync(link, handle, size, token));
        return multiple ? FormattableString.Invariant($"VIDEO_OK {size.Width} {size.Height} {after}") : "VIDEO_OK";
    }

    private async Task<bool> SelectRelayMonitorAsync(HttpsShareChannel link, string session, string? monitor)
    {
        try
        {
            await StopRelayStreamAsync();
            if (relay != link || videoLifetime is null)
                return false;
            var response = await link.SendAsync(monitor is null ? $"VIDEO {session}" : $"VIDEO {session} {monitor}");
            if (relay != link || videoLifetime is null || response == "VIDEO_UNAVAILABLE")
                return false;
            var size = GStreamerVideo.FullHd;
            var after = 0;
            if (monitor is not null)
            {
                var parts = response.Split(' ');
                if (parts.Length != 4 || parts[0] != "VIDEO_OK" || !int.TryParse(parts[1], out var width) ||
                    !int.TryParse(parts[2], out var height) || !int.TryParse(parts[3], out after) || after < 0)
                    throw new IOException("A megosztó nem küldött érvényes monitoradatot.");
                size = new Size(width, height);
                if (!GStreamerVideo.SupportsSize(size))
                    throw new IOException("A megosztott monitor felbontása nem használható.");
            }
            else if (response != "VIDEO_OK")
                return false;
            StartRelayStream(link, (source, token) => HttpsH264Video.ReceiveAsync(link, after, size,
                pixels => PostVideoFrame(link, pixels, size, source), token));
            previewTransport = size == GStreamerVideo.FullHd ? "H.264 · Full HD · HTTPS"
                : $"H.264 · {size.Width} × {size.Height} · HTTPS";
            UpdateWindowTitle();
            return true;
        }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException)
        {
            if (relay == link && !closing)
                ReportRelayFailure(RelayPhase.StartVideo, error);
            return false;
        }
    }

    private void StartRelayStream(HttpsShareChannel link, Func<CancellationTokenSource, CancellationToken, Task> stream)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(videoLifetime!.Token);
        relayVideoStop = source;
        relayVideoWorker = RunRelayStreamAsync(link, source, stream);
    }

    private async Task RunRelayStreamAsync(HttpsShareChannel link, CancellationTokenSource source,
        Func<CancellationTokenSource, CancellationToken, Task> stream)
    {
        try { await stream(source, source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error) when (IsVideoStartupError(error) || error is CryptographicException or OperationCanceledException)
        {
            if (CurrentVideo(link) && relayVideoStop == source)
                ReportRelayFailure(RelayPhase.VideoStream, error);
        }
    }

    private async Task StopRelayStreamAsync()
    {
        var source = relayVideoStop;
        if (source is null)
            return;
        var worker = relayVideoWorker;
        relayVideoStop = null;
        relayVideoWorker = Task.CompletedTask;
        source.Cancel();
        try { await worker; }
        finally { source.Dispose(); }
    }

    private string HandleVideoCommand(DirectShareChannel link, string command, string[] parts)
    {
        var share = sharedMonitors;
        if (share is null)
            return "ENDED";
        if (command == "OPEN")
            return share.StartResponse;
        if (videoStarted && parts.Length >= 3 && parts[0] == "MOUSE" && parts[1] == share.Id)
        {
            if (parts.Length >= 7)
            {
                var now = Stopwatch.GetTimestamp();
                if (parts.Length != 8 || !(MatchesVideoMouseLease(videoMouseLease, parts[7], now) ||
                    MatchesVideoMouseLease(previousVideoMouseLease, parts[7], now)))
                    return "MOUSE STALE";
                command = string.Join(" ", parts, 0, 7);
            }
            return CapturePicture(command, offerMouse: true);
        }
        if (parts.Length != 2 || parts[1] != share.Id)
            return "ENDED";
        if (parts[0] == "VIDEO_PING" && videoStarted)
        {
            lastVideoPing = DateTime.UtcNow;
            return "VIDEO_OK " + RenewVideoMouseLease();
        }
        if (parts[0] != "VIDEO")
            return "ENDED";
        StartVideoSender(share, link, (handle, token) => Task.Run(() => GStreamerVideo.Send(handle, link.SendVideo, token)));
        return "VIDEO_OK";
    }

    private void StartVideoSender(LocalScreenShare share, object link, Func<IntPtr, CancellationToken, Task> stream)
    {
        if (videoStarted)
            return;
        var monitor = share.StartResponse.Split(' ')[2];
        var bounds = share.ApprovedBounds(monitor) ?? throw new IOException("A jóváhagyott monitor már nem érhető el.");
        var handle = GStreamerVideo.MonitorHandle(bounds);
        var token = videoLifetime!.Token;
        capturedMonitor = monitor;
        videoStarted = true;
        lastVideoPing = DateTime.UtcNow;
        mouseWatchdog.Start();
        _ = WatchVideoAsync(link, () => stream(handle, token));
    }

    private string RenewVideoMouseLease()
    {
        var now = Stopwatch.GetTimestamp();
        if (videoMouseLease is { } current && current.Until - now > Stopwatch.Frequency * 2)
            return current.Token;
        previousVideoMouseLease = videoMouseLease;
        var token = Guid.NewGuid().ToString("N");
        videoMouseLease = (token, now + Stopwatch.Frequency * 4);
        return token;
    }

    private static bool MatchesVideoMouseLease((string Token, long Until)? lease, string token, long now) =>
        lease is { } value && value.Token == token && value.Until > now;

    private async Task WatchVideoAsync(object link, Func<Task> run)
    {
        try { await run(); }
        catch (OperationCanceledException) when (!CurrentVideo(link)) { }
        catch (Exception error) when (error is IOException or ExternalException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or CryptographicException or OperationCanceledException)
        {
            if (CurrentVideo(link) && link is HttpsShareChannel)
                ReportRelayFailure(RelayPhase.VideoStream, error);
            else if (CurrentVideo(link))
                StopMedia($"A H.264-videó megszakadt. {error.Message}");
        }
    }

    private bool CurrentVideo(object link) => !closing && (ReferenceEquals(media, link) || ReferenceEquals(relay, link));

    private void PostVideoFrame(object link, byte[] pixels) => PostVideoFrame(link, pixels, GStreamerVideo.FullHd);

    private void PostVideoFrame(object link, byte[] pixels, Size size, CancellationTokenSource? source = null)
    {
        if (!CurrentVideo(link) || (source is not null && relayVideoStop != source) ||
            Interlocked.CompareExchange(ref postedVideoFrame, 1, 0) != 0)
            return;
        Bitmap? frame = null;
        try
        {
            frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            var mapped = frame.LockBits(new Rectangle(Point.Empty, frame.Size), ImageLockMode.WriteOnly, frame.PixelFormat);
            try { Marshal.Copy(pixels, 0, mapped.Scan0, size.Width * size.Height * 4); }
            finally { frame.UnlockBits(mapped); }
            var delivery = frame;
            BeginInvoke(new Action(() =>
            {
                if (CurrentVideo(link) && (source is null || relayVideoStop == source))
                {
                    picture.PresentVideo(delivery);
                    if (previewFrameSize != size)
                    {
                        previewFrameSize = size;
                        UpdateHomeIndicators();
                    }
                }
                else
                    delivery.Dispose();
                Interlocked.Exchange(ref postedVideoFrame, 0);
            }));
        }
        catch (InvalidOperationException)
        {
            frame?.Dispose();
            Interlocked.Exchange(ref postedVideoFrame, 0);
        }
    }

    private void StopVideo()
    {
        _ = StopRelayStreamAsync();
        var video = videoLifetime;
        videoLifetime = null;
        videoStarted = false;
        videoMouseLease = previousVideoMouseLease = null;
        video?.Cancel();
        video?.Dispose();
    }

    private void UpdateMouseControls()
    {
        if (!remoteMouse.Pending && mouseApproval)
            completeApproval?.Invoke(false);
        blockMouse.Visible = remoteMouse.Granted;
        mouseStatus.Visible = remoteMouse.Pending || remoteMouse.Granted;
        mouseStatus.Text = remoteMouse.Granted ? "A társ egérkezelése aktív." : $"{PeerDisplayName} egérkezelést kér.";
    }

    private async void AskMousePermission()
    {
        if (closing || !remoteMouse.Pending || mouseApproval || completeApproval is not null)
            return;
        mouseApproval = true;
        var answer = await RequestApprovalAsync($"{PeerDisplayName} egérkezelést kér a megosztott monitoron.");
        mouseApproval = false;
        remoteMouse.Decide(answer.Accepted);
        if (!closing)
            UpdateMouseControls();
    }

    private void ShowDiagnostics()
    {
        if (diagnosticsPanel is null)
        {
            diagnosticsPanel = new DiagnosticsPanel(diagnostics, () => client, ClearDiagnosticsView);
            pageHost.Controls.Add(diagnosticsPanel);
        }
        diagnosticsPanel.ShowCurrentLog();
        page = Page.Diagnostics;
        ShowCurrentPage();
    }

    private void UpdateControls()
    {
        address.Enabled = name.Enabled = invite.Enabled = client is null && !busy;
        register.Enabled = !busy;
        register.Text = client is null ? "Csatlakozás a központhoz" : "Bontás a központtal";
        var ready = client is not null && !busy && outgoing is null;
        issue.Enabled = input.Enabled = ready && peer is null;
        pair.Enabled = issue.Enabled && input.Text.Length == 6 && input.Text.All(character => character is >= '0' and <= '9');
        view.Enabled = ready && peer is not null && online && !Sharing;
        forget.Enabled = ready && peer is not null;
        stopShare.Visible = sharedMonitors is not null;
        UpdateLayoutState();
    }

    private static bool IsConnectionError(Exception error) =>
        error is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or CryptographicException
            or InvalidOperationException or ArgumentException;

    private void ReportFailure(Exception error, string message)
    {
        if (closing)
            return;
        var diagnostic = error is SignalingFailure ? error.Message : error.GetType().Name;
        RememberDiagnostic(diagnostic);
        status.Text = $"{message} {diagnostic}";
    }

    private void RememberDiagnostic(string diagnostic)
    {
        lastDiagnostic = diagnostic;
        UpdateDiagnosticButton();
    }

    private void UpdateDiagnosticButton() => copyDiagnostic.Visible = copyDiagnostic.Enabled =
        lastDiagnostic is not null || peerFailureRecord is not null;

    private string BuildDiagnosticReport()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.Text))
            parts.Add(status.Text);
        if (lastDiagnostic is { } local && !parts.Contains(local))
            parts.Add("Saját gép részletei\r\n" + local);
        if (peerFailureRecord is { } remote)
            parts.Add(peerFailure.Text + "\r\n" + remote);
        return string.Join("\r\n\r\n", parts);
    }

    private static string Explain(string? error) => error switch
    {
        "invite" => "A belépési kulcs hibás.",
        "code" => "A párosítókód hibás, lejárt vagy már felhasználták.",
        "retry" => "Túl sok kódpróbálkozás. Várj egy percet.",
        "paired" => "Az egyik gép már társítva van.",
        "unpaired" => "Előbb társítani kell a két gépet.",
        "offline" => "A társ jelenleg nem érhető el.",
        "busy" => "Már folyamatban van egy kérés.",
        "request" => "Ez a kérés már lejárt vagy megválaszolták.",
        _ => "A központ elutasította a műveletet.",
    };
}
