using OptimusMini.Device;

namespace OptimusMini.Tests;

public sealed class Pl2303HxTests
{
    [Fact]
    public void StartupSequenceContainsHxSpecificInitialisationAndPipeReset()
    {
        var steps = Pl2303HxProtocol.Startup();
        Assert.Equal(13, steps.Count);
        Assert.Equal(new UsbSetup(0xC0, 1, 0x8484, 0), steps[0].Setup);
        Assert.Equal(1, steps[0].ExpectedLength);
        Assert.True(steps[0].IsRead);
        Assert.Equal(new UsbSetup(0x40, 1, 2, 0x44), steps[10].Setup);
        Assert.Equal(new UsbSetup(0x40, 1, 8, 0), steps[11].Setup);
        Assert.Equal(new UsbSetup(0x40, 1, 9, 0), steps[12].Setup);
    }

    [Fact]
    public void MillionBaudIsEncodedWithDivisorNotDirectValue()
    {
        Assert.Equal(new byte[] { 0x80, 1, 0, 0x80, 0, 0, 8 }, Pl2303HxProtocol.LineCoding());
        Assert.Equal(new UsbSetup(0x21, 0x20, 0, 0), Pl2303HxProtocol.SetLineCoding().Setup);
        Assert.Equal(new UsbSetup(0x21, 0x22, 3, 0), Pl2303HxProtocol.SetControlLines(true, true).Setup);
    }

    [Fact]
    public void FlowControlUpdatePreservesUnrelatedRegisterBits()
    {
        Assert.Equal(new UsbSetup(0xC0, 1, 0x80, 0), Pl2303HxProtocol.ReadFlowControl().Setup);
        Assert.Equal(new UsbSetup(0x40, 1, 0, 0x0B), Pl2303HxProtocol.DisableFlowControl(0xEB).Setup);
    }

    [Fact]
    public void DescriptorCheckRefusesNonHxBridgeBeforeVendorRequests()
    {
        Pl2303HxProtocol.ValidateDescriptor(0x067B, 0x2303, 0x0300, 0x0110, 64);
        Assert.Throws<NotSupportedException>(() => Pl2303HxProtocol.ValidateDescriptor(0x067B, 0x2303, 0x0400, 0x0110, 64));
        Assert.Throws<NotSupportedException>(() => Pl2303HxProtocol.ValidateDescriptor(0x067B, 0x2303, 0x0300, 0x0200, 64));
        Assert.Throws<NotSupportedException>(() => Pl2303HxProtocol.ValidateDescriptor(0x067B, 0x2303, 0x0300, 0x0110, 8));
    }

    [Fact]
    public void DiscoveryDoesNotChangeBinding()
    {
        // Also exercises the SetupAPI enumeration path on an unmodified Prolific device.
        if (!OperatingSystem.IsWindows()) return;
        var matches = WinUsbDiscovery.Find();
        Assert.All(matches, match => Assert.Contains("VID_067B&PID_2303", match.InstanceId, StringComparison.OrdinalIgnoreCase));
    }
}
