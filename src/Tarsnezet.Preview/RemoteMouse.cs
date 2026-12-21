using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class RemoteMouse
{
    private readonly Func<Rectangle, int, int, string, bool> apply;
    private string? grant;
    private bool held;
    private long releaseAt;

    public RemoteMouse() : this(Inject) { }

    internal RemoteMouse(Func<Rectangle, int, int, string, bool> apply) => this.apply = apply;

    public bool Pending { get; private set; }
    public bool Granted => grant is not null;

    public void Decide(bool allow)
    {
        if (Pending && allow)
            grant = Guid.NewGuid().ToString("N");
        Pending = false;
    }

    public void Revoke()
    {
        Release();
        Pending = false;
        grant = null;
    }

    public void Release()
    {
        if (held && apply(Rectangle.Empty, 0, 0, "RELEASE"))
            held = false;
    }

    public void ReleaseExpired()
    {
        if (held && Stopwatch.GetTimestamp() >= releaseAt)
            Release();
    }

    public string Command(string[] parts, string? activeMonitor, Rectangle? bounds)
    {
        if (parts.Length == 3 && parts[2] == "ASK")
        {
            Pending = !Granted;
            return Status;
        }
        if (parts.Length == 3 && parts[2] == "STATUS")
            return Status;
        if (parts.Length == 3 && parts[2] == "STOP")
        {
            Revoke();
            return Status;
        }
        if (parts.Length == 4 && grant is not null && parts[2] == grant && parts[3] == "RELEASE")
        {
            Release();
            return "MOUSE OK";
        }
        if (parts.Length != 7 || grant is null || parts[2] != grant || parts[3] != activeMonitor || bounds is null)
            return "MOUSE DENIED";
        if (!int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
            x is < 0 or > 10000 || y is < 0 or > 10000 ||
            parts[6] is not ("MOVE" or "LEFT" or "RIGHT" or "UP" or "DOWN" or "LDOWN" or "LUP" or "HOLD"))
            return "MOUSE INVALID";
        var action = parts[6];
        if (action is "LUP" or "HOLD" && !held)
            return "MOUSE STALE";
        if (action == "LDOWN" && held)
            return "MOUSE STALE";
        if (action != "HOLD" && !apply(bounds.Value, x, y, action))
            return "MOUSE BLOCKED";
        held = action == "LDOWN" || (held && action != "LUP");
        if (held)
            releaseAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 18 / 10;
        return "MOUSE OK";
    }

    private string Status => grant is not null ? "MOUSE GRANTED " + grant : Pending ? "MOUSE PENDING" : "MOUSE DENIED";

    private static bool Inject(Rectangle monitor, int x, int y, string action)
    {
        if (action == "RELEASE")
            return SendInput(1, new[] { new Input { Flags = 0x0004 } }, Marshal.SizeOf<Input>()) == 1;
        var desktop = SystemInformation.VirtualScreen;
        if (monitor.IsEmpty || desktop.Width < 2 || desktop.Height < 2 || !desktop.Contains(monitor))
            return false;
        var px = monitor.Left + (long)x * (monitor.Width - 1) / 10000 - desktop.Left;
        var py = monitor.Top + (long)y * (monitor.Height - 1) / 10000 - desktop.Top;
        // Center the absolute coordinates within the target pixel on the virtual desktop.
        var move = new Input
        {
            X = (int)((2 * px + 1) * 32768 / desktop.Width),
            Y = (int)((2 * py + 1) * 32768 / desktop.Height),
            Flags = 0xc001,
        };
        Input[] events = action switch
        {
            "LEFT" => new[] { move, new Input { Flags = 0x0002 }, new Input { Flags = 0x0004 } },
            "RIGHT" => new[] { move, new Input { Flags = 0x0008 }, new Input { Flags = 0x0010 } },
            "LDOWN" => new[] { move, new Input { Flags = 0x0002 } },
            "LUP" => new[] { move, new Input { Flags = 0x0004 } },
            "UP" => new[] { move, new Input { Flags = 0x0800, Data = 120 } },
            "DOWN" => new[] { move, new Input { Flags = 0x0800, Data = -120 } },
            _ => new[] { move },
        };
        var sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (sent == 2 && events.Length == 3)
            SendInput(1, new[] { events[2] }, Marshal.SizeOf<Input>());
        return sent == events.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        private uint Padding; // x64 INPUT union alignment
        public int X;
        public int Y;
        public int Data;
        public uint Flags;
        private uint Time;
        private UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
