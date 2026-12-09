# Verify the actual runner's argument construction without opening USB hardware.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot 'test-display-hypotheses.ps1'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$assignment = $ast.Find({ param($node)
    $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
    $node.Left.Extent.Text -eq '$arguments' -and $node.Operator -eq 'Equals'
}, $true)
if (-not $assignment) { throw 'Argument construction not found.' }
$buildArguments = [scriptblock]::Create($assignment.Extent.Text)
$ObserveSeconds = 20
foreach ($Simulate in @($false, $true)) {
    foreach ($scenario in @(
        @{ Id = 'baseline'; Args = @() },
        @{ Id = 'show'; Args = @('--refresh-ms', '500') },
        @{ Id = 'color-red'; Color = 'red'; Args = @('--legacy-power-order') },
        @{ Id = 'brightness-20'; Color = 'green'; Brightness = 20; Args = @('--legacy-power-order') },
        @{ Id = 'id'; Args = @() }
    )) {
        . $buildArguments
        if ($arguments -isnot [array]) { throw 'Arguments must remain an array.' }
        $expected = if ($scenario.Id -eq 'id') {
            if ($Simulate) { @('--simulate', '--id-only', '--latency-ms', '0') }
            else { @('--usb-ping', '--id') }
        } else {
            $expectedMode = @(if ($Simulate) { '--simulate'; '--latency-ms'; '0' } else { '--usb-all' })
            $expectedImage = @(if ($scenario.Color) { '--solid-color'; $scenario.Color } else { '--solid-white' })
            $expectedBrightness = if ($scenario.Brightness) { "$($scenario.Brightness)" } else { '60' }
            $expectedMode + $expectedImage + @('--brightness', $expectedBrightness, '--show-after-power', '--smoke', '--listen-seconds', '20') + $scenario.Args
        }
        if (($arguments -join '|') -ne ($expected -join '|')) { throw "Incorrect arguments: $arguments" }
        $arguments += @('--trace-dir', 'path with spaces')
        if ($arguments[-2] -ne '--trace-dir' -or $arguments[-1] -ne 'path with spaces') { throw 'Trace arguments corrupted.' }
    }
}
'PASS: hardware/simulator arguments for baseline, show, color, brightness and ID-only remain separate.'
