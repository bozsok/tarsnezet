using System.Runtime.InteropServices;
using System.Windows;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class SessionErrorWindow : Window
{
    private readonly SessionDisconnectInfo info;

    internal SessionErrorWindow(SessionDisconnectInfo info)
    {
        this.info = info;
        InitializeComponent();
        Title = info.Title;
        TitleText.Text = info.Title;
        SummaryText.Text = info.Summary;
        TechnicalTextBox.Text = info.TechnicalDetails;
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var fullText = $"{info.Title}\r\n{info.Summary}\r\n\r\n--- Technikai részletek ---\r\n{info.TechnicalDetails}";
        try
        {
            Clipboard.SetText(fullText);
            CopiedHintText.Visibility = Visibility.Visible;
        }
        catch (ExternalException)
        {
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e) => Close();
}
