using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Tarsnezet.Preview.Core;

namespace Tarsnezet.Preview.UI;

public partial class AboutView : UserControl
{
    private static readonly Regex InlinePattern = new(
        @"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))",
        RegexOptions.Compiled);

    public AboutView()
    {
        InitializeComponent();
        VersionBadgeText.Text = $"v{TarsnezetEngine.PreviewVersion}";
        RenderReadme(LoadEmbeddedReadme());
    }

    private static string LoadEmbeddedReadme()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Tarsnezet.README.md");
            if (stream is null)
                return "A README.md tartalma nem érhető el.";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return "A README.md tartalma nem olvasható.";
        }
    }

    private void RenderReadme(string markdown)
    {
        ContentPanel.Children.Clear();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCodeBlock = false;
        var codeBuffer = new StringBuilder();

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCodeBlock)
                {
                    AddCodeBlock(codeBuffer.ToString().TrimEnd());
                    codeBuffer.Clear();
                    inCodeBlock = false;
                }
                else
                {
                    inCodeBlock = true;
                }
                continue;
            }

            if (inCodeBlock)
            {
                codeBuffer.AppendLine(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                AddHeading(line.Substring(2).Trim(), 20, new Thickness(0, 0, 0, 10));
                continue;
            }
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = line.Substring(3).Trim();
                if (string.Equals(heading, "Indítás két gépen", StringComparison.OrdinalIgnoreCase))
                    break;
                AddHeading(heading, 15.5, new Thickness(0, 18, 0, 8));
                continue;
            }
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                AddHeading(line.Substring(4).Trim(), 13.5, new Thickness(0, 12, 0, 6));
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                AddBullet("•", line.Substring(2).Trim());
                continue;
            }

            var numbered = Regex.Match(line, @"^(\d+\.)\s+(.*)$");
            if (numbered.Success)
            {
                AddBullet(numbered.Groups[1].Value, numbered.Groups[2].Value.Trim());
                continue;
            }

            var paragraph = new TextBlock
            {
                FontSize = 13,
                LineHeight = 20,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            };
            AppendFormattedInlines(paragraph.Inlines, line);
            ContentPanel.Children.Add(paragraph);
        }
    }

    private void AddHeading(string text, double fontSize, Thickness margin)
    {
        ContentPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = margin,
        });
    }

    private void AddBullet(string marker, string text)
    {
        var grid = new Grid { Margin = new Thickness(6, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var markerBlock = new TextBlock
        {
            Text = marker,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(markerBlock, 0);

        var body = new TextBlock
        {
            FontSize = 13,
            LineHeight = 20,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        AppendFormattedInlines(body.Inlines, text);
        Grid.SetColumn(body, 1);

        grid.Children.Add(markerBlock);
        grid.Children.Add(body);
        ContentPanel.Children.Add(grid);
    }

    private void AddCodeBlock(string code)
    {
        ContentPanel.Children.Add(new Border
        {
            Background = (Brush)FindResource("InsetBrush"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 4, 0, 10),
            Child = new TextBlock
            {
                Text = code,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 12,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap,
            },
        });
    }

    private void AppendFormattedInlines(InlineCollection inlines, string text)
    {
        var lastIndex = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > lastIndex)
                inlines.Add(new Run(text.Substring(lastIndex, match.Index - lastIndex)));

            var token = match.Value;
            if (token.StartsWith("**", StringComparison.Ordinal) && token.EndsWith("**", StringComparison.Ordinal))
            {
                inlines.Add(new Run(token.Substring(2, token.Length - 4))
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                });
            }
            else if (token.StartsWith("`", StringComparison.Ordinal) && token.EndsWith("`", StringComparison.Ordinal))
            {
                inlines.Add(new Run(token.Substring(1, token.Length - 2))
                {
                    FontFamily = new FontFamily("Consolas, Courier New"),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("AccentTextBrush"),
                });
            }
            else if (token.StartsWith("[", StringComparison.Ordinal))
            {
                var closeBracket = token.IndexOf(']');
                var label = closeBracket > 1 ? token.Substring(1, closeBracket - 1) : token;
                inlines.Add(new Run(label)
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("AccentTextBrush"),
                });
            }

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < text.Length)
            inlines.Add(new Run(text.Substring(lastIndex)));
    }
}
