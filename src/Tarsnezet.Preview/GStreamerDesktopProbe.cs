using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace Tarsnezet.Preview;

internal static class GStreamerDesktopProbe
{
    private const int Width = GStreamerVideo.Width;
    private const int Height = GStreamerVideo.Height;
    private const int FrameRate = GStreamerVideo.FrameRate;
    private const int MarkerOrigin = 36;
    private const int MarkerPitch = 22;
    private const int MarkerY = 36;
    private const int MarkerBits = 12;
    private const int MarkerValues = 1 << MarkerBits;
    private static readonly Rectangle TextSample = new(36, 82, 890, 192);

    public static void Run(string runtime, string report)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        GStreamerPipeline.Initialize(runtime);
        var screen = Screen.AllScreens.FirstOrDefault(item => !item.Primary && IsFullHd(item))
            ?? Screen.AllScreens.FirstOrDefault(IsFullHd)
            ?? throw new InvalidOperationException("A helyi próbához valódi 1920 × 1080-as monitor szükséges.");
        var monitor = GStreamerVideo.MonitorHandle(screen.Bounds);

        using var pattern = new ProbeWindow(screen.Bounds);
        using var cancel = new CancellationTokenSource();
        string? result = null;
        Exception? error = null;
        var completed = false;
        pattern.FormClosing += (_, args) =>
        {
            if (completed)
                return;
            args.Cancel = true;
            cancel.Cancel();
        };
        pattern.Shown += async (_, _) =>
        {
            try
            {
                result = await Task.Run(() => TransferAsync(monitor, pattern.PaintedAt,
                    Path.ChangeExtension(report, ".png"), cancel.Token));
            }
            catch (Exception failure) { error = failure; }
            finally
            {
                completed = true;
                pattern.Close();
            }
        };
        Application.Run(pattern);
        if (error is not null)
            throw error;
        File.WriteAllText(report, result ?? throw new IOException("A Full HD próba nem adott eredményt."));
    }

    private static bool IsFullHd(Screen screen) => screen.Bounds.Width == Width && screen.Bounds.Height == Height;

    private static async Task<string> TransferAsync(IntPtr monitor, long[] paintedAt, string samplePath, CancellationToken canceled)
    {
        using var capture = GStreamerVideo.OpenCapture(monitor);
        using var decode = GStreamerVideo.OpenDecoder();
        using var sender = new RTCPeerConnection(new RTCConfiguration { X_BindAddress = IPAddress.Loopback });
        using var receiver = new RTCPeerConnection(new RTCConfiguration { X_BindAddress = IPAddress.Loopback });
        var encoded = Array.Empty<byte>();
        var start = Stopwatch.StartNew();
        var format = default(VideoFormat?);
        while (start.Elapsed.TotalSeconds < 5 && format is null)
        {
            canceled.ThrowIfCancellationRequested();
            var length = capture.Read(ref encoded, 100);
            if (length > 0)
                format = H264WebRtcProbe.ReadFormat(Copy(encoded, length));
        }
        if (format is null)
            throw new IOException("Nem érkezett Full HD H.264-videó a GStreamer kódolójától.");
        sender.addTrack(new MediaStreamTrack(format.Value, MediaStreamStatusEnum.SendOnly));
        receiver.addTrack(new MediaStreamTrack(format.Value, MediaStreamStatusEnum.RecvOnly));

        var receiveLock = new object();
        var acceptFrames = true;
        var packetError = default(Exception?);
        receiver.OnVideoFrameReceived += (_, _, bytes, codec) =>
        {
            lock (receiveLock)
            {
                if (!acceptFrames || packetError is not null || codec.Codec != VideoCodecsEnum.H264)
                    return;
                try { decode.Push(bytes); }
                catch (Exception failure) { packetError = failure; }
            }
        };

        try
        {
            await H264WebRtcProbe.ConnectAsync(sender, receiver).ConfigureAwait(false);
            var pixels = Array.Empty<byte>();
            var latencies = new List<double>();
            var lastMarker = -1;
            var lastSample = Array.Empty<byte>();
            var encodedBytes = 0L;
            var transmittedFrames = 0;
            var receivedFrames = 0;
            var run = Stopwatch.StartNew();
            while (run.Elapsed.TotalSeconds < 10)
            {
                canceled.ThrowIfCancellationRequested();
                lock (receiveLock)
                {
                    if (packetError is not null)
                        throw new IOException("A WebRTC-videó dekódolása megszakadt.", packetError);
                }
                var length = capture.Read(ref encoded, 50);
                if (length > 0)
                {
                    sender.SendVideo(90000 / FrameRate, Copy(encoded, length));
                    if (run.Elapsed.TotalSeconds >= 2)
                    {
                        encodedBytes += length;
                        transmittedFrames++;
                    }
                }
                if (decode.Read(ref pixels, 12) != Width * Height * 4 || run.Elapsed.TotalSeconds < 2)
                    continue;
                var marker = ReadMarker(pixels);
                if (marker < 0 || marker == lastMarker)
                    continue;
                var from = Interlocked.Read(ref paintedAt[marker]);
                var delay = (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;
                if (from == 0 || delay < 0 || delay > 2000)
                    continue;
                latencies.Add(delay);
                receivedFrames++;
                lastMarker = marker;
                if (run.Elapsed.TotalSeconds >= 8 && lastSample.Length == 0)
                    lastSample = Copy(pixels, Width * Height * 4);
            }
            if (latencies.Count < 30 || lastSample.Length == 0)
                throw new IOException($"Csak {latencies.Count} érvényes Full HD mérőkép érkezett.");
            SaveTextSample(lastSample, samplePath);
            var duration = run.Elapsed.TotalSeconds - 2;
            latencies.Sort();
            return
                $"GStreamer + Windows Media Foundation H.264 + helyi WebRTC, {Width} × {Height}.\r\n" +
                $"Görgetett tesztszöveg, {duration:0.0} másodperc mérése a bemelegítés után.\r\n" +
                $"Küldött képkockák: {transmittedFrames}. Fogadott, egyedi görgetési minták: {receivedFrames} ({receivedFrames / duration:0.0}/s).\r\n" +
                $"A forrásablak rajzolásától a dekódolásig: medián {Percentile(latencies, 0.50):0} ms, p95 {Percentile(latencies, 0.95):0} ms.\r\n" +
                $"Kódolt H.264-adat: {encodedBytes * 8 / duration / 1000000:0.00} Mbit/s, hálózati többlet nélkül.\r\n" +
                $"Dekódolt szövegminta, 1:1 képpont: {Path.GetFileName(samplePath)}";
        }
        finally
        {
            lock (receiveLock)
                acceptFrames = false;
            decode.EndInput();
        }
    }

    private static double Percentile(List<double> sorted, double proportion) =>
        sorted[(int)Math.Ceiling(sorted.Count * proportion) - 1];

    private static byte[] Copy(byte[] buffer, int length)
    {
        var copy = new byte[length];
        Buffer.BlockCopy(buffer, 0, copy, 0, length);
        return copy;
    }

    private static int ReadMarker(byte[] pixels)
    {
        var marker = 0;
        for (var index = 0; index < MarkerBits + 4; index++)
        {
            var position = ((MarkerY + 7) * Width + MarkerOrigin + index * MarkerPitch + 7) * 4;
            var brightness = pixels[position];
            if (brightness is > 55 and < 190)
                return -1;
            var bit = brightness < 55 ? 1 : 0;
            if (index < 4 && bit != (index % 2 == 0 ? 1 : 0))
                return -1;
            if (index >= 4)
                marker |= bit << (index - 4);
        }
        return marker;
    }

    private static void SaveTextSample(byte[] pixels, string path)
    {
        using var image = new Bitmap(TextSample.Width, TextSample.Height, PixelFormat.Format32bppRgb);
        var region = new Rectangle(Point.Empty, image.Size);
        var data = image.LockBits(region, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (var row = 0; row < region.Height; row++)
                Marshal.Copy(pixels, ((row + TextSample.Top) * Width + TextSample.Left) * 4,
                    IntPtr.Add(data.Scan0, row * data.Stride), region.Width * 4);
        }
        finally { image.UnlockBits(data); }
        image.Save(path, ImageFormat.Png);
    }

    private sealed class ProbeWindow : Form
    {
        private readonly Font title = new("Segoe UI", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font text = new("Consolas", 14, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font small = new("Consolas", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 / FrameRate };
        private readonly Stopwatch elapsed = Stopwatch.StartNew();

        public ProbeWindow(Rectangle screen)
        {
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = screen;
            BackColor = Color.White;
            DoubleBuffered = true;
            KeyPreview = true;
            KeyDown += (_, args) => { if (args.KeyCode == Keys.Escape) Close(); };
            timer.Tick += (_, _) => Invalidate();
            Shown += (_, _) => timer.Start();
        }

        public long[] PaintedAt { get; } = new long[MarkerValues];

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            var graphics = args.Graphics;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var frame = (int)(elapsed.ElapsedMilliseconds * FrameRate / 1000);
            var marker = frame % MarkerValues;
            for (var index = 0; index < MarkerBits + 4; index++)
            {
                var bit = index < 4 ? index % 2 == 0 : (marker & (1 << (index - 4))) != 0;
                graphics.FillRectangle(bit ? Brushes.Black : Brushes.White, MarkerOrigin + index * MarkerPitch, MarkerY, 16, 16);
            }
            graphics.DrawString("Társnézet – Full HD videópróba", title, Brushes.Black, 48, 87);
            graphics.DrawString("1920 × 1080   |   H.264 / WebRTC   |   Escape: kilépés", text, Brushes.Black, 48, 125);
            graphics.DrawString("Apró betűk, 12 képpont: Árvíztűrő tükörfúrógép. 0123456789 IiLlOo.", small, Brushes.Black, 48, 152);
            var clip = graphics.Save();
            graphics.SetClip(new Rectangle(44, 183, Width - 88, Height - 225));
            var offset = (frame * 2) % 22;
            for (var row = 0; row < 42; row++)
            {
                var line = (frame * 2 / 22 + row) % 1000;
                graphics.DrawString($"{line:000}  A távoli nézet követi a görgetést. Felbontás: 1920 × 1080.",
                    text, Brushes.Black, 48, 184 + row * 22 - offset);
                graphics.DrawString($"{line:000}  if (currentFrame.Id == expectedId) DrawFrame(currentFrame);",
                    small, Brushes.DarkBlue, 1040, 184 + row * 22 - offset);
            }
            graphics.Restore(clip);
            Interlocked.CompareExchange(ref PaintedAt[marker], Stopwatch.GetTimestamp(), 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                title.Dispose();
                text.Dispose();
                small.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
}
