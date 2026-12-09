using OptimusMini.Protocol;

namespace OptimusMini.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public void BrightnessCommandHasDocumentedLayoutAndZeroPadding()
    {
        var packet = ProtocolCodec.Brightness(60);
        Assert.Equal(197, packet.Length);
        Assert.Equal(9, packet[0]);
        Assert.Equal(0x3C, packet[1]);
        Assert.All(packet[2..196], value => Assert.Equal(0, value));
        Assert.Equal(0x45, packet[196]);
    }

    [Theory]
    [InlineData(255, 0, 0, 0x00, 0x1F, 0xA2)]
    [InlineData(0, 255, 0, 0x07, 0xE0, 0xA2)]
    [InlineData(0, 0, 255, 0xF8, 0x00, 0x02)]
    [InlineData(255, 255, 255, 0xFF, 0xFF, 0x42)]
    [InlineData(0, 0, 0, 0x00, 0x00, 0x02)]
    public void FullRowMatchesIndependentGoldenVectors(byte r, byte g, byte b, byte high, byte low, byte checksum)
    {
        var packet = ProtocolCodec.ImageRow(1, 0, TestImages.Solid(r, g, b));
        Assert.Equal(new byte[] { 1, 1, 0, 0 }, packet[..4]);
        for (var i = 4; i < 196; i += 2)
            Assert.Equal(new[] { high, low }, packet[i..(i + 2)]);
        Assert.Equal(checksum, packet[196]);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 0xC0)]
    [InlineData(95, 0x47, 0x40)]
    public void RowOffsetsAreBigEndian(int row, byte high, byte low)
    {
        var packet = ProtocolCodec.ImageRow(3, row, TestImages.Solid(0, 0, 0));
        Assert.Equal(high, packet[2]);
        Assert.Equal(low, packet[3]);
    }

    [Fact]
    public void AsymmetricCornersRevealBothCoordinateReversals()
    {
        var rgb = TestImages.Solid(0, 0, 0);
        rgb[0] = 255; // top-left red
        rgb[(96 * 96 - 1) * 3 + 2] = 255; // bottom-right blue
        var first = ProtocolCodec.ImageRow(1, 0, rgb);
        var last = ProtocolCodec.ImageRow(1, 95, rgb);
        Assert.Equal(new byte[] { 0xF8, 0 }, first[4..6]);
        Assert.Equal(new byte[] { 0, 0x1F }, last[194..196]);
        Assert.All(first[6..196], x => Assert.Equal(0, x));
        Assert.All(last[4..194], x => Assert.Equal(0, x));
    }

    [Fact]
    public void RejectsInvalidInputsBeforeGeneratingWireBytes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolCodec.Show(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolCodec.Show(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolCodec.Brightness(100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolCodec.ImageRow(1, 96, new byte[27648]));
        Assert.Throws<ArgumentException>(() => ProtocolCodec.ImageRow(1, 0, new byte[27647]));
    }

    [Fact]
    public void ParserHandlesEveryChunkSizeAndHeaderValuesInsidePayloads()
    {
        byte[] stream = [0, 0, 1, 3, 0, 1, 2, 0, 2, 0, 2];
        DeviceMessage[] expected = [new Acknowledgement(0), new KeyPressed(3), new Acknowledgement(1),
            new DeviceId(2), new Acknowledgement(2)];
        for (var chunk = 1; chunk <= stream.Length; chunk++)
        {
            var parser = new ResponseParser();
            var messages = new List<DeviceMessage>();
            for (var offset = 0; offset < stream.Length; offset += chunk)
                messages.AddRange(parser.Feed(stream.AsSpan(offset, Math.Min(chunk, stream.Length - offset))));
            Assert.Equal(expected, messages);
            Assert.False(parser.HasPartialMessage);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void IdCanBeSplitAtEitherBoundary(int split)
    {
        byte[] stream = [2, 0xAB, 0xCD];
        var parser = new ResponseParser();
        Assert.Empty(parser.Feed(stream.AsSpan(0, split)));
        Assert.True(parser.HasPartialMessage);
        Assert.Equal(new DeviceId(0xABCD), Assert.Single(parser.Feed(stream.AsSpan(split))));
    }

    [Fact]
    public void ParserRejectsCorruptStreamInsteadOfGuessingAnAck()
    {
        Assert.Throws<InvalidDataException>(() => new ResponseParser().Feed(new byte[] { 0xFF }));
        Assert.Throws<InvalidDataException>(() => new ResponseParser().Feed(new byte[] { 1, 4 }));
    }
}
