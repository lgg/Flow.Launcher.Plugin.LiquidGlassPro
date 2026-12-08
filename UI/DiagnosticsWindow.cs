using System;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using Flow.Launcher.Plugin.LiquidGlassPro.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.UI;

internal sealed class DiagnosticsWindow : Window
{
    private static SolidColorBrush BrushFrom(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    public DiagnosticsWindow(string report, bool dark)
    {
        Title = "Liquid Glass Pro — Rendering diagnostics";
        Width = 740; Height = 580; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        bool highContrast = SystemParameters.HighContrast;
        dark &= !highContrast;
        Brush background = dark ? BrushFrom("#202124") : SystemColors.WindowBrush;
        Brush foreground = dark ? BrushFrom("#E8EAED") : SystemColors.WindowTextBrush;
        Brush surface = dark ? BrushFrom("#17181A") : SystemColors.WindowBrush;
        Brush border = dark ? BrushFrom("#4B4D52") : SystemColors.ActiveBorderBrush;
        Brush button = dark ? BrushFrom("#303238") : SystemColors.ControlBrush;
        Brush hover = dark ? BrushFrom("#42454D") : SystemColors.ControlLightBrush;
        Brush pressed = dark ? BrushFrom("#525660") : SystemColors.ControlDarkBrush;
        Background = background;
        Foreground = foreground;
        Resources[SystemColors.WindowBrushKey] = surface;
        Resources[SystemColors.WindowTextBrushKey] = foreground;
        Resources[SystemColors.ControlBrushKey] = button;
        Resources[SystemColors.ControlTextBrushKey] = foreground;
        Resources[SystemColors.ControlLightBrushKey] = hover;
        Resources[SystemColors.ControlDarkBrushKey] = pressed;
        if (dark) SourceInitialized += (_, _) =>
        {
            int value = 1;
            var hwnd = new WindowInteropHelper(this).Handle;
            // Windows 10's immersive-dark caption support varies by build.
            if (Win32Interop.DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
                Win32Interop.DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
        };

        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = "Snapshot taken before this dialog opened. Includes startup, rendering transitions, performance and previous session events. Copy or save the complete report.",
            Foreground = foreground, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        grid.Children.Add(label);
        var text = new TextBox { Text = report, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Background = surface, Foreground = foreground, BorderBrush = border, CaretBrush = foreground,
            FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8) };
        Grid.SetRow(text, 1); grid.Children.Add(text);

        var lifetime = new CancellationTokenSource();
        Closed += (_, _) => lifetime.Cancel();
        var status = new TextBlock { Foreground = foreground, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0) };
        var copy = new Button { Content = "Copy report", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += async (_, _) =>
        {
            copy.IsEnabled = false;
            copy.Content = "Copying…";
            status.Text = "";
            try
            {
                await ClipboardRetry.CopyAsync(() => Clipboard.SetText(report), lifetime.Token);
                copy.Content = "Copied";
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex)
            {
                copy.Content = "Copy report";
                status.Text = $"Clipboard unavailable (0x{ex.HResult:X8}). Retry or use Save report…";
                text.Focus(); text.SelectAll();
            }
            finally { if (!lifetime.IsCancellationRequested) copy.IsEnabled = true; }
        };
        var save = new Button { Content = "Save report…", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        save.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { FileName = "LiquidGlassPro-diagnostics.txt", Filter = "Text report (*.txt)|*.txt", DefaultExt = ".txt", AddExtension = true };
            try
            {
                if (dialog.ShowDialog(this) == true)
                {
                    File.WriteAllText(dialog.FileName, report);
                    status.Text = "Report saved.";
                }
            }
            catch (Exception ex) { status.Text = $"Could not save report: {ex.Message}"; }
        };
        var close = new Button { Content = "Close", Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        close.Click += (_, _) => Close();
        if (dark)
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.BackgroundProperty, button));
            style.Setters.Add(new Setter(Control.ForegroundProperty, foreground));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, border));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            var template = new ControlTemplate(typeof(Button));
            var frame = new FrameworkElementFactory(typeof(Border));
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            frame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            frame.AppendChild(presenter);
            template.VisualTree = frame;
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(Control.BackgroundProperty, hover)); style.Triggers.Add(over);
            var down = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            down.Setters.Add(new Setter(Control.BackgroundProperty, pressed)); style.Triggers.Add(down);
            var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Control.BorderBrushProperty, foreground)); style.Triggers.Add(focus);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.6)); style.Triggers.Add(disabled);
            copy.Style = style; save.Style = style; close.Style = style;
        }
        buttons.Children.Add(copy); buttons.Children.Add(save); buttons.Children.Add(close);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 2); grid.Children.Add(footer);
        Content = grid;
    }
}
