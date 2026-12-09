namespace OptimusMini.Device;

public interface IDeviceTransport : IAsyncDisposable
{
    string Description { get; }
    ValueTask OpenAsync(CancellationToken cancellationToken);
    // Zero means an idle polling interval, not end-of-stream. Disconnect must throw.
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
    ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);
}
