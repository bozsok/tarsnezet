using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Tarsnezet.Preview;

internal enum VideoCodec
{
    H264,
    H265,
}

internal enum VideoQuality
{
    Normal = 0,
    Saver = 1,
    Sharp = 2,
}

internal static class GStreamerVideo
{
    public const int Width = 1920;
    public const int Height = 1080;
    public const int FrameRate = 30;
    public const int FrameBytes = Width * Height * 4;

    public static Size FullHd => new(Width, Height);

    public static bool SupportsH265Encoder() =>
        GStreamerPipeline.HasElement("mfh265enc") && GStreamerPipeline.HasElement("h265parse");

    public static bool SupportsH265Decoder() =>
        GStreamerPipeline.HasElement("d3d11h265dec") && GStreamerPipeline.HasElement("h265parse");

    public static string CodecLabel(VideoCodec codec) => codec == VideoCodec.H265 ? "H.265" : "H.264";

    public static int BitrateKbps(VideoCodec codec, VideoQuality quality) => (codec, quality) switch
    {
        (VideoCodec.H265, VideoQuality.Saver) => 1500,
        (VideoCodec.H265, VideoQuality.Sharp) => 4500,
        (VideoCodec.H265, _) => 2800,
        (_, VideoQuality.Saver) => 2500,
        (_, VideoQuality.Sharp) => 7000,
        _ => 4500,
    };

    public static bool SupportsSize(Size size) =>
        size.Width is >= 64 and <= 4096 && size.Height is >= 64 and <= 4096 &&
        size.Width % 2 == 0 && size.Height % 2 == 0;

    public static IntPtr MonitorHandle(Rectangle bounds)
    {
        if (!SupportsSize(bounds.Size))
            throw new IOException("A kijelző felbontása jelenleg nem használható a H.264-próbában.");
        var handle = MonitorFromPoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), 0);
        return handle != IntPtr.Zero ? handle : throw new IOException("A megosztott monitor már nem érhető el.");
    }

    public static GStreamerPipeline OpenCapture(IntPtr monitor) => OpenCapture(monitor, FullHd, VideoCodec.H264, VideoQuality.Normal);

    private static GStreamerPipeline OpenCapture(IntPtr monitor, Size size, VideoCodec codec, VideoQuality quality)
    {
        var handle = monitor.ToInt64().ToString(CultureInfo.InvariantCulture);
        var bitrate = BitrateKbps(codec, quality).ToString(CultureInfo.InvariantCulture);
        if (codec == VideoCodec.H265)
        {
            return new GStreamerPipeline(
                $"d3d11screencapturesrc capture-api=wgc monitor-handle={handle} show-cursor=true " +
                $"! video/x-raw(memory:D3D11Memory),width={size.Width},height={size.Height},framerate={FrameRate}/1 " +
                "! d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12 " +
                $"! mfh265enc bitrate={bitrate} low-latency=true gop-size=30 " +
                "! h265parse config-interval=-1 " +
                "! video/x-h265,stream-format=byte-stream,alignment=au ! appsink name=probeSink sync=false max-buffers=3",
                hasSource: false);
        }
        return new GStreamerPipeline(
            $"d3d11screencapturesrc capture-api=wgc monitor-handle={handle} show-cursor=true " +
            $"! video/x-raw(memory:D3D11Memory),width={size.Width},height={size.Height},framerate={FrameRate}/1 " +
            "! d3d11convert ! video/x-raw(memory:D3D11Memory),format=NV12 " +
            $"! mfh264enc bitrate={bitrate} low-latency=true gop-size=30 " +
            "! video/x-h264,profile=constrained-baseline ! h264parse config-interval=-1 " +
            "! video/x-h264,stream-format=byte-stream,alignment=au ! appsink name=probeSink sync=false max-buffers=3",
            hasSource: false);
    }

    public static GStreamerPipeline OpenDecoder() => OpenDecoder(FullHd, VideoCodec.H264, probe: true);

    private const int DecoderInputBuffers = 12;

    private static GStreamerPipeline OpenDecoder(Size size, VideoCodec codec, bool probe = false)
    {
        var source = $"appsrc name=probeSource is-live=true format=time do-timestamp=true max-buffers={DecoderInputBuffers} " +
            (probe ? "leaky-type=downstream " : "");
        if (codec == VideoCodec.H265)
        {
            return new GStreamerPipeline(
                source +
                "caps=video/x-h265,stream-format=byte-stream,alignment=au ! h265parse ! d3d11h265dec " +
                $"! d3d11convert ! d3d11download ! video/x-raw,format=BGRA,width={size.Width},height={size.Height} " +
                "! appsink name=probeSink sync=false max-buffers=2 drop=true", hasSource: true);
        }
        return new GStreamerPipeline(
            source +
            "caps=video/x-h264,stream-format=byte-stream,alignment=au ! h264parse ! d3d11h264dec " +
            $"! d3d11convert ! d3d11download ! video/x-raw,format=BGRA,width={size.Width},height={size.Height} " +
            "! appsink name=probeSink sync=false max-buffers=2 drop=true", hasSource: true);
    }

    public static void Send(IntPtr monitor, Action<byte[]> publish, CancellationToken cancellation) =>
        Send(monitor, FullHd, publish, cancellation, VideoCodec.H264, VideoQuality.Normal);

    public static void Send(IntPtr monitor, Size size, Action<byte[]> publish, CancellationToken cancellation,
        VideoCodec codec = VideoCodec.H264, VideoQuality quality = VideoQuality.Normal)
    {
        using var capture = OpenCapture(monitor, size, codec, quality);
        var buffer = Array.Empty<byte>();
        var sinceFrame = Stopwatch.StartNew();
        var receivedAnyFrame = false;
        while (!cancellation.IsCancellationRequested)
        {
            var length = capture.Read(ref buffer, 60);
            if (length == 0)
            {
                if (!receivedAnyFrame && sinceFrame.Elapsed.TotalSeconds > 10)
                    throw new IOException("A monitorról nem érkezett videókép.");
                continue;
            }
            receivedAnyFrame = true;
            sinceFrame.Restart();
            var copy = new byte[length];
            Buffer.BlockCopy(buffer, 0, copy, 0, length);
            if (!cancellation.IsCancellationRequested)
                publish(copy);
        }
    }

    public static void Receive(BlockingCollection<byte[]> encoded, Action<byte[]> present, CancellationToken cancellation) =>
        Receive(encoded, FullHd, present, cancellation, VideoCodec.H264);

    public static void Receive(BlockingCollection<byte[]> encoded, Size size, Action<byte[]> present, CancellationToken cancellation, VideoCodec codec = VideoCodec.H264)
    {
        using var decoder = OpenDecoder(size, codec);
        var bytes = size.Width * size.Height * 4;
        var pixels = Array.Empty<byte>();
        var sinceFrame = Stopwatch.StartNew();
        var receivedAnyFrame = false;
        while (!cancellation.IsCancellationRequested)
        {
            if (decoder.PendingInputBuffers < DecoderInputBuffers && encoded.TryTake(out var frame, 20))
                decoder.Push(frame);
            if (decoder.Read(ref pixels, 5) == bytes)
            {
                receivedAnyFrame = true;
                sinceFrame.Restart();
                present(pixels);
            }
            if (!receivedAnyFrame && sinceFrame.Elapsed.TotalSeconds > 10)
                throw new IOException("A fogadó nem kapott dekódolható videót.");
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
}
