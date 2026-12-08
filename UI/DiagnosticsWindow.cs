using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Flow.Launcher.Plugin.LiquidGlassPro.UI;

internal sealed class DiagnosticsWindow : Window
{
    public DiagnosticsWindow(string report)
    {
        Title = "Liquid Glass Pro — Rendering diagnostics";
        Width = 740; Height = 580; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = SystemColors.WindowBrush;
        Foreground = SystemColors.WindowTextBrush;
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = "Snapshot taken before this dialog opened. Copy the report to share diagnostics.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        grid.Children.Add(label);
        var text = new TextBox { Text = report, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8) };
        Grid.SetRow(text, 1); grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        var copy = new Button { Content = "Copy report", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(report); copy.Content = "Copied"; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Clipboard unavailable"); }
        };
        var close = new Button { Content = "Close", Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        close.Click += (_, _) => Close();
        buttons.Children.Add(copy); buttons.Children.Add(close);
        Grid.SetRow(buttons, 2); grid.Children.Add(buttons);
        Content = grid;
    }
}
