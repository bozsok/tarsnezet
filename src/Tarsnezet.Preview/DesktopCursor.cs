using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Tarsnezet.Preview;

internal static class DesktopCursor
{
    private const uint CursorShowing = 1;
    private const uint DrawNormal = 3;

    public static void Draw(Graphics graphics, Rectangle monitorBounds)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref cursor) || cursor.Flags != CursorShowing ||
            !monitorBounds.Contains(cursor.Position) || !GetIconInfo(cursor.Handle, out var icon))
            return;

        try
        {
            var deviceContext = graphics.GetHdc();
            try
            {
                DrawIconEx(deviceContext, cursor.Position.X - monitorBounds.X - icon.HotspotX,
                    cursor.Position.Y - monitorBounds.Y - icon.HotspotY, cursor.Handle,
                    0, 0, 0, IntPtr.Zero, DrawNormal);
            }
            finally
            {
                graphics.ReleaseHdc(deviceContext);
            }
        }
        finally
        {
            if (icon.Mask != IntPtr.Zero)
                DeleteObject(icon.Mask);
            if (icon.Color != IntPtr.Zero)
                DeleteObject(icon.Color);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Handle;
        public Point Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public int HotspotX;
        public int HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo cursor);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr cursor, out IconInfo icon);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height,
        uint animationStep, IntPtr brush, uint flags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
