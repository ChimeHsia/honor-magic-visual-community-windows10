using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MagicCommunity;

// Reads the icons Explorer publishes to notification-area owners by loading the
// project's own capture DLL into the shell's UI thread. Nothing is clicked or
// hidden here: the DLL only observes WM_COPYDATA traffic that already exists.
internal sealed class TrayCapture : IDisposable
{
    private const int SharedEntries = 256, EntrySize = 16728, SharedHeader = 288, SharedBytes = SharedHeader + SharedEntries * EntrySize;
    private const string Property = "MagicCommunity.NativeTrayCapture.2", CommandMessage = "MagicCommunity.NativeTrayCommand.2";

    private IntPtr mapping, view, changed, atom, hook, library, tray;
    private IntPtr proc;
    private uint explorerThread;
    private bool attached;

    internal sealed record Icon(string Id, string Tooltip, ulong Owner, string? Png, uint Version);

    // Last start outcome, for the host's own telemetry (null result means the
    // notification area could not be observed).
    internal static string LastError { get; private set; } = "";
    private static TrayCapture? Fail(string reason) { LastError = reason; return null; }

    internal static TrayCapture? Start()
    {
        LastError = "";
        string dll = Path.Combine(AppContext.BaseDirectory, "MagicTrayCapture.dll");
        if (!File.Exists(dll)) return Fail("dll-missing");
        var capture = new TrayCapture();
        capture.tray = FindWindowW("Shell_TrayWnd", null);
        if (capture.tray == IntPtr.Zero) return Fail("no-tray");
        capture.explorerThread = GetWindowThreadProcessId(capture.tray, out uint explorer);
        if (capture.explorerThread == 0 || explorer == 0) return Fail("no-thread");
        try
        {
            string name = "Local\\MagicNativeTray-" + Guid.NewGuid().ToString("N");
            capture.changed = CreateEventW(IntPtr.Zero, false, false, name + "-changed");
            if (capture.changed == IntPtr.Zero) return Fail("no-event");
            capture.mapping = CreateFileMappingW(new IntPtr(-1), IntPtr.Zero, 0x04, 0, SharedBytes, name);
            if (capture.mapping == IntPtr.Zero) return Fail("no-mapping");
            capture.view = MapViewOfFile(capture.mapping, 0x0006, 0, 0, SharedBytes);
            if (capture.view == IntPtr.Zero) return Fail("no-view");

capture.Write<uint>(0, 0x59415254);
capture.Write<uint>(4, 2);
capture.Write<uint>(8, SharedBytes);
capture.Write<uint>(12, explorer);
capture.Write<uint>(16, (uint)Environment.ProcessId);
capture.Write<ulong>(24, (ulong)System.Diagnostics.Process.GetCurrentProcess().StartTime.ToFileTimeUtc());
capture.WriteString(88, 100, name + "-changed");
            capture.atom = GlobalAddAtomW(name);
            if (capture.atom == IntPtr.Zero) return Fail("no-atom");
            if (!SetPropW(capture.tray, Property, capture.atom)) return Fail("no-property");

            capture.library = LoadLibraryW(dll);
            if (capture.library == IntPtr.Zero) return Fail("no-library");
            // The hook procedure must live inside the DLL: Windows derives an offset
            // from the module base, so a managed delegate here fails with error 0.
            capture.proc = GetProcAddress(capture.library, "MagicTrayCaptureProc");
            if (capture.proc == IntPtr.Zero) return Fail("no-proc");
            capture.hook = SetWindowsHookExW(12, capture.proc, capture.library, capture.explorerThread);
            if (capture.hook == IntPtr.Zero) return Fail("no-hook after " + Marshal.GetLastWin32Error());
            // The hook handle proves the DLL is loaded in the shell; the shared block
            // is what actually carries entries across.
            capture.attached = true;
            // Icons already on the taskbar were added before the hook existed. The
            // shell's own rebuild notice makes every owner re-add its icon, which is
            // the only way an observer can learn about icons it never saw created.
            uint created = RegisterWindowMessageW("TaskbarCreated");
            if (created != 0) SendNotifyMessageW(new IntPtr(0xFFFF), created, IntPtr.Zero, IntPtr.Zero);
            capture.Request();
            return capture;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            capture.Dispose();
            return Fail("exception");
        }
    }


    // Ask the DLL to re-publish every icon it has captured so far.
    internal void Request()
    {
        if (!attached) return;
        uint message = RegisterWindowMessageW(CommandMessage);
        if (message != 0) PostMessageW(tray, message, atom, IntPtr.Zero);
    }

    private readonly Dictionary<string, Icon> known = new(StringComparer.Ordinal);

    // Drains new notifications and returns the full current set: an icon stays on
    // the bar between polls even when the shell only ever sent it once.
    internal List<Icon> Read()
    {
        if (!attached) return new List<Icon>();
        uint read = Read<uint>(40), write = Read<uint>(36);
        for (uint index = read; index < write; index++)
        {
            int offset = SharedHeader + (int)(index % SharedEntries) * EntrySize;
            uint notification = Read<uint>(offset), id = Read<uint>(offset + 8), owner = Read<uint>(offset + 28), has = Read<uint>(offset + 328);
            if (id == 0 || owner == 0) continue;
            string key = id.ToString("X8");
            if (notification == 2) { known.Remove(key); continue; }
            ulong window = Read<ulong>(offset + 32);
            uint version = Read<uint>(offset + 16);
            string tooltip = ReadString(offset + 72, 128);
            string? png = has != 0 ? Encode(offset + 340, (int)Read<uint>(offset + 332), (int)Read<uint>(offset + 336)) : null;
            known[key] = new Icon(key, tooltip, window, png ?? known.GetValueOrDefault(key)?.Png, version);
        }
        if (write > read) Write<uint>(40, write);
        return known.Values.Take(24).ToList();
    }

    private string? Encode(int offset, int width, int height)
    {
        if (width is <= 0 or > 64 || height is <= 0 or > 64) return null;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        Marshal.Copy(view + offset, pixels, 0, pixels.Length);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.Length <= 96 * 1024 ? Convert.ToBase64String(stream.ToArray()) : null;
    }

    private T Read<T>(int offset) where T : struct => Marshal.PtrToStructure<T>(view + offset);
    private void Write<T>(int offset, T value) where T : struct => Marshal.StructureToPtr(value, view + offset, false);
    private void WriteString(int offset, int chars, string value)
    {
        var buffer = new byte[chars * 2];
        Encoding.Unicode.GetBytes(value, 0, Math.Min(value.Length, chars - 1), buffer, 0);
        Marshal.Copy(buffer, 0, view + offset, buffer.Length);
    }
    private string ReadString(int offset, int chars)
    {
        var buffer = new byte[chars * 2];
        Marshal.Copy(view + offset, buffer, 0, buffer.Length);
        string text = Encoding.Unicode.GetString(buffer);
        int end = text.IndexOf('\0');
        return (end >= 0 ? text[..end] : text).Trim();
    }

    public void Dispose()
    {
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        if (tray != IntPtr.Zero && atom != IntPtr.Zero) RemovePropW(tray, Property);
        if (atom != IntPtr.Zero) GlobalDeleteAtom((ushort)atom);
        if (view != IntPtr.Zero) UnmapViewOfFile(view);
        if (mapping != IntPtr.Zero) CloseHandle(mapping);
        if (changed != IntPtr.Zero) CloseHandle(changed);
        if (library != IntPtr.Zero) FreeLibrary(library);
        hook = mapping = view = changed = atom = library = tray = IntPtr.Zero;
        attached = false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string name, string? window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookExW(int id, IntPtr proc, IntPtr module, uint thread);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemovePropW(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool SendNotifyMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFileMappingW(IntPtr file, IntPtr attributes, uint protection, uint high, int low, string name);
    [DllImport("kernel32.dll")] private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint high, uint low, int bytes);
    [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(IntPtr address);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateEventW(IntPtr attributes, bool manual, bool initial, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern ushort GlobalAddAtomW(string name);
    [DllImport("kernel32.dll")] private static extern ushort GlobalDeleteAtom(ushort atom);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr library);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
