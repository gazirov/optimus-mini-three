using System.IO.Ports;
using OptimusMini.Device;
using OptimusMini.Protocol;

namespace OptimusMini.Diagnostic;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { return await RunAsync(Arguments.Parse(args)); }
        catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled."); return 130; }
        catch (Exception ex) { Console.Error.WriteLine($"ERROR: {ex.Message}"); return 1; }
    }

    private static async Task<int> RunAsync(Arguments args)
    {
        if (args.Help)
        {
            Console.WriteLine("""
                Optimus mini three — diagnostics (.NET 10)
                No arguments: simulator, interactive console. Real COM is always explicit.
                  --simulate                 Byte-stream simulator (default)
                  --port COM3                Real device, 1000000 baud, 8N1, no flow control
                  --list-ports               List port names without opening them
                  --list-usb                 List matching WinUSB devices; sends no requests
                  --usb-ping                 HX WinUSB: connect and perform 10 ping commands; no screen update
                  --usb-screen 1             HX WinUSB: upload only screen 1, 2 or 3; interactive keys
                  --usb-all                  HX WinUSB: upload all three screens
                  --usb-guid {GUID}          Override interface GUID discovery after WinUSB binding
                  --listen-seconds 20        Keep screen visible and record key presses before exit
                  --brightness 60            Documented OLED brightness: 20, 40 or 60 (default 20)
                  --legacy-power-order      Power ON before image upload, as in legacy C# example
                  --solid-red                Send a bright solid red image instead of corner pattern
                  --solid-white              Send FF FF pixels; rules out RGB/BGR and orientation
                  --solid-color COLOR        Fill all selected screens: black/white/red/green/blue
                  --rgb-test                 Fill screens 1/2/3 with red/green/blue
                  --show-after-power         Re-send show for each screen after power ON
                  --refresh-ms 1000          Repeat show at this interval while listening (replaces heartbeat)
                  --reload-ms 1500           Re-upload complete frames while listening (replaces heartbeat)
                  --power-delay-ms 1000      Pause after OFF and ON; keep-alive remains active
                  --dtr --rts --two-stop-bits Experimental serial line settings (default off/off/one)
                  --smoke                    Upload test images, check simulated keys, then exit
                  --id                       Query ID again after the connection's alignment check
                  --id-only                  Query ID + 10 ping without touching screens (selected transport)
                  --timeout-ms 4000          Command/partial-message deadline
                  --sync-gap-ms 2            Interval between sync bytes (try 40 for delayed ACK)
                  --sync-timeout-ms 5000     Overall open/synchronization deadline
                  --no-keep-alive            Disable the 1-second heartbeat
                  --chunk 1                  Simulator maximum RX fragment size
                  --latency-ms 2             Simulator response delay
                  --fault checksum|timeout|disconnect|truncated
                                             Inject fault into next ping after image upload; exit 2 if detected
                  --trace-dir PATH           Per-run TX/RX trace directory
                Interactive keys: 1/2/3 simulate press, P ping, I read ID, O on, F off, Q exit.
                """);
            return 0;
        }
        if (args.ListPorts)
        {
            var ports = SerialTransport.GetPortNames();
            Console.WriteLine(ports.Length == 0 ? "No COM ports found." : string.Join(Environment.NewLine, ports));
            return 0;
        }
        if (args.ListUsb)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WinUSB requires Windows.");
            var matches = WinUsbDiscovery.Find(args.UsbGuid);
            Console.WriteLine(matches.Count == 0 ? "No matching WinUSB PL2303 interface. Check driver binding and interface GUID." :
                string.Join(Environment.NewLine, matches.Select(x => $"{x.InstanceId} GUID={x.InterfaceGuid} Path={x.DevicePath}")));
            return matches.Count == 0 ? 1 : 0;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            if (args.IsUsb && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WinUSB requires Windows.");
            var simulator = args.Port is null && !args.IsUsb ? new SimulatedTransport
            {
                MaxReadChunk = args.Chunk,
                ResponseDelay = TimeSpan.FromMilliseconds(args.LatencyMs)
            } : null;
            IDeviceTransport transport = simulator is not null ? simulator : args.IsUsb ?
                new WinUsbHxTransport(args.UsbGuid, args.Dtr, args.Rts) :
                new SerialTransport(new SerialSettings(args.Port!, args.Dtr, args.Rts,
                    args.TwoStopBits ? StopBits.Two : StopBits.One));
            using var trace = new TraceLog(args.TraceDirectory);
            await using var session = new DeviceSession(transport, new SessionOptions
            {
                CommandTimeout = TimeSpan.FromMilliseconds(args.TimeoutMs),
                SynchronizationByteInterval = TimeSpan.FromMilliseconds(args.SyncGapMs),
                SynchronizationTimeout = TimeSpan.FromMilliseconds(args.SyncTimeoutMs),
                KeepAliveInterval = args.NoKeepAlive || args.PingOnly || args.RefreshMs > 0 || args.ReloadMs > 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(1),
                PowerOffOnDispose = !args.PingOnly
            });
            session.Trace += trace.Write;
            session.Trace += entry =>
            {
                if (entry.Kind is "STATE" or "ERROR" or "FRAME" or "ID" or "CLOSE") Console.WriteLine(entry);
            };
            Console.WriteLine(transport.Description);
            Console.WriteLine($"Trace: {trace.FilePath}");
            await session.ConnectAsync(stop.Token);
            if (args.PingOnly)
            {
                if (args.ReadId || args.IdOnly)
                    Console.WriteLine($"Device ID: {await session.ReadIdAsync(stop.Token):X4}");
                for (var i = 1; i <= 10; i++)
                {
                    await session.PingAsync(stop.Token);
                    Console.WriteLine($"PING {i}/10 ACK");
                }
                Console.WriteLine("PING OK: synchronization + 10 confirmed responses. No images or power commands sent.");
                return 0;
            }
            var keysSeen = new bool[3];
            var allKeys = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var keyReader = Task.Run(async () =>
            {
                await foreach (var key in session.ReadKeyPressesAsync())
                {
                    Console.WriteLine($"KEY {key}");
                    keysSeen[key - 1] = true;
                    if (keysSeen.All(x => x)) allKeys.TrySetResult();
                }
            });

            try
            {
                if (!args.LegacyPowerOrder)
                {
                    await session.SetPowerAsync(false, stop.Token);
                    await Task.Delay(args.PowerDelayMs, stop.Token);
                }
                if (args.LegacyPowerOrder)
                {
                    // Exact legacy example order: ON, brightness, frames (not brightness, ON).
                    await session.SetPowerAsync(true, stop.Token);
                    await Task.Delay(args.PowerDelayMs, stop.Token);
                }
                await session.SetBrightnessAsync(args.Brightness, stop.Token);
                // Key events enter the same byte stream while row ACKs are being processed.
                var simulatedPresses = simulator is null ? Task.CompletedTask : Task.Run(async () =>
                {
                    for (var key = 1; key <= 3; key++)
                    {
                        await Task.Delay(25, stop.Token);
                        simulator.PressKey(key);
                    }
                });
                try
                {
                    for (var screen = args.UsbScreen ?? 1; screen <= (args.UsbScreen ?? 3); screen++)
                    {
                        await session.ShowImageAsync(screen, ImageFor(args, screen), token: stop.Token);
                    }
                }
                finally { await simulatedPresses; }
                if (!args.LegacyPowerOrder)
                {
                    await session.SetPowerAsync(true, stop.Token);
                    await Task.Delay(args.PowerDelayMs, stop.Token);
                }
                if (args.ShowAfterPower)
                    for (var screen = args.UsbScreen ?? 1; screen <= (args.UsbScreen ?? 3); screen++)
                        await session.ShowBufferedImageAsync(screen, stop.Token);
                if (args.ListenSeconds > 0)
                {
                    Console.WriteLine($"OLED ON — press each physical key now; listening for {args.ListenSeconds} seconds." +
                        (args.RefreshMs > 0 ? $" Repeating show every {args.RefreshMs}ms instead of ping." : "") +
                        (args.ReloadMs > 0 ? $" Re-uploading frames at target interval {args.ReloadMs}ms instead of ping." : ""));
                    if (args.RefreshMs > 0 || args.ReloadMs > 0)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var duration = TimeSpan.FromSeconds(args.ListenSeconds);
                        var interval = TimeSpan.FromMilliseconds(Math.Max(args.RefreshMs, args.ReloadMs));
                        var cycles = 0;
                        while (clock.Elapsed < duration)
                        {
                            var started = clock.Elapsed;
                            for (var screen = args.UsbScreen ?? 1; screen <= (args.UsbScreen ?? 3); screen++)
                                if (args.ReloadMs > 0)
                                    await session.ShowImageAsync(screen, ImageFor(args, screen), token: stop.Token);
                                else await session.ShowBufferedImageAsync(screen, stop.Token);
                            cycles++;
                            // No catch-up burst: a slow transfer extends its cycle rather than
                            // accumulating an unbounded backlog of missed timer ticks.
                            var remaining = interval - (clock.Elapsed - started);
                            if (remaining > duration - clock.Elapsed) remaining = duration - clock.Elapsed;
                            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, stop.Token);
                        }
                        Console.WriteLine($"{(args.ReloadMs > 0 ? "RELOAD" : "SHOW")} cycles acknowledged: {cycles}; elapsed={clock.Elapsed.TotalSeconds:F3}s.");
                    }
                    else await Task.Delay(TimeSpan.FromSeconds(args.ListenSeconds), stop.Token);
                    Console.WriteLine($"Listening complete. Device state: {session.State}.");
                    if (session.State != SessionState.Ready) throw session.LastError ?? new IOException("Device disconnected during listening.");
                }
                if (args.ReadId) Console.WriteLine($"Device ID: {await session.ReadIdAsync(stop.Token):X4}");
                if (simulator is not null) await allKeys.Task.WaitAsync(TimeSpan.FromSeconds(2), stop.Token);

                if (args.Fault != SimulatedFault.None)
                {
                    simulator!.InjectNextFault(args.Fault);
                    try { await session.PingAsync(stop.Token); }
                    catch (Exception ex) when (session.State == SessionState.Faulted)
                    {
                        Console.WriteLine($"INJECTED FAULT DETECTED: {session.LastError?.Message ?? ex.Message}");
                        return 2;
                    }
                    throw new InvalidOperationException("Injected fault was not detected.");
                }

                if (args.IsUsb && !args.Smoke && Console.IsInputRedirected)
                {
                    Console.WriteLine(args.ListenSeconds > 0
                        ? "USB listening window finished; input redirected, exiting. Inspect device/trace."
                        : "USB screen uploaded; input redirected, no interactive key wait. Inspect device/trace.");
                    return 0;
                }
                if (args.Smoke || Console.IsInputRedirected)
                {
                    Console.WriteLine(simulator is null
                        ? $"SMOKE OK: {(args.UsbScreen is null ? "three" : "one")} image transfer(s) acknowledged. Inspect physical screens and keys separately."
                        : "SMOKE OK: three frames acknowledged; keys 1, 2, 3 received through fragmented byte stream.");
                    return 0;
                }

                Console.WriteLine("1/2/3 = simulated press; P = ping; I = ID; O/F = on/off; Q = quit.");
                while (!stop.IsCancellationRequested && session.State == SessionState.Ready)
                {
                    if (!Console.KeyAvailable) { await Task.Delay(50, stop.Token); continue; }
                    switch (Console.ReadKey(true).Key)
                    {
                        case ConsoleKey.D1: simulator?.PressKey(1); break;
                        case ConsoleKey.D2: simulator?.PressKey(2); break;
                        case ConsoleKey.D3: simulator?.PressKey(3); break;
                        case ConsoleKey.P: await session.PingAsync(stop.Token); break;
                        case ConsoleKey.I: Console.WriteLine($"ID: {await session.ReadIdAsync(stop.Token):X4}"); break;
                        case ConsoleKey.O: await session.SetPowerAsync(true, stop.Token); break;
                        case ConsoleKey.F: await session.SetPowerAsync(false, stop.Token); break;
                        case ConsoleKey.Q: return 0;
                    }
                }
                return session.State == SessionState.Faulted ? 1 : 0;
            }
            finally
            {
                await session.DisposeAsync();
                await keyReader;
            }
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static byte[] ImageFor(Arguments args, int screen) => args.SolidColor is { } color ? color switch
        {
            "black" => TestImages.Solid(0, 0, 0),
            "white" => TestImages.Solid(255, 255, 255),
            "red" => TestImages.Solid(255, 0, 0),
            "green" => TestImages.Solid(0, 255, 0),
            "blue" => TestImages.Solid(0, 0, 255),
            _ => throw new ArgumentException($"Unknown solid color: {color}.")
        } : args.SolidWhite ? TestImages.Solid(255, 255, 255) :
        args.RgbTest ? screen switch
        {
            1 => TestImages.Solid(255, 0, 0),
            2 => TestImages.Solid(0, 255, 0),
            _ => TestImages.Solid(0, 0, 255)
        } : args.SolidRed ? TestImages.Solid(255, 0, 0) : TestImages.Orientation(screen);

    private sealed class Arguments
    {
        public string? Port { get; private set; }
        public string? SolidColor;
        public bool Help, ListPorts, ListUsb, UsbPing, UsbAll, Dtr, Rts, TwoStopBits, Smoke, ReadId, IdOnly, NoKeepAlive, LegacyPowerOrder, SolidRed, SolidWhite, RgbTest, ShowAfterPower;
        public int? UsbScreen;
        public Guid? UsbGuid;
        public bool IsUsb => UsbPing || UsbAll || UsbScreen.HasValue;
        public bool PingOnly => UsbPing || IdOnly;
        public int TimeoutMs = 4000, SyncGapMs = 2, SyncTimeoutMs = 5000, Chunk = 1, LatencyMs = 2, ListenSeconds, Brightness = 20, RefreshMs, ReloadMs, PowerDelayMs;
        public SimulatedFault Fault;
        public string TraceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptimusMini", "Logs");

        public static Arguments Parse(string[] args)
        {
            var result = new Arguments();
            var explicitSimulator = false;
            for (var i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}.");
                switch (args[i])
                {
                    case "--help" or "-h": result.Help = true; break;
                    case "--simulate": explicitSimulator = true; break;
                    case "--port": result.Port = Value(); break;
                    case "--list-ports": result.ListPorts = true; break;
                    case "--list-usb": result.ListUsb = true; break;
                    case "--usb-ping": result.UsbPing = true; break;
                    case "--usb-screen": result.UsbScreen = int.Parse(Value()); break;
                    case "--usb-all": result.UsbAll = true; break;
                    case "--usb-guid": result.UsbGuid = Guid.Parse(Value()); break;
                    case "--dtr": result.Dtr = true; break;
                    case "--rts": result.Rts = true; break;
                    case "--two-stop-bits": result.TwoStopBits = true; break;
                    case "--smoke": result.Smoke = true; break;
                    case "--id": result.ReadId = true; break;
                    case "--id-only": result.IdOnly = true; break;
                    case "--no-keep-alive": result.NoKeepAlive = true; break;
                    case "--timeout-ms": result.TimeoutMs = int.Parse(Value()); break;
                    case "--sync-gap-ms": result.SyncGapMs = int.Parse(Value()); break;
                    case "--sync-timeout-ms": result.SyncTimeoutMs = int.Parse(Value()); break;
                    case "--chunk": result.Chunk = int.Parse(Value()); break;
                    case "--latency-ms": result.LatencyMs = int.Parse(Value()); break;
                    case "--listen-seconds": result.ListenSeconds = int.Parse(Value()); break;
                    case "--brightness": result.Brightness = int.Parse(Value()); break;
                    case "--legacy-power-order": result.LegacyPowerOrder = true; break;
                    case "--solid-red": result.SolidRed = true; break;
                    case "--solid-white": result.SolidWhite = true; break;
                    case "--solid-color": result.SolidColor = Value().ToLowerInvariant(); break;
                    case "--rgb-test": result.RgbTest = true; break;
                    case "--show-after-power": result.ShowAfterPower = true; break;
                    case "--refresh-ms": result.RefreshMs = int.Parse(Value()); break;
                    case "--reload-ms": result.ReloadMs = int.Parse(Value()); break;
                    case "--power-delay-ms": result.PowerDelayMs = int.Parse(Value()); break;
                    case "--trace-dir": result.TraceDirectory = Value(); break;
                    case "--fault": result.Fault = Value() switch
                    {
                        "checksum" => SimulatedFault.BadChecksum,
                        "timeout" => SimulatedFault.MissingResponse,
                        "disconnect" => SimulatedFault.Disconnect,
                        "truncated" => SimulatedFault.TruncatedResponse,
                        var value => throw new ArgumentException($"Unknown fault: {value}.")
                    }; break;
                    default: throw new ArgumentException($"Unknown option: {args[i]}. Use --help.");
                }
            }
            if (result.Port is not null && (explicitSimulator || result.Fault != SimulatedFault.None || result.IsUsb))
                throw new ArgumentException("--port cannot be combined with --simulate, --fault or --usb-* modes.");
            if (result.IsUsb && (explicitSimulator || result.Fault != SimulatedFault.None || result.TwoStopBits))
                throw new ArgumentException("WinUSB mode cannot be combined with simulator, injected faults or two stop bits.");
            if (result.UsbPing && (result.UsbScreen.HasValue || result.UsbAll) || result.UsbAll && result.UsbScreen.HasValue)
                throw new ArgumentException("Choose only one of --usb-ping, --usb-screen or --usb-all.");
            if ((result.SolidRed ? 1 : 0) + (result.SolidWhite ? 1 : 0) + (result.RgbTest ? 1 : 0) + (result.SolidColor is null ? 0 : 1) > 1)
                throw new ArgumentException("Choose one image: --solid-red, --solid-white, --solid-color or --rgb-test.");
            if (result.SolidColor is not (null or "black" or "white" or "red" or "green" or "blue"))
                throw new ArgumentException("Solid color must be black, white, red, green or blue.");
            if (result.RgbTest && result.UsbScreen.HasValue) throw new ArgumentException("--rgb-test requires three screens.");
            if (result.UsbScreen.HasValue) ProtocolCodec.ValidateScreen(result.UsbScreen.Value);
            if (result.Brightness is not (20 or 40 or 60)) throw new ArgumentException("Brightness must be 20, 40 or 60.");
            if (result.RefreshMs != 0 && (result.RefreshMs is < 250 or > 10000 || result.ListenSeconds == 0 || result.PingOnly))
                throw new ArgumentException("--refresh-ms requires --listen-seconds and 250..10000ms; not available with --usb-ping.");
            if (result.ReloadMs != 0 && (result.ReloadMs is < 500 or > 10000 || result.ListenSeconds == 0 || result.PingOnly || result.RefreshMs != 0))
                throw new ArgumentException("--reload-ms requires --listen-seconds and 500..10000ms; cannot combine with ping/refresh.");
            if (result.PowerDelayMs is < 0 or > 3000) throw new ArgumentException("Power delay must be 0..3000ms.");
            if (result.SyncGapMs is < 1 or > 1000 || result.SyncTimeoutMs is < 100 or > 120000)
                throw new ArgumentException("Require sync gap 1..1000ms and sync timeout 100..120000ms.");
            if (result.PingOnly && (result.ListenSeconds != 0 || result.LegacyPowerOrder || result.ShowAfterPower ||
                result.SolidWhite || result.SolidRed || result.SolidColor is not null || result.RgbTest || result.PowerDelayMs != 0 || result.Fault != SimulatedFault.None))
                throw new ArgumentException("Ping/ID-only mode cannot be combined with display experiments or injected faults.");
            if (result.TimeoutMs < 20 || result.Chunk < 1 || result.LatencyMs < 0 || result.ListenSeconds is < 0 or > 300)
                throw new ArgumentException("Require timeout >=20ms, chunk >=1, latency >=0ms, listen 0..300s.");
            return result;
        }
    }
}
