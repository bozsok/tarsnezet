using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tarsnezet.Preview.Core;

internal enum ApprovalKind
{
    Pair,
    View,
    Mouse,
}

internal sealed class ApprovalRequest
{
    public ApprovalKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public Screen[]? Screens { get; set; }
    public bool SingleMonitor { get; set; }
    public CancellationToken Cancellation { get; set; }
}

internal sealed class ApprovalResult
{
    public bool Accepted { get; set; }
    public Screen[] Screens { get; set; } = Array.Empty<Screen>();
}

internal sealed class PeerState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Alias { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias!;
    public bool Online { get; set; }
    public MonitorSummary[] Displays { get; set; } = Array.Empty<MonitorSummary>();
    public int? PreferredMonitor { get; set; }
    public string? LastKnownCodec { get; set; }
    public bool HasCachedData { get; set; }
}

internal sealed class SessionDisconnectInfo
{
    public string Title { get; set; } = "A közvetítés megszakadt";
    public string Summary { get; set; } = "";
    public string TechnicalDetails { get; set; } = "";
}

internal sealed class TarsnezetEngine : IDisposable
{
    private enum RelayPhase { Runtime = 1, Handshake, OpenMonitor, StartVideo, Serve, VideoStream }

    private readonly string dataDirectory;
    private readonly Action<Action> dispatch;
    private readonly DiagnosticLog diagnostics;
    private readonly RemoteMouse remoteMouse = new();
    private readonly System.Threading.Timer pollTimer;
    private readonly System.Threading.Timer mouseWatchdog;
    private readonly string? h264Runtime = FindVideoRuntime();

    private InternetSignaling? client;
    private DirectShareChannel? media;
    private HttpsShareChannel? relay;
    private LocalScreenShare? sharedMonitors;

    private CancellationTokenSource? videoLifetime;
    private CancellationTokenSource? relayVideoStop;
    private Task relayVideoWorker = Task.CompletedTask;
    private CancellationTokenSource? directVideoStop;
    private Task directVideoWorker = Task.CompletedTask;
    private readonly object directVideoQueueLock = new();
    private BlockingCollection<byte[]>? directVideoQueue;
    private bool directReceiveNeedsKeyFrame;
    private int directStreamId;
    private int directExpectedStreamId;
    private int directMinExpectedStreamId = 1;
    private TaskCompletionSource<bool>? firstDirectFrameReady;
    private string? activeDirectRequestId;
    private Screen[]? activeDirectApproved;
    private DateTime directFallbackGraceUntil;
    private bool directP2pMultiVideo;
    private CancellationTokenSource? approvalCancellation;

    private bool videoStarted;
    private VideoCodec activeVideoCodec = VideoCodec.H264;
    private VideoQuality videoQuality = VideoQuality.Normal;
    private bool minimizeToTray;
    private bool? h265EncoderSupported;
    private bool? h265DecoderSupported;
    private DateTime lastVideoPing;
    private int postedVideoFrame;
    private byte[]? videoFrameBuffer;
    private (string Token, long Until)? videoMouseLease;
    private (string Token, long Until)? previousVideoMouseLease;

    private bool connectingPicture;
    private bool busy;
    private bool closing;
    private bool departureComplete;
    private bool signalingFailed;
    private bool pollActive;
    private bool mouseApproval;
    private bool approvalInProgress;

    private string serverAddress = "";
    private string machineName = Environment.MachineName;
    private readonly List<PeerState> peers = new();
    private string? activePeerId;
    private string? peer;
    private string? peerIdentity;
    private string? peerAlias;
    private bool online;
    private MonitorSummary[] peerDisplays = Array.Empty<MonitorSummary>();
    private int? preferredMonitor;
    private int? lastLatencyMs;
    private string? lastKnownCodec;
    private bool hasCachedPeerData;

    private string pairingCode = "";
    private DateTime codeExpires;
    private string? outgoing;
    private string? answered;
    private string? capturedMonitor;
    private string? previewTransport;
    private Size? previewFrameSize;
    private string statusText = "";
    private string? lastDiagnostic;
    private string? peerFailureText;
    private string? peerFailureRecord;
    private bool readingPeerFailure;
    private DateTime nextPeerFailureRead;
    private DateTimeOffset peerFailureSince;

    public TarsnezetEngine(string dataDirectory, Action<Action> dispatch)
    {
        this.dataDirectory = dataDirectory;
        this.dispatch = dispatch;
        diagnostics = new DiagnosticLog(dataDirectory);
        peerFailureSince = diagnostics.StartedAt;
        diagnostics.FailureQueued += () => _ = diagnostics.UploadAsync(client);

        Viewer = new ViewerEngine(
            SendPictureRequestAsync,
            HandleViewerEnded,
            dispatch,
            diagnostics,
            sendMouse: SendMouseRequestAsync,
            readLive: ReadLivePictureAsync,
            localStopping: MarkUserStop);

        Viewer.StateChanged += NotifyState;

        pollTimer = new System.Threading.Timer(_ =>
        {
            if (closing) return;
            dispatch(() => _ = PollTickAsync());
        }, null, Timeout.Infinite, Timeout.Infinite);

        mouseWatchdog = new System.Threading.Timer(_ =>
        {
            if (closing) return;
            remoteMouse.ReleaseExpired();
        }, null, Timeout.Infinite, Timeout.Infinite);

        LoadSavedSettings();
    }

    public static string PreviewVersion =>
        typeof(TarsnezetEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public ViewerEngine Viewer { get; }
    public DiagnosticLog Diagnostics => diagnostics;
    public Func<ApprovalRequest, Task<ApprovalResult>>? ApprovalHandler { get; set; }
    public event Action? StateChanged;
    public event Action<SessionDisconnectInfo>? SessionErrorOccurred;

    // Olvasható állapotok a UI számára
    public string ServerAddress => serverAddress;
    public string MachineName => machineName;
    public bool IsConnected => client is not null;
    public bool IsServerReachable => client is not null && pollActive && !signalingFailed;
    public bool IsConnecting => client is not null && !signalingFailed && !pollActive;
    public bool IsHttps => client?.Endpoint.StartsWith("https:", StringComparison.OrdinalIgnoreCase) == true;
    public string? ServerHost => client is null ? null : new Uri(client.Endpoint).Authority;
    public bool IsBusy => busy;
    public bool IsApprovalInProgress => approvalInProgress;

    public IReadOnlyList<PeerState> Peers => peers;
    public PeerState? ActivePeer => peers.FirstOrDefault(p => p.Id == activePeerId) ?? peers.FirstOrDefault();
    public string? PeerName => peer;
    public string? PeerAlias => peerAlias;
    public string? PeerDisplayName => peerAlias ?? peer;
    public bool HasPeer => peers.Count > 0;
    public bool IsAnyPeerOnline => peers.Any(p => p.Online);
    public bool IsPeerOnline => IsAnyPeerOnline;
    public MonitorSummary[] PeerDisplays => peerDisplays;
    public int? PreferredMonitor
    {
        get => preferredMonitor;
        set
        {
            if (preferredMonitor == value) return;
            preferredMonitor = value;
            if (ActivePeer is { } current)
                current.PreferredMonitor = value;
            NotifyState();
        }
    }

    public void SelectPreferredMonitor(string peerId, int monitorNumber)
    {
        var target = peers.FirstOrDefault(p => p.Id == peerId);
        if (target is null || target.PreferredMonitor == monitorNumber)
            return;
        target.PreferredMonitor = monitorNumber;
        if (target.Id == ActivePeer?.Id)
            preferredMonitor = monitorNumber;
        NotifyState();
    }

    public string PeerDisplayNameFor(string? peerId, string fallback) =>
        peers.FirstOrDefault(p => p.Id == peerId)?.DisplayName ?? fallback;

    public int? LastLatencyMs => lastLatencyMs;
    public string? ActiveVideoCodec => videoStarted && Sharing ? GStreamerVideo.CodecLabel(activeVideoCodec) : null;
    public string? ActiveOrKnownCodec => ActiveVideoCodec ?? lastKnownCodec;
    public bool HasVideoRuntime => h264Runtime is not null;
    public bool VideoCapabilitiesProbed => h265EncoderSupported.HasValue && h265DecoderSupported.HasValue;
    public bool SupportsH265Encoder => h265EncoderSupported == true;
    public bool SupportsH265Decoder => h265DecoderSupported == true;
    public bool SupportsH265 => SupportsH265Encoder && SupportsH265Decoder;
    public bool HasCachedPeerData => hasCachedPeerData;

    public bool Sharing => media is not null || relay is not null;
    public bool IsHosting => sharedMonitors is not null;
    public bool IsViewing => Viewer.Active;
    public bool IsEncryptedRelay => relay is not null && Sharing;
    public bool IsDirectP2p => media is not null && Sharing;
    public string? PreviewTransport => previewTransport;
    public Size? PreviewFrameSize => previewFrameSize;

    public bool RemoteMousePending => remoteMouse.Pending;
    public bool RemoteMouseGranted => remoteMouse.Granted;

    public string PairingCode => pairingCode;
    public bool HasOutgoingRequest => outgoing is not null;
    public string StatusText => statusText;
    public string? PeerFailureText => peerFailureText;
    public bool CanCopyDiagnostic => lastDiagnostic is not null || peerFailureRecord is not null;
    public bool CursorVisibleInSnapshot => Viewer.CursorVisible;
    public VideoQuality VideoQuality => videoQuality;
    public bool MinimizeToTray => minimizeToTray;

    public bool CanRequestView => client is not null && !busy && outgoing is null && peer is not null && online && !Sharing && !approvalInProgress;
    public bool CanRequestViewFor(string peerId) =>
        client is not null && !busy && outgoing is null && !Sharing && !approvalInProgress &&
        peers.Any(p => p.Id == peerId && p.Online);
    public bool CanStartPairing => client is not null && !approvalInProgress && !Sharing && peers.Count < 16;
    public bool CanIssueOrPair => client is not null && !busy && outgoing is null && !Sharing && peers.Count < 16;
    public bool CanForgetPeer => client is not null && !busy && outgoing is null && peers.Count > 0;

    private void LoadSavedSettings()
    {
        try
        {
            var lastAddress = Path.Combine(dataDirectory, "server.txt");
            if (File.Exists(lastAddress))
                serverAddress = File.ReadAllText(lastAddress).Trim();
            var lastName = Path.Combine(dataDirectory, "name.txt");
            if (File.Exists(lastName))
            {
                var savedName = File.ReadAllText(lastName).Trim();
                if (!string.IsNullOrEmpty(savedName))
                    machineName = savedName;
            }
            Viewer.SetCursorVisible(!File.Exists(Path.Combine(dataDirectory, "hide-cursor")));
            minimizeToTray = File.Exists(Path.Combine(dataDirectory, "minimize-to-tray"));
            var qualityFile = Path.Combine(dataDirectory, "quality.txt");
            if (File.Exists(qualityFile) && Enum.TryParse<VideoQuality>(File.ReadAllText(qualityFile).Trim(), ignoreCase: true, out var savedQuality))
                videoQuality = savedQuality;
            WindowsStartup.EnsureDefaultEnabled(dataDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            statusText = "A korábbi szervercím nem olvasható.";
        }
    }

    public async Task StartAsync()
    {
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        ProbeVideoCapabilitiesInBackground();
        if (!busy && client is null && !string.IsNullOrWhiteSpace(serverAddress))
            await ConnectOrDisconnectAsync(serverAddress, machineName, "");
    }

    private void ProbeVideoCapabilitiesInBackground()
    {
        if (h264Runtime is null || VideoCapabilitiesProbed)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                GStreamerPipeline.Initialize(h264Runtime);
                h265EncoderSupported = GStreamerVideo.SupportsH265Encoder();
                h265DecoderSupported = GStreamerVideo.SupportsH265Decoder();
                if (!closing)
                    dispatch(NotifyState);
            }
            catch
            {
                h265EncoderSupported = false;
                h265DecoderSupported = false;
            }
        });
    }

    public async Task<bool> ConnectOrDisconnectAsync(string addressInput, string nameInput, string inviteInput)
    {
        if (closing || busy)
            return false;

        if (client is not null)
        {
            var previous = client;
            busy = true;
            StopPolling();
            MarkUserStop();
            StopMedia("A kapcsolat lezárult.", orderly: true);
            await previous.NotifyDepartureAsync();
            if (closing)
                return false;
            previous.Dispose();
            client = null;
            busy = false;
            diagnostics.ResetServer();
            signalingFailed = false;
            peers.Clear();
            activePeerId = null;
            SetPeer(null, null);
            ClearPeerFailure();
            online = false;
            outgoing = null;
            answered = null;
            pairingCode = "";
            lastLatencyMs = null;
            NotifyState();
            return true;
        }

        var trimmedAddress = addressInput.Trim();
        var trimmedName = nameInput.Trim();
        if (!InternetSignaling.TryEndpoint(trimmedAddress, out var endpoint) || string.IsNullOrWhiteSpace(trimmedName))
        {
            statusText = "Adj meg szervercímet és gépnevet. Külső szerverhez HTTPS-cím szükséges.";
            NotifyState();
            return false;
        }

        serverAddress = trimmedAddress;
        machineName = trimmedName;
        busy = true;
        NotifyState();

        try
        {
            var key = InternetSignaling.LoadIdentity(endpoint, dataDirectory);
            client = new InternetSignaling(endpoint, key);
            var sw = Stopwatch.StartNew();
            var result = await client.SendAsync("register", new Dictionary<string, object>
            {
                ["name"] = trimmedName,
                ["invite"] = inviteInput.Trim(),
                ["displays"] = LocalDisplays(),
            });
            sw.Stop();
            if (closing)
                return false;
            if (!result.ok)
            {
                diagnostics.Write(DiagnosticEvent.SignalingError, 6);
                statusText = Explain(result.error);
                client.Dispose();
                client = null;
                return false;
            }
            lastLatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(Path.Combine(dataDirectory, "server.txt"), endpoint.AbsoluteUri);
            File.WriteAllText(Path.Combine(dataDirectory, "name.txt"), trimmedName);
            serverAddress = endpoint.AbsoluteUri;
            diagnostics.Write(DiagnosticEvent.Connected);
            statusText = "";
            await ApplySnapshotAsync(result);
            if (!closing)
                StartPolling();
            return true;
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            diagnostics.Write(DiagnosticEvent.SignalingError, DiagnosticLog.ErrorCode(error));
            client?.Dispose();
            client = null;
            ReportFailure(error, "A csatlakozás nem sikerült.");
            return false;
        }
        finally
        {
            busy = false;
            if (!closing)
                NotifyState();
        }
    }

    public Task GenerateCodeAsync() => CommandAsync("code");

    public Task PairWithCodeAsync(string codeInput) =>
        CommandAsync("pair", new Dictionary<string, object> { ["code"] = codeInput.Trim() });

    public Task ForgetPeerAsync(string? peerId = null)
    {
        var targetId = peerId ?? ActivePeer?.Id;
        var args = string.IsNullOrEmpty(targetId) ? null : new Dictionary<string, object> { ["peer"] = targetId! };
        return CommandAsync("forget", args);
    }

    public async Task RequestViewAsync(string? peerId = null)
    {
        var target = (string.IsNullOrEmpty(peerId) ? ActivePeer : peers.FirstOrDefault(p => p.Id == peerId));
        if (target is not null)
            SelectActivePeer(target);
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
        var args = new Dictionary<string, object>
        {
            ["relay"] = true,
            ["sharp"] = true,
            ["retry"] = true,
            ["mouse"] = true,
            ["fast_mouse"] = true,
            ["h264"] = h264Runtime is not null,
            ["h264_https"] = h264Runtime is not null,
            ["h264_monitors"] = h264Runtime is not null,
            ["p2p"] = h264Runtime is not null,
        };
        if (target is not null && !string.IsNullOrEmpty(target.Id))
            args["peer"] = target.Id;
        await CommandAsync("view", args);
    }

    public void StopSharingByHost()
    {
        diagnostics.Write(DiagnosticEvent.LocalStop);
        MarkUserStop();
        StopMedia("A megosztás leállt.", orderly: true);
    }

    public void RevokeRemoteMouse()
    {
        remoteMouse.Revoke();
        UpdateMouseControls();
    }

    public void SetCursorVisible(bool visible)
    {
        Viewer.SetCursorVisible(visible);
        try
        {
            var file = Path.Combine(dataDirectory, "hide-cursor");
            if (visible)
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
            else
            {
                Directory.CreateDirectory(dataDirectory);
                File.WriteAllText(file, "");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            statusText = "Az egérmutató beállítása nem menthető.";
        }
        NotifyState();
    }

    public void SetVideoQuality(VideoQuality quality)
    {
        if (videoQuality == quality)
            return;
        videoQuality = quality;
        try
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(Path.Combine(dataDirectory, "quality.txt"), quality.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            statusText = "A képminőség beállítása nem menthető.";
        }
        NotifyState();
        if (IsViewing && Viewer.SelectedMonitor is { } currentMonitor)
            _ = Viewer.SelectMonitorAsync(currentMonitor, forceReload: true);
    }

    public void SetMinimizeToTray(bool enabled)
    {
        if (minimizeToTray == enabled)
            return;
        minimizeToTray = enabled;
        try
        {
            var file = Path.Combine(dataDirectory, "minimize-to-tray");
            if (enabled)
            {
                Directory.CreateDirectory(dataDirectory);
                File.WriteAllText(file, "");
            }
            else if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            statusText = "A tálcabeállítás nem menthető.";
        }
        NotifyState();
    }

    public string SavePeerAlias(string aliasText, string? peerId = null)
    {
        var target = string.IsNullOrEmpty(peerId) ? ActivePeer : peers.FirstOrDefault(p => p.Id == peerId);
        var key = target is null ? (peerIdentity ?? peer) : (string.IsNullOrEmpty(target.Id) ? target.Name : target.Id);
        if (AliasPathFor(key) is not { } file)
            return "";
        var alias = aliasText.Trim();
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
            var saved = alias.Length == 0 ? null : alias;
            if (target is not null)
                target.Alias = saved;
            if (target is null || target.Id == ActivePeer?.Id)
                peerAlias = saved;
            NotifyState();
            return saved is null ? "A társ eredeti neve látható." : "A társ megjelenített neve mentve.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "A társ megjelenített neve nem menthető.";
        }
    }

    public void ClearDiagnosticsView()
    {
        BeginViewDiagnostics();
        diagnostics.ClearView(peerFailureSince);
        NotifyState();
    }

    public async Task<(bool Ok, string Content, string Status)> ReadServerLogsAsync(bool archived)
    {
        if (client is not { } server)
            return (false, "", "A szervernaplóhoz csatlakozz a központhoz.");
        try
        {
            var result = await server.SendAsync("diagnostics_read");
            if (!result.ok)
                return (false, "", "A szerveren a naplózás nem érhető el.");
            var own = diagnostics.SelectEntries(result.diagnostic_log ?? Array.Empty<string>(), archived);
            var remote = diagnostics.SelectEntries(result.peer_diagnostic_log ?? Array.Empty<string>(), archived);
            var text = "Saját gép" + Environment.NewLine + string.Join(Environment.NewLine, own)
                + Environment.NewLine + Environment.NewLine
                + "Társított gép" + Environment.NewLine + string.Join(Environment.NewLine, remote);
            var msg = own.Length + remote.Length == 0
                ? "A szerveren nincs megjeleníthető bejegyzés."
                : archived ? "Szerveres naplóarchívum" : "Szervernapló";
            return (true, text, msg);
        }
        catch (Exception error) when (IsConnectionError(error) || error is ObjectDisposedException)
        {
            return (false, "", "A szervernapló nem olvasható.");
        }
    }

    public string BuildDiagnosticReport()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(statusText))
            parts.Add(statusText);
        if (lastDiagnostic is { } local && !parts.Contains(local))
            parts.Add("Saját gép részletei\r\n" + local);
        if (peerFailureRecord is { } remote && peerFailureText is not null)
            parts.Add(peerFailureText + "\r\n" + remote);
        return string.Join("\r\n\r\n", parts);
    }

    public async Task PrepareShutdownAsync()
    {
        if (departureComplete || client is not { } current)
            return;
        if (closing)
            return;
        closing = true;
        StopPolling();
        CancelActiveApproval();
        remoteMouse.Revoke();
        MarkUserStop();
        try
        {
            await current.NotifyDepartureAsync();
        }
        finally
        {
            departureComplete = true;
        }
    }

    private void StartPolling()
    {
        pollActive = true;
        pollTimer.Change(2500, 2500);
    }

    private void StopPolling()
    {
        pollActive = false;
        pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private async Task PollTickAsync()
    {
        await PollAsync();
        if (!closing)
        {
            _ = diagnostics.UploadAsync(client);
            _ = ReadPeerFailureAsync();
        }
    }

    private async Task CommandAsync(string action, Dictionary<string, object>? arguments = null)
    {
        if (busy || client is null)
            return;
        busy = true;
        NotifyState();
        try
        {
            var result = await client.SendAsync(action, arguments);
            if (closing)
                return;
            if (!result.ok)
            {
                statusText = Explain(result.error);
                return;
            }
            if (result.code is not null)
            {
                pairingCode = result.code;
                codeExpires = DateTime.UtcNow.AddMinutes(3);
                statusText = "A kód három percig használható.";
            }
            else if (result.request is not null)
            {
                outgoing = result.request;
                statusText = "A társ válaszára vár.";
            }
            else if (action == "forget")
            {
                var forgottenId = arguments is not null && arguments.TryGetValue("peer", out var raw) ? raw as string : ActivePeer?.Id;
                if (Sharing && (forgottenId is null || forgottenId == activePeerId))
                    StopMedia("A társítás megszűnt.");
                if (forgottenId is not null)
                    peers.RemoveAll(p => p.Id == forgottenId);
                else
                    peers.Clear();
                if (activePeerId == forgottenId)
                    activePeerId = peers.FirstOrDefault()?.Id;
                SyncActivePeerFields();
                diagnostics.ResetServer();
                ClearPeerFailure();
                outgoing = null;
                statusText = "A társítás megszűnt.";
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
                NotifyState();
        }
    }

    private async Task PollAsync()
    {
        if (busy || closing || client is null)
            return;
        busy = true;
        try
        {
            var sw = Stopwatch.StartNew();
            var result = await client.SendAsync("poll", new Dictionary<string, object> { ["displays"] = LocalDisplays() });
            sw.Stop();
            if (closing)
                return;
            if (result.ok)
            {
                lastLatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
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
                statusText = Explain(result.error);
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
                NotifyState();
        }
    }

    private async Task ApplySnapshotAsync(SignalResponse snapshot)
    {
        var incomingPeers = snapshot.peers is not null
            ? snapshot.peers
            : snapshot.peer is not null
                ? new[]
                {
                    new SignalPeer
                    {
                        id = snapshot.peer_id ?? snapshot.peer,
                        name = snapshot.peer,
                        online = snapshot.online,
                        displays = snapshot.peer_displays,
                    },
                }
                : Array.Empty<SignalPeer>();

        var existingById = peers.ToDictionary(p => p.Id, StringComparer.Ordinal);
        peers.Clear();
        foreach (var item in incomingPeers)
        {
            var id = string.IsNullOrEmpty(item.id) ? item.name : item.id;
            if (!existingById.TryGetValue(id, out var state))
            {
                state = new PeerState { Id = id, Name = item.name };
                LoadPeerAliasAndCache(state);
            }
            state.Name = item.name;
            state.Online = item.online;
            if (item.online && item.displays is { Length: > 0 })
            {
                state.Displays = item.displays;
                if (!state.Displays.Any(d => d.number == state.PreferredMonitor))
                    state.PreferredMonitor = (state.Displays.FirstOrDefault(d => d.primary) ?? state.Displays[0]).number;
                if (state.LastKnownCodec is null && h264Runtime is not null)
                    state.LastKnownCodec = SupportsH265 ? "H.265" : "H.264";
                SavePeerCacheFor(state);
            }
            else if (!item.online && state.Displays.Length == 0)
            {
                LoadPeerAliasAndCache(state);
            }
            peers.Add(state);
        }

        if (activePeerId is null || !peers.Any(p => p.Id == activePeerId))
            activePeerId = peers.FirstOrDefault()?.Id;
        SyncActivePeerFields();

        var requests = snapshot.requests ?? Array.Empty<SignalRequest>();

        if (Sharing && (ActivePeer is null || media?.Closed == true ||
            (media is not null && !connectingPicture && sharedMonitors is not null &&
             (videoLifetime is null ? sharedMonitors.Expired : DateTime.UtcNow - lastVideoPing > TimeSpan.FromSeconds(20) ||
              (!directP2pMultiVideo && capturedMonitor is not null &&
               sharedMonitors.ApprovedBounds(capturedMonitor)?.Size != new Size(GStreamerVideo.Width, GStreamerVideo.Height))))))
        {
            var matchingRelay = activeDirectRequestId is { } fallbackRequest
                ? requests.FirstOrDefault(r => r.id == fallbackRequest && r.relay)
                : null;
            var hostP2pClosed = media is not null && !connectingPicture && media.PeerStopped != true &&
                sharedMonitors is not null && matchingRelay is not null && activeDirectApproved is not null;
            if (hostP2pClosed && matchingRelay!.relay_viewer_ready)
            {
                var reqId = activeDirectRequestId!;
                var screensToShare = activeDirectApproved!;
                StopMedia("Váltás HTTPS-közvetítésre…", orderly: true);
                _ = ConnectRelayAsync(reqId, screensToShare, allowSharp: true, allowRetry: true,
                    offerMouse: true, fastMouse: true, liveView: false, useVideo: true, multiVideo: true);
            }
            else if (hostP2pClosed && (directFallbackGraceUntil == DateTime.MinValue || DateTime.UtcNow < directFallbackGraceUntil))
            {
                if (directFallbackGraceUntil == DateTime.MinValue)
                    directFallbackGraceUntil = DateTime.UtcNow.AddSeconds(5);
            }
            else
            {
                var orderlyPeerStop = media?.PeerStopped == true;
                var unexpectedDirectClose = media is not null && !connectingPicture && !orderlyPeerStop;
                var directState = media?.DiagnosticState ?? "nincs";
                var pingAge = (DateTime.UtcNow - lastVideoPing).TotalSeconds;
                var closeCause = media?.Closed == true
                    ? $"WebRTC csatorna lezárult ({directState})"
                    : $"Közvetlen életjel (VIDEO_PING) időtúllépés ({pingAge:0.0} mp; {directState})";
                var role = sharedMonitors is null ? "néző" : "megosztó";
                var codecLabel = GStreamerVideo.CodecLabel(activeVideoCodec);
                var peerLabel = PeerDisplayName ?? "ismeretlen";
                var host = ServerHost ?? "ismeretlen";
                StopMedia(orderlyPeerStop ? "A társ leállította a képernyőmegosztást." : "A képátvitel lezárult.", orderly: orderlyPeerStop);
                if (unexpectedDirectClose && !closing)
                {
                    SessionErrorOccurred?.Invoke(new SessionDisconnectInfo
                    {
                        Title = "A közvetítés megszakadt",
                        Summary = "A közvetlen P2P kapcsolat megszakadt a két számítógép között. Pár másodperc múlva újra indíthatod a megtekintést.",
                        TechnicalDetails = BuildTechnicalDetails(role, "Közvetlen P2P (WebRTC)", codecLabel,
                            "Közvetlen adatcsatorna", 2, new IOException(closeCause), host, peerLabel),
                    });
                }
            }
        }

        if (DateTime.UtcNow >= codeExpires)
            pairingCode = "";

        var own = requests.LastOrDefault(item => !item.incoming && (item.id == outgoing || item.status == "pending"));
        if (own is not null)
        {
            outgoing = own.status == "pending" ? own.id : null;
            if (own.status == "accepted" && own.kind == "pair")
            {
                pairingCode = "";
                diagnostics.ResetServer();
            }
            statusText = own.status switch
            {
                "pending" => "A társ válaszára vár.",
                "accepted" when own.kind == "pair" => "A társítás sikerült.",
                "accepted" => "A társ jóváhagyta a megtekintést.",
                "denied" => "A társ elutasította a kérést.",
                _ => "A kérés lejárt.",
            };
            if (own.status == "accepted" && own.kind == "view" && (own.media || own.relay))
            {
                if (!string.IsNullOrEmpty(own.peer_id) && peers.FirstOrDefault(p => p.Id == own.peer_id) is { } targetPeer)
                    SelectActivePeer(targetPeer);
                _ = own.relay ? ConnectHybridAsync(own.id, null, own.sharp, own.retry, own.mouse, own.fast_mouse,
                        own.live_view, own.h264_https, own.h264_monitors, own.p2p)
                    : ConnectMediaAsync(own.id, null, own.h264);
            }
        }
        else
        {
            outgoing = null;
        }

        NotifyState();

        var incoming = requests.FirstOrDefault(item => item.incoming && item.status == "pending");
        if (incoming is null || incoming.id == answered || client is null || approvalInProgress || Sharing)
            return;

        if (incoming.kind == "pair")
            pairingCode = "";
        else if (incoming.kind == "view" && !Sharing)
        {
            if (!string.IsNullOrEmpty(incoming.peer_id) && peers.FirstOrDefault(p => p.Id == incoming.peer_id) is { } senderPeer)
                SelectActivePeer(senderPeer);
            BeginViewDiagnostics();
        }

        var screens = incoming.kind == "view" ? Screen.AllScreens.OrderBy(LocalScreenShare.MonitorNumber).ToArray() : null;
        var multiVideo = incoming.h264_monitors_offered && incoming.h264_https_offered;
        var fullHd = screens?.Where(screen => multiVideo ? GStreamerVideo.SupportsSize(screen.Bounds.Size)
            : screen.Bounds.Size == GStreamerVideo.FullHd).ToArray();
        var useVideo = (incoming.h264_offered || incoming.h264_https_offered) && h264Runtime is not null && fullHd is { Length: > 0 };
        var requesterName = incoming.kind == "pair"
            ? incoming.name
            : PeerDisplayNameFor(incoming.peer_id, incoming.name);

        var request = new ApprovalRequest
        {
            Kind = incoming.kind == "pair" ? ApprovalKind.Pair : ApprovalKind.View,
            Title = incoming.kind == "pair" ? "Társítási kérelem" : "Megtekintési kérelem",
            Message = incoming.kind == "pair"
                ? $"{incoming.name} társítást kér ezzel a számítógéppel."
                : useVideo && !multiVideo
                    ? $"{requesterName} Full HD videót kér. Válassz ki egy monitort a megosztáshoz."
                    : $"{requesterName} megtekintési kérést küldött. Válaszd ki a megosztandó monitorokat.",
            Screens = useVideo ? fullHd : screens,
            SingleMonitor = useVideo && !multiVideo,
        };

        var decision = await RequestApprovalAsync(request);
        if (closing)
            return;
        var approved = decision.Accepted && screens is not null ? decision.Screens : null;
        var result = await client.SendAsync("decide", new Dictionary<string, object>
        {
            ["request"] = incoming.id,
            ["allow"] = decision.Accepted,
            ["media"] = approved is not null,
            ["relay"] = true,
            ["sharp"] = true,
            ["retry"] = true,
            ["mouse"] = true,
            ["fast_mouse"] = true,
            ["h264"] = useVideo,
            ["h264_https"] = useVideo && incoming.h264_https_offered,
            ["h264_monitors"] = useVideo && multiVideo,
            ["p2p"] = useVideo && multiVideo && incoming.p2p_offered,
        });
        answered = incoming.id;
        if (result.ok && decision.Accepted && incoming.kind == "pair")
            diagnostics.ResetServer();
        statusText = result.ok ? decision.Accepted ? "A kérést elfogadtad." : "A kérést elutasítottad." : Explain(result.error);
        NotifyState();

        if (result.ok && approved is not null)
            _ = result.relay ? ConnectHybridAsync(incoming.id, approved, result.sharp, result.retry, result.mouse,
                    result.fast_mouse, result.live_view, result.h264_https, result.h264_monitors, result.p2p)
                : ConnectMediaAsync(incoming.id, approved, result.h264);
    }

    private async Task<ApprovalResult> RequestApprovalAsync(ApprovalRequest request)
    {
        if (approvalInProgress || ApprovalHandler is null)
            return new ApprovalResult { Accepted = false };
        approvalInProgress = true;
        approvalCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        NotifyState();
        try
        {
            var withToken = new ApprovalRequest
            {
                Kind = request.Kind,
                Title = request.Title,
                Message = request.Message,
                Screens = request.Screens,
                SingleMonitor = request.SingleMonitor,
                Cancellation = approvalCancellation.Token,
            };
            return await ApprovalHandler(withToken);
        }
        finally
        {
            approvalCancellation?.Dispose();
            approvalCancellation = null;
            approvalInProgress = false;
            if (!closing)
                NotifyState();
        }
    }

    private void CancelActiveApproval()
    {
        try { approvalCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void SelectActivePeer(PeerState target)
    {
        activePeerId = target.Id;
        SyncActivePeerFields();
    }

    private void SyncActivePeerFields()
    {
        var current = ActivePeer;
        if (current is null)
        {
            peer = null;
            peerIdentity = null;
            peerAlias = null;
            online = false;
            peerDisplays = Array.Empty<MonitorSummary>();
            preferredMonitor = null;
            hasCachedPeerData = false;
            lastKnownCodec = null;
            return;
        }
        peer = current.Name;
        peerIdentity = current.Id;
        peerAlias = current.Alias;
        online = current.Online;
        peerDisplays = current.Displays;
        preferredMonitor = current.PreferredMonitor;
        hasCachedPeerData = current.HasCachedData;
        lastKnownCodec = current.LastKnownCodec;
    }

    private void SetPeer(string? name, string? identity)
    {
        peer = name;
        peerIdentity = identity;
        if (name is null)
        {
            peerDisplays = Array.Empty<MonitorSummary>();
            preferredMonitor = null;
            peerAlias = null;
            hasCachedPeerData = false;
            lastKnownCodec = null;
        }
    }

    private void LoadPeerAliasAndCache(PeerState state)
    {
        try
        {
            if (AliasPathFor(state.Id) is { } file && File.Exists(file))
            {
                var saved = File.ReadAllText(file).Trim();
                state.Alias = string.IsNullOrEmpty(saved) ? null : saved;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            statusText = "A társ megjelenített neve nem olvasható.";
        }

        var cached = PeerCache.Load(dataDirectory, client?.Endpoint, state.Id);
        if (cached is null)
            return;
        state.HasCachedData = true;
        if (cached.Displays is { Length: > 0 })
        {
            state.Displays = cached.Displays;
            if (!state.Displays.Any(d => d.number == state.PreferredMonitor))
                state.PreferredMonitor = (state.Displays.FirstOrDefault(d => d.primary) ?? state.Displays[0]).number;
        }
        if (lastLatencyMs is null && cached.LastLatencyMs is { } ms)
            lastLatencyMs = ms;
        if (state.LastKnownCodec is null && !string.IsNullOrEmpty(cached.LastCodec))
            state.LastKnownCodec = cached.LastCodec;
    }

    private void SavePeerCache()
    {
        if (ActivePeer is { } current)
        {
            current.LastKnownCodec = lastKnownCodec;
            SavePeerCacheFor(current);
        }
    }

    private void SavePeerCacheFor(PeerState state)
    {
        if (client is null)
            return;
        state.HasCachedData = true;
        PeerCache.Save(dataDirectory, client.Endpoint, state.Id, new PeerCacheData
        {
            Displays = state.Displays,
            LastLatencyMs = lastLatencyMs,
            LastCodec = state.LastKnownCodec,
        });
    }

    private string? AliasPathFor(string? peerKey)
    {
        if (client is null || string.IsNullOrEmpty(peerKey))
            return null;
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(client.Endpoint + "\n" + peerKey));
        return Path.Combine(dataDirectory, "aliases", BitConverter.ToString(hash).Replace("-", "") + ".txt");
    }

    private static MonitorSummary[] LocalDisplays() => Screen.AllScreens
        .Select(screen => new MonitorSummary
        {
            number = int.TryParse(LocalScreenShare.MonitorNumber(screen), out var number) ? number : 0,
            width = screen.Bounds.Width,
            height = screen.Bounds.Height,
            primary = screen.Primary,
        })
        .Where(display => display.number > 0)
        .Take(16)
        .ToArray();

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

    private async Task ConnectHybridAsync(string request, Screen[]? approved, bool allowSharp,
        bool allowRetry, bool offerMouse, bool fastMouse, bool liveView, bool useVideo, bool multiVideo, bool tryP2p)
    {
        if (tryP2p && useVideo && multiVideo)
        {
            if (await TryConnectDirectP2pAsync(request, approved))
                return;
            if (closing || client is null || Sharing)
                return;
            statusText = "Közvetlen kapcsolat nem érhető el · váltás HTTPS-közvetítésre…";
            NotifyState();
        }
        await ConnectRelayAsync(request, approved, allowSharp, allowRetry, offerMouse, fastMouse, liveView, useVideo, multiVideo);
    }

    private async Task<bool> TryConnectDirectP2pAsync(string request, Screen[]? approved)
    {
        var server = client;
        if (server is null || Sharing || closing)
            return false;
        DirectShareChannel? link = null;
        var sw = Stopwatch.StartNew();
        var p2pStage = 1; // 1: STUN/SDP, 2: ICE összekapcsolódás, 3: videó indítása
        try
        {
            PrepareVideo();
            link = new DirectShareChannel(
                approved is null ? null : command => HandleDirectMultiVideoCommandAsync(link!, command),
                video: false,
                receive: null,
                local: server.LocalEndpoint,
                dataVideo: true,
                receiveDataVideo: approved is null ? OnDirectVideoFrame : null);
            media = link;
            directP2pMultiVideo = true;
            activeDirectRequestId = request;
            activeDirectApproved = approved;
            connectingPicture = true;
            if (approved is not null)
                sharedMonitors = new LocalScreenShare(approved);

            if (approved is null)
            {
                statusText = "Külső hálózati cím felderítése (STUN)…";
                NotifyState();
                var offerSdp = await link.CreateOfferAsync();
                await PublishMediaDescriptionAsync(server, "media_offer", request, offerSdp);
                statusText = "Várakozás a társ hálózati adataira (P2P)…";
                NotifyState();
                link.SetAnswer(await WaitForDescriptionAsync(server, link, request, answer: true, timeoutSeconds: 14));
            }
            else
            {
                statusText = "Várakozás a társ hálózati adataira (P2P)…";
                NotifyState();
                var offer = await WaitForDescriptionAsync(server, link, request, answer: false, timeoutSeconds: 14);
                statusText = "Külső hálózati cím felderítése (STUN)…";
                NotifyState();
                var answerSdp = await link.CreateAnswerAsync(offer);
                await PublishMediaDescriptionAsync(server, "media_answer", request, answerSdp);
            }

            p2pStage = 2;
            statusText = "Közvetlen P2P összekapcsolódás…";
            NotifyState();
            await link.WaitReadyAsync(TimeSpan.FromSeconds(6));
            if (media != link || closing)
                return true;

            diagnostics.StartSession(approved is null, relay: false);
            diagnostics.Write(DiagnosticEvent.P2pConnected, 0, 0, (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds));
            lastVideoPing = DateTime.UtcNow;
            Volatile.Write(ref directMinExpectedStreamId, 1);
            p2pStage = 3;

            if (approved is null)
            {
                statusText = "Közvetlen kapcsolat létrejött · videó indítása…";
                NotifyState();
                var opening = await link.SendAsync("OPEN");
                if (media != link || closing)
                    return true;
                opening = PreferStartingMonitor(opening);
                StartPicture(opening, 1000, "Közvetlen",
                    allowSharp: false, offerMouse: true, fastMouse: true, liveView: false,
                    videoStream: true, useVideoHeartbeat: true,
                    switchMonitor: (session, monitor) => SelectDirectMonitorAsync(link, session, monitor));
                var parts = opening.Split(' ');
                var firstFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                firstDirectFrameReady = firstFrame;
                link.ChannelClosed += () => firstFrame.TrySetException(new IOException("A közvetlen csatorna lezárult az első kép előtt."));
                if (!await SelectDirectMonitorAsync(link, parts[1], parts[2]))
                    throw new IOException("A megosztó nem indította el a közvetlen videót.");
                if (media != link || closing)
                    return true;
                await firstFrame.Task;
                firstDirectFrameReady = null;
                if (media != link || closing)
                    return true;
                if (await link.SendAsync($"VIDEO_READY {parts[1]}") != "VIDEO_OK")
                    throw new IOException("A megosztó nem nyugtázta a közvetlen kapcsolat elindulását.");
                if (media != link || closing)
                    return true;
                Viewer.SetMonitorSwitching(false);
                statusText = $"{GStreamerVideo.CodecLabel(activeVideoCodec)}-videó · Közvetlen";
                _ = ReleaseUnusedRelayAsync(server, request);
            }
            else
            {
                statusText = "Közvetlen kapcsolat létrejött · várakozás az első képre…";
                NotifyState();
                var viewerReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                firstDirectFrameReady = viewerReady;
                link.ChannelClosed += () => viewerReady.TrySetException(new IOException("A néző lezárta a közvetlen próbát."));
                if (await Task.WhenAny(viewerReady.Task, Task.Delay(TimeSpan.FromSeconds(14))) != viewerReady.Task)
                    throw new TimeoutException("A néző nem igazolta vissza az első közvetlen képkockát.");
                await viewerReady.Task;
                firstDirectFrameReady = null;
                if (media != link || closing)
                    return true;
                mouseWatchdog.Change(150, 150);
                statusText = "A jóváhagyott monitorok megosztása aktív · Közvetlen";
            }
            connectingPicture = false;
            diagnostics.Write(DiagnosticEvent.SessionReady);
            NotifyState();
            return true;
        }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException or ApplicationException or
            System.Net.Sockets.SocketException or DllNotFoundException or EntryPointNotFoundException)
        {
            diagnostics.Write(DiagnosticEvent.P2pFallback, p2pStage, DiagnosticLog.ErrorCode(error),
                (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds));
            if (media == link)
            {
                media = null;
                sharedMonitors = null;
                connectingPicture = false;
                directP2pMultiVideo = false;
                previewTransport = null;
                previewFrameSize = null;
                StopVideo();
                Viewer.Reset();
            }
            link?.Dispose();
            return false;
        }
    }

    private static async Task ReleaseUnusedRelayAsync(InternetSignaling server, string request)
    {
        try
        {
            await server.SendAsync("relay", new Dictionary<string, object>
            {
                ["request"] = request,
                ["phase"] = "end",
                ["user_stopped"] = false,
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
        }
    }

    private void OnDirectVideoFrame(int streamId, byte[] frame)
    {
        lock (directVideoQueueLock)
        {
            var expected = Volatile.Read(ref directExpectedStreamId);
            var queue = directVideoQueue;
            if (queue is null || expected < 0 || (expected == 0
                ? streamId < Volatile.Read(ref directMinExpectedStreamId)
                : streamId != expected))
                return;
            if (directReceiveNeedsKeyFrame && (expected == 0 || !HttpsH264Video.IsKeyFrame(frame, activeVideoCodec)))
                return;
            try { directReceiveNeedsKeyFrame = !queue.TryAdd(frame); }
            catch (InvalidOperationException) { }
        }
    }

    private async Task<string> HandleDirectMultiVideoCommandAsync(DirectShareChannel link, string command)
    {
        var share = sharedMonitors;
        if (closing || media != link || share is null)
            return "ENDED";
        if (command == "OPEN")
            return share.StartResponse;
        var parts = command.Split(' ');
        if (parts.Length == 2 && parts[0] == "END" && parts[1] == share.Id)
        {
            dispatch(() =>
            {
                if (media == link)
                    StopMedia("A társ leállította a megtekintést.", orderly: true);
            });
            return "ENDED";
        }
        if (parts.Length == 2 && parts[0] == "VIDEO_PING" && parts[1] == share.Id)
        {
            lastVideoPing = DateTime.UtcNow;
            return "VIDEO_OK " + RenewVideoMouseLease();
        }
        if (parts.Length == 2 && parts[0] == "VIDEO_READY" && parts[1] == share.Id)
        {
            firstDirectFrameReady?.TrySetResult(true);
            return "VIDEO_OK";
        }
        if (videoStarted && parts.Length >= 3 && parts[0] == "MOUSE" && parts[1] == share.Id)
        {
            var effectiveCommand = command;
            if (parts.Length >= 7)
            {
                var now = Stopwatch.GetTimestamp();
                if (parts.Length != 8 || !(MatchesVideoMouseLease(videoMouseLease, parts[7], now) ||
                    MatchesVideoMouseLease(previousVideoMouseLease, parts[7], now)))
                    return "MOUSE STALE";
                effectiveCommand = string.Join(" ", parts, 0, 7);
            }
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatch(() => tcs.TrySetResult(CapturePicture(effectiveCommand, offerMouse: true)));
            return await tcs.Task.ConfigureAwait(false);
        }
        if (parts.Length != 3 || parts[0] != "VIDEO" || parts[1] != share.Id)
            return "ENDED";

        var requestedH265 = false;
        var quality = VideoQuality.Normal;
        string monitor;
        if (int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
            num > H265MonitorOffset)
        {
            var qualityCode = num / QualityMonitorStride;
            if (qualityCode is 1 or 2)
                quality = (VideoQuality)qualityCode;
            var rem = num % QualityMonitorStride;
            if (rem > H265MonitorOffset)
            {
                requestedH265 = true;
                monitor = (rem - H265MonitorOffset).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                monitor = rem.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        else
        {
            monitor = parts[2];
        }

        var codec = requestedH265 && GStreamerVideo.SupportsH265Encoder() ? VideoCodec.H265 : VideoCodec.H264;
        var bounds = share.ApprovedBounds(monitor);
        if (bounds is null || !GStreamerVideo.SupportsSize(bounds.Value.Size))
            return "VIDEO_UNAVAILABLE";
        var handle = GStreamerVideo.MonitorHandle(bounds.Value);
        videoStarted = false;
        capturedMonitor = null;
        remoteMouse.Release();
        await StopDirectStreamAsync();
        if (media != link || videoLifetime is null)
            return "ENDED";

        var sid = Interlocked.Increment(ref directStreamId);
        var size = bounds.Value.Size;
        capturedMonitor = monitor;
        activeVideoCodec = codec;
        lastKnownCodec = GStreamerVideo.CodecLabel(codec);
        SavePeerCache();
        videoStarted = true;
        lastVideoPing = DateTime.UtcNow;
        dispatch(NotifyState);

        var source = CancellationTokenSource.CreateLinkedTokenSource(videoLifetime.Token);
        directVideoStop = source;
        directVideoWorker = RunDirectStreamAsync(link, source, token =>
            Task.Run(() => GStreamerVideo.Send(handle, size,
                frame => link.SendDataVideoFrame(sid, frame, HttpsH264Video.IsKeyFrame(frame, codec)),
                token, codec, quality), token));

        var codecToken = codec == VideoCodec.H265 ? "H265" : "H264";
        return FormattableString.Invariant($"VIDEO_OK {size.Width} {size.Height} {sid} {codecToken}");
    }

    private async Task<bool> SelectDirectMonitorAsync(DirectShareChannel link, string session, string monitor)
    {
        BlockingCollection<byte[]>? queue = null;
        var queueOwnedByWorker = false;
        try
        {
            await StopDirectStreamAsync();
            if (media != link || videoLifetime is null)
                return false;

            queue = new BlockingCollection<byte[]>(16);
            lock (directVideoQueueLock)
            {
                directVideoQueue = queue;
                directReceiveNeedsKeyFrame = false;
                Volatile.Write(ref directExpectedStreamId, 0);
            }

            string response;
            if (int.TryParse(monitor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
                num > 0 && num < H265MonitorOffset)
            {
                var wantH265 = GStreamerVideo.SupportsH265Decoder();
                var qualityOffset = (int)videoQuality * QualityMonitorStride;
                var encodedMonitor = (qualityOffset + (wantH265 ? H265MonitorOffset : 0) + num)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
                response = await link.SendAsync($"VIDEO {session} {encodedMonitor}");
            }
            else
            {
                response = await link.SendAsync($"VIDEO {session} {monitor}");
            }
            if (media != link || videoLifetime is null || response == "VIDEO_UNAVAILABLE")
                return false;

            var parts = response.Split(' ');
            if ((parts.Length != 4 && parts.Length != 5) || parts[0] != "VIDEO_OK" ||
                !int.TryParse(parts[1], out var width) || !int.TryParse(parts[2], out var height) ||
                !int.TryParse(parts[3], out var sid) || sid < 0)
                throw new IOException("A megosztó nem küldött érvényes monitoradatot.");

            var codec = parts.Length == 5 && string.Equals(parts[4], "H265", StringComparison.Ordinal)
                ? VideoCodec.H265
                : VideoCodec.H264;
            var size = new Size(width, height);
            if (!GStreamerVideo.SupportsSize(size))
                throw new IOException("A megosztott monitor felbontása nem használható.");

            activeVideoCodec = codec;
            videoStarted = true;
            lastKnownCodec = GStreamerVideo.CodecLabel(codec);
            SavePeerCache();

            Volatile.Write(ref directExpectedStreamId, sid);
            Volatile.Write(ref directMinExpectedStreamId, sid + 1);
            var activeQueue = queue;
            queueOwnedByWorker = true;
            var source = CancellationTokenSource.CreateLinkedTokenSource(videoLifetime.Token);
            directVideoStop = source;
            directVideoWorker = RunDirectStreamAsync(link, source, token =>
                Task.Run(() =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        GStreamerVideo.Receive(activeQueue, size, pixels => PostVideoFrame(link, pixels, size, source), token, codec);
                    }
                    finally
                    {
                        lock (directVideoQueueLock)
                        {
                            if (ReferenceEquals(directVideoQueue, activeQueue))
                            {
                                Volatile.Write(ref directExpectedStreamId, -1);
                                directVideoQueue = null;
                            }
                        }
                        activeQueue.Dispose();
                    }
                }));

            previewTransport = size == GStreamerVideo.FullHd ? "Full HD · Közvetlen"
                : $"{size.Width} × {size.Height} · Közvetlen";
            NotifyState();
            return true;
        }
        catch (Exception error) when (IsConnectionError(error) || error is TimeoutException)
        {
            if (connectingPicture)
                throw;
            if (media == link && !closing)
            {
                var role = sharedMonitors is null ? "néző" : "megosztó";
                var codecLabel = GStreamerVideo.CodecLabel(activeVideoCodec);
                var host = ServerHost ?? "ismeretlen";
                var peerLabel = PeerDisplayName ?? "ismeretlen";
                var code = DiagnosticLog.ErrorCode(error);
                StopMedia($"Közvetlen videó indítása · {error.Message}");
                SessionErrorOccurred?.Invoke(new SessionDisconnectInfo
                {
                    Title = "A közvetítés megszakadt",
                    Summary = $"A közvetlen P2P videófolyam indítása nem sikerült: {error.Message}",
                    TechnicalDetails = BuildTechnicalDetails(role, "Közvetlen P2P (WebRTC)", codecLabel,
                        "Videó indítása", code, error, host, peerLabel),
                });
            }
            return false;
        }
        finally
        {
            if (!queueOwnedByWorker && queue is not null)
            {
                lock (directVideoQueueLock)
                {
                    if (ReferenceEquals(directVideoQueue, queue))
                    {
                        Volatile.Write(ref directExpectedStreamId, -1);
                        directVideoQueue = null;
                    }
                }
                queue.Dispose();
            }
        }
    }

    private async Task RunDirectStreamAsync(DirectShareChannel link, CancellationTokenSource source,
        Func<CancellationToken, Task> stream)
    {
        try { await stream(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error) when (IsVideoStartupError(error) || error is CryptographicException or OperationCanceledException)
        {
            if (CurrentVideo(link) && directVideoStop == source)
            {
                if (connectingPicture && firstDirectFrameReady is { } awaitingFirst)
                {
                    awaitingFirst.TrySetException(error);
                    return;
                }
                dispatch(() =>
                {
                    if (!CurrentVideo(link))
                        return;
                    if (connectingPicture && firstDirectFrameReady is { } pendingFirst)
                    {
                        pendingFirst.TrySetException(error);
                        return;
                    }
                    var role = sharedMonitors is null ? "néző" : "megosztó";
                    var codecLabel = GStreamerVideo.CodecLabel(activeVideoCodec);
                    var host = ServerHost ?? "ismeretlen";
                    var peerLabel = PeerDisplayName ?? "ismeretlen";
                    var code = DiagnosticLog.ErrorCode(error);
                    StopMedia($"Közvetlen videó megszakadt · {error.Message}");
                    if (!closing)
                        SessionErrorOccurred?.Invoke(new SessionDisconnectInfo
                        {
                            Title = "A közvetítés megszakadt",
                            Summary = $"A közvetlen P2P videófolyam váratlanul megszakadt: {error.Message}",
                            TechnicalDetails = BuildTechnicalDetails(role, "Közvetlen P2P (WebRTC)", codecLabel,
                                "Videó képátvitel", code, error, host, peerLabel),
                        });
                });
            }
        }
    }

    private async Task StopDirectStreamAsync()
    {
        lock (directVideoQueueLock)
        {
            Volatile.Write(ref directExpectedStreamId, -1);
            var queue = directVideoQueue;
            directVideoQueue = null;
            queue?.CompleteAdding();
        }
        var source = directVideoStop;
        if (source is null)
            return;
        var worker = directVideoWorker;
        directVideoStop = null;
        directVideoWorker = Task.CompletedTask;
        source.Cancel();
        try { await worker; }
        finally { source.Dispose(); }
    }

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
            dispatch(() =>
            {
                if (approved is null)
                    Viewer.ShowRetry(cause.HasValue);
                else
                {
                    statusText = cause.HasValue ? "Képátvitel újrapróbálása…" : "A jóváhagyott monitorok megosztása aktív.";
                    NotifyState();
                }
            });
        };
        relay = link;
        if (approved is not null)
            sharedMonitors = new LocalScreenShare(approved);
        statusText = "Közvetített képátvitel létrehozása…";
        NotifyState();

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
                StartPicture(opening, 1000, multiVideo ? "HTTPS" : useVideo ? "Full HD · HTTPS" : "közvetített kapcsolat",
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
                    Viewer.SetMonitorSwitching(false);
                }
                lastKnownCodec = useVideo ? GStreamerVideo.CodecLabel(activeVideoCodec) : "Állóképes";
                SavePeerCache();
                diagnostics.Write(DiagnosticEvent.SessionReady);
                statusText = useVideo ? $"{GStreamerVideo.CodecLabel(activeVideoCodec)}-videó · HTTPS" : "Élő kép · közvetített kapcsolat";
                NotifyState();
            }
            else
            {
                phase = RelayPhase.Serve;
                statusText = "A jóváhagyott monitorok megosztása aktív.";
                diagnostics.Write(DiagnosticEvent.SessionReady);
                lastKnownCodec = useVideo ? "H.264" : "Állóképes";
                SavePeerCache();
                NotifyState();
                if (fastMouse)
                {
                    mouseWatchdog.Change(150, 150);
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
        var role = sharedMonitors is null ? "néző" : "megosztó";
        var codecLabel = GStreamerVideo.CodecLabel(activeVideoCodec);
        var host = ServerHost ?? "ismeretlen";
        var peerLabel = PeerDisplayName ?? "ismeretlen";
        var step = RelayPhaseName(phase);
        var code = DiagnosticLog.ErrorCode(error);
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
        var summary = ExplainRelayDisconnect(phase, error, code);
        var technical = BuildTechnicalDetails(role, "HTTPS közvetítés", codecLabel, step, code, error, host, peerLabel);
        diagnostics.SessionFailure(detail, error, (int)phase);
        StopMedia(detail);
        RememberDiagnostic(detail);
        if (!closing)
            SessionErrorOccurred?.Invoke(new SessionDisconnectInfo
            {
                Title = "A közvetítés megszakadt",
                Summary = summary,
                TechnicalDetails = technical,
            });
    }

    private static string ExplainRelayDisconnect(RelayPhase phase, Exception error, int code) => code switch
    {
        403 => "A webtárhely tűzfala átmenetileg elutasította a kéréseket (HTTP 403), és az újrapróbálkozás sem járt sikerrel. Pár másodperc múlva újra indíthatod a megtekintést.",
        429 => "A webtárhely túl sok kérést jelzett (HTTP 429). Próbáld meg alacsonyabb képminőséggel (Takarékos) vagy pár másodperc múlva újra.",
        500 or 502 or 503 or 504 => $"A webtárhely átmeneti szerverhibát jelzett (HTTP {code}). Próbáld újra pár másodperc múlva.",
        7 => "A közvetített munkamenet lejárt vagy lezárult a jelzőszerveren (előfordulhat hosszabb hálózati akadásnál vagy ha a másik gépen megszakadt a kapcsolat).",
        1 => "A jelzőszerver túl sokáig nem válaszolt (időtúllépés). Ellenőrizd az internetkapcsolatot, majd próbáld újra.",
        2 => "Hálózati kapcsolat megszakadt a jelzőszerver felé. Ellenőrizd az internetkapcsolatot.",
        5 => "A munkamenet titkosítása hibát jelzett, ezért biztonsági okból lezárult a kapcsolat.",
        8 or 9 or 10 => error.Message,
        _ => $"{RelayPhaseName(phase)} közben váratlan hiba történt: {error.Message}",
    };

    private string BuildTechnicalDetails(string role, string transport, string codec, string phase,
        int code, Exception error, string host, string peerLabel)
    {
        var lines = new List<string>
        {
            $"Verzió: v{PreviewVersion}",
            $"Időpont: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (UTC: {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ})",
            $"Szerepkör: {role} · Társ: {peerLabel}",
            $"Átvitel: {transport} · Kodek: {codec} · Minőség: {videoQuality}",
            $"Szerver: {host}",
            $"Szakasz: {phase} · Hibakód: {code}",
            $"Kivétel: {error.GetType().FullName} (HResult: 0x{error.HResult:X8})",
            $"Üzenet: {error.Message}",
        };
        if (error.InnerException is { } inner)
            lines.Add($"Belső kivétel: {inner.GetType().Name}: {inner.Message}");
        return string.Join(Environment.NewLine, lines);
    }

    private static string RelayPhaseName(RelayPhase phase) => phase switch
    {
        RelayPhase.Runtime => "Videó futtatókörnyezet betöltése",
        RelayPhase.Handshake => "Titkosított kapcsolat létrehozása",
        RelayPhase.OpenMonitor => "Megosztott monitor megnyitása",
        RelayPhase.StartVideo => "Videó indítása",
        RelayPhase.Serve => "Közvetített megosztás",
        RelayPhase.VideoStream => "Videó képátvitel",
        _ => "Képátvitel",
    };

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
            statusText = "Közvetlen képátvitel létrehozása…";
            NotifyState();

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
                StartPicture(opening, 180, useVideo ? "Full HD" : "közvetlen kapcsolat",
                    offerMouse: useVideo, fastMouse: useVideo, videoStream: useVideo);
                if (encoded is not null)
                {
                    var token = videoLifetime!.Token;
                    _ = WatchVideoAsync(link, () => Task.Run(() => GStreamerVideo.Receive(encoded, pixels => PostVideoFrame(link, pixels), token)));
                    if (await link.SendAsync("VIDEO " + opening.Split(' ')[1]) != "VIDEO_OK")
                        throw new IOException("A megosztó nem indította el a Full HD videót.");
                    videoStarted = true;
                }
            }
            diagnostics.Write(DiagnosticEvent.SessionReady);
            statusText = useVideo ? "Full HD H.264 videókapcsolat." :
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
                NotifyState();
            }
        }
    }

    private static async Task PublishMediaDescriptionAsync(InternetSignaling server, string action, string request, string description)
    {
        var result = await server.SendAsync(action, new Dictionary<string, object> { ["request"] = request, ["sdp"] = description });
        if (!result.ok)
            throw new SignalingFailure(action, result.error == "action" ? "a szerverfrissítés hiányzik" : "a szerver elutasította a képátvitelt");
    }

    private static async Task<string> WaitForDescriptionAsync(InternetSignaling server, DirectShareChannel link, string request, bool answer, int timeoutSeconds = 35)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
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
        try
        {
            await link.ServeMouseAsync(command => videoLifetime is not null && !videoStarted ? "MOUSE DENIED"
                : CapturePicture(command, offerMouse: true), () => remoteMouse.Granted);
        }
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
                dispatch(() =>
                {
                    UpdateMouseControls();
                    statusText = "Az egérkapcsolat megszakadt.";
                    NotifyState();
                });
            }
        }
    }

    private void StartPicture(string opening, int interval, string transport, bool allowSharp = false,
        bool offerMouse = false, bool fastMouse = false, bool liveView = false, bool videoStream = false,
        bool useVideoHeartbeat = true, Func<string, string, Task<bool>>? switchMonitor = null)
    {
        if (!Viewer.Start(opening, interval, allowSharp, offerMouse, fastMouse, liveView, videoStream, useVideoHeartbeat, switchMonitor))
            throw new IOException("A megosztás nem indult el.");
        if (Viewer.Active)
        {
            previewTransport = transport;
            NotifyState();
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
            var wasGranted = remoteMouse.Granted;
            var result = remoteMouse.Command(parts, capturedMonitor, capturedMonitor is null ? null : share.ApprovedBounds(capturedMonitor));
            if (remoteMouse.Pending && !wasPending)
                dispatch(AskMousePermission);
            if (remoteMouse.Pending != wasPending || remoteMouse.Granted != wasGranted)
                dispatch(UpdateMouseControls);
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
        dispatch(() =>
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
        });
        return result.Task;
    }

    private const int H265MonitorOffset = 1000;
    private const int QualityMonitorStride = 10000;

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
        var requestedH265 = false;
        var quality = VideoQuality.Normal;
        string monitor;
        if (multiple)
        {
            if (int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
                num > H265MonitorOffset)
            {
                var qualityCode = num / QualityMonitorStride;
                if (qualityCode is 1 or 2)
                    quality = (VideoQuality)qualityCode;
                var rem = num % QualityMonitorStride;
                if (rem > H265MonitorOffset)
                {
                    requestedH265 = true;
                    monitor = (rem - H265MonitorOffset).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    monitor = rem.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            else
            {
                monitor = parts[2];
            }
        }
        else
        {
            monitor = share.StartResponse.Split(' ')[2];
        }
        var codec = requestedH265 && GStreamerVideo.SupportsH265Encoder() ? VideoCodec.H265 : VideoCodec.H264;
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
        activeVideoCodec = codec;
        lastKnownCodec = GStreamerVideo.CodecLabel(codec);
        SavePeerCache();
        videoStarted = true;
        NotifyState();
        StartRelayStream(link, (_, token) => HttpsH264Video.SendAsync(link, handle, size, token, codec, quality));
        if (requestedH265)
        {
            var codecToken = codec == VideoCodec.H265 ? "H265" : "H264";
            return FormattableString.Invariant($"VIDEO_OK {size.Width} {size.Height} {after} {codecToken}");
        }
        return multiple ? FormattableString.Invariant($"VIDEO_OK {size.Width} {size.Height} {after}") : "VIDEO_OK";
    }

    private async Task<bool> SelectRelayMonitorAsync(HttpsShareChannel link, string session, string? monitor)
    {
        try
        {
            await StopRelayStreamAsync();
            if (relay != link || videoLifetime is null)
                return false;
            string response;
            if (monitor is not null &&
                int.TryParse(monitor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
                num > 0 && num < H265MonitorOffset)
            {
                var wantH265 = GStreamerVideo.SupportsH265Decoder();
                var qualityOffset = (int)videoQuality * QualityMonitorStride;
                var candidates = new List<string>(3);
                if (qualityOffset > 0 && wantH265)
                    candidates.Add((qualityOffset + H265MonitorOffset + num).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (qualityOffset > 0 && !wantH265)
                    candidates.Add((qualityOffset + num).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (wantH265)
                    candidates.Add((H265MonitorOffset + num).ToString(System.Globalization.CultureInfo.InvariantCulture));
                candidates.Add(monitor);

                response = "VIDEO_UNAVAILABLE";
                foreach (var candidate in candidates)
                {
                    response = await link.SendAsync($"VIDEO {session} {candidate}");
                    if (relay != link || videoLifetime is null)
                        return false;
                    if (response.StartsWith("VIDEO_OK", StringComparison.Ordinal))
                        break;
                }
            }
            else
            {
                response = await link.SendAsync(monitor is null ? $"VIDEO {session}" : $"VIDEO {session} {monitor}");
            }
            if (relay != link || videoLifetime is null || response == "VIDEO_UNAVAILABLE")
                return false;
            var size = GStreamerVideo.FullHd;
            var after = 0;
            var codec = VideoCodec.H264;
            var parts = response.Split(' ');
            if (monitor is not null)
            {
                if ((parts.Length != 4 && parts.Length != 5) || parts[0] != "VIDEO_OK" || !int.TryParse(parts[1], out var width) ||
                    !int.TryParse(parts[2], out var height) || !int.TryParse(parts[3], out after) || after < 0)
                    throw new IOException("A megosztó nem küldött érvényes monitoradatot.");
                if (parts.Length == 5 && string.Equals(parts[4], "H265", StringComparison.Ordinal))
                    codec = VideoCodec.H265;
                size = new Size(width, height);
                if (!GStreamerVideo.SupportsSize(size))
                    throw new IOException("A megosztott monitor felbontása nem használható.");
            }
            else if (response != "VIDEO_OK")
                return false;
            activeVideoCodec = codec;
            videoStarted = true;
            lastKnownCodec = GStreamerVideo.CodecLabel(codec);
            SavePeerCache();
            StartRelayStream(link, (source, token) => HttpsH264Video.ReceiveAsync(link, after, size,
                pixels => PostVideoFrame(link, pixels, size, source), token, codec));
            previewTransport = size == GStreamerVideo.FullHd ? "Full HD · HTTPS"
                : $"{size.Width} × {size.Height} · HTTPS";
            NotifyState();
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
                dispatch(() => ReportRelayFailure(RelayPhase.VideoStream, error));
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
        mouseWatchdog.Change(150, 150);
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
            dispatch(() =>
            {
                if (CurrentVideo(link) && link is HttpsShareChannel)
                    ReportRelayFailure(RelayPhase.VideoStream, error);
                else if (CurrentVideo(link))
                    StopMedia($"A H.264-videó megszakadt. {error.Message}");
            });
        }
    }

    private bool CurrentVideo(object link) => !closing && (ReferenceEquals(media, link) || ReferenceEquals(relay, link));

    private void PostVideoFrame(object link, byte[] pixels) => PostVideoFrame(link, pixels, GStreamerVideo.FullHd);

    private void PostVideoFrame(object link, byte[] pixels, Size size, CancellationTokenSource? source = null)
    {
        var activeSource = link is HttpsShareChannel ? relayVideoStop : directVideoStop;
        if (!CurrentVideo(link) || (source is not null && activeSource != source) ||
            Interlocked.CompareExchange(ref postedVideoFrame, 1, 0) != 0)
            return;
        var required = size.Width * size.Height * 4;
        if (videoFrameBuffer is null || videoFrameBuffer.Length != required)
            videoFrameBuffer = new byte[required];
        var buffer = videoFrameBuffer;
        Buffer.BlockCopy(pixels, 0, buffer, 0, required);
        dispatch(() =>
        {
            try
            {
                var currentSource = link is HttpsShareChannel ? relayVideoStop : directVideoStop;
                if (CurrentVideo(link) && (source is null || currentSource == source))
                {
                    Viewer.PresentVideoPixels(buffer, size.Width, size.Height);
                    if (ReferenceEquals(media, link))
                        firstDirectFrameReady?.TrySetResult(true);
                    if (previewFrameSize != size)
                    {
                        previewFrameSize = size;
                        NotifyState();
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref postedVideoFrame, 0);
            }
        });
    }

    private void StopVideo()
    {
        _ = StopRelayStreamAsync();
        _ = StopDirectStreamAsync();
        directP2pMultiVideo = false;
        activeDirectRequestId = null;
        activeDirectApproved = null;
        directFallbackGraceUntil = DateTime.MinValue;
        firstDirectFrameReady?.TrySetCanceled();
        firstDirectFrameReady = null;
        var video = videoLifetime;
        videoLifetime = null;
        videoStarted = false;
        activeVideoCodec = VideoCodec.H264;
        videoMouseLease = previousVideoMouseLease = null;
        video?.Cancel();
        video?.Dispose();
    }

    private void UpdateMouseControls()
    {
        if (!remoteMouse.Pending && mouseApproval)
            CancelActiveApproval();
        NotifyState();
    }

    private async void AskMousePermission()
    {
        if (closing || !remoteMouse.Pending || mouseApproval || approvalInProgress)
            return;
        mouseApproval = true;
        var answer = await RequestApprovalAsync(new ApprovalRequest
        {
            Kind = ApprovalKind.Mouse,
            Title = "Egérkezelési kérelem",
            Message = $"{PeerDisplayName} egérkezelést kér a megosztott monitoron.",
        });
        mouseApproval = false;
        remoteMouse.Decide(answer.Accepted);
        if (!closing)
            UpdateMouseControls();
    }

    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs args)
    {
        if (args.Reason != Microsoft.Win32.SessionSwitchReason.SessionLock || closing)
            return;
        dispatch(() =>
        {
            if (Sharing)
            {
                diagnostics.Write(DiagnosticEvent.WindowsLocked);
                StopMedia("A Windows zárolása leállította a megosztást.");
            }
        });
    }

    private void MarkUserStop()
    {
        if (relay is not null)
            relay.UserStopped = true;
        if (media is not null)
            media.SendBye();
    }

    private void HandleViewerEnded(string message)
    {
        var orderly = relay?.UserStopped == true || media?.PeerStopped == true ||
            string.Equals(message, "A megtekintés befejeződött.", StringComparison.Ordinal);
        var wasDirect = media is not null;
        var transport = wasDirect ? "Közvetlen P2P (WebRTC)" : "HTTPS közvetítés";
        var codecLabel = GStreamerVideo.CodecLabel(activeVideoCodec);
        var peerLabel = PeerDisplayName ?? "ismeretlen";
        var host = ServerHost ?? "ismeretlen";
        var directState = media?.DiagnosticState;
        var finalMessage = media?.PeerStopped == true ? "A társ leállította a képernyőmegosztást." : message;
        StopMedia(finalMessage, orderly: orderly);
        if (!orderly && !closing)
        {
            var techError = directState is not null
                ? new IOException($"{message} ({directState})")
                : new IOException(message);
            SessionErrorOccurred?.Invoke(new SessionDisconnectInfo
            {
                Title = "A közvetítés megszakadt",
                Summary = $"{message} Pár másodperc múlva újra indíthatod a megtekintést.",
                TechnicalDetails = BuildTechnicalDetails("néző", transport, codecLabel,
                    "Néző kapcsolat", 2, techError, host, peerLabel),
            });
        }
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
        mouseWatchdog.Change(Timeout.Infinite, Timeout.Infinite);
        connectingPicture = false;
        previewTransport = null;
        previewFrameSize = null;
        Viewer.Reset();
        link?.Dispose();
        relayLink?.Dispose();
        statusText = message;
        if (!closing)
            NotifyState();
    }

    private void BeginViewDiagnostics()
    {
        peerFailureSince = DateTimeOffset.UtcNow;
        lastDiagnostic = null;
        ClearPeerFailure();
    }

    private void ClearPeerFailure()
    {
        peerFailureText = null;
        peerFailureRecord = null;
        nextPeerFailureRead = DateTime.MinValue;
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
                if (peerFailureRecord is not null)
                {
                    ClearPeerFailure();
                    NotifyState();
                }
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
            peerFailureText = $"A társ legutóbbi képátviteli hibája ({when.ToLocalTime():MM.dd. HH:mm:ss})\r\n" +
                $"{RelayPhaseName((RelayPhase)phase)} · {reason}";
            peerFailureRecord = line;
            NotifyState();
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

    private void PrepareVideo()
    {
        if (h264Runtime is null)
            throw new IOException("A GStreamer futtatókörnyezet nem érhető el.");
        GStreamerPipeline.Initialize(h264Runtime);
        videoLifetime = new CancellationTokenSource();
    }

    private static string? FindVideoRuntime()
    {
        var path = Environment.GetEnvironmentVariable("TARSNEZET_GSTREAMER");
        var portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gstreamer");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, "bin", "gstreamer-1.0-0.dll")))
            return path;
        return File.Exists(Path.Combine(portable, "bin", "gstreamer-1.0-0.dll")) ? portable : null;
    }

    private static bool IsVideoStartupError(Exception error) =>
        error is IOException or ExternalException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static bool IsConnectionError(Exception error) =>
        error is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or CryptographicException
            or InvalidOperationException or ArgumentException;

    private void ReportFailure(Exception error, string message)
    {
        if (closing)
            return;
        var diagnostic = error is SignalingFailure ? error.Message : error.GetType().Name;
        RememberDiagnostic(diagnostic);
        statusText = $"{message} {diagnostic}";
    }

    private void RememberDiagnostic(string diagnostic) => lastDiagnostic = diagnostic;

    private static string Explain(string? error) => error switch
    {
        "invite" => "A belépési kulcs hibás.",
        "code" => "A párosítókód hibás, lejárt vagy már felhasználták.",
        "retry" => "Túl sok kódpróbálkozás. Várj egy percet.",
        "paired" => "Ez a gép már társítva van veled.",
        "full" => "Elérted a társítható gépek maximális számát.",
        "unpaired" => "Előbb társítani kell a két gépet.",
        "offline" => "A társ jelenleg nem érhető el.",
        "busy" => "Már folyamatban van egy kérés.",
        "request" => "Ez a kérés már lejárt vagy megválaszolták.",
        _ => "A központ elutasította a műveletet.",
    };

    private void NotifyState() => StateChanged?.Invoke();

    public void Dispose()
    {
        closing = true;
        CancelActiveApproval();
        diagnostics.Write(DiagnosticEvent.AppClosed);
        diagnostics.EndSession();
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        pollTimer.Dispose();
        mouseWatchdog.Dispose();
        remoteMouse.Revoke();
        StopVideo();
        Viewer.Dispose();
        media?.Dispose();
        relay?.Dispose();
        client?.Dispose();
    }
}
