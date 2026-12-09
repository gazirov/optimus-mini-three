using OptimusMini.Device;
using OptimusMini.Protocol;

namespace OptimusMini.Tests;

public sealed class SessionTests
{
    private static SessionOptions Options => new()
    {
        CommandTimeout = TimeSpan.FromMilliseconds(250),
        KeepAliveInterval = TimeSpan.Zero
    };

    private static SimulatedTransport Simulator() => new() { ResponseDelay = TimeSpan.Zero, MaxReadChunk = 1 };

    [Fact]
    public async Task KeysAreDeliveredBothAtIdleAndBetweenImageAcks()
    {
        var simulator = new SimulatedTransport { ResponseDelay = TimeSpan.Zero, KeyBeforeEveryAck = 2 };
        await using var session = new DeviceSession(simulator, Options);
        await session.ConnectAsync();
        simulator.PressKey(3);
        await session.ShowImageAsync(1, TestImages.Solid(255, 0, 0));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await using var keys = session.ReadKeyPressesAsync(deadline.Token).GetAsyncEnumerator();
        var seen = new List<int>();
        // One ID request at connection + explicit key + 96 rows + show.
        for (var i = 0; i < 99; i++)
        {
            Assert.True(await keys.MoveNextAsync());
            seen.Add(keys.Current);
        }
        Assert.Equal(98, seen.Count(x => x == 2));
        Assert.Single(seen, x => x == 3);
        Assert.Equal(1, simulator.ShowCount);
        Assert.Equal(Enumerable.Repeat(new byte[] { 0, 0x1F }, 9216).SelectMany(x => x).ToArray(),
            simulator.GetVisibleWireImage(1));
    }

    [Theory]
    [InlineData(SimulatedFault.BadChecksum)]
    [InlineData(SimulatedFault.MissingResponse)]
    [InlineData(SimulatedFault.TruncatedResponse)]
    [InlineData(SimulatedFault.Disconnect)]
    public async Task StreamFailureFaultsSessionAndBlocksFollowingCommands(SimulatedFault fault)
    {
        var simulator = Simulator();
        await using var session = new DeviceSession(simulator, Options);
        await session.ConnectAsync();
        simulator.InjectNextFault(fault);
        await Assert.ThrowsAnyAsync<Exception>(() => session.PingAsync());
        Assert.Equal(SessionState.Faulted, session.State);
        Assert.NotNull(session.LastError);
        var packets = simulator.PacketCount;
        await Assert.ThrowsAnyAsync<Exception>(() => session.SetPowerAsync(true));
        Assert.Equal(packets, simulator.PacketCount);
    }

    [Fact]
    public async Task CancelledInFlightCommandRequiresFreshSession()
    {
        var simulator = Simulator();
        await using var session = new DeviceSession(simulator, Options);
        await session.ConnectAsync();
        simulator.InjectNextFault(SimulatedFault.MissingResponse);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.PingAsync(cancel.Token));
        Assert.Equal(SessionState.Faulted, session.State);
    }

    [Fact]
    public async Task IdResponseIsParsedAcrossSingleByteReads()
    {
        await using var session = new DeviceSession(Simulator(), Options);
        await session.ConnectAsync();
        Assert.Equal(0x1234, await session.ReadIdAsync());
    }

    [Fact]
    public async Task HeartbeatKeepsConnectionAliveWithoutTurningOnDisplays()
    {
        var simulator = Simulator();
        await using var session = new DeviceSession(simulator, Options with { KeepAliveInterval = TimeSpan.FromMilliseconds(20) });
        await session.ConnectAsync();
        await session.SetPowerAsync(false);
        var count = simulator.PacketCount;
        await Task.Delay(160);
        Assert.True(simulator.PacketCount > count);
        Assert.False(simulator.PoweredOn);
        Assert.Equal(SessionState.Ready, session.State);
    }

    [Fact]
    public async Task DisposalTurnsOffOledAndCompletesEventStream()
    {
        var simulator = Simulator();
        var session = new DeviceSession(simulator, Options);
        await session.ConnectAsync();
        await session.SetPowerAsync(true);
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.False(simulator.PoweredOn);
        Assert.Equal(SessionState.Closed, session.State);
        await using var events = session.ReadKeyPressesAsync().GetAsyncEnumerator();
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task DiagnosticPingModeDoesNotSendPowerCommandOnDispose()
    {
        var simulator = Simulator();
        var session = new DeviceSession(simulator, Options with { PowerOffOnDispose = false });
        await session.ConnectAsync();
        var count = simulator.PacketCount;
        await session.DisposeAsync();
        Assert.Equal(count, simulator.PacketCount);
    }

    [Fact]
    public async Task ExplicitShowAfterPowerReusesUploadedImage()
    {
        var simulator = Simulator();
        await using var session = new DeviceSession(simulator, Options);
        await session.ConnectAsync();
        await session.SetPowerAsync(false);
        await session.ShowImageAsync(1, TestImages.Solid(255, 0, 0));
        var packets = simulator.PacketCount;
        await session.SetPowerAsync(true);
        await session.ShowBufferedImageAsync(1);
        Assert.Equal(packets + 2, simulator.PacketCount);
        Assert.Equal(2, simulator.ShowCount);
        Assert.Equal(new byte[] { 0, 0x1F }, simulator.GetVisibleWireImage(1)[..2]);
    }

    [Fact]
    public async Task RejectedShowAckDoesNotReportFrameSuccess()
    {
        var simulator = Simulator();
        await using var session = new DeviceSession(new InterceptTransport(simulator, packet =>
        {
            if (packet.Length == 197 && packet.Span[0] == 4) simulator.InjectNextFault(SimulatedFault.BadChecksum);
        }), Options);
        var frameConfirmed = false;
        session.Trace += trace => { if (trace.Kind == "FRAME") frameConfirmed = true; };
        await session.ConnectAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => session.ShowImageAsync(2, TestImages.Orientation(2)));
        Assert.False(frameConfirmed);
        Assert.Equal(SessionState.Faulted, session.State);
    }

    [Fact]
    public async Task PartialImageFailureDoesNotSendShowCommand()
    {
        var simulator = Simulator();
        var rows = 0;
        await using var session = new DeviceSession(new InterceptTransport(simulator, packet =>
        {
            if (packet.Length == 197 && packet.Span[0] == 1 && ++rows == 10)
                simulator.InjectNextFault(SimulatedFault.MissingResponse);
        }), Options);
        await session.ConnectAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => session.ShowImageAsync(1, TestImages.Orientation(1)));
        Assert.Equal(10, rows);
        Assert.Equal(0, simulator.ShowCount);
    }

    [Fact]
    public async Task FrameUsesImmutableSnapshotWhileCallerChangesBuffer()
    {
        var simulator = Simulator();
        var rgb = TestImages.Solid(255, 0, 0);
        await using var session = new DeviceSession(new InterceptTransport(simulator, packet =>
        {
            if (packet.Length == 197 && packet.Span[0] == 1) Array.Clear(rgb);
        }), Options);
        await session.ConnectAsync();
        await session.ShowImageAsync(1, rgb);
        Assert.Equal(new byte[] { 0, 0x1F }, simulator.GetVisibleWireImage(1)[..2]);
        Assert.Equal(new byte[] { 0, 0x1F }, simulator.GetVisibleWireImage(1)[^2..]);
    }

    [Fact]
    public async Task MissingSynchronizationResponseHasGlobalDeadline()
    {
        await using var session = new DeviceSession(new SilentTransport(), Options with
        {
            SynchronizationTimeout = TimeSpan.FromMilliseconds(100), MaximumSyncBytes = 5
        });
        await Assert.ThrowsAsync<TimeoutException>(() => session.ConnectAsync());
        Assert.Equal(SessionState.Faulted, session.State);
    }

    [Theory]
    [InlineData(0, 20, 0)]
    [InlineData(30, 80, 0)]
    [InlineData(0, 20, 0x37)]
    public async Task SynchronizationStopsAtAckHeaderBeforeDelayedChecksum(int headerDelayMs, int gapMs, byte syncChecksum)
    {
        var transport = new DelayedSyncTransport(headerDelayMs, syncChecksum);
        await using var session = new DeviceSession(transport, Options with
        {
            SynchronizationByteInterval = TimeSpan.FromMilliseconds(gapMs),
            SynchronizationTimeout = TimeSpan.FromSeconds(3),
            PowerOffOnDispose = false
        });
        await session.ConnectAsync();
        await session.SetPowerAsync(false); // Nonzero checksum: zero-only ping cannot verify alignment.
        Assert.Equal(4, transport.SyncBytes);
        Assert.Equal(SessionState.Ready, session.State);
    }

    // A byte-stream test double that rejects any byte sent after the sync packet
    // boundary. Its checksum arrives much later than the ACK header.
    private sealed class DelayedSyncTransport(int headerDelayMs, byte syncChecksum = 0) : IDeviceTransport
    {
        private readonly System.Threading.Channels.Channel<(byte Value, int DelayMs)> _input =
            System.Threading.Channels.Channel.CreateUnbounded<(byte, int)>();
        public int SyncBytes { get; private set; }
        public string Description => "Delayed sync ACK";
        public ValueTask OpenAsync(CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length == 1)
            {
                if (++SyncBytes > 4) throw new InvalidDataException("Extra sync byte shifted the packet boundary.");
                if (SyncBytes == 4)
                {
                    _input.Writer.TryWrite((0, headerDelayMs));
                    _input.Writer.TryWrite((syncChecksum, 200));
                }
            }
            else
            {
                Assert.Equal(197, bytes.Length);
                if (bytes.Span[0] == 8)
                {
                    _input.Writer.TryWrite((2, 0));
                    _input.Writer.TryWrite((0x12, 0));
                    _input.Writer.TryWrite((0x34, 0));
                }
                else
                {
                    _input.Writer.TryWrite((0, 0));
                    _input.Writer.TryWrite((bytes.Span[^1], 0));
                }
            }
            return ValueTask.CompletedTask;
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            var item = await _input.Reader.ReadAsync(token);
            await Task.Delay(item.DelayMs, token);
            buffer.Span[0] = item.Value;
            return 1;
        }
        public ValueTask DisposeAsync()
        {
            _input.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task HeaderDelayedPastNextSyncWriteCannotProduceFalseReady()
    {
        var transport = new ShiftedStreamTransport();
        await using var session = new DeviceSession(transport, Options);
        var states = new List<string>();
        session.Trace += entry => { if (entry.Kind == "STATE") states.Add(entry.Text); };
        await Assert.ThrowsAnyAsync<Exception>(() => session.ConnectAsync());
        Assert.True(transport.SyncBytes > 4);
        Assert.Equal(1, transport.Probes);
        Assert.Equal(SessionState.Faulted, session.State);
        Assert.DoesNotContain("Ready", states);
        var writes = transport.Writes;
        await Assert.ThrowsAnyAsync<Exception>(() => session.SetPowerAsync(true));
        Assert.Equal(writes, transport.Writes);
    }

    // Actual 197-byte accumulator: writes are NOT packet boundaries. Keep the
    // first ACK in the USB input queue until at least one extra zero was sent.
    // This deterministically models a header delayed longer than the write gap.
    private sealed class ShiftedStreamTransport : IDeviceTransport
    {
        private readonly System.Threading.Channels.Channel<byte> _input =
            System.Threading.Channels.Channel.CreateUnbounded<byte>();
        private readonly TaskCompletionSource _overshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly byte[] _packet = new byte[197];
        private int _position = 193;
        private bool _firstRead = true;
        public int SyncBytes { get; private set; }
        public int Probes { get; private set; }
        public int Writes { get; private set; }
        public string Description => "Shifted byte stream with delayed sync header";
        public ValueTask OpenAsync(CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Writes++;
            if (bytes.Length == 1)
            {
                if (++SyncBytes > 4) _overshot.TrySetResult();
            }
            else
            {
                Assert.Equal(ProtocolCodec.ReadId(), bytes.ToArray());
                Probes++;
            }
            foreach (var value in bytes.Span)
            {
                _packet[_position++] = value;
                if (_position != 197) continue;
                var sum = ProtocolCodec.Checksum(_packet.AsSpan(0, 196));
                // Aligned ReadId returns ID. A shifted probe is parsed as ping
                // and may even return ACK 08, but cannot return the required ID.
                if (_packet[0] == 8 && sum == _packet[196])
                {
                    _input.Writer.TryWrite(2);
                    _input.Writer.TryWrite(0x12);
                    _input.Writer.TryWrite(0x34);
                }
                else
                {
                    _input.Writer.TryWrite(0);
                    _input.Writer.TryWrite(sum);
                }
                _position = 0;
            }
            return ValueTask.CompletedTask;
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (_firstRead)
            {
                await _overshot.Task.WaitAsync(token);
                _firstRead = false;
            }
            var value = await _input.Reader.ReadAsync(token);
            buffer.Span[0] = value;
            return 1;
        }
        public ValueTask DisposeAsync()
        {
            _input.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class InterceptTransport(IDeviceTransport inner, Action<ReadOnlyMemory<byte>> beforeWrite) : IDeviceTransport
    {
        public string Description => inner.Description;
        public ValueTask OpenAsync(CancellationToken token) => inner.OpenAsync(token);
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token) => inner.ReadAsync(buffer, token);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            beforeWrite(bytes);
            return inner.WriteAsync(bytes, token);
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class SilentTransport : IDeviceTransport
    {
        public string Description => "No response";
        public ValueTask OpenAsync(CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token) => ValueTask.CompletedTask;
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
