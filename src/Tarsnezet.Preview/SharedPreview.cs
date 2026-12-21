using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class SharedPreview : UserControl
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
    private readonly bool compactToolbar;
    private readonly Action? localStopping;
    private readonly Timer timer = new() { Interval = 180 };
    private readonly Timer mouseTimer = new() { Interval = 170 };
    private readonly FlowLayoutPanel toolbar = new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        Padding = new Padding(6, 3, 6, 3),
        BackColor = SystemColors.Control,
    };
    private readonly PictureBox picture = new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        SizeMode = PictureBoxSizeMode.Zoom,
        BackColor = Color.FromArgb(25, 30, 37),
    };
    private readonly Label monitorLabel = new() { Text = "Monitor", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox cursor = new() { Text = "Egérmutató", Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox sharp = new()
    {
        Text = "Élesebb kép", AutoSize = true, Anchor = AnchorStyles.Left, Visible = false,
        AccessibleDescription = "Több képrészlet, lassabb frissítés",
    };
    private readonly Button stop = new() { Text = "Megtekintés leállítása", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button mouse = new() { Text = "Egérkezelés", AutoSize = true, Visible = false, Anchor = AnchorStyles.Left };
    private readonly Label sourceStatus = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label liveMode = new() { Text = "Gyors nézet · egérkezelés", AutoSize = true, Visible = false, Anchor = AnchorStyles.Left };
    private string? session;
    private string? monitor;
    private bool fetching;
    private bool streaming;
    private bool videoHeartbeat;
    private Func<string, string, Task<bool>>? selectVideoMonitor;
    private bool selectingMonitor;
    private string? videoMouseLease;
    private bool sendingMouse;
    private bool frameWaiting;
    private bool fastMouse;
    private bool liveAvailable;
    private bool interactive;
    private DateTime lastLivePicture;
    private DateTime liveRetryAfter;
    private bool dragging;
    private string? mouseGrant;
    private bool mousePending;
    private string? mouseRequest;
    private readonly LinkedList<(string Command, DateTime Expires)> pointerEvents = new();
    private DateTime nextHold;
    private DateTime nextMouseStatus;
    private DateTime nextInteractiveFrame;
    private int normalFrameInterval;

    public SharedPreview(Func<string, Task<string>> send, Action<string> ended,
        DiagnosticLog? diagnostics = null, Action? showDiagnostics = null, Func<string, Task<string>>? sendMouse = null,
        Func<string, Task<string>>? readLive = null, bool compactToolbar = false, Action? localStopping = null)
    {
        this.send = send;
        this.sendMouse = sendMouse;
        this.readLive = readLive;
        this.ended = ended;
        this.diagnostics = diagnostics;
        this.compactToolbar = compactToolbar;
        this.localStopping = localStopping;
        Dock = DockStyle.Fill;
        Visible = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(picture, 0, 1);
        Controls.Add(layout);
        toolbar.Controls.AddRange(new Control[] { monitorLabel, cursor, sharp, mouse, stop });
        if (showDiagnostics is not null)
        {
            var log = new Button { Text = "Napló…", AutoSize = true, Anchor = AnchorStyles.Left };
            log.Click += (_, _) => showDiagnostics();
            toolbar.Controls.Add(log);
        }
        toolbar.Controls.AddRange(new Control[] { liveMode, sourceStatus });
        timer.Tick += async (_, _) =>
        {
            UpdatePreviewMode();
            await RefreshFrameAsync();
        };
        sharp.CheckedChanged += (_, _) =>
        {
            UpdatePreviewMode();
            _ = RefreshFrameAsync();
        };
        stop.Click += async (_, _) => await StopAsync("A megtekintés befejeződött.");
        mouse.Click += async (_, _) =>
        {
            var wasInteractive = interactive;
            mouseRequest = mouseGrant is not null || mousePending ? "STOP" : "ASK";
            CancelDrag(release: false);
            mouseGrant = null;
            mousePending = false;
            UpdatePreviewMode();
            if (wasInteractive != interactive)
                _ = RefreshFrameAsync();
            mouse.Enabled = false;
            await ProcessMouseAsync();
        };
        mouseTimer.Tick += async (_, _) =>
        {
            if (dragging && (FindForm()?.ContainsFocus != true || !picture.Capture || (MouseButtons & MouseButtons.Left) == 0))
                CancelDrag(release: true);
            await ProcessMouseAsync();
        };
        picture.MouseMove += (_, args) => QueuePointer(args.Location, "MOVE");
        picture.MouseDown += async (_, args) =>
        {
            if (!fastMouse || args.Button != MouseButtons.Left || !QueuePointer(args.Location, "LDOWN"))
                return;
            dragging = true;
            picture.Capture = true;
            nextHold = DateTime.UtcNow.AddMilliseconds(550);
            await ProcessMouseAsync();
        };
        picture.MouseUp += async (_, args) =>
        {
            if (!dragging || args.Button != MouseButtons.Left)
                return;
            if (!QueuePointer(args.Location, "LUP"))
                QueueRelease();
            dragging = false;
            picture.Capture = false;
            await ProcessMouseAsync();
        };
        picture.MouseCaptureChanged += (_, _) =>
        {
            if (dragging && !picture.Capture)
                CancelDrag(release: true);
        };
        picture.MouseClick += async (_, args) =>
        {
            if (args.Button == MouseButtons.Right || (!fastMouse && args.Button == MouseButtons.Left))
            {
                QueuePointer(args.Location, args.Button == MouseButtons.Left ? "LEFT" : "RIGHT");
                await ProcessMouseAsync();
            }
        };
        MouseWheel += async (_, args) =>
        {
            if (args.Delta != 0)
            {
                QueuePointer(picture.PointToClient(System.Windows.Forms.Cursor.Position), args.Delta > 0 ? "UP" : "DOWN");
                await ProcessMouseAsync();
            }
        };
    }

    public bool Active => session is not null;

    public void Reset() => ClosePreview();

    public void ShowRetry(bool enabled)
    {
        if (enabled)
            CancelDrag(release: true);
        if (enabled || sourceStatus.Text == RetryMessage)
            sourceStatus.Text = enabled ? RetryMessage : "";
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
        cursor.Visible = !streaming && !compactToolbar;
        monitorLabel.Visible = !compactToolbar || items.Length > 3;
        sharp.Checked = false;
        sharp.Visible = allowSharp;
        mouse.Visible = offerMouse;
        fastMouse = fastPointer && sendMouse is not null;
        liveAvailable = allowLive && fastMouse && readLive is not null;
        liveRetryAfter = DateTime.MinValue;
        UpdatePreviewMode();
        UpdateMouseButton();
        session = items[1];
        foreach (var old in toolbar.Controls.OfType<RadioButton>().ToArray())
        {
            toolbar.Controls.Remove(old);
            old.Dispose();
        }
        RadioButton? firstMonitor = null;
        var monitorIndex = 1;
        foreach (var number in items.Skip(2).OrderBy(number => int.TryParse(number, out var value) ? value : int.MaxValue))
        {
            var button = new RadioButton
            {
                Text = number, AccessibleName = $"{number}. monitor", Appearance = Appearance.Button,
                AutoSize = true, Anchor = AnchorStyles.Left,
            };
            button.Visible = !compactToolbar || items.Length > 3;
            button.CheckedChanged += async (_, _) =>
            {
                if (!button.Checked)
                    return;
                monitor = number;
                CancelDrag(release: true);
                diagnostics?.SelectMonitor(int.TryParse(number, out var monitorNumber) ? monitorNumber : 0);
                sourceStatus.Text = "";
                ClearFrame();
                if (!streaming)
                    _ = RefreshFrameAsync();
                else if (selectVideoMonitor is { } select && !selectingMonitor && session is { } id)
                {
                    SetMonitorSwitching(true);
                    sourceStatus.Text = "Monitorváltás…";
                    var changed = await select(id, number);
                    if (id == session && !IsDisposed)
                    {
                        SetMonitorSwitching(false);
                        sourceStatus.Text = changed ? "" : "Ez a monitor jelenleg nem érhető el.";
                    }
                }
            };
            toolbar.Controls.Add(button);
            toolbar.Controls.SetChildIndex(button, monitorIndex++);
            if (number == items[2])
                firstMonitor = button;
        }

        Visible = true;
        timer.Interval = streaming ? 1500 : frameInterval;
        mouseTimer.Interval = streaming && fastMouse && !videoHeartbeat ? 50 : 170;
        firstMonitor!.Checked = true;
        SetMonitorSwitching(selectingMonitor);
        if (!streaming || videoHeartbeat)
            timer.Start();
        if (offerMouse)
            mouseTimer.Start();
        return true;
    }

    public void SetCursorVisible(bool visible) => cursor.Checked = visible;

    public void SetMonitorSwitching(bool active)
    {
        selectingMonitor = active;
        foreach (var button in toolbar.Controls.OfType<RadioButton>())
            button.Enabled = !active;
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
            // A disconnected sender expires the viewing session when frame requests stop.
        }
        finally
        {
            if (video)
                ended(message);
        }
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
                        videoMouseLease = response.Substring(prefix.Length);
                    else
                        ended("A H.264-videó leállt.");
                }
            }
            catch (Exception error) when (error is IOException or TimeoutException or ObjectDisposedException)
            {
                if (id == session)
                    ended("A H.264-videó kapcsolata megszakadt.");
            }
            finally { fetching = false; }
            return;
        }
        var live = interactive;
        try
        {
            var sharper = sharp.Checked && !live;
            var quality = sharper ? " SHARP" : "";
            var command = $"FRAME {id} {selected} {(cursor.Checked ? "1" : "0")}{quality}";
            var response = await (live ? readLive! : send)(command);
            if (id != session || selected != monitor)
                return;
            if (live != interactive || (!live && sharper != sharp.Checked))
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
                var unavailable = toolbar.Controls.OfType<RadioButton>().FirstOrDefault(button => button.Text == selected);
                if (unavailable is not null)
                {
                    toolbar.Controls.Remove(unavailable);
                    unavailable.Dispose();
                }
                sourceStatus.Text = $"A(z) {selected}. monitor nem érhető el.";
                return;
            }
            if (!response.StartsWith("IMAGE ", StringComparison.Ordinal))
            {
                diagnostics?.Write(DiagnosticEvent.FrameEnded, response == "ERROR" ? 4 : 7);
                ClosePreview();
                ended("A megosztás leállt. A folytatáshoz küldj új kérést.");
                return;
            }

            using var stream = new MemoryStream(Convert.FromBase64String(response.Substring(6)));
            using var image = Image.FromStream(stream);
            ClearFrame();
            picture.Image = new Bitmap(image);
            if (live)
                lastLivePicture = DateTime.UtcNow;
            diagnostics?.Frame(image.Width, image.Height);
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

    public void PresentVideo(Bitmap frame)
    {
        if (!Active || !streaming)
        {
            frame.Dispose();
            return;
        }
        ClearFrame();
        picture.Image = frame;
        diagnostics?.Frame(frame.Width, frame.Height);
    }

    private bool QueuePointer(Point point, string action)
    {
        if (mouseGrant is null || monitor is null || sourceStatus.Text == RetryMessage ||
            FindForm()?.ContainsFocus != true || picture.Image is not { } image)
            return false;
        var scale = Math.Min((double)picture.ClientSize.Width / image.Width, (double)picture.ClientSize.Height / image.Height);
        var width = (int)(image.Width * scale);
        var height = (int)(image.Height * scale);
        var imageArea = new Rectangle((picture.ClientSize.Width - width) / 2, (picture.ClientSize.Height - height) / 2, width, height);
        if (width < 2 || height < 2)
            return false;
        if (!imageArea.Contains(point))
        {
            if (!dragging)
                return false;
            point = new Point(Math.Min(imageArea.Right - 1, Math.Max(imageArea.Left, point.X)),
                Math.Min(imageArea.Bottom - 1, Math.Max(imageArea.Top, point.Y)));
        }
        var x = 10000 * (point.X - imageArea.Left) / (width - 1);
        var y = 10000 * (point.Y - imageArea.Top) / (height - 1);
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
        if (picture.Capture)
            picture.Capture = false;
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
                (DateTime.UtcNow < pending.Value.Expires && sourceStatus.Text != RetryMessage &&
                 picture.Image is not null && FindForm()?.ContainsFocus == true))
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
            if (parts.Length == 3 && parts[0] == "MOUSE" && parts[1] == "GRANTED" && Guid.TryParseExact(parts[2], "N", out _))
                mouseGrant = parts[2];
            else if (response is "MOUSE DENIED" or "MOUSE INVALID" || command == "STOP")
                mouseGrant = null;
            mousePending = response == "MOUSE PENDING";
            if (mouseGrant is null)
                CancelDrag(release: false);
            UpdateMouseButton();
            UpdatePreviewMode();
            if (wasInteractive != interactive)
                _ = RefreshFrameAsync();
            if (response == "MOUSE BLOCKED" && sourceStatus.Text != RetryMessage)
                sourceStatus.Text = MouseBlockedMessage;
            else if ((response == "MOUSE OK" || command == "STATUS" && parts.Length == 3 && parts[1] == "GRANTED") &&
                sourceStatus.Text == MouseBlockedMessage)
                sourceStatus.Text = "";
            if (fastMouse && !streaming && !interactive && response == "MOUSE OK" && !sharp.Checked && DateTime.UtcNow >= nextInteractiveFrame &&
                !command.EndsWith(" HOLD", StringComparison.Ordinal))
            {
                nextInteractiveFrame = DateTime.UtcNow.AddMilliseconds(650);
                _ = RefreshFrameAsync();
            }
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
                    mouseTimer.Stop();
                    mouse.Visible = false;
                    sourceStatus.Text = "Az egérkapcsolat megszakadt.";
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
            if (streaming && fastMouse && !videoHeartbeat && id == session && IsHandleCreated &&
                (pointerEvents.Count > 0 || mouseRequest is not null))
                BeginInvoke((Action)(() => _ = ProcessMouseAsync()));
        }
    }

    private void UpdateMouseButton()
    {
        mouse.Enabled = true;
        mouse.Text = mousePending ? "Egérkérés visszavonása" :
            mouseGrant is not null ? "Egérkezelés kikapcsolása" : "Egérkezelés";
    }

    private void UpdatePreviewMode()
    {
        var enable = liveAvailable && mouseGrant is not null && DateTime.UtcNow >= liveRetryAfter;
        if (enable && !interactive)
            lastLivePicture = DateTime.UtcNow;
        interactive = enable;
        liveMode.Visible = enable;
        sharp.Enabled = !enable;
        timer.Interval = streaming ? 1500 : enable ? LiveReadInterval : sharp.Checked ? SharpFrameInterval : normalFrameInterval;
    }

    private void FallBackToSnapshots()
    {
        liveRetryAfter = DateTime.UtcNow.AddSeconds(8);
        UpdatePreviewMode();
    }

    private void ClosePreview()
    {
        session = null;
        streaming = false;
        selectVideoMonitor = null;
        selectingMonitor = false;
        videoHeartbeat = false;
        videoMouseLease = null;
        monitor = null;
        timer.Stop();
        mouseTimer.Stop();
        CancelDrag(release: false);
        mouseGrant = mouseRequest = null;
        interactive = false;
        mousePending = frameWaiting = false;
        ClearFrame();
        Visible = false;
    }

    private void ClearFrame()
    {
        var previous = picture.Image;
        picture.Image = null;
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClosePreview();
            timer.Dispose();
            mouseTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
