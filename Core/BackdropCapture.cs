using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

public sealed class BackdropCapture : IDisposable
{
    private WriteableBitmap? _bitmap;
    private int _width;
    private int _height;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _dibBits;
    private IntPtr _oldBitmap;
    private byte[] _blurScratch = [];
    private byte[] _lastPixels = [];
    private int _lastBlur = -1;
    private bool _disposed;

    public WriteableBitmap? Bitmap => _bitmap;
    public double AverageLuminance { get; private set; } = 0.2;

    public unsafe bool CaptureBehindWindow(FrameworkElement target, double blurRadiusDip)
    {
        if (_disposed || !target.IsVisible || target.ActualWidth < 2 || target.ActualHeight < 2)
            return false;

        Point topLeft;
        Point bottomRight;
        try
        {
            topLeft = target.PointToScreen(new Point(0, 0));
            bottomRight = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));
        }
        catch
        {
            return false;
        }

        int srcX = (int)Math.Round(topLeft.X);
        int srcY = (int)Math.Round(topLeft.Y);
        int width = Math.Max(2, (int)Math.Round(bottomRight.X - topLeft.X));
        int height = Math.Max(2, (int)Math.Round(bottomRight.Y - topLeft.Y));

        EnsureBuffers(width, height);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero || _bitmap is null)
            return false;

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return false;

        try
        {
            new Span<byte>((void*)_dibBits, checked(width * height * 4)).Clear();
            bool ok = Win32Interop.CopyDesktopRegion(_memDc, screenDc, srcX, srcY, width, height);

            if (!ok)
                return false;
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        double dpiScale = width / Math.Max(1.0, target.ActualWidth);
        return ProcessPixels(width, height, blurRadiusDip * dpiScale);
    }

    internal unsafe bool CaptureSnapshot(DesktopSnapshot snapshot, PixelRegion region, double blurRadiusPx)
    {
        if (_disposed || region.IsEmpty || !snapshot.Bounds.Contains(region)) return false;
        int width = region.Right - region.Left, height = region.Bottom - region.Top;
        EnsureBuffers(width, height);
        if (_dibBits == IntPtr.Zero || _bitmap == null) return false;
        int offset = checked((region.Top - snapshot.Bounds.Top) * snapshot.Stride + (region.Left - snapshot.Bounds.Left) * 4);
        var dest = new Span<byte>((void*)_dibBits, checked(width * height * 4));
        for (int y = 0; y < height; y++)
            snapshot.Pixels.AsSpan(offset + y * snapshot.Stride, width * 4).CopyTo(dest.Slice(y * width * 4, width * 4));
        return ProcessPixels(width, height, blurRadiusPx);
    }

    private unsafe bool ProcessPixels(int width, int height, double blurRadiusPx)
    {
        if (_bitmap == null) return false;
        int blurPx = (int)Math.Round(Math.Clamp(blurRadiusPx, 0, 40));

        int byteCount = checked(width * height * 4);
        var pixels = new ReadOnlySpan<byte>((void*)_dibBits, byteCount);
        if (_lastBlur == blurPx && pixels.SequenceEqual(_lastPixels)) return true;
        if (_lastPixels.Length != byteCount) _lastPixels = new byte[byteCount];
        _bitmap.Lock();
        try
        {
            Buffer.MemoryCopy((void*)_dibBits, (void*)_bitmap.BackBuffer, byteCount, byteCount);
            byte* ptr = (byte*)_bitmap.BackBuffer;
            AverageLuminance = ForceOpaqueAlphaAndSampleLuminance(ptr, width, height);
            if (blurPx > 0)
            {
                if (_blurScratch.Length < byteCount)
                    _blurScratch = new byte[byteCount];
                ApplyGaussianLikeBlurBgra(ptr, _blurScratch, width, height, blurPx);
            }
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            pixels.CopyTo(_lastPixels);
            _lastBlur = blurPx;
        }
        finally
        {
            _bitmap.Unlock();
        }

        return true;
    }

    public static unsafe double ForceOpaqueAlphaAndSampleLuminance(byte* bgra, int width, int height)
    {
        long totalBytes = (long)width * height * 4;
        for (long i = 3; i < totalBytes; i += 4)
        {
            bgra[i] = 255;
        }

        const int cols = 8;
        const int rows = 4;
        double sum = 0;
        int samples = 0;
        for (int r = 0; r < rows; r++)
        {
            int py = (int)((r + 0.5) * height / rows);
            for (int c = 0; c < cols; c++)
            {
                int px = (int)((c + 0.5) * width / cols);
                long idx = ((long)py * width + px) * 4;
                double b = bgra[idx] / 255.0;
                double g = bgra[idx + 1] / 255.0;
                double red = bgra[idx + 2] / 255.0;
                sum += 0.299 * red + 0.587 * g + 0.114 * b;
                samples++;
            }
        }

        return samples > 0 ? sum / samples : 0.2;
    }

    public static unsafe void ApplyGaussianLikeBlurBgra(byte* srcDst, byte[] scratch, int width, int height, int radius)
    {
        if (radius <= 0 || width < 4 || height < 4) return;
        // 3-pass separable sliding-window box blur closely approximates true Gaussian blur in O(1) per pixel.
        int r1 = Math.Max(1, (int)Math.Round(radius * 0.55));
        int r2 = Math.Max(1, (int)Math.Round(radius * 0.45));
        fixed (byte* tmp = scratch)
        {
            BoxBlurPass(srcDst, tmp, width, height, r1);
            BoxBlurPass(srcDst, tmp, width, height, r2);
            BoxBlurPass(srcDst, tmp, width, height, Math.Max(1, r2 / 2));
        }
    }

    private static unsafe void BoxBlurPass(byte* buf, byte* tmp, int w, int h, int r)
    {
        int diam = r * 2 + 1;

        // Horizontal pass: buf -> tmp
        for (int y = 0; y < h; y++)
        {
            byte* rowSrc = buf + y * w * 4;
            byte* rowDst = tmp + y * w * 4;

            int sumB = rowSrc[0] * (r + 1);
            int sumG = rowSrc[1] * (r + 1);
            int sumR = rowSrc[2] * (r + 1);
            for (int i = 1; i <= r; i++)
            {
                int sx = Math.Min(i, w - 1) * 4;
                sumB += rowSrc[sx];
                sumG += rowSrc[sx + 1];
                sumR += rowSrc[sx + 2];
            }

            for (int x = 0; x < w; x++)
            {
                int dstIdx = x * 4;
                rowDst[dstIdx] = (byte)(sumB / diam);
                rowDst[dstIdx + 1] = (byte)(sumG / diam);
                rowDst[dstIdx + 2] = (byte)(sumR / diam);
                rowDst[dstIdx + 3] = 255;

                int addX = Math.Min(x + r + 1, w - 1) * 4;
                int subX = Math.Max(x - r, 0) * 4;
                sumB += rowSrc[addX] - rowSrc[subX];
                sumG += rowSrc[addX + 1] - rowSrc[subX + 1];
                sumR += rowSrc[addX + 2] - rowSrc[subX + 2];
            }
        }

        // Vertical pass: tmp -> buf
        int stride = w * 4;
        for (int x = 0; x < w; x++)
        {
            int colOff = x * 4;
            int sumB = tmp[colOff] * (r + 1);
            int sumG = tmp[colOff + 1] * (r + 1);
            int sumR = tmp[colOff + 2] * (r + 1);
            for (int i = 1; i <= r; i++)
            {
                int sy = Math.Min(i, h - 1) * stride + colOff;
                sumB += tmp[sy];
                sumG += tmp[sy + 1];
                sumR += tmp[sy + 2];
            }

            for (int y = 0; y < h; y++)
            {
                int dstIdx = y * stride + colOff;
                buf[dstIdx] = (byte)(sumB / diam);
                buf[dstIdx + 1] = (byte)(sumG / diam);
                buf[dstIdx + 2] = (byte)(sumR / diam);
                buf[dstIdx + 3] = 255;

                int addY = Math.Min(y + r + 1, h - 1) * stride + colOff;
                int subY = Math.Max(y - r, 0) * stride + colOff;
                sumB += tmp[addY] - tmp[subY];
                sumG += tmp[addY + 1] - tmp[subY + 1];
                sumR += tmp[addY + 2] - tmp[subY + 2];
            }
        }
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_bitmap != null && _dibBits != IntPtr.Zero && _width == width && _height == height)
            return;

        ReleaseGdiBuffers();

        _width = width;
        _height = height;
        _lastPixels = [];
        _lastBlur = -1;

        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        try
        {
            _memDc = Win32Interop.CreateCompatibleDC(screenDc);
            var bmi = new Win32Interop.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = width;
            bmi.bmiHeader.biHeight = -height;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            _dibBitmap = Win32Interop.CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap != IntPtr.Zero)
            {
                _oldBitmap = Win32Interop.SelectObject(_memDc, _dibBitmap);
            }
        }
        finally
        {
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
    }

    private void ReleaseGdiBuffers()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                Win32Interop.SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }
            if (_dibBitmap != IntPtr.Zero)
            {
                Win32Interop.DeleteObject(_dibBitmap);
                _dibBitmap = IntPtr.Zero;
            }
            Win32Interop.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseGdiBuffers();
        _bitmap = null;
    }
}
