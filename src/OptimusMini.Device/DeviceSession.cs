using System.Diagnostics;
using System.Threading.Channels;
using OptimusMini.Protocol;

namespace OptimusMini.Device;

public enum SessionState { Disconnected, Opening, Synchronizing, Ready, Faulted, Closing, Closed }

public sealed record SessionOptions
{
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan SynchronizationTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan SynchronizationByteInterval { get; init; } = TimeSpan.FromMilliseconds(2);
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(1);
    public int MaximumSyncBytes { get; init; } = 512;
    public bool PowerOffOnDispose { get; init; } = true;
}

/// <summary>
/// One-shot connection. After a stream fault, dispose and create a new session: no blind
/// retry can safely correlate a late ACK (the wire protocol has no transaction IDs).
/// </summary>
public sealed class DeviceSession : IAsyncDisposable
{
    private readonly IDeviceTransport _transport;
    private readonly SessionOptions _options;
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<int> _keys = Channel.CreateUnbounded<int>();
    private readonly object _sync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TaskCompletionSource<DeviceMessage>? _pending;
    private byte? _expectedChecksum;
    private bool _expectId;
    private Task? _reader;
    private Task? _heartbeat;
    private Task? _disposeTask;
    private volatile SessionState _state;
    private bool _connectStarted;
    private readonly TaskCompletionSource _syncAckStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SessionState State => _state;
    public Exception? LastError { get; private set; }
    public string Description => _transport.Description;
    // Subscribers must return promptly; UI clients marshal to their dispatcher.
    public event Action<TraceEntry>? Trace;

    public DeviceSession(IDeviceTransport transport, SessionOptions? options = null)
    {
        _transport = transport;
        _options = options ?? new SessionOptions();
        if (_options.CommandTimeout <= TimeSpan.Zero || _options.SynchronizationTimeout <= TimeSpan.Zero ||
            _options.KeepAliveInterval < TimeSpan.Zero || _options.MaximumSyncBytes < 1 ||
            _options.SynchronizationByteInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
    }

    public IAsyncEnumerable<int> ReadKeyPressesAsync(CancellationToken token = default) => _keys.Reader.ReadAllAsync(token);

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_connectStarted || _disposeTask is not null) throw new InvalidOperationException("Use a new session to reconnect.");
            _connectStarted = true;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        deadline.CancelAfter(_options.SynchronizationTimeout);
        try
        {
            SetState(SessionState.Opening);
            Log("INFO", Description);
            await _transport.OpenAsync(deadline.Token).ConfigureAwait(false);
            Log("INFO", _transport.Description);
            SetState(SessionState.Synchronizing);
            // Completing a partially received packet can produce any checksum.
            // Only this initial response is exempt from normal checksum validation.
            var completion = BeginResponse(null, false);
            _reader = Task.Run(ReadLoopAsync);
            try
            {
                var sent = 0;
                for (; sent < _options.MaximumSyncBytes && !completion.Task.IsCompleted && !_syncAckStarted.Task.IsCompleted; sent++)
                {
                    await WriteAsync(new byte[] { 0 }, deadline.Token).ConfigureAwait(false);
                    // Stop on the ACK header, not its delayed checksum byte. A zero sent
                    // between those bytes can start the next device packet and shift commands.
                    await Task.WhenAny(completion.Task, _syncAckStarted.Task,
                        Task.Delay(_options.SynchronizationByteInterval, deadline.Token)).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                }
                await completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                Log("SYNC", $"ACK received after {sent} zero bytes; interval={_options.SynchronizationByteInterval.TotalMilliseconds}ms.");
            }
            finally { ClearResponse(completion); }
            // A zero-only ping also succeeds at a shifted packet boundary. Read ID
            // has checksum 08, changes no screen state, and must return an actual ID
            // (an ACK alone is insufficient). Fail closed if sync zeros overshot.
            var verified = (DeviceId)await ExchangeAsync(ProtocolCodec.ReadId(), true, deadline.Token).ConfigureAwait(false);
            Log("SYNC", $"Alignment verified by device ID {verified.Value:X4}.");
            lock (_sync)
            {
                _stop.Token.ThrowIfCancellationRequested();
                SetState(SessionState.Ready);
            }
            if (_options.KeepAliveInterval > TimeSpan.Zero) _heartbeat = Task.Run(HeartbeatLoopAsync);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_stop.IsCancellationRequested)
        {
            var error = new TimeoutException($"Connection/synchronization did not complete within {_options.SynchronizationTimeout.TotalMilliseconds}ms.");
            Fault(error);
            throw error;
        }
        catch (Exception ex)
        {
            Fault(ex);
            throw;
        }
    }

    public Task PingAsync(CancellationToken token = default) => ExecuteAsync(ProtocolCodec.Ping(), token);
    public Task SetPowerAsync(bool on, CancellationToken token = default) => ExecuteAsync(ProtocolCodec.Power(on), token);
    public Task SetBrightnessAsync(int brightness, CancellationToken token = default) => ExecuteAsync(ProtocolCodec.Brightness(brightness), token);
    public Task ShowBufferedImageAsync(int screen, CancellationToken token = default) => ExecuteAsync(ProtocolCodec.Show(screen), token);

    public async Task<ushort> ReadIdAsync(CancellationToken token = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _commands.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            var response = await ExchangeAsync(ProtocolCodec.ReadId(), true, linked.Token).ConfigureAwait(false);
            return ((DeviceId)response).Value;
        }
        finally { _commands.Release(); }
    }

    public async Task ShowImageAsync(int screen, ReadOnlyMemory<byte> rgb, bool suppressDarkGreen = false,
        CancellationToken token = default)
    {
        ProtocolCodec.ValidateScreen(screen);
        if (rgb.Length != ProtocolCodec.RgbFrameLength) throw new ArgumentException("Expected a 96x96 RGB24 frame.", nameof(rgb));
        // Snapshot before awaiting: callers may edit their preview while a transfer runs.
        var snapshot = rgb.ToArray();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _commands.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            for (var row = 0; row < ProtocolCodec.ScreenSize; row++)
                await ExchangeAsync(ProtocolCodec.ImageRow(screen, row, snapshot, suppressDarkGreen), false, linked.Token).ConfigureAwait(false);
            await ExchangeAsync(ProtocolCodec.Show(screen), false, linked.Token).ConfigureAwait(false);
            Log("FRAME", $"Screen {screen} displayed (96 rows + show acknowledged).");
        }
        finally { _commands.Release(); }
    }

    private async Task ExecuteAsync(byte[] packet, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _commands.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            await ExchangeAsync(packet, false, linked.Token).ConfigureAwait(false);
        }
        finally { _commands.Release(); }
    }

    private async Task<DeviceMessage> ExchangeAsync(byte[] packet, bool expectId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var response = BeginResponse(packet[^1], expectId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        deadline.CancelAfter(_options.CommandTimeout);
        try
        {
            await WriteAsync(packet, deadline.Token).ConfigureAwait(false);
            return await response.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !_stop.IsCancellationRequested)
        {
            var error = new TimeoutException($"No complete response to command {packet[0]:X2} within {_options.CommandTimeout.TotalMilliseconds}ms.");
            Fault(error);
            throw error;
        }
        catch (Exception ex)
        {
            // Even caller cancellation after a write leaves ACK ownership uncertain.
            Fault(ex);
            throw;
        }
        finally { ClearResponse(response); }
    }

    private TaskCompletionSource<DeviceMessage> BeginResponse(byte? checksum, bool expectId)
    {
        lock (_sync)
        {
            if (_pending is not null) throw new InvalidOperationException("Only one command may be in flight.");
            _expectedChecksum = checksum;
            _expectId = expectId;
            return _pending = new TaskCompletionSource<DeviceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void ClearResponse(TaskCompletionSource<DeviceMessage> response)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_pending, response)) _pending = null;
            // Observe a failure even when cancellation/write failure won the race.
            if (response.Task.IsFaulted) _ = response.Task.Exception;
        }
    }

    private async Task WriteAsync(byte[] bytes, CancellationToken token)
    {
        Log("TX", Convert.ToHexString(bytes));
        await _transport.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[512];
        var parser = new ResponseParser();
        long? partialSince = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                if (partialSince is { } since)
                {
                    var left = _options.CommandTimeout - Stopwatch.GetElapsedTime(since);
                    if (left <= TimeSpan.Zero) throw new TimeoutException("Incomplete response message.");
                    timeout.CancelAfter(left);
                }
                int count;
                try { count = await _transport.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                { throw new TimeoutException("Incomplete response message."); }
                if (count == 0) continue;
                Log("RX", Convert.ToHexString(buffer.AsSpan(0, count)));
                if (State != SessionState.Synchronizing)
                {
                    foreach (var message in parser.Feed(buffer.AsSpan(0, count))) HandleMessage(message);
                }
                else for (var i = 0; i < count; i++)
                {
                    if (State == SessionState.Synchronizing && !parser.HasPartialMessage && buffer[i] == 0)
                        _syncAckStarted.TrySetResult();
                    foreach (var message in parser.Feed(buffer.AsSpan(i, 1))) HandleMessage(message);
                }
                if (!parser.HasPartialMessage) partialSince = null;
                else partialSince ??= Stopwatch.GetTimestamp();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { Fault(ex); }
    }

    private void HandleMessage(DeviceMessage message)
    {
        if (message is KeyPressed key)
        {
            Log("KEY", key.Key.ToString());
            _keys.Writer.TryWrite(key.Key);
            return;
        }
        lock (_sync)
        {
            if (_pending is null || _pending.Task.IsCompleted)
                throw new InvalidDataException($"Unexpected/late response: {message}.");
            if (message is Acknowledgement ack)
            {
                if (_expectedChecksum is { } expected && ack.Checksum != expected)
                    throw new InvalidDataException($"Checksum mismatch: expected {expected:X2}, received {ack.Checksum:X2}.");
                Log("ACK", ack.Checksum.ToString("X2"));
                // Accept ACK-before-ID. ID-followed-by-ACK remains hardware-dependent.
                if (!_expectId) _pending.TrySetResult(ack);
            }
            else if (_expectId && message is DeviceId id)
            {
                Log("ID", id.Value.ToString("X4"));
                _pending.TrySetResult(id);
            }
            else throw new InvalidDataException($"Unexpected response: {message}.");
        }
    }

    private async Task HeartbeatLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(_options.KeepAliveInterval);
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                await PingAsync(_stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { Fault(ex); }
    }

    private void EnsureReady()
    {
        if (State != SessionState.Ready) throw new InvalidOperationException($"Device is {State}. Reconnect before sending commands.");
    }

    private void Fault(Exception error)
    {
        lock (_sync)
        {
            if (State is SessionState.Closing or SessionState.Closed or SessionState.Faulted) return;
            LastError = error;
            _state = SessionState.Faulted;
            _pending?.TrySetException(error);
        }
        Log("ERROR", error.Message);
        _stop.Cancel();
        _keys.Writer.TryComplete();
    }

    private void SetState(SessionState state)
    {
        _state = state;
        Log("STATE", state.ToString());
    }

    private void Log(string kind, string text) => Trace?.Invoke(new TraceEntry(_clock.Elapsed, kind, text));

    public ValueTask DisposeAsync()
    {
        lock (_sync) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        if (_options.PowerOffOnDispose && State == SessionState.Ready)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try { await SetPowerAsync(false, deadline.Token).ConfigureAwait(false); }
            catch (Exception ex) { Log("CLOSE", $"OFF not confirmed: {ex.Message}"); }
        }
        SetState(SessionState.Closing);
        _stop.Cancel();
        lock (_sync) _pending?.TrySetCanceled();
        try { await _transport.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception ex) { Log("CLOSE", $"Transport close: {ex.Message}"); }
        foreach (var task in new[] { _reader, _heartbeat })
        {
            if (task is null) continue;
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception ex) { Log("CLOSE", ex.Message); }
        }
        _keys.Writer.TryComplete();
        SetState(SessionState.Closed);
    }
}
