using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MagicCommunity;

// Real system readings for the toolbar's status group. Every value here is
// measured through Win32/CoreAudio/Windows Networking; nothing is estimated.
internal sealed record NativeSystemStatus(
    bool BatteryKnown, double BatteryPercent, bool Charging,
    bool VolumeKnown, double Volume, bool Muted,
    bool NetworkKnown, bool Online, bool Wifi, int Signal)
{
    internal static NativeSystemStatus Read()
    {
        bool batteryKnown = GetSystemPowerStatus(out PowerStatus power) && power.Percent != 255 && power.Percent <= 100;
        var (volume, muted, volumeKnown) = Audio();
        var (online, wifi, signal, networkKnown) = Network();
        return new(batteryKnown, batteryKnown ? power.Percent : 0, power.Ac == 0, volumeKnown, volume, muted,
                   networkKnown, online, wifi, signal);
    }

    private static (double Volume, bool Muted, bool Known) Audio()
    {
        IMMDevice? device = null;
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) < 0 || device is null) return (0, false, false);
            var id = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref id, 1, IntPtr.Zero, out var volumeInterface) < 0 || volumeInterface is null) return (0, false, false);
            if (volumeInterface.GetMasterVolumeLevelScalar(out float level) < 0) return (0, false, false);
            int mute = volumeInterface.GetMute(out bool muted);
            if (mute < 0) muted = false;
            return (Math.Clamp(level, 0, 1), muted, true);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return (0, false, false); }
        finally { if (device is not null && Marshal.IsComObject(device)) Marshal.FinalReleaseComObject(device); }
    }

    private static (bool Online, bool Wifi, int Signal, bool Known) Network()
    {
        try
        {
            bool online = false, wifi = false;
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.NetworkInterfaceType == NetworkInterfaceType.Loopback || card.OperationalStatus != OperationalStatus.Up) continue;
                if (card.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                online = true;
                if (card.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) wifi = true;
            }
            if (!online) return (false, false, 0, true);
            return (true, wifi, wifi ? Rssi() : 0, true);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return (false, false, 0, false); }
    }

    // WLAN_INTF_OPCODE_RSSI returns dBm per interface; the bars show percent.
    private static int Rssi()
    {
        IntPtr handle = IntPtr.Zero;
        IntPtr list = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return 0;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return 0;
            int count = Marshal.ReadInt32(list);
            if (count <= 0 || count > 32) return 0;
            var first = Marshal.PtrToStructure<Guid>(IntPtr.Add(list, 8));
            int opcode = 0x10000102; // wlan_intf_opcode_rssi
            if (WlanQueryInterface(handle, ref first, opcode, IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero) != 0 || data == IntPtr.Zero) return 0;
            try
            {
                int dbm = Marshal.ReadInt32(data);
                return Math.Clamp((dbm + 100) * 2, 0, 100);
            }
            finally { WlanFreeMemory(data); }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return 0; }
        finally
        {
            if (list != IntPtr.Zero) WlanFreeMemory(list);
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus { public byte Ac, Flag, Percent, Saver; public uint Life, Full; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int flow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid id, int classContext, IntPtr activation, [MarshalAs(UnmanagedType.Interface)] out IAudioEndpointVolume volume);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint count);
        int SetMasterVolumeLevel(float level, IntPtr context);
        int SetMasterVolumeLevelScalar(float level, IntPtr context);
        int GetMasterVolumeLevel(out float level);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint channel, float level, IntPtr context);
        int SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
        int GetChannelVolumeLevel(uint channel, out float level);
        int GetChannelVolumeLevelScalar(uint channel, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr valueType);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}
