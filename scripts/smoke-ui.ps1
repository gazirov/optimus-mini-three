# Run with Windows PowerShell 5.1 (UIAutomationClient from .NET Framework).
param([Parameter(Mandatory = $true)][string]$DotnetPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'src\OptimusMini.App\bin\Debug\net10.0-windows\OptimusMini.App.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Build the Debug solution first.' }
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$process = Start-Process -FilePath $exe -PassThru

function Find-Control($window, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Invoke-Control($control) {
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Wait-Until([scriptblock]$condition, [int]$seconds = 20) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        if (& $condition) { return }
        if ($process.HasExited) { throw "Application exited: $($process.ExitCode)" }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'UI smoke check timed out.'
}

try {
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne [IntPtr]::Zero }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    Wait-Until { $null -ne (Find-Control $window 'TransportMode') }
    $mode = Find-Control $window 'TransportMode'
    $selector = $mode.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $selector.Expand()
    $simulatorItem = $mode.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'Simulator')))
    if ($null -eq $simulatorItem) { throw 'Simulator option not found.' }
    $simulatorItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $selector.Collapse()
    Invoke-Control (Find-Control $window 'ConnectButton')
    Wait-Until { (Find-Control $window 'UploadButton').Current.IsEnabled }
    if ((Find-Control $window 'SessionStatus').Current.Name -ne 'Ready') { throw 'Expected Ready state.' }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SimulatedPress')
    $buttons = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($buttons.Count -ne 3) { throw 'Expected three simulated keys.' }
    foreach ($button in $buttons) { Invoke-Control $button }
    Wait-Until {
        $countCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'PressCount')
        $counts = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $countCondition)
        $matches = @($counts | Where-Object { $_.Current.Name -match ': 1$' })
        $matches.Count -eq 3
    }
    Invoke-Control (Find-Control $window 'DisconnectButton')
    Wait-Until { (Find-Control $window 'ConnectButton').Current.IsEnabled }
    if ((Find-Control $window 'SessionStatus').Current.Name -ne 'Disconnected') { throw 'Expected Disconnected state.' }
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(10000)) { throw 'Application failed to close.' }
    if ($process.ExitCode -ne 0) { throw "Application exit code: $($process.ExitCode)" }
    'UI SMOKE OK: connect, upload, three key presses, disconnect, close.'
}
catch { throw "UI smoke failed: $($_.Exception.Message) at $($_.ScriptStackTrace)" }
finally {
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (-not $process.WaitForExit(5000)) { $process.Kill() }
    }
    $process.Dispose()
}
