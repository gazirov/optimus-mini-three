namespace OptimusMini.Protocol;

public static class ProtocolCodec
{
    public const int ScreenSize = 96;
    public const int RgbFrameLength = ScreenSize * ScreenSize * 3;
    public const int RowLength = ScreenSize * 2;
    public const int PacketLength = 197;

    public static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        var sum = 0;
        foreach (var value in bytes) sum += value;
        return unchecked((byte)sum);
    }

    public static byte[] Ping() => Command(0);
    public static byte[] Power(bool enabled) => Command(enabled ? (byte)2 : (byte)3);
    public static byte[] ReadId() => Command(8);

    public static byte[] Brightness(int value)
    {
        if (value is not (20 or 40 or 60))
            throw new ArgumentOutOfRangeException(nameof(value), "Documented brightness: 20, 40, 60.");
        return Command(9, (byte)value);
    }

    public static byte[] Show(int screen)
    {
        ValidateScreen(screen);
        return Command(4, (byte)screen);
    }

    // Canonical input: top-down RGB24. Reproduce the legacy reversal of X and Y.
    // Gamma/temperature correction is deliberately absent in the diagnostic profile.
    public static byte[] ImageRow(int screen, int deviceRow, ReadOnlySpan<byte> rgb,
        bool suppressDarkGreen = false)
    {
        ValidateScreen(screen);
        if (deviceRow is < 0 or >= ScreenSize)
            throw new ArgumentOutOfRangeException(nameof(deviceRow));
        if (rgb.Length != RgbFrameLength)
            throw new ArgumentException($"Expected {RgbFrameLength} RGB24 bytes.", nameof(rgb));

        var packet = new byte[PacketLength];
        var offset = deviceRow * RowLength;
        packet[0] = 1;
        packet[1] = (byte)screen;
        packet[2] = (byte)(offset >> 8);
        packet[3] = (byte)offset;
        for (var x = 0; x < ScreenSize; x++)
        {
            var source = ((ScreenSize - 1 - deviceRow) * ScreenSize + ScreenSize - 1 - x) * 3;
            var r = rgb[source];
            var g = rgb[source + 1];
            var b = rgb[source + 2];
            if (suppressDarkGreen && g < 8) g = 0;
            packet[4 + x * 2] = (byte)((b & 0xF8) | (g >> 5));
            packet[5 + x * 2] = (byte)(((g & 0x1C) << 3) | (r >> 3));
        }
        packet[^1] = Checksum(packet.AsSpan(0, PacketLength - 1));
        return packet;
    }

    public static void ValidateScreen(int screen)
    {
        if (screen is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(screen));
    }

    private static byte[] Command(byte command, byte argument = 0)
    {
        var packet = new byte[PacketLength];
        packet[0] = command;
        packet[1] = argument;
        packet[^1] = unchecked((byte)(command + argument));
        return packet;
    }
}
