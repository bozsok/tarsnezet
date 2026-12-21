using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Tarsnezet.Preview.UI;

public partial class H265HelpWindow : Window
{
    private const string HevcStoreUri = "ms-windows-store://pdp/?productid=9nmzlz57r3t7";
    private const string HevcStoreWebUrl = "https://apps.microsoft.com/detail/9nmzlz57r3t7";

    public H265HelpWindow(bool encoderSupported, bool decoderSupported)
    {
        InitializeComponent();
        ApplyStatus(EncoderPill, EncoderStatusText, encoderSupported);
        ApplyStatus(DecoderPill, DecoderStatusText, decoderSupported);
    }

    private void ApplyStatus(System.Windows.Controls.Border pill, System.Windows.Controls.TextBlock text, bool supported)
    {
        pill.Background = (Brush)FindResource(supported ? "SuccessFillBrush" : "DangerSubtleBrush");
        text.Foreground = (Brush)FindResource(supported ? "SuccessTextBrush" : "DangerTextBrush");
        text.Text = supported ? "Elérhető" : "Hiányzik";
    }

    private void OpenStoreButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(HevcStoreUri) { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo(HevcStoreWebUrl) { UseShellExecute = true });
            }
            catch
            {
                // Ha nincs társított böngésző/Store, ne omoljon össze
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
