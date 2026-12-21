using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Tarsnezet.Preview;

internal enum DiagnosticEvent
{
    LoggingStarted, LoggingStopped, Connected, SignalingError, SignalingRecovered,
    SessionStarted, SessionReady, SessionError, SessionEnded, AppClosed,
    MonitorSelected, SourceUnavailable, FrameStats, FrameError, FrameEnded, LocalStop, WindowsLocked,
    P2pConnected, P2pFallback,
}

internal sealed class DiagnosticLog
{
    private const int MaxFileBytes = 128 * 1024;
    private const int MaxPending = 200;
    private static readonly object FileLock = new();
    private readonly string path;
    private readonly string settingsPath;
    private readonly Queue<string> pending = new();
    private bool uploading;
    private bool serverEnabled;
    private int serverGeneration;
    private DateTime nextUpload;
    private DateTime retryUploadAfter;
    private Stopwatch? session;
    private string role = "none";
    private int frames;
    private long lastSample;
    private bool sampleNextFrame;
    private DateTimeOffset visibleSince;

    public DiagnosticLog(string directory)
    {
        StartedAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        visibleSince = StartedAt;
        path = Path.Combine(directory, "diagnostics.log");
        settingsPath = Path.Combine(directory, "diagnostics.settings");
        Enabled = true;
        try
        {
            if (File.Exists(settingsPath))
            {
                var setting = File.ReadAllText(settingsPath);
                Enabled = setting != "off";
                serverEnabled = setting == "server";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocalError = "A naplóbeállítások beolvasása nem sikerült.";
        }
    }

    public bool Enabled { get; private set; }
    public DateTimeOffset StartedAt { get; }
    public bool ServerEnabled => serverEnabled;
    public string? LocalError { get; private set; }
    public string? ServerStatus { get; private set; }
    public string? LatestSessionFailure { get; private set; }
    public event Action? FailureQueued;

    public void SessionFailure(string detail, Exception error, int phase)
    {
        LatestSessionFailure = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {role}\r\n{detail}";
        Write(DiagnosticEvent.SessionError, ErrorCode(error), phase);
    }

    public void Configure(bool enabled, bool upload)
    {
        if (Enabled && !enabled)
            Write(DiagnosticEvent.LoggingStopped);
        if (!enabled || !upload)
            ResetServer();
        serverEnabled = enabled && upload;
        if (serverEnabled)
            nextUpload = DateTime.MinValue;
        if (enabled && !Enabled)
        {
            Enabled = true;
            sampleNextFrame = true;
            Write(DiagnosticEvent.LoggingStarted);
        }
        Enabled = enabled;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, serverEnabled ? "server" : Enabled ? "local" : "off");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocalError = "A naplóbeállítások mentése nem sikerült.";
        }
    }

    public void StartSession(bool viewer, bool relay)
    {
        role = viewer ? (relay ? "viewer_https" : "viewer_direct") : (relay ? "host_https" : "host_direct");
        session = Stopwatch.StartNew();
        frames = 0;
        sampleNextFrame = true;
        Write(DiagnosticEvent.SessionStarted);
    }

    public void EndSession()
    {
        if (session is null)
            return;
        Write(DiagnosticEvent.SessionEnded, (int)session.Elapsed.TotalSeconds, frames);
        session = null;
        role = "none";
    }

    public void Frame(int width, int height)
    {
        if (!Enabled || session is null)
            return;
        ++frames;
        var elapsed = session.ElapsedMilliseconds / 1000;
        if (!sampleNextFrame && elapsed - lastSample < 30)
            return;
        sampleNextFrame = false;
        lastSample = elapsed;
        Write(DiagnosticEvent.FrameStats, frames, width, height);
    }

    public void SelectMonitor(int number)
    {
        sampleNextFrame = true;
        Write(DiagnosticEvent.MonitorSelected, number);
    }

    public void Write(DiagnosticEvent kind, int first = 0, int second = 0, int third = 0)
    {
        if (!Enabled)
            return;
        // Only fixed event names, roles and numeric measurements enter the log.
        var line = FormattableString.Invariant($"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {role} {kind} {first} {second} {third}");
        try
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length >= MaxFileBytes)
                    File.Delete(path);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            LocalError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocalError = "A helyi napló írása nem sikerült.";
        }
        if (serverEnabled)
        {
            if (pending.Count == MaxPending)
                pending.Dequeue();
            pending.Enqueue(line);
            if (kind == DiagnosticEvent.SessionError)
                FailureQueued?.Invoke();
        }
    }

    public string Read()
    {
        try
        {
            lock (FileLock)
                return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocalError = "A helyi napló olvasása nem sikerült.";
            return "";
        }
    }

    public void ClearView(DateTimeOffset since)
    {
        visibleSince = since;
        LatestSessionFailure = null;
    }

    public string ReadEntries(bool archived)
    {
        return string.Join(Environment.NewLine,
            SelectEntries(Read().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries), archived));
    }

    public string[] SelectEntries(IEnumerable<string> lines, bool archived) =>
        lines.Where(line => TryReadTimestamp(line, out var when) && (archived ? when < visibleSince : when >= visibleSince)).ToArray();

    public static bool TryReadTimestamp(string line, out DateTimeOffset when)
    {
        var end = line.IndexOf(' ');
        when = default;
        return end > 0 && DateTimeOffset.TryParseExact(line.Substring(0, end), "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when);
    }

    public void ResetServer()
    {
        pending.Clear();
        ++serverGeneration;
        ServerStatus = null;
        nextUpload = DateTime.MinValue;
        retryUploadAfter = DateTime.MinValue;
    }

    public async Task UploadAsync(InternetSignaling? server)
    {
        var now = DateTime.UtcNow;
        if (!serverEnabled || uploading || pending.Count == 0 || server is null || now < retryUploadAfter ||
            (now < nextUpload && !pending.Any(IsSessionError)))
            return;
        uploading = true;
        nextUpload = now.AddSeconds(10);
        var generation = serverGeneration;
        try
        {
            do
            {
                var batch = pending.Take(40).ToArray();
                var result = await server.SendAsync("diagnostics_store", new() { ["lines"] = batch });
                if (!serverEnabled || generation != serverGeneration)
                    return;
                if (!result.ok)
                {
                    ServerStatus = "A szerveren a naplófeltöltés nem érhető el.";
                    retryUploadAfter = DateTime.UtcNow.AddMinutes(1);
                    return;
                }
                // Acknowledge the batch even if the queue rolled over while it was in flight.
                var sent = new HashSet<string>(batch);
                while (pending.Count > 0 && sent.Contains(pending.Peek()))
                    pending.Dequeue();
                ServerStatus = "A napló elküldve.";
            } while (pending.Any(IsSessionError));
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or HttpRequestException)
        {
            if (serverEnabled && generation == serverGeneration)
            {
                ServerStatus = "A feltöltés később újrapróbálkozik.";
                retryUploadAfter = DateTime.UtcNow.AddSeconds(5);
            }
        }
        finally
        {
            uploading = false;
        }
    }

    private static bool IsSessionError(string line) => line.Contains(" SessionError ");

    public static int ErrorCode(Exception error) => error switch
    {
        SignalingFailure signal => signal.DiagnosticCode,
        VideoRuntimeFailure runtime => runtime.DiagnosticCode,
        TimeoutException or TaskCanceledException => 1,
        HttpRequestException or System.Net.Sockets.SocketException => 2,
        FormatException or ArgumentException => 3,
        System.Runtime.InteropServices.ExternalException => 4,
        System.Security.Cryptography.CryptographicException => 5,
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException => 8,
        _ => 6,
    };
}
