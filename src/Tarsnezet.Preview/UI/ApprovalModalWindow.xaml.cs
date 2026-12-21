using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tarsnezet.Preview.Core;
using WinForms = System.Windows.Forms;

namespace Tarsnezet.Preview.UI;

public partial class ApprovalModalWindow : Window
{
    private readonly List<CheckBox> monitorChecks = new();
    private readonly bool singleMonitor;
    private readonly CancellationTokenRegistration cancelRegistration;
    private bool accepted;
    private bool updatingSelection;

    internal ApprovalModalWindow(ApprovalRequest request)
    {
        InitializeComponent();
        singleMonitor = request.SingleMonitor;

        Title = $"Társnézet – {request.Title}";
        TitleText.Text = request.Title;
        MessageText.Text = request.Message;
        IconGlyph.Text = request.Kind switch
        {
            ApprovalKind.Pair => "\uE71B",
            ApprovalKind.Mouse => "\uE962",
            _ => "\uE7F4",
        };

        if (request.Screens is { Length: > 0 } screens)
        {
            MonitorListPanel.Visibility = Visibility.Visible;
            var primary = screens.FirstOrDefault(s => s.Primary) ?? screens[0];
            foreach (var screen in screens)
            {
                var check = BuildMonitorCheckBox(screen, ReferenceEquals(screen, primary));
                monitorChecks.Add(check);
                MonitorListPanel.Children.Add(check);
            }
            UpdateAcceptState();
        }

        cancelRegistration = request.Cancellation.Register(() =>
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded)
                {
                    accepted = false;
                    Close();
                }
            }));
        });

        ContentRendered += (_, _) =>
        {
            WindowFlasher.BringToFrontAndFlash(this);
            System.Windows.Input.Keyboard.Focus(RejectButton);
        };
        Closed += (_, _) => cancelRegistration.Dispose();
    }

    public ApprovalModalWindow(string title, string message, string confirmLabel, bool isDanger)
    {
        InitializeComponent();
        Title = $"Társnézet – {title}";
        TitleText.Text = title;
        SubtitleText.Text = isDanger ? "Visszafordíthatatlan művelet" : "Megerősítés";
        MessageText.Text = message;
        IconGlyph.Text = isDanger ? "\uE7BA" : "\uE946";
        AcceptButton.Content = confirmLabel;
        RejectButton.Content = "Mégse";
        if (isDanger)
            AcceptButton.Style = (Style)FindResource("DangerButton");

        ContentRendered += (_, _) =>
        {
            WindowFlasher.BringToFrontAndFlash(this);
            System.Windows.Input.Keyboard.Focus(RejectButton);
        };
    }

    internal ApprovalResult GetResult() => new()
    {
        Accepted = accepted,
        Screens = accepted
            ? monitorChecks.Where(c => c.IsChecked == true).Select(c => (WinForms.Screen)c.Tag).ToArray()
            : Array.Empty<WinForms.Screen>(),
    };

    private CheckBox BuildMonitorCheckBox(WinForms.Screen screen, bool initiallySelected)
    {
        var number = LocalScreenShare.MonitorNumber(screen);
        var w = screen.Bounds.Width;
        var h = screen.Bounds.Height;
        var orientation = h > w ? "Álló" : h == w ? "Négyzetes" : "Fekvő";
        var gcd = Gcd(w, h);
        var ratio = $"{w / gcd}:{h / gcd}";

        var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = $"{number}. kijelző ({(screen.Primary ? "Főképernyő" : "Másodlagos")})",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (screen.Primary)
        {
            titleRow.Children.Add(new Border
            {
                Background = (Brush)FindResource("AccentSubtleBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "ELSŐDLEGES",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("AccentTextBrush"),
                },
            });
        }
        textCol.Children.Add(titleRow);
        textCol.Children.Add(new TextBlock
        {
            Text = $"{w} × {h}  ·  {ratio}  ·  {orientation}",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 2, 0, 0),
        });

        var check = new CheckBox
        {
            Style = (Style)FindResource("MonitorCardCheckBox"),
            Content = textCol,
            Tag = screen,
            IsChecked = initiallySelected,
        };
        check.Checked += OnMonitorSelectionChanged;
        check.Unchecked += OnMonitorSelectionChanged;
        return check;
    }

    private void OnMonitorSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (updatingSelection)
            return;
        if (singleMonitor && sender is CheckBox current && current.IsChecked == true)
        {
            updatingSelection = true;
            try
            {
                foreach (var other in monitorChecks)
                {
                    if (!ReferenceEquals(other, current))
                        other.IsChecked = false;
                }
            }
            finally
            {
                updatingSelection = false;
            }
        }
        UpdateAcceptState();
    }

    private void UpdateAcceptState()
    {
        AcceptButton.IsEnabled = monitorChecks.Count == 0 || monitorChecks.Any(c => c.IsChecked == true);
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Max(1, a);
    }

    private void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        accepted = true;
        DialogResult = true;
        Close();
    }

    private void RejectButton_Click(object sender, RoutedEventArgs e)
    {
        accepted = false;
        DialogResult = false;
        Close();
    }
}
