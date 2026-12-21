using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Tarsnezet.Preview;

internal sealed class ApprovalDialog : Form
{
    private readonly List<CheckBox> monitors = new();

    public ApprovalDialog(string question, Screen[]? screens = null)
        : this(question, screens, false)
    {
    }

    public ApprovalDialog(string question, Screen[]? screens, bool singleMonitor)
    {
        Text = "Társnézet – Jóváhagyás";
        StartPosition = FormStartPosition.CenterParent;
        var monitorRows = screens?.Length ?? 0;
        ClientSize = new Size(400, 120 + monitorRows * 25);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var label = new Label { Text = question, Location = new Point(12, 12), Size = new Size(376, 34) };
        var no = new Button { Text = "Elutasítás", Location = new Point(184, 72 + monitorRows * 25), Width = 96, DialogResult = DialogResult.No };
        var yes = new Button { Text = "Elfogadás", Location = new Point(288, 72 + monitorRows * 25), Width = 96, DialogResult = DialogResult.Yes };
        Controls.AddRange(new Control[] { label, no, yes });
        if (screens is not null)
        {
            foreach (var screen in screens)
            {
                var option = new CheckBox
                {
                    Location = new Point(12, 48 + monitors.Count * 25),
                    AutoSize = true,
                    Text = $"{LocalScreenShare.MonitorNumber(screen)}. monitor · {screen.Bounds.Width} × {screen.Bounds.Height}",
                    Tag = screen,
                };
                option.CheckedChanged += (_, _) =>
                {
                    if (singleMonitor && option.Checked)
                    {
                        foreach (var other in monitors.Where(item => item != option))
                            other.Checked = false;
                    }
                    yes.Enabled = monitors.Any(item => item.Checked);
                };
                monitors.Add(option);
                Controls.Add(option);
            }
            yes.Enabled = false;
            if (monitors.Count > 0)
                (monitors.FirstOrDefault(option => ((Screen)option.Tag).Primary) ?? monitors[0]).Checked = true;
        }
        CancelButton = no;
        ActiveControl = no;

        var timer = new Timer { Interval = 30_000 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            DialogResult = DialogResult.Abort;
        };
        Shown += (_, _) => timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }

    public IEnumerable<Screen> ApprovedScreens => monitors.Where(item => item.Checked).Select(item => (Screen)item.Tag);

}
