using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MagicCommunity;

// The host owns collection, NativeSystemPresentation owns formatting. Keeping that
// split means the toolbar and the Dock share one contract with the independent
// backend route instead of a second, hand-rolled snapshot.
internal sealed class HostShellData(AppController controller, bool interactive)
{
    // The Dock keeps applications only: the toolbar already carries the tray, so
    // repeating it below duplicated every system state.
    private readonly JsonElement configuration = Configuration();

    private static JsonElement Configuration()
    {
        var node = NativeSystemBarDefaults.CreateInstalledConfiguration();
        if (node["dock"]?["sections"]?["right"] is JsonArray right)
            for (int i = right.Count - 1; i >= 0; i--)
                if (right[i]?["kind"]?.GetValue<string>() == "module" &&
                    right[i]?["module"]?.GetValue<string>() == "magic.tray")
                    right.RemoveAt(i);
        return JsonSerializer.SerializeToElement(node);
    }

    private string stamp = "";
    internal string Stamp => stamp;
    internal int WindowCount { get; private set; }
    internal int AppCount { get; private set; }
    internal string Rejected { get; private set; } = "";
    internal NativeSystemStatus Status { get; private set; } = NativeSystemStatus.Read();
    private JsonElement publishedSnapshot, publishedConfiguration;
    private Dictionary<string, JsonElement> publishedProviders = new(StringComparer.Ordinal);
    internal NativeSystemPresentationSession.Published Published() =>
        new(publishedConfiguration, publishedSnapshot, publishedProviders);

    internal JsonObject Build()
    {
        var windows = ReadWindows();
        WindowCount = windows.Count;
        AppCount = windows.Select(window => window.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        stamp = string.Join('|', windows.Select(window => $"{window.Handle}:{window.Title}"));
        Status = NativeSystemStatus.Read();

        var snapshot = JsonSerializer.SerializeToElement(Snapshot(windows));
        var providers = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (topic, value) in Providers()) providers[topic] = JsonSerializer.SerializeToElement(value);
        // Projection vs. interaction stays the presentation layer's call: the
        // preview harness is read-only and only a real takeover accepts clicks.
        var view = NativeSystemPresentation.Project(snapshot, configuration, providers, interactive, Environment.ProcessId);
        publishedConfiguration = configuration;
        publishedSnapshot = snapshot;
        publishedProviders = providers;
        return view;
    }

    private JsonObject Snapshot(IReadOnlyList<AppWindow> windows)
    {
        var rows = new JsonArray();
        foreach (var window in windows)
            rows.Add(new JsonObject
            {
                ["id"] = window.Handle.ToString(CultureInfo.InvariantCulture),
                ["hwnd"] = window.Handle.ToString(CultureInfo.InvariantCulture),
                ["title"] = window.Title,
                ["executable"] = window.Path,
                ["left"] = window.Left,
                ["top"] = window.Top,
                ["right"] = window.Right,
                ["bottom"] = window.Bottom,
                ["minimized"] = window.Minimized,
                ["focused"] = window.Focused,
            });
        var displays = new JsonArray();
        foreach (var screen in controller.Screens)
            displays.Add(new JsonObject
            {
                ["id"] = screen.Id,
                ["primary"] = screen.Primary,
                ["dpi"] = screen.Dpi == 0 ? 96 : screen.Dpi,
                ["left"] = screen.X,
                ["top"] = screen.Y,
                ["width"] = screen.Width,
                ["height"] = screen.Height,
            });
        var power = new JsonObject();
        if (Status.BatteryKnown)
        {
            power["batteryPercent"] = Math.Round(Status.BatteryPercent);
            power["acLineStatus"] = Status.Charging ? 1 : 0;
        }
        var system = new JsonObject { ["power"] = power };
        if (MemoryLoad() is { } load) system["memoryLoadPercent"] = load;
        return new JsonObject
        {
            ["protocol"] = NativeSystemClient.Protocol,
            ["revision"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["windowMoving"] = false,
            ["uacPending"] = false,
            ["windows"] = rows,
            ["displays"] = displays,
            ["system"] = system,
        };
    }

    // Only measured values are published; a missing provider stays unavailable
    // instead of showing an invented number.
    private Dictionary<string, JsonObject> Providers() => new(StringComparer.Ordinal)
    {
        ["launches"] = new JsonObject { ["items"] = new JsonArray() },
        ["audio"] = new JsonObject
        {
            ["available"] = Status.VolumeKnown,
            ["volume"] = Math.Round(Status.Volume, 3),
            ["muted"] = Status.Muted,
        },
        ["wifi"] = new JsonObject
        {
            ["available"] = Status.NetworkKnown,
            ["interfaces"] = Status.NetworkKnown
                ? new JsonArray(new JsonObject
                {
                    ["state"] = Status.Online ? 1 : 0,
                    ["networks"] = new JsonArray(new JsonObject
                    {
                        ["connected"] = Status.Online,
                        ["signal"] = Status.Signal,
                    }),
                })
                : new JsonArray(),
        },
        ["input"] = Input(),
        ["notifications"] = new JsonObject { ["available"] = false, ["access"] = "denied", ["notifications"] = new JsonArray() },
        ["tray"] = new JsonObject { ["available"] = false, ["icons"] = new JsonArray() },
        ["brightness"] = new JsonObject { ["available"] = false, ["displays"] = new JsonArray() },
        ["media"] = new JsonObject { ["available"] = false, ["sessions"] = new JsonArray() },
        ["bluetooth"] = new JsonObject { ["available"] = false, ["radioOn"] = false, ["devices"] = new JsonArray() },
    };

    private static JsonObject Input()
    {
        var layouts = new JsonArray();
        int count = GetKeyboardLayoutList(0, null);
        if (count is > 0 and < 64)
        {
            var handles = new IntPtr[count];
            if (GetKeyboardLayoutList(count, handles) == count)
            {
                IntPtr active = GetKeyboardLayout(0);
                foreach (var handle in handles)
                {
                    int lcid = (int)(handle.ToInt64() & 0xFFFF);
                    string locale = Locale(lcid);
                    layouts.Add(new JsonObject
                    {
                        ["id"] = lcid.ToString("X8", CultureInfo.InvariantCulture),
                        ["locale"] = locale,
                        ["name"] = locale,
                        ["selected"] = handle == active,
                    });
                }
            }
        }
        return new JsonObject
        {
            ["available"] = layouts.Count > 0,
            ["imeAvailable"] = false,
            ["imeOpen"] = false,
            ["imeNative"] = false,
            ["layouts"] = layouts,
        };
    }

    private static string Locale(int lcid)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(lcid);
            return culture.Name.Length > 0 ? culture.Name : "und";
        }
        catch (CultureNotFoundException) { return "und"; }
        catch (ArgumentException) { return "und"; }
    }

    private List<AppWindow> ReadWindows()
    {
        var result = new List<AppWindow>();
        int self = Environment.ProcessId;
        var rejected = new Dictionary<string, int>(StringComparer.Ordinal);
        void No(string reason) { rejected[reason] = rejected.TryGetValue(reason, out int count) ? count + 1 : 1; }
        IntPtr foreground = GetForegroundWindow();
        EnumWindows((window, _) =>
        {
            try
            {
                if (result.Count >= 96) { No("capped"); return false; }
                if (!IsWindowVisible(window)) { No("invisible"); return true; }
                bool iconic = IsIconic(window);
                if ((GetWindowLongPtr(window, -16).ToInt64() & 0x00CF0000) == 0) { No("style"); return true; }
                long extended = GetWindowLongPtr(window, -20).ToInt64();
                if ((extended & 0x00000080) != 0) { No("tool"); return true; }
                if ((extended & 0x08000000) != 0) { No("noactivate"); return true; }
                if (Cloaked(window)) { No("cloaked"); return true; }
                GetWindowThreadProcessId(window, out uint pid);
                if (pid == 0 || (int)pid == self) { No("self"); return true; }
                if (ClassName(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") { No("shell"); return true; }
                Rect bounds;
                if (iconic)
                {
                    if (!MonitorBounds(window, out bounds)) { No("rect"); return true; }
                }
                else
                {
                    if (!GetWindowRect(window, out bounds)) { No("rect"); return true; }
                    if (bounds.Right - bounds.Left < 80 || bounds.Bottom - bounds.Top < 40) { No("small"); return true; }
                }
                string path = ProcessPath((int)pid);
                if (path.Length == 0) { No("path"); return true; }
                if (path.EndsWith("MagicDesktopComposition.exe", StringComparison.OrdinalIgnoreCase)) { No("renderer"); return true; }
                result.Add(new AppWindow(window.ToInt64(), Title(window), path,
                    bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, iconic, window == foreground));
                return true;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { No("callback"); return true; }
        }, IntPtr.Zero);
        Rejected = string.Join(' ', rejected.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}"));
        return result;
    }

    private static bool MonitorBounds(IntPtr window, out Rect bounds)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        IntPtr monitor = MonitorFromWindow(window, 2); // MONITOR_DEFAULTTONEAREST
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) { bounds = default; return false; }
        bounds = info.Monitor;
        return true;
    }

    private static double? MemoryLoad()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? Math.Round((double)status.MemoryLoad) : null;
    }

    private static string ProcessPath(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return "";
        try
        {
            var text = new StringBuilder(1024);
            uint size = (uint)text.Capacity;
            return QueryFullProcessImageName(process, 0, text, ref size) ? text.ToString(0, (int)size) : "";
        }
        finally { CloseHandle(process); }
    }

    private static bool Cloaked(IntPtr window) =>
        DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) >= 0 && cloaked != 0;

    private static string ClassName(IntPtr window)
    {
        var text = new StringBuilder(128);
        int length = GetClassName(window, text, text.Capacity);
        return length > 0 ? text.ToString(0, length) : "";
    }

    private static string Title(IntPtr window)
    {
        int length = GetWindowTextLength(window);
        if (length <= 0 || length > 512) return "";
        var text = new StringBuilder(length + 1);
        int written = GetWindowText(window, text, text.Capacity);
        return written > 0 ? text.ToString(0, written) : "";
    }

    private sealed record AppWindow(long Handle, string Title, string Path, int Left, int Top, int Right, int Bottom, bool Minimized, bool Focused);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    private delegate bool Callback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder text, ref uint size);
}
