using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OptimusMini.Device;

/// <summary>Experimental PL2303HX bridge via winusb.sys. Only a matching HX device is opened.</summary>
[SupportedOSPlatform("windows")]
public sealed class WinUsbHxTransport : IDeviceTransport
{
    private readonly Guid? _guid;
    private readonly bool _dtr, _rts;
    private SafeFileHandle? _file;
    private IntPtr _usb;
    private byte _in, _out;
    private readonly object _operationsLock = new();
    private int _activeOperations;
    private TaskCompletionSource _idle = Completed();
    private bool _closing;
    public string Description { get; private set; } = "WinUSB PL2303HX (not open)";

    public WinUsbHxTransport(Guid? interfaceGuid = null, bool dtr = false, bool rts = false)
    {
        _guid = interfaceGuid;
        _dtr = dtr;
        _rts = rts;
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    public async ValueTask OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = WinUsbDiscovery.Find(_guid);
        if (candidates.Count != 1)
            throw new IOException($"Expected exactly one connected WinUSB PL2303 device, found {candidates.Count}. Use --list-usb and optionally --usb-guid. Current Prolific COM driver cannot be used by WinUSB.");
        var device = candidates[0];
        try
        {
            // Synchronous control setup is kept on the opening worker; subsequent bulk calls
            // run on workers with finite pipe timeouts. The caller's cancellation is checked
            // between setup requests; an in-progress native control call may not be cancellable.
            await Task.Run(() => OpenCore(device, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch { Release(); throw; }
    }

    private void OpenCore(WinUsbCandidate device, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _file = Native.CreateFile(device.DevicePath, 0xC0000000, 0, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (_file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Opening WinUSB device failed.");
        if (!Native.WinUsb_Initialize(_file, out _usb)) Fail("WinUsb_Initialize");

        // Verify actual USB descriptor before sending any vendor-specific request.
        var descriptor = Transfer(new UsbStep(new UsbSetup(0x80, 6, 0x0100, 0), new byte[18], 18));
        if (descriptor.Length != 18 || descriptor[0] != 18 || descriptor[1] != 1)
            throw new InvalidDataException("Invalid USB device descriptor.");
        Pl2303HxProtocol.ValidateDescriptor(BitConverter.ToUInt16(descriptor, 8), BitConverter.ToUInt16(descriptor, 10),
            BitConverter.ToUInt16(descriptor, 12), BitConverter.ToUInt16(descriptor, 2), descriptor[7]);

        if (!Native.WinUsb_QueryInterfaceSettings(_usb, 0, out var iface)) Fail("WinUsb_QueryInterfaceSettings");
        if (iface.InterfaceNumber != 0 || iface.AlternateSetting != 0)
            throw new NotSupportedException("Only PL2303 interface 0 alternate setting 0 is supported.");
        for (byte index = 0; index < iface.NumEndpoints; index++)
        {
            if (!Native.WinUsb_QueryPipe(_usb, 0, index, out var pipe)) Fail("WinUsb_QueryPipe");
            if (pipe.PipeType != 2) continue; // bulk; interrupt status endpoint isn't UART data
            if ((pipe.PipeId & 0x80) != 0)
            {
                if (_in != 0) throw new NotSupportedException("More than one bulk IN endpoint.");
                _in = pipe.PipeId;
            }
            else
            {
                if (_out != 0) throw new NotSupportedException("More than one bulk OUT endpoint.");
                _out = pipe.PipeId;
            }
        }
        if (_in == 0 || _out == 0) throw new IOException("Bulk IN/OUT endpoints missing.");
        uint readTimeout = 100, writeTimeout = 1000;
        if (!Native.WinUsb_SetPipePolicy(_usb, _in, 3, 4, ref readTimeout)) Fail("Set bulk IN timeout");
        if (!Native.WinUsb_SetPipePolicy(_usb, _out, 3, 4, ref writeTimeout)) Fail("Set bulk OUT timeout");
        foreach (var step in Pl2303HxProtocol.Startup())
        {
            token.ThrowIfCancellationRequested();
            _ = Transfer(step);
        }
        token.ThrowIfCancellationRequested();
        _ = Transfer(Pl2303HxProtocol.SetLineCoding());
        _ = Transfer(Pl2303HxProtocol.SetControlLines(_dtr, _rts));
        var flowRegister = Transfer(Pl2303HxProtocol.ReadFlowControl());
        _ = Transfer(Pl2303HxProtocol.DisableFlowControl(flowRegister[0]));
        Description = $"WinUSB {device.InstanceId}, GUID={device.InterfaceGuid}, bulk IN={_in:X2}, OUT={_out:X2}, 1M 8N1, DTR={_dtr}, RTS={_rts}";
    }

    private byte[] Transfer(UsbStep step)
    {
        var buffer = step.Data.Length == 0 ? [] : (byte[])step.Data.Clone();
        var request = new Native.SetupPacket(step.Setup.RequestType, step.Setup.Request, step.Setup.Value, step.Setup.Index, (ushort)buffer.Length);
        if (!Native.WinUsb_ControlTransfer(_usb, request, buffer, (uint)buffer.Length, out var sent, IntPtr.Zero))
            Fail($"Control {step.Setup.RequestType:X2}/{step.Setup.Request:X2} value={step.Setup.Value:X4} index={step.Setup.Index:X4}");
        if (sent != step.ExpectedLength)
            throw new IOException($"Short USB control transfer: expected {step.ExpectedLength}, got {sent}.");
        return buffer;
    }

    private static void Fail(string action) => throw new Win32Exception(Marshal.GetLastWin32Error(), action);

    private async Task<T> NativeCall<T>(Func<T> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_operationsLock)
        {
            if (_closing || _usb == IntPtr.Zero) throw new IOException("WinUSB transport is closed.");
            if (_activeOperations++ == 0) _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            // Do not abandon a native operation after cancellation: buffer and interface
            // handles must remain alive until WinUSB finishes (pipe timeout is finite).
            return await Task.Run(action).ConfigureAwait(false);
        }
        finally
        {
            lock (_operationsLock) if (--_activeOperations == 0) _idle.TrySetResult();
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty) throw new ArgumentException("Empty read buffer.", nameof(buffer));
        var received = await NativeCall(() =>
        {
            var bytes = new byte[buffer.Length];
            if (!Native.WinUsb_ReadPipe(_usb, _in, bytes, (uint)bytes.Length, out var count, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 121 or 1460) return (Bytes: bytes, Count: 0);
                throw new Win32Exception(error, "WinUsb_ReadPipe");
            }
            return (Bytes: bytes, Count: checked((int)count));
        }, cancellationToken).ConfigureAwait(false);
        received.Bytes.AsMemory(0, received.Count).CopyTo(buffer);
        return received.Count;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        var copy = bytes.ToArray();
        await NativeCall(() =>
        {
            if (!Native.WinUsb_WritePipe(_usb, _out, copy, (uint)copy.Length, out var count, IntPtr.Zero)) Fail("WinUsb_WritePipe");
            if (count != copy.Length) throw new IOException($"Short USB write: {count}/{copy.Length}.");
            return count;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        Task idle;
        lock (_operationsLock)
        {
            _closing = true;
            idle = _idle.Task;
        }
        // Never free native handles while an I/O worker could still access them.
        await idle.ConfigureAwait(false);
        Release();
    }

    private void Release()
    {
        if (_usb != IntPtr.Zero) { _ = Native.WinUsb_Free(_usb); _usb = IntPtr.Zero; }
        _file?.Dispose();
        _file = null;
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct SetupPacket(byte requestType, byte request, ushort value, ushort index, ushort length)
        {
            public byte RequestType = requestType, Request = request;
            public ushort Value = value, Index = index, Length = length;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct InterfaceDescriptor
        {
            public byte Length, DescriptorType, InterfaceNumber, AlternateSetting, NumEndpoints, InterfaceClass,
                InterfaceSubClass, InterfaceProtocol, Interface;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct PipeInfo { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_Initialize(SafeFileHandle file, out IntPtr handle);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_Free(IntPtr handle);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_ControlTransfer(IntPtr handle, SetupPacket request, [Out] byte[] buffer,
            uint length, out uint transferred, IntPtr overlapped);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_QueryInterfaceSettings(IntPtr handle, byte alternate, out InterfaceDescriptor descriptor);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_QueryPipe(IntPtr handle, byte alternate, byte index, out PipeInfo pipe);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_SetPipePolicy(IntPtr handle, byte pipe, uint policy, uint length, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_ReadPipe(IntPtr handle, byte pipe, [Out] byte[] buffer, uint length, out uint transferred, IntPtr overlapped);
        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WinUsb_WritePipe(IntPtr handle, byte pipe, byte[] buffer, uint length, out uint transferred, IntPtr overlapped);
    }
}
