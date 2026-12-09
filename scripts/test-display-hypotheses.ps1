# Interactive, one-variable-at-a-time experiments. No driver rebinding is performed.
[CmdletBinding()]
param(
    [switch]$Simulate,
    [switch]$Automatic,
    [ValidateRange(1, 120)][int]$ObserveSeconds = 15,
    [ValidateSet('all', 'baseline', 'legacy', 'delay', 'dtr', 'rts', 'both', 'show', 'reload', 'id', 'colors', 'brightness')]
    [string]$Case = 'all',
    [switch]$ColdStart,
    [ValidateRange(1, 1000)][int]$SyncGapMs = 2,
    [ValidateRange(100, 120000)][int]$SyncTimeoutMs = 5000,
    [string]$UsbGuid,
    [string]$DotnetPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path -LiteralPath $root)) { throw 'Project directory missing.' }
if (-not $DotnetPath) {
    $installed = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($installed) { $DotnetPath = $installed.Source }
    else { $DotnetPath = Join-Path $env:TEMP 'opencode\dotnet\dotnet.exe' }
}
if (-not (Test-Path -LiteralPath $DotnetPath)) { throw 'Provide .NET 10 SDK via -DotnetPath.' }
if ($ColdStart -and $Automatic) { throw 'Cold start needs manual unplug/replug; cannot use -Automatic.' }
if ($UsbGuid) { $null = [Guid]::Parse($UsbGuid) }
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$project = Join-Path $root 'src\OptimusMini.Diagnostic\OptimusMini.Diagnostic.csproj'
& $DotnetPath build $project --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$dll = Join-Path $root 'src\OptimusMini.Diagnostic\bin\Debug\net10.0\OptimusMini.Diagnostic.dll'

if (-not $Simulate) {
    $discovery = @('--list-usb')
    if ($UsbGuid) { $discovery += @('--usb-guid', $UsbGuid) }
    & $DotnetPath $dll @discovery
    if ($LASTEXITCODE -ne 0) { throw 'WinUSB keyboard is not available. Connect it and close other device applications.' }
}

$directory = Join-Path $root ('artifacts\display-experiments\' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$null = New-Item -ItemType Directory -Path $directory -Force
$scenarios = @(
    @{ Id = 'baseline'; Description = 'White FF FF, 60%, OFF -> upload/show -> ON -> show; DTR/RTS off; ping 1s'; Args = @(); CompareTo = $null },
    @{ Id = 'legacy'; Description = 'Change only power order: ON -> brightness -> upload/show (legacy example)'; Args = @('--legacy-power-order'); CompareTo = 'baseline' },
    @{ Id = 'delay'; Description = 'Change only pauses: 1000ms after OFF and ON'; Args = @('--power-delay-ms', '1000'); CompareTo = 'baseline' },
    @{ Id = 'dtr'; Description = 'Change only DTR: on, RTS off'; Args = @('--dtr'); CompareTo = 'baseline' },
    @{ Id = 'rts'; Description = 'Change only RTS: on, DTR off'; Args = @('--rts'); CompareTo = 'baseline' },
    @{ Id = 'both'; Description = 'DTR+RTS on; compare against DTR-only / RTS-only'; Args = @('--dtr', '--rts'); CompareTo = 'dtr/rts' },
    @{ Id = 'show'; Description = 'Replace ping with show every 500ms; DTR/RTS off'; Args = @('--refresh-ms', '500'); CompareTo = 'baseline' },
    @{ Id = 'reload'; Description = 'Replace ping with complete white frame upload, target cycle 1500ms'; Args = @('--reload-ms', '1500'); CompareTo = 'baseline' },
    @{ Id = 'id'; Description = 'Read controller ID, then ten ping; no image or power commands'; Args = @(); CompareTo = $null }
)
if ($Case -eq 'colors') {
    $scenarios = @(foreach ($color in @('white', 'black', 'red', 'green', 'blue', 'white')) {
        @{ Id = "color-$color"; Color = $color; Description = "All screens $color; ON -> brightness -> upload/show; ping 1s"; Args = @('--legacy-power-order'); CompareTo = 'color-white' }
    })
    $scenarios[-1].Id = 'color-white-repeat'
    $scenarios[0].CompareTo = $null
} elseif ($Case -eq 'brightness') {
    $scenarios = @(foreach ($brightness in @(20, 40, 60, 20)) {
        @{ Id = "brightness-$brightness"; Brightness = $brightness; Color = 'green';
            Description = "All screens green; documented brightness $brightness; legacy order; ping 1s";
            Args = @('--legacy-power-order'); CompareTo = 'brightness-20' }
    })
    $scenarios[-1].Id = 'brightness-20-repeat'
    $scenarios[0].CompareTo = $null
} elseif ($Case -ne 'all') { $scenarios = @($scenarios | Where-Object Id -eq $Case) }
$results = [System.Collections.Generic.List[object]]::new()
$reportPath = Join-Path $directory 'results.json'

function Get-TraceEvidence([string]$traceDirectory) {
    $traceFiles = @(Get-ChildItem -LiteralPath $traceDirectory -Filter 'session-*.log')
    if ($traceFiles.Count -ne 1) { throw 'Expected one protocol trace per case.' }
    $commands = [System.Collections.Generic.List[object]]::new()
    $keys = [System.Collections.Generic.List[int]]::new()
    $acks = 0
    $errors = 0
    foreach ($line in Get-Content -LiteralPath $traceFiles[0].FullName) {
        if ($line -match '^\s*([0-9.]+)ms TX\s+([0-9A-F]{394})$') {
            $commands.Add([pscustomobject]@{
                TimeMs = [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
                Code = [Convert]::ToInt32($Matches[2].Substring(0, 2), 16)
                Packet = $Matches[2]
            })
        }
        elseif ($line -match 'ms ACK\s+') { $acks++ }
        elseif ($line -match 'ms KEY\s+([123])$') { $keys.Add([int]$Matches[1]) }
        elseif ($line -match 'ms ERROR\s+') { $errors++ }
    }
    return [pscustomobject]@{
        TracePath = $traceFiles[0].FullName; Commands = $commands.ToArray()
        RowCommands = @($commands | Where-Object Code -eq 1).Count
        ShowCommands = @($commands | Where-Object Code -eq 4).Count
        PowerCommands = @($commands | Where-Object { $_.Code -in 2, 3 }).Count
        Acknowledgements = $acks; Key1 = @($keys | Where-Object { $_ -eq 1 }).Count
        Key2 = @($keys | Where-Object { $_ -eq 2 }).Count; Key3 = @($keys | Where-Object { $_ -eq 3 }).Count
        Errors = $errors
    }
}

function Assert-SimulatorCase($scenario, $evidence) {
    if ($evidence.Errors -ne 0) { throw 'Protocol errors in simulator trace.' }
    if ($scenario.Id -eq 'id') {
        if ($evidence.RowCommands -ne 0 -or $evidence.PowerCommands -ne 0 -or $evidence.ShowCommands -ne 0) {
            throw 'ID-only case unexpectedly touched displays.'
        }
        # One ID request verifies connection alignment, another belongs to this case.
        if (@($evidence.Commands | Where-Object Code -eq 8).Count -ne 2) { throw 'Connection/case ID request missing.' }
        return
    }
    if ($evidence.RowCommands -lt 288) { throw 'Incomplete upload of three frames.' }
    if ($scenario.Id -eq 'reload' -and $evidence.RowCommands -le 288) { throw 'Reload case did not re-upload.' }
    if ($scenario.Id -ne 'reload' -and $evidence.RowCommands -ne 288) { throw 'Unexpected frame reload.' }
    if ($scenario.Id -eq 'show' -and $evidence.ShowCommands -le 6) { throw 'Show repetition missing.' }
    $pixel = switch ($scenario.Color) {
        'black' { '0000' }; 'red' { '001F' }; 'green' { '07E0' }; 'blue' { 'F800' }; default { 'FFFF' }
    }
    foreach ($row in @($evidence.Commands | Where-Object Code -eq 1)) {
        if ($row.Packet.Substring(8, 384) -ne ($pixel * 96)) { throw "Unexpected solid-color wire payload; expected $pixel pixels." }
    }
    $firstOn = @($evidence.Commands | Where-Object Code -eq 2)[0]
    $firstRow = @($evidence.Commands | Where-Object Code -eq 1)[0]
    $brightness = @($evidence.Commands | Where-Object Code -eq 9)[0]
    $expectedBrightness = if ($scenario.Brightness) { $scenario.Brightness } else { 60 }
    if ([Convert]::ToInt32($brightness.Packet.Substring(2, 2), 16) -ne $expectedBrightness) {
        throw "Unexpected brightness command; expected $expectedBrightness."
    }
    if ($scenario.Args -contains '--legacy-power-order') {
        if ($firstOn.TimeMs -ge $brightness.TimeMs -or $brightness.TimeMs -ge $firstRow.TimeMs) {
            throw 'Legacy ON -> brightness -> upload order not reproduced.'
        }
    } elseif ($firstOn.TimeMs -le $firstRow.TimeMs) { throw 'Expected frames to be uploaded before ON.' }
    if ($scenario.Id -eq 'delay') {
        $firstOff = @($evidence.Commands | Where-Object Code -eq 3)[0]
        $showAfterOn = @($evidence.Commands | Where-Object { $_.Code -eq 4 -and $_.TimeMs -gt $firstOn.TimeMs })[0]
        if ($firstRow.TimeMs - $firstOff.TimeMs -lt 900 -or $showAfterOn.TimeMs - $firstOn.TimeMs -lt 900) {
            throw 'Requested power pauses were not observed in trace.'
        }
    }
}

"Reports: $directory"
foreach ($scenario in $scenarios) {
    "`n=== $($scenario.Id): $($scenario.Description) ==="
    if (-not $Automatic) {
        $instruction = if ($ColdStart) {
            'Unplug the keyboard for 20 seconds, replug, then press ENTER. Each case is a fresh power-up.'
        } else { 'Get ready to watch the three screens. Press ENTER to start (q to stop).' }
        if ((Read-Host $instruction) -eq 'q') { break }
    }
    $traceDirectory = Join-Path $directory $scenario.Id
    $null = New-Item -ItemType Directory -Path $traceDirectory
    $arguments = @(if ($scenario.Id -eq 'id') {
        if ($Simulate) { @('--simulate', '--id-only', '--latency-ms', '0') }
        else { @('--usb-ping', '--id') }
    } else {
        $mode = @(if ($Simulate) { @('--simulate', '--latency-ms', '0') } else { @('--usb-all') })
        $imageArgs = @(if ($scenario.Color) { '--solid-color'; $scenario.Color } else { '--solid-white' })
        $brightnessValue = if ($scenario.Brightness) { $scenario.Brightness } else { 60 }
        $mode + $imageArgs + @('--brightness', "$brightnessValue", '--show-after-power', '--smoke', '--listen-seconds', "$ObserveSeconds") + $scenario.Args
    })
    $arguments += @('--trace-dir', $traceDirectory)
    $arguments += @('--sync-gap-ms', "$SyncGapMs", '--sync-timeout-ms', "$SyncTimeoutMs")
    if ($UsbGuid -and -not $Simulate) { $arguments += @('--usb-guid', $UsbGuid) }
    $started = [DateTime]::UtcNow
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $consolePath = Join-Path $traceDirectory 'console.txt'
    # Native output is echoed and saved, including errors; result is the native exit code.
    & $DotnetPath $dll @arguments 2>&1 | Tee-Object -FilePath $consolePath
    $code = $LASTEXITCODE
    $clock.Stop()
    $evidence = $null
    $evidenceError = $null
    try { $evidence = Get-TraceEvidence $traceDirectory }
    catch {
        $evidenceError = $_.Exception.Message
        if ($code -eq 0) { $code = 1 }
    }
    $verification = if ($evidenceError) {
        "Trace unavailable: $evidenceError. See console.txt for the original error."
    } elseif ($Simulate -and $code -eq 0) {
        try { Assert-SimulatorCase $scenario $evidence; 'simulator trace verified' }
        catch { $code = 1; "FAILED: $($_.Exception.Message)" }
    } else { 'hardware observation required; ACK is not optical feedback' }
    # Keep compact evidence in JSON; raw command packets are retained in the trace.
    $evidence = $evidence | Select-Object -Property * -ExcludeProperty Commands
    $observation = if ($Simulate) { 'simulator-only; no physical observation' }
        elseif ($Automatic) { 'not recorded; automatic run' }
        elseif ($scenario.Id -eq 'id') { 'not applicable' }
        else { Read-Host 'Screen result: black / lit / flicker; which keys? Describe colours and any KEY events' }
    $results.Add([pscustomobject]@{
        Case = $scenario.Id; CompareTo = $scenario.CompareTo; Description = $scenario.Description
        Color = if ($scenario.Color) { $scenario.Color } elseif ($scenario.Id -ne 'id') { 'white' } else { $null }
        Brightness = if ($scenario.Id -eq 'id') { $null } elseif ($scenario.Brightness) { $scenario.Brightness } else { 60 }
        Arguments = $arguments; StartedUtc = $started.ToString('O'); DurationSeconds = $clock.Elapsed.TotalSeconds
        ExitCode = $code; Observation = $observation; ColdStartRequested = [bool]$ColdStart
        Evidence = $evidence; Verification = $verification
        Simulator = [bool]$Simulate; ConsolePath = $consolePath; TraceDirectory = $traceDirectory
    })
    [pscustomobject]@{
        SchemaVersion = 1; HostOs = [Environment]::OSVersion.ToString(); Cases = $results.ToArray()
        Note = 'Exit code 0 means commands acknowledged, not proof that OLED is lit. Cold start is operator-reported, not measured.'
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding utf8
    if ($code -ne 0) {
        "Case failed (exit $code). Report saved; subsequent hardware cases stopped to avoid comparing a faulty session."
        break
    }
}
"Results: $reportPath"
if ($results.Count -eq 0) { exit 130 }
if (@($results | Where-Object ExitCode -ne 0).Count -gt 0) { exit 1 }
exit 0
