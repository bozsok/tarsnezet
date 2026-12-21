using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed partial class InternetTestWindow
{
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLeftButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    protected override CreateParams CreateParams
    {
        get
        {
            const int thickFrame = 0x00040000;
            const int systemMenu = 0x00080000;
            const int minimizeBox = 0x00020000;
            const int maximizeBox = 0x00010000;
            var parameters = base.CreateParams;
            parameters.Style |= thickFrame | systemMenu | minimizeBox | maximizeBox;
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmNcCalcSize && message.LParam != IntPtr.Zero)
        {
            if (IsZoomed(message.HWnd))
            {
                var proposed = Marshal.PtrToStructure<NativeRectangle>(message.LParam);
                var bounds = Rectangle.FromLTRB(proposed.Left, proposed.Top, proposed.Right, proposed.Bottom);
                var workArea = Rectangle.Intersect(bounds, Screen.FromRectangle(bounds).WorkingArea);
                if (workArea.Width > 0 && workArea.Height > 0)
                    Marshal.StructureToPtr(new NativeRectangle(workArea), message.LParam, false);
            }
            message.Result = IntPtr.Zero;
            return;
        }

        if (message.Msg == WmNcHitTest && !IsZoomed(message.HWnd))
        {
            var value = message.LParam.ToInt64();
            var point = PointToClient(new Point(unchecked((short)value), unchecked((short)(value >> 16))));
            var edge = Math.Max(4, 5 * DeviceDpi / 96);
            var left = point.X < edge;
            var right = point.X >= ClientSize.Width - edge;
            var top = point.Y < edge;
            var bottom = point.Y >= ClientSize.Height - edge;
            var hit = top ? (left ? HtTopLeft : right ? HtTopRight : HtTop)
                : bottom ? (left ? HtBottomLeft : right ? HtBottomRight : HtBottom)
                : left ? HtLeft : right ? HtRight : 0;
            if (hit != 0)
            {
                message.Result = new IntPtr(hit);
                return;
            }
        }
        base.WndProc(ref message);
    }

    private FlowLayoutPanel BuildCaptionButtons()
    {
        var user = CaptionButton("\uE77B", "Beállítások megnyitása", (_, _) =>
        {
            if (completeApproval is null)
                OpenSettings();
        });
        user.BackColor = Accent;
        user.ForeColor = Color.White;
        user.Size = new Size(31, 31);
        user.Margin = new Padding(3, 1, 8, 1);
        user.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 90, 158);
        RoundControl(user, 17);
        var minimize = CaptionButton("\uE921", "Kis méret", (_, _) => WindowState = FormWindowState.Minimized);
        var maximize = CaptionButton("\uE922", "Teljes méret", (_, _) => ToggleMaximize());
        var close = CaptionButton("\uE8BB", "Bezárás", (_, _) => Close());
        close.FlatAppearance.MouseOverBackColor = Color.MistyRose;
        Resize += (_, _) =>
        {
            maximize.Text = WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922";
            maximize.AccessibleName = WindowState == FormWindowState.Maximized ? "Visszaállítás" : "Teljes méret";
        };
        var tools = Row(user, minimize, maximize, close);
        tools.Margin = Padding.Empty;
        return tools;
    }

    private static Button CaptionButton(string glyph, string name, EventHandler action)
    {
        var button = new Button
        {
            Text = glyph, AccessibleName = name, Size = new Size(34, 33),
            Margin = Padding.Empty, FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe MDL2 Assets", 10F), ForeColor = SecondaryText, BackColor = Color.White,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = InsetColor;
        button.Click += action;
        return button;
    }

    private void AddCaptionDrag(params Control[] controls)
    {
        foreach (var control in controls)
        {
            control.MouseDown += (_, args) =>
            {
                if (args.Button != MouseButtons.Left)
                    return;
                if (args.Clicks == 2)
                {
                    ToggleMaximize();
                    return;
                }
                var position = Cursor.Position;
                var cursor = unchecked((ushort)position.X | ((int)(ushort)position.Y << 16));
                ReleaseCapture();
                SendMessage(Handle, WmNcLeftButtonDown, new IntPtr(HtCaption), new IntPtr(cursor));
            };
        }
    }

    private void ToggleMaximize() => WindowState = WindowState == FormWindowState.Maximized
        ? FormWindowState.Normal : FormWindowState.Maximized;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left, Top, Right, Bottom;

        public NativeRectangle(Rectangle rectangle)
        {
            Left = rectangle.Left;
            Top = rectangle.Top;
            Right = rectangle.Right;
            Bottom = rectangle.Bottom;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
