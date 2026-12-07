using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MagicCommunity.Platform.Effects;

/// <summary>A static photograph of the background, blurred in our own pixels. No compositor
/// material or private API. Capture BEFORE showing the owner; refresh only while it is hidden.
/// The caller owns cache invalidation after moves, wallpaper changes and DPI changes.</summary>
public static class SelfDrawnGlass
{
    public sealed record Background(BitmapSource Image, string Source, string Detail);

    public static Background Capture(int left, int top, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        string rejection;
        try {
            byte[] pixels = CaptureScreen(left, top, width, height);
            int visible = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i] > 8 || pixels[i + 1] > 8 || pixels[i + 2] > 8) visible++;
            // Do not mistake a few nonzero cursor/capture artefacts for an accessible desktop.
            if (visible > width * (long)height / 200)
                return new(Freeze(width, height, pixels), "BitBlt", "Screen DC, SRCCOPY; captured before demo HWND became visible.");
            rejection = "BitBlt returned >=99.5% near-black pixels (channels <=8).";
        }
        catch (Win32Exception error) { rejection = "Screen DC capture failed: " + error.Message; }
        return Wallpaper(left, top, width, height, rejection);
    }

    /// <summary>1/8 WIC downsample, three separable box passes, WIC upsample, tint and
    /// deterministic +/-2 grain. Output is opaque, frozen and reusable across WPF frames.</summary>
    public static BitmapSource Render(BitmapSource background, int reduction = 8)
    {
        if (reduction < 2 || reduction > 32) throw new ArgumentOutOfRangeException(nameof(reduction));
        int width = background.PixelWidth, height = background.PixelHeight;
        int smallWidth = Math.Max(1, width / reduction), smallHeight = Math.Max(1, height / reduction);
        var scaled = new TransformedBitmap(background, new ScaleTransform((double)smallWidth / width, (double)smallHeight / height));
        var format = new FormatConvertedBitmap(scaled, PixelFormats.Bgr32, null, 0);
        byte[] small = new byte[smallWidth * smallHeight * 4], scratch = new byte[small.Length];
        format.CopyPixels(small, smallWidth * 4, 0);
        for (int pass = 0; pass < 3; pass++) {
            Box(small, scratch, smallWidth, smallHeight, true);
            Box(scratch, small, smallWidth, smallHeight, false);
        }
        var up = new TransformedBitmap(Freeze(smallWidth, smallHeight, small), new ScaleTransform((double)width / smallWidth, (double)height / smallHeight));
        byte[] pixels = new byte[width * height * 4];
        up.CopyPixels(pixels, width * 4, 0);
        uint noise = 0x19641207;
        for (int i = 0; i < pixels.Length; i += 4) {
            noise ^= noise << 13; noise ^= noise >> 17; noise ^= noise << 5;
            int grain = (int)(noise % 5) - 2;
            // A 38% midnight tint preserves the underlying wallpaper's colour structure.
            pixels[i] = (byte)Math.Clamp((pixels[i] * 158 + 31 * 98) / 256 + grain, 0, 255);
            pixels[i + 1] = (byte)Math.Clamp((pixels[i + 1] * 158 + 25 * 98) / 256 + grain, 0, 255);
            pixels[i + 2] = (byte)Math.Clamp((pixels[i + 2] * 158 + 20 * 98) / 256 + grain, 0, 255);
            pixels[i + 3] = 255;
        }
        return Freeze(width, height, pixels);
    }

    /// <summary>Same blur, kept at 1/reduction. A blurred image carries no detail finer than
    /// the blur radius, so upsampling it back to native pixels buys nothing and costs the
    /// texture budget on every frame: the brush stretches the small image itself, which is
    /// where a drag spends its time. Returns the scale the caller needs to map native
    /// coordinates into the cached pixels.</summary>
    public static (BitmapSource Image, double Scale) RenderLowRes(BitmapSource background, int reduction = 8)
    {
        if (reduction < 2 || reduction > 32) throw new ArgumentOutOfRangeException(nameof(reduction));
        int width = background.PixelWidth, height = background.PixelHeight;
        int smallWidth = Math.Max(1, width / reduction), smallHeight = Math.Max(1, height / reduction);
        var scaled = new TransformedBitmap(background, new ScaleTransform((double)smallWidth / width, (double)smallHeight / height));
        var format = new FormatConvertedBitmap(scaled, PixelFormats.Bgr32, null, 0);
        byte[] small = new byte[smallWidth * smallHeight * 4], scratch = new byte[small.Length];
        format.CopyPixels(small, smallWidth * 4, 0);
        for (int pass = 0; pass < 3; pass++) {
            Box(small, scratch, smallWidth, smallHeight, true);
            Box(scratch, small, smallWidth, smallHeight, false);
        }
        uint noise = 0x19641207;
        for (int i = 0; i < small.Length; i += 4) {
            noise ^= noise << 13; noise ^= noise >> 17; noise ^= noise << 5;
            // One step of grain instead of two: at this scale the brush interpolates each texel
            // over 8x8 native pixels, so a wider range would read as blocky noise rather than film.
            int grain = (int)(noise % 3) - 1;
            small[i] = (byte)Math.Clamp((small[i] * 158 + 31 * 98) / 256 + grain, 0, 255);
            small[i + 1] = (byte)Math.Clamp((small[i + 1] * 158 + 25 * 98) / 256 + grain, 0, 255);
            small[i + 2] = (byte)Math.Clamp((small[i + 2] * 158 + 20 * 98) / 256 + grain, 0, 255);
            small[i + 3] = 255;
        }
        return (Freeze(smallWidth, smallHeight, small), (double)smallWidth / width);
    }

    private static void Box(byte[] source, byte[] destination, int width, int height, bool horizontal)
    {
        const int radius = 2;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) {
                int target = (y * width + x) * 4;
                for (int c = 0; c < 3; c++) {
                    int sum = 0;
                    for (int d = -radius; d <= radius; d++) {
                        int sx = horizontal ? Math.Clamp(x + d, 0, width - 1) : x;
                        int sy = horizontal ? y : Math.Clamp(y + d, 0, height - 1);
                        sum += source[(sy * width + sx) * 4 + c];
                    }
                    destination[target + c] = (byte)(sum / 5);
                }
                destination[target + 3] = 255;
            }
    }

    private static BitmapSource Freeze(int width, int height, byte[] pixels)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        image.Freeze(); return image;
    }

    private static Background Wallpaper(int left, int top, int width, int height, string rejection)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        string path = Environment.ExpandEnvironmentVariables(key?.GetValue("WallPaper") as string ?? "");
        if (!File.Exists(path)) throw new IOException(rejection + " Registry wallpaper file is missing: " + path);
        string style = key?.GetValue("WallpaperStyle")?.ToString() ?? "10";
        bool tiled = key?.GetValue("TileWallpaper")?.ToString() == "1";
        BitmapSource wallpaper;
        using (var stream = File.OpenRead(path)) {
            wallpaper = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            wallpaper.Freeze();
        }
        var nativeRect = new NativeRect { Left = left, Top = top, Right = left + width, Bottom = top + height };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromRect(ref nativeRect, 2), ref info)) throw new Win32Exception();
        var monitor = info.Monitor;
        if (style == "22") monitor = new NativeRect { Left = GetSystemMetrics(76), Top = GetSystemMetrics(77),
            Right = GetSystemMetrics(76) + GetSystemMetrics(78), Bottom = GetSystemMetrics(77) + GetSystemMetrics(79) };
        double mw = monitor.Right - monitor.Left, mh = monitor.Bottom - monitor.Top;
        double iw = wallpaper.PixelWidth, ih = wallpaper.PixelHeight;
        double sx = mw / iw, sy = mh / ih;
        if (style is "10" or "22") sx = sy = Math.Max(sx, sy); // Fill / span
        else if (style == "6") sx = sy = Math.Min(sx, sy); // Fit
        else if (style != "2") sx = sy = 1; // Center / tile; 2 = stretch
        double dw = iw * sx, dh = ih * sy;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            var desktop = SystemColors.DesktopColor;
            dc.DrawRectangle(new SolidColorBrush(desktop), null, new Rect(0, 0, width, height));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
            if (tiled) {
                double ox = monitor.Left - left, oy = monitor.Top - top;
                double firstX = ox + Math.Floor(-ox / iw) * iw, firstY = oy + Math.Floor(-oy / ih) * ih;
                for (double y = firstY; y < height; y += ih)
                    for (double x = firstX; x < width; x += iw) dc.DrawImage(wallpaper, new Rect(x, y, iw, ih));
            }
            else dc.DrawImage(wallpaper, new Rect(monitor.Left - left + (mw - dw) / 2,
                monitor.Top - top + (mh - dh) / 2, dw, dh));
            dc.Pop();
        }
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual); result.Freeze();
        return new(result, "RegistryWallpaper", $"{rejection} HKCU\\Control Panel\\Desktop\\WallPaper={path}; style={style}; tile={tiled}; monitor={monitor.Left},{monitor.Top},{mw},{mh}. Wallpaper crop only; desktop icons/other windows are unavailable.");
    }

    private static byte[] CaptureScreen(int left, int top, int width, int height)
    {
        nint screen = GetDC(0), memory = 0, bitmap = 0, previous = 0;
        try {
            if (screen == 0) throw new Win32Exception();
            memory = CreateCompatibleDC(screen);
            if (memory == 0) throw new Win32Exception();
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(screen, ref info, 0, out nint bits, 0, 0);
            if (bitmap == 0) throw new Win32Exception();
            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) throw new Win32Exception();
            if (!BitBlt(memory, 0, 0, width, height, screen, left, top, 0x00CC0020)) throw new Win32Exception();
            if (!GdiFlush()) throw new Win32Exception();
            byte[] pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length); return pixels;
        }
        finally {
            if (previous != 0 && previous != -1) SelectObject(memory, previous);
            if (bitmap != 0) EffectNative.DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            if (screen != 0) ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, ImageSize; public int XPelsPerMeter, YPelsPerMeter; public uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint rop);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint MonitorFromRect(ref NativeRect rect, uint flags);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetSystemMetrics(int index);
}
