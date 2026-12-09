using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace OptimusMini.Device;

public sealed record WinUsbCandidate(string InstanceId, Guid InterfaceGuid, string DevicePath);

[SupportedOSPlatform("windows")]
public static class WinUsbDiscovery
{
    private const string UsbInstances = @"SYSTEM\CurrentControlSet\Enum\USB";
    private const int Present = 0x02, DeviceInterface = 0x10, ErrorNoMoreItems = 259;

    public static IReadOnlyList<WinUsbCandidate> Find(Guid? selectedGuid = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var result = new List<WinUsbCandidate>();
        using var devices = Registry.LocalMachine.OpenSubKey(UsbInstances + @"\VID_067B&PID_2303");
        if (devices is null) return result;
        foreach (var suffix in devices.GetSubKeyNames())
        {
            using var instance = devices.OpenSubKey(suffix);
            if (!string.Equals(instance?.GetValue("Service") as string, "WinUSB", StringComparison.OrdinalIgnoreCase)) continue;
            var instanceId = $@"USB\VID_067B&PID_2303\{suffix}";
            var guids = selectedGuid.HasValue ? [selectedGuid.Value] : ReadGuids(instance).Distinct();
            foreach (var guid in guids)
                foreach (var candidate in FindInterfaces(guid))
                    if (candidate.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
                        result.Add(candidate);
        }
        return result;
    }

    private static IEnumerable<Guid> ReadGuids(RegistryKey? instance)
    {
        if (instance is null) yield break;
        using var parameters = instance.OpenSubKey("Device Parameters");
        foreach (var key in new[] { instance, parameters })
        {
            var value = key?.GetValue("DeviceInterfaceGUIDs");
            var strings = value switch { string single => [single], string[] multiple => multiple, _ => Array.Empty<string>() };
            foreach (var text in strings)
                if (Guid.TryParse(text, out var guid)) yield return guid;
        }
    }

    private static IEnumerable<WinUsbCandidate> FindInterfaces(Guid guid)
    {
        var set = Native.SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, Present | DeviceInterface);
        if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevs failed.");
        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new Native.InterfaceData { Size = Marshal.SizeOf<Native.InterfaceData>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorNoMoreItems) break;
                    throw new Win32Exception(error, "SetupDiEnumDeviceInterfaces failed.");
                }
                _ = Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var bytes, IntPtr.Zero);
                if (bytes < 8 || bytes > 65536) throw new IOException("Unexpected WinUSB interface path size.");
                var buffer = Marshal.AllocHGlobal(checked((int)bytes));
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    var devInfo = new Native.DeviceInfo { Size = Marshal.SizeOf<Native.DeviceInfo>() };
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, bytes, out _, ref devInfo))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInterfaceDetail failed.");
                    var path = Marshal.PtrToStringUni(buffer + 4) ?? throw new IOException("Missing WinUSB path.");
                    var id = new StringBuilder(512);
                    if (!Native.SetupDiGetDeviceInstanceId(set, ref devInfo, id, id.Capacity, out _))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInstanceId failed.");
                    yield return new WinUsbCandidate(id.ToString(), guid, path);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        finally { _ = Native.SetupDiDestroyDeviceInfoList(set); }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct InterfaceData { public int Size; public Guid ClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] public struct DeviceInfo { public int Size; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, uint size, out uint required, IntPtr info);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, uint size, out uint required, ref DeviceInfo info);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInstanceIdW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref DeviceInfo info, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
