using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MagicCommunity.Platform.Effects;

/// <summary>Explicit, isolated visual demonstration. Never constructed by normal startup.</summary>
public static class GlassDemo
{
    private const int Width = 900, Height = 600, Margin = 28;

    public static int Run(string root, string[] args)
    {
        string runId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        string output = Path.Combine(root, "artifacts", "glass-demo", runId);
        Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window {
            Title = "Magic Community · Self-drawn glass demo", Width = Width, Height = Height,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual, Background = Brushes.Transparent,
            ShowInTaskbar = true, UseLayoutRounding = true
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        nint hwnd = new WindowInteropHelper(window).EnsureHandle();
        uint dpi = EffectNative.GetDpiForWindow(hwnd);
        double scale = dpi / 96.0;
        window.Width = Width / scale; window.Height = Height / scale;
        var work = SystemParameters.WorkArea;
        window.Left = work.Left + (work.Width - window.Width) / 2;
        window.Top = work.Top + (work.Height - window.Height) / 2;
        // Make the capture and HWND use the same PHYSICAL rectangle at any startup DPI.
        if (!SetWindowPos(hwnd, 0, (int)Math.Round(window.Left * scale), (int)Math.Round(window.Top * scale), Width, Height, 0x14)
            || !EffectNative.GetWindowRect(hwnd, out var rect)) throw new InvalidOperationException("Demo HWND placement failed.");

        var captureWatch = Stopwatch.StartNew();
        var surround = SelfDrawnGlass.Capture(rect.Left - Margin, rect.Top - Margin, Width + 2 * Margin, Height + 2 * Margin);
        captureWatch.Stop();
        var background = new CroppedBitmap(surround.Image, new Int32Rect(Margin, Margin, Width, Height));
        background.Freeze();
        Save(surround.Image, Path.Combine(output, "00-background.png"));
        var watch = Stopwatch.StartNew();
        var glass = SelfDrawnGlass.Render(background);
        watch.Stop();
        double firstFrameMs = watch.Elapsed.TotalMilliseconds;
        var samples = new List<double>();
        for (int i = 0; i < 9; i++) {
            watch.Restart(); SelfDrawnGlass.Render(background); watch.Stop();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        var view = new DemoSurface();
        var viewport = new Viewbox { Stretch = Stretch.Fill, Child = view };
        window.Content = viewport;
        using var region = new RoundedCornerRegion(hwnd);
        int exitCode = 1;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () => {
            try {
                // A shown top-level HWND is used in all three states, not an offscreen drawing.
                window.Show();
                if (!EffectNative.GetWindowRect(hwnd, out var shown) || shown.Left != rect.Left || shown.Top != rect.Top
                    || shown.Right - shown.Left != Width || shown.Bottom - shown.Top != Height)
                    throw new InvalidOperationException("Shown HWND does not match the captured physical rectangle.");
                var shots = new List<BitmapSource>();
                var regionResults = new List<EffectResult>();
                for (int state = 0; state < 3; state++) {
                    bool rounded = state > 0;
                    var result = region.SetEnabled(rounded, 22 / scale);
                    regionResults.Add(result);
                    if (result.Outcome != EffectOutcome.Applied) throw new InvalidOperationException(result.Note);
                    view.SetState(state == 2 ? glass : null, rounded);
                    await Task.Delay(180); // Allow shown-window layout/render messages to run.
                    window.UpdateLayout();
                    var live = Snapshot(viewport, Width, Height);
                    var screenshot = Surround(live, surround.Image);
                    string name = state switch { 0 => "01-before.png", 1 => "02-rounded.png", _ => "03-glass.png" };
                    Save(screenshot, Path.Combine(output, name)); shots.Add(screenshot);
                }
                Save(Compare(shots[0], shots[2]), Path.Combine(output, "04-compare.png"));
                var report = new {
                    runId, backgroundSource = surround.Source, backgroundDetail = surround.Detail,
                    width = Width, height = Height, dpi, hwnd = $"0x{hwnd:X}", shownTopLevelWindow = true,
                    screenRectangle = new { rect.Left, rect.Top, rect.Right, rect.Bottom },
                    captureMs = captureWatch.Elapsed.TotalMilliseconds, firstFrameMs,
                    warmFrameMedianMs = samples.Order().ElementAt(samples.Count / 2), warmFrameSamplesMs = samples,
                    timingScope = "900x600 WIC downsample + 3 box passes + WIC upsample + tint/grain + frozen bitmap; excludes background capture, UI and PNG encoding.",
                    degradation = "Static cached frame: never regenerate on paint. If a refresh exceeds 8ms, build/cache the blurred wallpaper once per monitor/DPI/wallpaper, crop on movement, or increase reduction from 8 to 16. Refresh after hiding the owner to avoid self-capture. Current demo measures and caches synchronously once; no live drag refresh.",
                    export = "RenderTargetBitmap of the shown HWND's WPF viewport, composed over the captured surrounding background; 04 juxtaposes those actual exports at 1:1, before / glass.",
                    regionResults, allPass = true,
                    images = new[] { "01-before.png", "02-rounded.png", "03-glass.png", "04-compare.png" }.Select(name => Path.Combine(output, name)).ToArray(),
                    limitations = "Static self-drawn wallpaper/screen photograph, not system material. Native HRGN edges are binary and may show a one-pixel step; WPF content clip is antialiased. Wallpaper fallback cannot include desktop icons or intervening windows. No live updates while dragging."
                };
                File.WriteAllText(Path.Combine(output, "report.json"), JsonSerializer.Serialize(report, StateStore.Json));
                exitCode = 0;
            }
            catch (Exception error) {
                File.WriteAllText(Path.Combine(output, "failure.json"), JsonSerializer.Serialize(new { allPass = false, error = error.ToString() }, StateStore.Json));
            }
            finally {
                region.Restore(); // Restore while HWND is still alive; Dispose remains idempotent.
                window.Close(); app.Shutdown(exitCode);
            }
        }));
        app.Run(); return exitCode;
    }

    private static BitmapSource Snapshot(FrameworkElement viewport, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            dc.DrawRectangle(new VisualBrush(viewport) { Stretch = Stretch.Fill }, null, new Rect(0, 0, width, height));
        }
        return Render(visual, width, height);
    }

    private static BitmapSource Surround(BitmapSource live, BitmapSource background)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            dc.DrawImage(background, new Rect(0, 0, background.PixelWidth, background.PixelHeight));
            dc.DrawImage(live, new Rect(Margin, Margin, Width, Height));
        }
        return Render(visual, background.PixelWidth, background.PixelHeight);
    }

    private static BitmapSource Compare(BitmapSource before, BitmapSource after)
    {
        int w = before.PixelWidth, h = before.PixelHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(13, 18, 28)), null, new Rect(0, 0, w * 2 + 24, h + 76));
            Label(dc, "01 / BEFORE", 28, 24, 15, Brushes.White);
            Label(dc, "03 / SELF-DRAWN GLASS", w + 52, 24, 15, Brushes.White);
            dc.DrawImage(before, new Rect(0, 76, w, h));
            dc.DrawImage(after, new Rect(w + 24, 76, w, h));
        }
        return Render(visual, w * 2 + 24, h + 76);
    }

    private static BitmapSource Render(Visual visual, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze(); return bitmap;
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private static void Label(DrawingContext dc, string text, double x, double y, double size, Brush brush, bool bold = false)
    {
        var format = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, 1);
        dc.DrawText(format, new Point(x, y));
    }

    // A real WPF window surface with drag, close and selectable navigation. The same content
    // is retained in each screenshot so geometry and material are the only visual variables.
    private sealed class DemoSurface : FrameworkElement
    {
        private BitmapSource? glass;
        private bool rounded;
        private int selected;
        public DemoSurface()
        {
            Width = GlassDemo.Width; Height = GlassDemo.Height;
            MouseLeftButtonDown += (_, e) => {
                Point p = e.GetPosition(this);
                if (p.Y < 64 && p.X > 848) Window.GetWindow(this)?.Close();
                else if (p.Y < 64) Window.GetWindow(this)?.DragMove();
                else if (p.X < 202 && p.Y > 128 && p.Y < 320) {
                    selected = Math.Clamp((int)((p.Y - 128) / 48), 0, 3); InvalidateVisual();
                }
            };
        }

        public void SetState(BitmapSource? image, bool round)
        {
            glass = image; rounded = round;
            Clip = new RectangleGeometry(new Rect(0, 0, Width, Height), round ? 22 : 0, round ? 22 : 0);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(29, 35, 47)), null, new Rect(0, 0, Width, Height));
            if (glass is not null) dc.DrawImage(glass, new Rect(0, 0, Width, Height));
            Brush white = Brushes.White, muted = new SolidColorBrush(Color.FromRgb(199, 208, 222));
            var line = new Pen(new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)), 1);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, 10, 18, 29)), null, new Rect(0, 64, 202, 536));
            dc.DrawLine(line, new Point(0, 64.5), new Point(900, 64.5));
            dc.DrawLine(line, new Point(202.5, 64), new Point(202.5, 600));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(135, 173, 245)), null, new Rect(25, 22, 21, 21), 6, 6);
            Label(dc, "M", 29, 21, 15, new SolidColorBrush(Color.FromRgb(24, 38, 61)), true);
            Label(dc, "Magic Community", 58, 21, 16, white, true);
            Label(dc, "DESKTOP", 27, 96, 10, muted, true);
            string[] menu = ["Overview", "Appearance", "Collections", "Preferences"];
            for (int i = 0; i < menu.Length; i++) {
                double y = 128 + i * 48;
                if (i == selected) dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(38, 202, 222, 255)), null, new Rect(16, y, 170, 40), 9, 9);
                Label(dc, menu[i], 32, y + 9, 14, i == selected ? white : muted, i == selected);
            }
            Label(dc, "Your space, in focus.", 242, 103, 31, white, true);
            Label(dc, "A quieter desktop. Everything where it belongs.", 244, 153, 14, muted);
            Card(dc, new Rect(242, 204, 292, 152), "Workspace", "Make room for your next idea", "12 collections  /  48 items", white, muted);
            Card(dc, new Rect(550, 204, 308, 152), "Today", "Monday, December 7", "A fresh start for your desktop", white, muted);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(62, 11, 20, 34)), line, new Rect(242, 376, 616, 126), 14, 14);
            Label(dc, "Continue creating", 264, 398, 17, white, true);
            Label(dc, "Your favourite tools, just a little closer.", 264, 428, 13, muted);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(205, 176, 203, 255)), null, new Rect(692, 419, 144, 42), 10, 10);
            Label(dc, "Open workspace", 708, 430, 13, new SolidColorBrush(Color.FromRgb(21, 35, 55)), true);
            Label(dc, "Personal desktop", 244, 548, 12, muted);
            Label(dc, "Magic Community", 741, 548, 12, muted);
            dc.DrawLine(new Pen(muted, 1), new Point(867, 27), new Point(877, 37));
            dc.DrawLine(new Pen(muted, 1), new Point(877, 27), new Point(867, 37));
            // One PHYSICAL pixel at the demonstrated 900x600 size; inset prevents region clipping.
            var edge = new Pen(new SolidColorBrush(Color.FromArgb(145, 223, 235, 255)), 1);
            dc.DrawRoundedRectangle(null, edge, new Rect(.5, .5, Width - 1, Height - 1), rounded ? 21.5 : 0, rounded ? 21.5 : 0);
        }

        private static void Card(DrawingContext dc, Rect rect, string title, string subtitle, string detail, Brush white, Brush muted)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(72, 12, 23, 39)),
                new Pen(new SolidColorBrush(Color.FromArgb(40, 240, 246, 255)), 1), rect, 14, 14);
            Label(dc, title, rect.X + 22, rect.Y + 23, 19, white, true);
            Label(dc, subtitle, rect.X + 22, rect.Y + 59, 13, muted);
            Label(dc, detail, rect.X + 22, rect.Y + 112, 12, muted);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
