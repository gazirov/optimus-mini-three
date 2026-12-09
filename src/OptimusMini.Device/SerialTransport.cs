using System.IO.Ports;

namespace OptimusMini.Device;

public sealed record SerialSettings(string PortName, bool Dtr = false, bool Rts = false,
    StopBits StopBits = StopBits.One);

/// <summary>
/// Bounded synchronous SerialPort calls on workers avoid relying on BaseStream's
/// driver-dependent async cancellation. Real PL2303 timing still needs validation.
/// </summary>
public sealed class SerialTransport : IDeviceTransport
{
    private readonly SerialPort _port;
    public string Description { get; }

    public SerialTransport(SerialSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.PortName);
        _port = new SerialPort(settings.PortName, 1_000_000, Parity.None, 8, settings.StopBits)
        {
            Handshake = Handshake.None,
            DtrEnable = settings.Dtr,
            RtsEnable = settings.Rts,
            ReadTimeout = 100,
            WriteTimeout = 1000
        };
        Description = $"{settings.PortName}: 1000000 bps, 8N/{settings.StopBits}, handshake=None, " +
                      $"DTR={settings.Dtr}, RTS={settings.Rts}, read=100ms, write=1000ms";
    }

    public static string[] GetPortNames() => SerialPort.GetPortNames().Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public async ValueTask OpenAsync(CancellationToken cancellationToken)
    {
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            _port.Open();
            _port.DiscardInBuffer();
            _port.DiscardOutBuffer();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var temp = new byte[buffer.Length];
        var count = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return _port.Read(temp, 0, temp.Length); }
            catch (TimeoutException) { return 0; }
        }, cancellationToken).ConfigureAwait(false);
        temp.AsMemory(0, count).CopyTo(buffer);
        return count;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        var data = bytes.ToArray();
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            _port.Write(data, 0, data.Length);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await Task.Run(_port.Dispose).ConfigureAwait(false);
}
