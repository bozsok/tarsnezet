using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class LocalScreenShare
{
    private const int MaxCompactBytes = 120 * 1024;
    private const int MaxSharpBytes = 384 * 1024;
    private const int MaxInteractiveBytes = 32 * 1024;
    private readonly Dictionary<string, string> monitors;
    private readonly string[] monitorOrder;
    private DateTime lastFrame = DateTime.UtcNow;

    public LocalScreenShare(IEnumerable<Screen> approvedScreens)
    {
        var ordered = approvedScreens.OrderByDescending(screen => screen.Primary).ToArray();
        monitors = ordered.ToDictionary(MonitorNumber, screen => screen.DeviceName);
        monitorOrder = ordered.Select(MonitorNumber).ToArray();
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public bool Expired => IsExpired(TimeSpan.FromSeconds(12));
    public string StartResponse => $"ALLOWED {Id} {string.Join(" ", monitorOrder)}";
    public bool IsExpired(TimeSpan waitingTime) => DateTime.UtcNow - lastFrame > waitingTime;

    public Rectangle? ApprovedBounds(string number)
    {
        return monitors.TryGetValue(number, out var device)
            ? Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == device)?.Bounds
            : null;
    }

    public static string MonitorNumber(Screen screen)
    {
        const string prefix = @"\\.\DISPLAY";
        return screen.DeviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? screen.DeviceName.Substring(prefix.Length)
            : screen.DeviceName;
    }

    public string GetFrame(string number, bool showCursor, bool compact = false, bool sharp = false, bool interactive = false)
    {
        if (!monitors.TryGetValue(number, out var device))
            return "UNAVAILABLE";
        var screen = Screen.AllScreens.FirstOrDefault(candidate => candidate.DeviceName == device);
        if (screen is null)
            return "UNAVAILABLE";

        var bounds = screen.Bounds;
        using var frame = new Bitmap(bounds.Width, bounds.Height,
            compact ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            if (showCursor)
                DesktopCursor.Draw(graphics, bounds);
        }

        var encoded = compact
            ? EncodeCompact(frame, interactive ? MaxInteractiveBytes : sharp ? MaxSharpBytes : MaxCompactBytes, interactive)
            : EncodeLocal(frame);
        lastFrame = DateTime.UtcNow;
        return encoded is null ? "ERROR" : "IMAGE " + Convert.ToBase64String(encoded);
    }

    private static byte[] EncodeLocal(Bitmap frame)
    {
        using var output = new MemoryStream();
        if (Math.Max(frame.Width, frame.Height) > 1920)
        {
            var scale = 1920.0 / Math.Max(frame.Width, frame.Height);
            using var scaled = new Bitmap(frame, Math.Max(1, (int)(frame.Width * scale)), Math.Max(1, (int)(frame.Height * scale)));
            scaled.Save(output, ImageFormat.Jpeg);
        }
        else
        {
            frame.Save(output, ImageFormat.Jpeg);
        }

        return output.ToArray();
    }

    private static byte[]? EncodeCompact(Bitmap frame, int maxBytes, bool interactive = false)
    {
        var jpeg = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
        var longestEdge = Math.Max(frame.Width, frame.Height);
        var preferredSize = Math.Min(interactive ? 960 : 1920, longestEdge);
        using var output = new MemoryStream();
        var sizes = new[] { preferredSize, 1600, 1360, 1200, 1024, 880, 720, 640, 480, 360 };
        foreach (var size in sizes.Where(size => size <= preferredSize).Distinct())
        {
            var scale = (double)size / longestEdge;
            using var reduced = size == longestEdge ? null : ResizeFrame(frame, scale, interactive);
            var candidate = reduced ?? frame;
            if (!interactive && size == preferredSize)
            {
                candidate.Save(output, ImageFormat.Png);
                if (output.Length <= maxBytes)
                    return output.ToArray();
            }
            if (TryEncodeJpeg(candidate, jpeg, output, maxBytes))
                return output.ToArray();
        }
        return null;
    }

    private static bool TryEncodeJpeg(Bitmap frame, ImageCodecInfo codec, MemoryStream output, int maxBytes)
    {
        using var settings = new EncoderParameters(1);
        settings.Param[0] = new EncoderParameter(Encoder.Quality, 65L);
        output.SetLength(0);
        frame.Save(output, codec, settings);
        if (output.Length <= maxBytes)
            return true;

        // A smaller adjustment to JPEG quality can preserve the resolution near the byte limit.
        if (output.Length > maxBytes * 3 / 2)
            return false;
        settings.Param[0].Dispose();
        settings.Param[0] = new EncoderParameter(Encoder.Quality, 48L);
        output.SetLength(0);
        frame.Save(output, codec, settings);
        return output.Length <= maxBytes;
    }

    private static Bitmap ResizeFrame(Bitmap frame, double scale, bool interactive)
    {
        var reduced = new Bitmap(Math.Max(1, (int)(frame.Width * scale)), Math.Max(1, (int)(frame.Height * scale)),
            PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(reduced);
        graphics.InterpolationMode = interactive ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(frame, 0, 0, reduced.Width, reduced.Height);
        return reduced;
    }
}
