using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MagicCommunity;

// Exports the real main window with the glass preview on, so a palette regression shows up in a
// diff instead of waiting for someone to notice white text on a white button. Not on any default
// path: it only runs when --main-window-shot is passed explicitly.
internal static class MainWindowShot
{
    internal static int Run(string root, string[] args)
    {
        string output = Path.Combine(root, "artifacts", "main-window");
        Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exit = 1;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            MainWindow? window = null;
            try
            {
                var controller = new AppController(Path.Combine(output, "fixture"));
                var preferences = new CommunityPreferences { GlassPreview = true };
                preferences.Save(controller);
                window = new MainWindow(controller);
                window.Show(); window.Activate();
                await Task.Delay(700);
                window.UpdateLayout();
                foreach (var combo in FindAll<System.Windows.Controls.ComboBox>(window))
                    Console.WriteLine($"combo bg={combo.Background} fg={combo.Foreground} template={combo.Template?.GetType().Name ?? "null"} size={combo.ActualWidth}x{combo.ActualHeight}");
                Save(Platform.Effects.GlassWiredNative.Snapshot(window), Path.Combine(output, "main-window.png"));
                exit = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally
            {
                try { window?.Close(); } catch { }
                app.Shutdown(exit);
            }
        }));
        app.Run(); return exit;
    }

    private static IEnumerable<T> FindAll<T>(System.Windows.DependencyObject node) where T : System.Windows.DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
