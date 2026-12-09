using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OptimusMini.Device;

namespace OptimusMini.App;

public sealed class MainViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private DeviceSession? _session;
    private SimulatedTransport? _simulator;
    private TraceLog? _trace;
    private Task? _keyReader;
    private Task _activeOperation = Task.CompletedTask;
    private CancellationTokenSource? _operationCancellation;
    private bool _busy, _shuttingDown;
    private string _error = "", _tracePath = "Трасса появится после подключения.";
    private bool _dtr, _rts, _twoStopBits;
    private string _transportMode = "Simulator", _usbGuidText = "";
    private string _portName = "";
    private int _brightness = 20;

    public ObservableCollection<string> Ports { get; } = [];
    public ObservableCollection<string> Logs { get; } = [];
    public ObservableCollection<ScreenViewModel> Screens { get; } = [];
    public int[] BrightnessValues { get; } = [20, 40, 60];
    public string[] TransportModes { get; } = ["Simulator", "COM", "WinUSB (HX)"];
    public string TransportMode { get => _transportMode; set => Set(ref _transportMode, value); }
    public string UsbGuidText { get => _usbGuidText; set => Set(ref _usbGuidText, value); }
    public bool Dtr { get => _dtr; set => Set(ref _dtr, value); }
    public bool Rts { get => _rts; set => Set(ref _rts, value); }
    public bool TwoStopBits { get => _twoStopBits; set => Set(ref _twoStopBits, value); }
    public string PortName { get => _portName; set => Set(ref _portName, value); }
    public int Brightness { get => _brightness; set => Set(ref _brightness, value); }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public string TracePath { get => _tracePath; private set => Set(ref _tracePath, value); }
    public bool CanConfigure => !_busy && _session is null && !_shuttingDown;
    public string Status => $"{(_session?.State.ToString() ?? "Disconnected")}{(_busy ? " · операция выполняется…" : "")}";
    private bool CanSend => !_busy && !_shuttingDown && _session?.State == SessionState.Ready;
    private bool CanSimulatePress => !_shuttingDown && _simulator is not null && _session?.State == SessionState.Ready;

    public RelayCommand RefreshPortsCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand UploadCommand { get; }
    public RelayCommand PingCommand { get; }
    public RelayCommand ReadIdCommand { get; }
    public RelayCommand PowerOnCommand { get; }
    public RelayCommand PowerOffCommand { get; }
    public RelayCommand BrightnessCommand { get; }
    public RelayCommand BadChecksumCommand { get; }
    public RelayCommand TimeoutCommand { get; }
    public RelayCommand DropCommand { get; }
    public RelayCommand SaveCommand { get; }

    public MainViewModel()
    {
        RefreshPortsCommand = new RelayCommand(RefreshPorts, () => CanConfigure);
        ConnectCommand = Operation(ConnectAsync, () => CanConfigure);
        DisconnectCommand = Operation(_ => DisconnectAsync(), () => !_busy && _session is not null);
        CancelCommand = new RelayCommand(() => _operationCancellation?.Cancel(), () => _busy);
        UploadCommand = Operation(UploadAsync);
        PingCommand = Operation(token => _session!.PingAsync(token));
        ReadIdCommand = Operation(async token => AddLog($"Device ID: {await _session!.ReadIdAsync(token):X4}"));
        PowerOnCommand = Operation(token => _session!.SetPowerAsync(true, token));
        PowerOffCommand = Operation(token => _session!.SetPowerAsync(false, token));
        BrightnessCommand = Operation(token => _session!.SetBrightnessAsync(Brightness, token));
        BadChecksumCommand = FaultCommand(SimulatedFault.BadChecksum);
        TimeoutCommand = FaultCommand(SimulatedFault.MissingResponse);
        DropCommand = FaultCommand(SimulatedFault.Disconnect);
        SaveCommand = new RelayCommand(Save, () => !_busy && !_shuttingDown);
        for (var i = 1; i <= 3; i++)
            Screens.Add(new ScreenViewModel(i, PressKey, () => CanSimulatePress, ReportError));
        Load();
        RefreshPorts();
        AddLog("Готово. Выберите Simulator, COM или WinUSB (HX) и нажмите «Подключить».");
    }

    private RelayCommand Operation(Func<CancellationToken, Task> operation, Func<bool>? enabled = null) =>
        new(() => _activeOperation = RunAsync(operation), enabled ?? (() => CanSend));

    private RelayCommand FaultCommand(SimulatedFault fault) => Operation(async token =>
    {
        // Heartbeat is serialized with the ping; either may encounter the injected failure.
        _simulator!.InjectNextFault(fault);
        await _session!.PingAsync(token);
    }, () => CanSend && _simulator is not null);

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (_busy || _shuttingDown) return;
        _busy = true;
        Error = "";
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        RefreshState();
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException)
        {
            Error = _session?.LastError?.Message ?? "Операция отменена. После прерывания обмена переподключите устройство.";
            AddLog(Error);
        }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            _operationCancellation = null;
            _busy = false;
            RefreshState();
        }
    }

    private async Task ConnectAsync(CancellationToken token)
    {
        if (TransportMode == "COM" && string.IsNullOrWhiteSpace(PortName)) throw new InvalidOperationException("Выберите COM-порт.");
        if (!TransportModes.Contains(TransportMode)) throw new InvalidOperationException("Выберите транспорт.");
        Guid? guid = TransportMode != "WinUSB (HX)" || string.IsNullOrWhiteSpace(UsbGuidText)
            ? null : Guid.Parse(UsbGuidText);
        _simulator = TransportMode == "Simulator" ? new SimulatedTransport() : null;
        IDeviceTransport transport = TransportMode switch
        {
            "Simulator" => _simulator!,
            "COM" => new SerialTransport(new SerialSettings(PortName, Dtr, Rts, TwoStopBits ? StopBits.Two : StopBits.One)),
            "WinUSB (HX)" when !TwoStopBits => new WinUsbHxTransport(guid, Dtr, Rts),
            "WinUSB (HX)" => throw new InvalidOperationException("WinUSB (HX) поддерживает только 8N1."),
            _ => throw new InvalidOperationException("Неизвестный транспорт.")
        };
        try { _trace = new TraceLog(Path.Combine(LabSettings.DirectoryPath, "Logs")); }
        catch { await transport.DisposeAsync(); throw; }
        TracePath = $"Трасса: {_trace.FilePath}";
        _session = new DeviceSession(transport);
        _session.Trace += _trace.Write;
        _session.Trace += OnTrace;
        await _session.ConnectAsync(token);
        var session = _session;
        _keyReader = Task.Run(async () =>
        {
            await foreach (var key in session.ReadKeyPressesAsync())
                await _dispatcher.InvokeAsync(() => Screens[key - 1].PressCount++);
        });
        await UploadAsync(token);
    }

    private async Task UploadAsync(CancellationToken token)
    {
        var frames = Screens.Select(screen => screen.Snapshot()).ToArray();
        await _session!.SetPowerAsync(false, token);
        await _session.SetBrightnessAsync(Brightness, token);
        for (var screen = 1; screen <= 3; screen++)
            await _session.ShowImageAsync(screen, frames[screen - 1], token: token);
        await _session.SetPowerAsync(true, token);
        AddLog("Все три изображения подтверждены. OLED включены. Превью показывает исходный RGB24, а не чтение с устройства.");
    }

    private void PressKey(int key)
    {
        try { _simulator?.PressKey(key); }
        catch (Exception ex) { ReportError(ex); }
    }

    private async Task DisconnectAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
            if (_keyReader is not null) await _keyReader;
            _session.Trace -= OnTrace;
            if (_trace is not null) _session.Trace -= _trace.Write;
        }
        _session = null;
        _simulator = null;
        _keyReader = null;
        _trace?.Dispose();
        _trace = null;
        RefreshState();
    }

    private void OnTrace(TraceEntry entry)
    {
        if (entry.Kind is "RX" or "TX" or "ACK") return; // Full bytes go to file, not to the UI queue.
        _dispatcher.BeginInvoke(() =>
        {
            AddLog(entry.ToString());
            if (entry.Kind == "ERROR") Error = entry.Text;
            RefreshState();
        });
    }

    private void RefreshPorts()
    {
        try
        {
            Ports.Clear();
            foreach (var port in SerialTransport.GetPortNames()) Ports.Add(port);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Load()
    {
        try
        {
            var settings = LabSettings.Load();
            TransportMode = settings.TransportMode ?? (settings.UseSimulator ? "Simulator" : "COM");
            UsbGuidText = settings.UsbGuidText;
            PortName = settings.PortName;
            Dtr = settings.Dtr;
            Rts = settings.Rts;
            TwoStopBits = settings.TwoStopBits;
            Brightness = settings.Brightness;
            for (var i = 0; i < 3; i++) Screens[i].SetFrame(settings.Frames[i]);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Save()
    {
        try
        {
            new LabSettings
            {
                UseSimulator = TransportMode == "Simulator", TransportMode = TransportMode,
                UsbGuidText = UsbGuidText, PortName = PortName, Dtr = Dtr, Rts = Rts,
                TwoStopBits = TwoStopBits, Brightness = Brightness,
                Frames = Screens.Select(screen => screen.Snapshot()).ToArray()
            }.Save();
            AddLog($"Настройки сохранены: {LabSettings.FilePath}");
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void ReportError(Exception ex) { Error = ex.Message; AddLog($"ERROR: {ex.Message}"); }
    private void AddLog(string text)
    {
        Logs.Insert(0, text);
        while (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);
    }

    private void RefreshState()
    {
        Changed(nameof(CanConfigure));
        Changed(nameof(Status));
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task ShutdownAsync()
    {
        _shuttingDown = true;
        _operationCancellation?.Cancel();
        await _activeOperation;
        await DisconnectAsync();
    }
}
