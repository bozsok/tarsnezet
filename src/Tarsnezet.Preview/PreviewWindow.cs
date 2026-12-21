using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class PreviewWindow : Form
{
    private readonly FlowLayoutPanel monitorButtons = new() { AutoSize = true, WrapContents = true };
    private readonly Button startButton = new() { Text = "Előnézet indítása", AutoSize = true };
    private readonly CheckBox cursorCheckBox = new() { Text = "Egérmutató", Checked = true, AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Margin = new Padding(8) };
    private readonly PictureBox preview = new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(25, 30, 37),
        SizeMode = PictureBoxSizeMode.Zoom,
        Margin = new Padding(8),
    };
    private readonly Timer refreshTimer = new() { Interval = 125 };
    private Screen? selectedScreen;

    public PreviewWindow()
    {
        Text = "Társnézet – Helyi monitorpróba";
        ClientSize = new Size(960, 620);
        MinimumSize = new Size(520, 330);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var controls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        controls.Controls.Add(monitorButtons);
        controls.Controls.Add(startButton);
        controls.Controls.Add(cursorCheckBox);
        cursorCheckBox.Margin = new Padding(12, 8, 3, 3);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(controls, 0, 0);
        layout.Controls.Add(preview, 0, 1);
        layout.Controls.Add(status, 0, 2);
        Controls.Add(layout);

        startButton.Click += (_, _) =>
        {
            if (refreshTimer.Enabled)
                StopPreview("Az előnézet leállt.");
            else
                StartPreview();
        };
        refreshTimer.Tick += (_, _) => RefreshFrame();
        Load += (_, _) => LoadMonitors();
        FormClosed += (_, _) =>
        {
            refreshTimer.Dispose();
            ClearFrame();
        };
    }

    private void LoadMonitors()
    {
        var screens = Screen.AllScreens.OrderBy(screen => screen.DeviceName, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var screen in screens)
        {
            var number = LocalScreenShare.MonitorNumber(screen);
            var button = new RadioButton
            {
                Appearance = Appearance.Button,
                AutoSize = true,
                Text = number,
                AccessibleName = $"{number}. monitor",
            };
            button.CheckedChanged += (_, _) =>
            {
                if (!button.Checked)
                    return;
                selectedScreen = screen;
                status.Text = $"{button.Text}. monitor · {screen.Bounds.Width} × {screen.Bounds.Height}";
                if (refreshTimer.Enabled)
                    RefreshFrame();
            };
            monitorButtons.Controls.Add(button);
        }

        if (screens.Length == 0)
        {
            startButton.Enabled = false;
            status.Text = "A Windows nem jelzett elérhető monitort.";
            return;
        }

        var initialIndex = Array.FindIndex(screens, screen => screen.DeviceName != Screen.FromControl(this).DeviceName);
        ((RadioButton)monitorButtons.Controls[Math.Max(0, initialIndex)]).Checked = true;
        status.Text += " · Az előnézethez kattints az indítógombra.";
    }

    private void StartPreview()
    {
        refreshTimer.Start();
        startButton.Text = "Előnézet leállítása";
        RefreshFrame();
    }

    private void RefreshFrame()
    {
        var screen = Screen.AllScreens.FirstOrDefault(candidate => candidate.DeviceName == selectedScreen?.DeviceName);
        if (screen is null)
        {
            StopPreview("A kiválasztott monitor nem érhető el.");
            return;
        }

        try
        {
            var frame = preview.Image as Bitmap;
            if (frame is null || frame.Size != screen.Bounds.Size)
            {
                ClearFrame();
                frame = new Bitmap(screen.Bounds.Width, screen.Bounds.Height);
                preview.Image = frame;
            }

            using (var graphics = Graphics.FromImage(frame))
            {
                graphics.CopyFromScreen(screen.Bounds.Location, Point.Empty, screen.Bounds.Size);
                if (cursorCheckBox.Checked)
                    DesktopCursor.Draw(graphics, screen.Bounds);
            }

            preview.Invalidate();
            var selected = monitorButtons.Controls.OfType<RadioButton>().First(button => button.Checked);
            status.Text = $"{selected.Text}. monitor · {screen.Bounds.Width} × {screen.Bounds.Height} · Helyi előnézet";
        }
        catch (Win32Exception error)
        {
            StopPreview($"A monitor képe nem olvasható. Hibakód: {error.NativeErrorCode}");
        }
    }

    private void StopPreview(string message)
    {
        refreshTimer.Stop();
        startButton.Text = "Előnézet indítása";
        ClearFrame();
        status.Text = message;
    }

    private void ClearFrame()
    {
        var frame = preview.Image;
        preview.Image = null;
        frame?.Dispose();
    }
}
