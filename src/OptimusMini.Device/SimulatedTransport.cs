using System.Threading.Channels;
using OptimusMini.Protocol;

namespace OptimusMini.Device;

public enum SimulatedFault { None, BadChecksum, MissingResponse, Disconnect, TruncatedResponse }

/// <summary>A byte-stream model, not a claim about undocumented firmware behaviour.</summary>
public sealed class SimulatedTransport : IDeviceTransport
{
    private readonly Channel<byte> _incoming = Channel.CreateUnbounded<byte>();
    private readonly object _sync = new();
    private readonly byte[][] _ram = [new byte[18432], new byte[18432], new byte[18432]];
    private readonly byte[][] _visible = [new byte[18432], new byte[18432], new byte[18432]];
    private bool _open;
    private bool _disposed;
    private int _syncZeros;
    private SimulatedFault _nextFault;

    public string Description => $"SIMULATOR: max RX chunk={MaxReadChunk}, latency={ResponseDelay.TotalMilliseconds}ms";
    public int MaxReadChunk { get; init; } = 1;
    public TimeSpan ResponseDelay { get; init; } = TimeSpan.FromMilliseconds(2);
    public int? KeyBeforeEveryAck { get; init; }
    public bool PoweredOn { get; private set; }
    public int Brightness { get; private set; } = 20;
    public int PacketCount { get; private set; }
    public int ShowCount { get; private set; }

    public void InjectNextFault(SimulatedFault fault) { lock (_sync) _nextFault = fault; }

    public void PressKey(int key)
    {
        ProtocolCodec.ValidateScreen(key);
        lock (_sync)
        {
            EnsureOpen();
            Emit(1, (byte)key);
        }
    }

    public byte[] GetVisibleWireImage(int screen)
    {
        ProtocolCodec.ValidateScreen(screen);
        lock (_sync) return (byte[])_visible[screen - 1].Clone();
    }

    public ValueTask OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _open = true;
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty) throw new ArgumentException("Empty read buffer.", nameof(buffer));
        if (!await _incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            throw new IOException("Simulated device disconnected.");
        var count = 0;
        while (count < Math.Min(buffer.Length, Math.Max(1, MaxReadChunk)) && _incoming.Reader.TryRead(out var value))
            buffer.Span[count++] = value;
        return count;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ResponseDelay > TimeSpan.Zero)
            await Task.Delay(ResponseDelay, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            EnsureOpen();
            var data = bytes.Span;
            if (data.Length == 1 && data[0] == 0)
            {
                // Model a controller with a partial packet pending at connection time.
                if (++_syncZeros == 4) Emit(0, 0);
                return;
            }
            if (data.Length != 197) throw new InvalidDataException("Simulator expected a 197-byte packet.");
            PacketCount++;
            var sum = unchecked((byte)data[..196].ToArray().Sum(x => (int)x));
            if (sum != data[196]) { Emit(0, sum); return; }

            var fault = _nextFault;
            _nextFault = SimulatedFault.None;
            if (fault == SimulatedFault.Disconnect)
            {
                _open = false;
                _incoming.Writer.TryComplete();
                throw new IOException("Simulated USB disconnect.");
            }

            // Commands may execute even if their response is lost.
            switch (data[0])
            {
                case 0: break;
                case 1:
                    ProtocolCodec.ValidateScreen(data[1]);
                    var offset = (data[2] << 8) | data[3];
                    if (offset % 192 != 0 || offset > 18240) throw new InvalidDataException("Bad row offset.");
                    data.Slice(4, 192).CopyTo(_ram[data[1] - 1].AsSpan(offset));
                    break;
                case 2: PoweredOn = true; break;
                case 3: PoweredOn = false; break;
                case 4:
                    ProtocolCodec.ValidateScreen(data[1]);
                    _ram[data[1] - 1].CopyTo(_visible[data[1] - 1], 0);
                    ShowCount++;
                    break;
                case 8: break;
                case 9:
                    if (data[1] is not (20 or 40 or 60)) throw new InvalidDataException("Bad brightness.");
                    Brightness = data[1];
                    break;
                default: throw new InvalidDataException($"Unsupported simulated command {data[0]:X2}.");
            }
            if (fault == SimulatedFault.MissingResponse) return;
            if (fault == SimulatedFault.TruncatedResponse) { Emit(0); return; }
            if (KeyBeforeEveryAck is { } key) Emit(1, checked((byte)key));
            if (fault == SimulatedFault.BadChecksum) { Emit(0, unchecked((byte)(sum + 1))); return; }
            if (data[0] == 8) Emit(2, 0x12, 0x34); // Model: ID only, without an extra ACK.
            else Emit(0, sum);
        }
    }

    private void Emit(params byte[] bytes)
    {
        foreach (var value in bytes) _incoming.Writer.TryWrite(value);
    }

    private void EnsureOpen()
    {
        if (!_open || _disposed) throw new IOException("Simulator is not connected.");
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _open = false;
            _disposed = true;
            _incoming.Writer.TryComplete();
        }
        return ValueTask.CompletedTask;
    }
}
