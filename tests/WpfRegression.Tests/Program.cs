using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class Program
{
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("FAIL: " + description);
        Console.WriteLine("PASS: " + description);
    }

    [STAThread]
    private static void Main()
    {
        var source = new DrawingImage(new GeometryDrawing(Brushes.Blue, null,
            new RectangleGeometry(new Rect(0, 0, 700, 2145))));
        var image = new BackdropImage { Source = source };
        var layer = new ZeroLayoutBackdropLayer { Child = image, ClipToBounds = true };
        var host = new Grid();
        host.Children.Add(layer);
        var content = new Border { Width = 700, Height = 131 };
        host.Children.Add(content);
        host.Measure(new Size(700, double.PositiveInfinity));
        Check(host.DesiredSize.Height == 131, "Tall source cannot inflate launcher desired height");
        host.Arrange(new Rect(0, 0, 700, 131));
        Check(image.ActualWidth == 700 && image.ActualHeight == 131, "Backdrop fits the launcher exactly");
        Check(layer.Clip is RectangleGeometry clip && clip.Rect == new Rect(0, 0, 700, 131) && clip.RadiusX == 20, "Backdrop is clipped to rounded window bounds");
        content.Height = 479;
        // The test uses a disconnected visual tree without a Window layout manager.
        // Explicitly remeasure the parent, as WPF does during a live layout pass.
        host.InvalidateMeasure();
        host.Measure(new Size(700, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, 700, 479));
        Check(host.DesiredSize.Height == 479, $"Host follows content height (actual desired {host.DesiredSize.Height})");
        Check(image.ActualHeight == 479, $"Backdrop tracks changing result count (actual {image.ActualHeight})");
        Check(layer.Clip is RectangleGeometry resized && resized.Rect == new Rect(0, 0, 700, 479), "Rounded clip follows resize");
        image.Source = new DrawingImage(new GeometryDrawing(Brushes.Red, null,
            new RectangleGeometry(new Rect(0, 0, 3840, 2160))));
        host.Measure(new Size(700, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, 700, 479));
        Check(image.ActualHeight == 479 && host.DesiredSize.Height == 479, "Source replacement does not change layout");

        const int busy = unchecked((int)0x800401D0);
        int attempts = 0, waits = 0;
        Task Wait(int _, CancellationToken token) { waits++; token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        ClipboardRetry.CopyAsync(() => { if (++attempts < 3) throw new COMException("busy", busy); }, CancellationToken.None, Wait).GetAwaiter().GetResult();
        Check(attempts == 3 && waits == 2, "Transient clipboard contention retries");
        attempts = 0;
        try { ClipboardRetry.CopyAsync(() => { attempts++; throw new COMException("busy", busy); }, CancellationToken.None, Wait).GetAwaiter().GetResult(); throw new Exception("Expected error"); }
        catch (COMException ex) when (ex.HResult == busy) { Check(attempts == 8, "Persistent contention bounded to eight attempts"); }
        attempts = 0;
        try { ClipboardRetry.CopyAsync(() => { attempts++; throw new COMException("other error", unchecked((int)0x80004005)); }, CancellationToken.None, Wait).GetAwaiter().GetResult(); throw new Exception("Expected error"); }
        catch (COMException) { Check(attempts == 1, "Unrelated clipboard errors are not retried"); }
        using var cts = new CancellationTokenSource();
        attempts = 0;
        try { ClipboardRetry.CopyAsync(() => { attempts++; throw new COMException("busy", busy); }, cts.Token, (_, _) => { cts.Cancel(); return Task.CompletedTask; }).GetAwaiter().GetResult(); throw new Exception("Expected cancellation"); }
        catch (OperationCanceledException) { Check(attempts == 1, "Closing report cancels clipboard retry"); }
        int lockDepth = 0;
        bool available = false;
        bool TryPresent() { lockDepth++; return available && lockDepth == 1; }
        void Unlock() { lockDepth--; }
        bool allDeferred = true;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            using var failed = PresentationLock.TryAcquire(TryPresent, Unlock);
            allDeferred &= !failed.Acquired;
        }
        Check(allDeferred, "Contended presentation skips drawing");
        Check(lockDepth == 0, "Failed WPF TryLock attempts never leak lock depth");
        available = true;
        using (var recovered = PresentationLock.TryAcquire(TryPresent, Unlock))
            Check(recovered.Acquired, "Presentation recovers after contention");
        Check(lockDepth == 0, "Successful presentation releases lock");
        var realImage = new System.Windows.Interop.D3DImage();
        using (var real = PresentationLock.TryAcquire(realImage, 3))
            Check(real.Acquired, "Real WPF D3DImage lease acquires");
        realImage.Lock();
        try
        {
            // WPF nested TryLock returns false but still increments the count.
            using var nested = PresentationLock.TryAcquire(realImage, 3);
            Check(!nested.Acquired, "Real WPF nested TryLock reports false");
        }
        finally { realImage.Unlock(); }
        using (var real = PresentationLock.TryAcquire(realImage, 3))
            Check(real.Acquired, "Real WPF lease reacquires after nested false result");
        Console.WriteLine("WPF layout, presentation and clipboard checks passed.");
    }
}
