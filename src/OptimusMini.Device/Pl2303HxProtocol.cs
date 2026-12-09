namespace OptimusMini.Device;

// Based on the publicly documented Linux pl2303 HX device sequence (see docs/06-pl2303-winusb.md).
// This is a fresh, self-contained representation of USB transactions, not Linux kernel code.
public readonly record struct UsbSetup(byte RequestType, byte Request, ushort Value, ushort Index);
public readonly record struct UsbStep(UsbSetup Setup, byte[] Data, int ExpectedLength)
{
    public bool IsRead => (Setup.RequestType & 0x80) != 0;
}

public static class Pl2303HxProtocol
{
    private static UsbStep Read(ushort value) => new(new UsbSetup(0xC0, 1, value, 0), new byte[1], 1);
    private static UsbStep Write(ushort value, ushort index) => new(new UsbSetup(0x40, 1, value, index), [], 0);

    public static IReadOnlyList<UsbStep> Startup() =>
    [
        Read(0x8484), Write(0x0404, 0), Read(0x8484), Read(0x8383), Read(0x8484),
        Write(0x0404, 1), Read(0x8484), Read(0x8383), Write(0, 1), Write(1, 0), Write(2, 0x44),
        Write(8, 0), Write(9, 0)
    ];

    public static byte[] LineCoding(int baudRate = 1_000_000)
    {
        if (baudRate != 1_000_000) throw new ArgumentOutOfRangeException(nameof(baudRate));
        // 12 MHz * 32 / 384 = 1,000,000: divisor encoding (direct 1M falls back to 9600).
        return [0x80, 0x01, 0x00, 0x80, 0, 0, 8]; // 8N1
    }

    public static UsbStep SetLineCoding() => new(new UsbSetup(0x21, 0x20, 0, 0), LineCoding(), 7);
    public static UsbStep SetControlLines(bool dtr, bool rts) =>
        new(new UsbSetup(0x21, 0x22, (ushort)((dtr ? 1 : 0) | (rts ? 2 : 0)), 0), [], 0);
    public static UsbStep ReadFlowControl() => Read(0x80);
    public static UsbStep DisableFlowControl(byte registerValue) => Write(0, (ushort)(registerValue & 0x0F));

    public static void ValidateDescriptor(ushort vid, ushort pid, ushort deviceRelease, ushort usbVersion, byte ep0Packet)
    {
        if (vid != 0x067B || pid != 0x2303 || deviceRelease != 0x0300 ||
            usbVersion is not (0x0110 or 0x0101) || ep0Packet != 64)
            throw new NotSupportedException($"Expected PL2303HX VID:PID=067B:2303, bcdDevice=0300, bcdUSB=0110, EP0=64; got {vid:X4}:{pid:X4}, {deviceRelease:X4}, {usbVersion:X4}, {ep0Packet}.");
    }
}
