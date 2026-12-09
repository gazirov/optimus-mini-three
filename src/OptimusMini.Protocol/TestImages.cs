namespace OptimusMini.Protocol;

public static class TestImages
{
    public static byte[] Solid(byte r, byte g, byte b)
    {
        var data = new byte[ProtocolCodec.RgbFrameLength];
        for (var i = 0; i < data.Length; i += 3)
        {
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
        }
        return data;
    }

    // Unequal corner markers, upward arrow and 1/2/3 bars reveal mirroring and rotation.
    public static byte[] Orientation(int screen)
    {
        ProtocolCodec.ValidateScreen(screen);
        var rgb = Solid(16, 16, 24);
        for (var y = 0; y < 96; y++)
        for (var x = 0; x < 96; x++)
        {
            var i = (y * 96 + x) * 3;
            (byte r, byte g, byte b)? color = null;
            if (x < 16 && y < 16) color = (255, 0, 0);
            if (x >= 80 && y < 16) color = (0, 255, 0);
            if (x < 16 && y >= 80) color = (0, 0, 255);
            if (x >= 80 && y >= 80) color = (255, 255, 0);
            if ((y is >= 20 and <= 40 && Math.Abs(x - 48) <= y - 20) ||
                (y is > 40 and < 65 && x is >= 44 and <= 52)) color = (255, 255, 255);
            if (y is >= 70 and < 76 && x >= 26 && x < 26 + screen * 14 && (x - 26) % 14 < 8)
                color = (0, 255, 255);
            if (color is { } c) (rgb[i], rgb[i + 1], rgb[i + 2]) = c;
        }
        return rgb;
    }
}
