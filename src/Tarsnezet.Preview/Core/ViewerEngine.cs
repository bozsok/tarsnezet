using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tarsnezet.Preview.Core;

internal enum ViewerMouseState
{
    Unavailable,
    Idle,
    Pending,
    Granted,
}

internal sealed class ViewerEngine : IDisposable
{
    private const int SharpFrameInterval = 3500;
    private const int LiveReadInterval = 190;
    private const string RetryMessage = "Képátvitel újrapróbálása…";
    private const string MouseBlockedMessage = "A Windows nem hajtotta végre az egérműveletet.";

    private readonly Func<string, Task<string>> send;
    private readonly Func<string, Task<string>>? sendMouse;
    private readonly Func<string, Task<string>>? readLive;
    private readonly Action<string> ended;
    private readonly DiagnosticLog? diagnostics;
    private readonly Action? localStopping;
    private readonly Action<Action> dispatch;

    private readonly System.Threading.Timer frameTimer;
    private readonly System.Threading.Timer mouseTimer;

    private readonly List<string> monitors = new();
    private readonly LinkedList<(string Command, DateTime Expires)> pointerEvents = new();

    private string? session;
    private string? monitor;
    private bool fetching;
    private bool streaming;
    private bool videoHeartbeat;
    private bool videoHeartbeatTimedOut;
    private Func<string, string, Task<bool>>? selectVideoMonitor;
    private bool selectingMonitor;
    private string? videoMouseLease;
    private bool sendingMouse;
    private bool frameWaiting;
    private bool fastMouse;
    private bool liveAvailable;
    private bool interactive;
    private bool cursorVisible = true;
    private bool sharpChecked;
    private bool allowSharp;
    private bool offerMouse;
    private DateTime lastLivePicture;
    private DateTime liveRetryAfter;
    private bool dragging;
    private string? mouseGrant;
    private bool mousePending;
    private string? mouseRequest;
    private DateTime nextHold;
    private DateTime nextMouseStatus;
    private DateTime nextInteractiveFrame;
    private int normalFrameInterval;
    private int activeFrameInterval = Timeout.Infinite;
    private string sourceStatus = "";
    private bool hasImage;
    private bool isWindowFocused = true;
    private bool disposed;

    public ViewerEngine(
        Func<string, Task<string>> send,
        Action<string> ended,
        Action<Action> dispatch,
        DiagnosticLog? diagnostics = null,
        Func<string, Task<string>>? sendMouse = null,
        Func<string, Task<string>>? readLive = null,
        Action? localStopping = null)
    {
        this.send = send;
        this.ended = ended;
        this.dispatch = dispatch;
        this.diagnostics = diagnostics;
        this.sendMouse = sendMouse;
        this.readLive = readLive;
        this.localStopping = localStopping;

        frameTimer = new System.Threading.Timer(_ =>
        {
            if (disposed) return;
            dispatch(() =>
            {
                if (disposed || session is null) return;
                UpdatePreviewMode();
                _ = RefreshFrameAsync();
            });
        }, null, Timeout.Infinite, Timeout.Infinite);

        mouseTimer = new System.Threading.Timer(_ =>
        {
            if (disposed) return;
            dispatch(() =>
            {
                if (disposed || session is null) return;
                if (dragging && !isWindowFocused)
                    CancelDrag(release: true);
                _ = ProcessMouseAsync();
            });
        }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool Active => session is not null;
    public bool IsStreaming => streaming;
    public bool SelectingMonitor => selectingMonitor;
    public bool ShowSharpOption => allowSharp && !streaming;
    public bool SharpEnabled => sharpChecked;
    public bool InteractiveLiveMode => interactive;
    public bool MouseControlAvailable => offerMouse;
    public bool CursorVisible => cursorVisible;
    public string? SelectedMonitor => monitor;
    public IReadOnlyList<string> Monitors => monitors;
    public string SourceStatus => sourceStatus;
    public bool IsDragging => dragging;

    public ViewerMouseState MouseState =>
        !offerMouse ? ViewerMouseState.Unavailable
        : mousePending ? ViewerMouseState.Pending
        : mouseGrant is not null ? ViewerMouseState.Granted
        : ViewerMouseState.Idle;

    public event Action? StateChanged;
    public event Action<byte[], int, int>? VideoFrameReady;
    public event Action<byte[], int, int>? SnapshotFrameReady;
    public event Action? FrameCleared;

    public void SetWindowFocused(bool focused)
    {
        isWindowFocused = focused;
        if (!focused && dragging)
            CancelDrag(release: true);
    }

    public void SetCursorVisible(bool visible) => cursorVisible = visible;

    public void SetSharp(bool enabled)
    {
        if (sharpChecked == enabled)
            return;
        sharpChecked = enabled;
        UpdatePreviewMode();
        if (Active && !streaming)
            _ = RefreshFrameAsync();
        NotifyState();
    }

    public void Reset() => ClosePreview();

    public void ShowRetry(bool enabled)
    {
        if (enabled)
            CancelDrag(release: true);
        if (enabled || sourceStatus == RetryMessage)
        {
            sourceStatus = enabled ? RetryMessage : "";
            NotifyState();
        }
    }

    public bool Start(string response, int frameInterval = 180, bool allowSharp = false, bool offerMouse = false,
        bool fastPointer = false, bool allowLive = false, bool videoStream = false, bool useVideoHeartbeat = true,
        Func<string, string, Task<bool>>? switchMonitor = null)
    {
        var items = response.Split(' ');
        if (items.Length < 3 || items[0] != "ALLOWED" || !Guid.TryParseExact(items[1], "N", out _))
            return false;

        normalFrameInterval = frameInterval;
        streaming = videoStream;
        selectVideoMonitor = switchMonitor;
        selectingMonitor = switchMonitor is not null;
        videoHeartbeat = videoStream && useVideoHeartbeat;
        videoHeartbeatTimedOut = false;
        this.allowSharp = allowSharp;
        sharpChecked = false;
        this.offerMouse = offerMouse;
        fastMouse = fastPointer && sendMouse is not null;
        liveAvailable = allowLive && fastMouse && readLive is not null;
        liveRetryAfter = DateTime.MinValue;
        sourceStatus = "";
        session = items[1];

        monitors.Clear();
        monitors.AddRange(items.Skip(2).OrderBy(number => int.TryParse(number, out var value) ? value : int.MaxValue));
        monitor = items[2];
        diagnostics?.SelectMonitor(int.TryParse(monitor, out var initialNumber) ? initialNumber : 0);

        UpdatePreviewMode();
        var framePeriod = streaming ? 1500 : frameInterval;
        var mousePeriod = streaming && fastMouse && !videoHeartbeat ? 50 : 170;

        if (!streaming || videoHeartbeat)
        {
            activeFrameInterval = framePeriod;
            frameTimer.Change(0, framePeriod);
        }
        else
        {
            activeFrameInterval = Timeout.Infinite;
        }
        if (offerMouse)
            mouseTimer.Change(mousePeriod, mousePeriod);

        NotifyState();
        return true;
    }

    public async Task SelectMonitorAsync(string number, bool forceReload = false)
    {
        if (!Active || (!forceReload && monitor == number) || selectingMonitor || !monitors.Contains(number))
            return;
        monitor = number;
        CancelDrag(release: true);
        diagnostics?.SelectMonitor(int.TryParse(number, out var monitorNumber) ? monitorNumber : 0);
        sourceStatus = "";
        ClearFrame();
        NotifyState();

        if (!streaming)
        {
            _ = RefreshFrameAsync();
            return;
        }
        if (selectVideoMonitor is { } select && session is { } id)
        {
            SetMonitorSwitching(true);
            sourceStatus = forceReload ? "Minőség frissítése…" : "Monitorváltás…";
            NotifyState();
            var changed = await select(id, number);
            if (id == session && !disposed)
            {
                SetMonitorSwitching(false);
                sourceStatus = changed ? "" : "Ez a monitor jelenleg nem érhető el.";
                NotifyState();
            }
        }
    }

    public void SetMonitorSwitching(bool active)
    {
        selectingMonitor = active;
        NotifyState();
    }

    public async Task ToggleMouseControlAsync()
    {
        if (!Active || !offerMouse)
            return;
        var wasInteractive = interactive;
        mouseRequest = mouseGrant is not null || mousePending ? "STOP" : "ASK";
        CancelDrag(release: false);
        mouseGrant = null;
        mousePending = false;
        UpdatePreviewMode();
        if (wasInteractive != interactive)
            _ = RefreshFrameAsync();
        NotifyState();
        await ProcessMouseAsync();
    }

    public void OnPointerMove(int normX, int normY) => QueuePointer(normX, normY, "MOVE");

    public async Task OnLeftDownAsync(int normX, int normY)
    {
        if (!fastMouse)
        {
            if (QueuePointer(normX, normY, "LEFT"))
                await ProcessMouseAsync();
            return;
        }
        if (!QueuePointer(normX, normY, "LDOWN"))
            return;
        dragging = true;
        nextHold = DateTime.UtcNow.AddMilliseconds(550);
        await ProcessMouseAsync();
    }

    public async Task OnLeftUpAsync(int normX, int normY, bool insideImage)
    {
        if (!dragging)
            return;
        if (insideImage)
        {
            if (!QueuePointer(normX, normY, "LUP"))
                QueueRelease();
        }
        else
        {
            QueueRelease();
        }
        dragging = false;
        await ProcessMouseAsync();
    }

    public async Task OnRightClickAsync(int normX, int normY)
    {
        if (QueuePointer(normX, normY, "RIGHT"))
            await ProcessMouseAsync();
    }

    public async Task OnWheelAsync(int normX, int normY, int delta)
    {
        if (delta == 0)
            return;
        if (QueuePointer(normX, normY, delta > 0 ? "UP" : "DOWN"))
            await ProcessMouseAsync();
    }

    public void OnMouseCaptureLost()
    {
        if (dragging)
            CancelDrag(release: true);
    }

    public async Task StopAsync(string message)
    {
        var id = session;
        if (id is null)
            return;
        localStopping?.Invoke();
        diagnostics?.Write(DiagnosticEvent.LocalStop);
        var video = streaming;
        ClosePreview();
        if (!video)
            ended(message);
        try
        {
            var notification = send("END " + id);
            if (video)
                await Task.WhenAny(notification, Task.Delay(1500));
            if (notification.IsCompleted || !video)
                await notification;
        }
        catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (video)
                ended(message);
        }
    }

    public void PresentVideoPixels(byte[] pixels, int width, int height)
    {
        if (!Active || !streaming)
            return;
        hasImage = true;
        VideoFrameReady?.Invoke(pixels, width, height);
        diagnostics?.Frame(width, height);
    }

    private async Task RefreshFrameAsync()
    {
        var id = session;
        var selected = monitor;
        if (id is null || selected is null)
            return;
        if (streaming && !videoHeartbeat)
            return;
        if (fetching || (!fastMouse && sendingMouse))
        {
            frameWaiting = true;
            return;
        }

        frameWaiting = false;
        fetching = true;
        if (streaming)
        {
            try
            {
                var response = await send("VIDEO_PING " + id);
                if (id == session)
                {
                    const string prefix = "VIDEO_OK ";
                    if (response.StartsWith(prefix, StringComparison.Ordinal) &&
                        Guid.TryParseExact(response.Substring(prefix.Length), "N", out _))
                    {
                        videoMouseLease = response.Substring(prefix.Length);
                        videoHeartbeatTimedOut = false;
                    }
                    else
                    {
                        diagnostics?.Write(DiagnosticEvent.FrameEnded, 7);
                        ended("A videó leállt.");
                    }
                }
            }
            catch (TimeoutException error)
            {
                if (id == session)
                {
                    diagnostics?.Write(DiagnosticEvent.FrameError, DiagnosticLog.ErrorCode(error), videoHeartbeatTimedOut ? 2 : 1);
                    if (videoHeartbeatTimedOut)
                        ended("A videó kapcsolata nem válaszol.");
                    else
                        videoHeartbeatTimedOut = true;
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                if (id == session)
                {
                    diagnostics?.Write(DiagnosticEvent.FrameError, DiagnosticLog.ErrorCode(error));
                    ended("A videó kapcsolata megszakadt.");
                }
            }
            finally { fetching = false; }
            return;
        }

        var live = interactive;
        try
        {
            var sharper = sharpChecked && !live;
            var quality = sharper ? " SHARP" : "";
            var command = $"FRAME {id} {selected} {(cursorVisible ? "1" : "0")}{quality}";
            var response = await (live ? readLive! : send)(command);
            if (id != session || selected != monitor)
                return;
            if (live != interactive || (!live && sharper != sharpChecked))
                return;
            if (live && response == "LIVE_WAIT")
            {
                if (DateTime.UtcNow - lastLivePicture >= TimeSpan.FromSeconds(3))
                    FallBackToSnapshots();
                return;
            }
            if (response == "UNAVAILABLE")
            {
                diagnostics?.Write(DiagnosticEvent.SourceUnavailable, int.TryParse(selected, out var number) ? number : 0);
                ClearFrame();
                monitor = null;
                monitors.Remove(selected);
                sourceStatus = $"A(z) {selected}. monitor nem érhető el.";
                NotifyState();
                return;
            }
            if (!response.StartsWith("IMAGE ", StringComparison.Ordinal))
            {
                diagnostics?.Write(DiagnosticEvent.FrameEnded, response == "ERROR" ? 4 : 7);
                ClosePreview();
                ended("A megosztás leállt. A folytatáshoz küldj új kérést.");
                return;
            }

            var bytes = Convert.FromBase64String(response.Substring(6));
            int w, h;
            using (var ms = new MemoryStream(bytes))
            using (var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false))
            {
                w = img.Width;
                h = img.Height;
            }
            hasImage = true;
            SnapshotFrameReady?.Invoke(bytes, w, h);
            if (live)
                lastLivePicture = DateTime.UtcNow;
            diagnostics?.Frame(w, h);
        }
        catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException or
                                      UnauthorizedAccessException or FormatException or ArgumentException or
                                      System.Security.Cryptography.CryptographicException)
        {
            if (id == session && live == interactive)
            {
                if (live)
                    FallBackToSnapshots();
                else
                {
                    diagnostics?.Write(DiagnosticEvent.FrameError, DiagnosticLog.ErrorCode(error));
                    ClosePreview();
                    ended("Megszakadt a képátvitel. Küldhetsz új kérést.");
                }
            }
        }
        finally
        {
            fetching = false;
        }
    }

    private bool QueuePointer(int normX, int normY, string action)
    {
        if (mouseGrant is null || monitor is null || sourceStatus == RetryMessage || !isWindowFocused || !hasImage)
            return false;
        var x = Math.Min(10000, Math.Max(0, normX));
        var y = Math.Min(10000, Math.Max(0, normY));
        var command = FormattableString.Invariant($"{mouseGrant} {monitor} {x} {y} {action}");
        if (pointerEvents.Last is { } last && last.Value.Command.EndsWith(" MOVE", StringComparison.Ordinal))
            pointerEvents.RemoveLast();
        if (pointerEvents.Count >= 24)
        {
            if (action != "MOVE")
                CancelDrag(release: true);
            return false;
        }
        pointerEvents.AddLast((command, DateTime.UtcNow.AddSeconds(2)));
        return true;
    }

    private void QueueRelease()
    {
        if (mouseGrant is not null && fastMouse)
            pointerEvents.AddLast((mouseGrant + " RELEASE", DateTime.MaxValue));
    }

    private void CancelDrag(bool release)
    {
        var wasDragging = dragging || pointerEvents.Any(item =>
            item.Command.EndsWith(" LUP", StringComparison.Ordinal) || item.Command.EndsWith(" RELEASE", StringComparison.Ordinal));
        dragging = false;
        pointerEvents.Clear();
        if (wasDragging && release)
            QueueRelease();
    }

    private async Task ProcessMouseAsync()
    {
        var id = session;
        if (id is null || sendingMouse || (!fastMouse && fetching))
            return;
        var command = mouseRequest;
        while (command is null && pointerEvents.First is { } pending)
        {
            pointerEvents.RemoveFirst();
            if (pending.Value.Command.EndsWith(" RELEASE", StringComparison.Ordinal) ||
                (DateTime.UtcNow < pending.Value.Expires && sourceStatus != RetryMessage && hasImage && isWindowFocused))
                command = pending.Value.Command;
        }
        if (command is null && dragging && mouseGrant is not null && monitor is not null && DateTime.UtcNow >= nextHold)
        {
            command = $"{mouseGrant} {monitor} 0 0 HOLD";
            nextHold = DateTime.UtcNow.AddMilliseconds(550);
        }
        if (command is null && (mousePending || mouseGrant is not null) && DateTime.UtcNow >= nextMouseStatus)
            command = "STATUS";
        if (command is null)
            return;
        if (command == "STATUS")
            nextMouseStatus = DateTime.UtcNow.AddSeconds(2);
        var wireCommand = command;
        if (videoHeartbeat && command.IndexOf(' ') >= 0 && !command.EndsWith(" RELEASE", StringComparison.Ordinal))
        {
            if (videoMouseLease is null)
                return;
            wireCommand += " " + videoMouseLease;
        }
        mouseRequest = null;
        sendingMouse = true;
        try
        {
            var response = await (fastMouse ? sendMouse! : send)($"MOUSE {id} {wireCommand}");
            if (id != session)
                return;
            var parts = response.Split(' ');
            if (mouseRequest == "STOP")
                return;
            var wasInteractive = interactive;
            var prevMouseState = MouseState;
            var prevStatus = sourceStatus;
            if (parts.Length == 3 && parts[0] == "MOUSE" && parts[1] == "GRANTED" && Guid.TryParseExact(parts[2], "N", out _))
                mouseGrant = parts[2];
            else if (response is "MOUSE DENIED" or "MOUSE INVALID" || command == "STOP")
                mouseGrant = null;
            mousePending = response == "MOUSE PENDING";
            if (mouseGrant is null)
                CancelDrag(release: false);
            UpdatePreviewMode();
            if (wasInteractive != interactive)
                _ = RefreshFrameAsync();
            if (response == "MOUSE BLOCKED" && sourceStatus != RetryMessage)
                sourceStatus = MouseBlockedMessage;
            else if ((response == "MOUSE OK" || command == "STATUS" && parts.Length == 3 && parts[1] == "GRANTED") &&
                sourceStatus == MouseBlockedMessage)
                sourceStatus = "";
            if (fastMouse && !streaming && !interactive && response == "MOUSE OK" && !sharpChecked && DateTime.UtcNow >= nextInteractiveFrame &&
                !command.EndsWith(" HOLD", StringComparison.Ordinal))
            {
                nextInteractiveFrame = DateTime.UtcNow.AddMilliseconds(650);
                _ = RefreshFrameAsync();
            }
            if (prevMouseState != MouseState || wasInteractive != interactive || prevStatus != sourceStatus)
                NotifyState();
        }
        catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException or UnauthorizedAccessException or
                                      System.Security.Cryptography.CryptographicException)
        {
            if (id == session)
            {
                if (fastMouse)
                {
                    CancelDrag(release: false);
                    mousePending = false;
                    mouseGrant = null;
                    UpdatePreviewMode();
                    mouseTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    offerMouse = false;
                    sourceStatus = "Az egérkapcsolat megszakadt.";
                    NotifyState();
                }
                else
                {
                    ClosePreview();
                    ended("Megszakadt a képátvitel. Küldhetsz új kérést.");
                }
            }
        }
        finally
        {
            sendingMouse = false;
            if (frameWaiting)
                _ = RefreshFrameAsync();
            if (streaming && fastMouse && !videoHeartbeat && id == session && !disposed &&
                (pointerEvents.Count > 0 || mouseRequest is not null))
                dispatch(() => _ = ProcessMouseAsync());
        }
    }

    private void UpdatePreviewMode()
    {
        var enable = liveAvailable && mouseGrant is not null && DateTime.UtcNow >= liveRetryAfter;
        if (enable && !interactive)
            lastLivePicture = DateTime.UtcNow;
        interactive = enable;
        if (session is not null && (!streaming || videoHeartbeat))
        {
            var interval = streaming ? 1500 : enable ? LiveReadInterval : sharpChecked ? SharpFrameInterval : normalFrameInterval;
            if (interval != activeFrameInterval)
            {
                activeFrameInterval = interval;
                frameTimer.Change(interval, interval);
            }
        }
    }

    private void FallBackToSnapshots()
    {
        liveRetryAfter = DateTime.UtcNow.AddSeconds(8);
        UpdatePreviewMode();
        NotifyState();
    }

    private void ClosePreview()
    {
        session = null;
        streaming = false;
        selectVideoMonitor = null;
        selectingMonitor = false;
        videoHeartbeat = false;
        videoHeartbeatTimedOut = false;
        videoMouseLease = null;
        monitor = null;
        monitors.Clear();
        frameTimer.Change(Timeout.Infinite, Timeout.Infinite);
        activeFrameInterval = Timeout.Infinite;
        mouseTimer.Change(Timeout.Infinite, Timeout.Infinite);
        CancelDrag(release: false);
        mouseGrant = mouseRequest = null;
        interactive = false;
        mousePending = frameWaiting = false;
        sourceStatus = "";
        ClearFrame();
        NotifyState();
    }

    private void ClearFrame()
    {
        hasImage = false;
        FrameCleared?.Invoke();
    }

    private void NotifyState() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ClosePreview();
        frameTimer.Dispose();
        mouseTimer.Dispose();
    }
}
