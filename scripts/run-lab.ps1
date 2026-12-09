[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Position = 0)]
    [ValidateSet('app', 'diagnostic', 'test', 'build')]
    [string]$Mode = 'app',
    [string]$DotnetPath,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArguments
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $DotnetPath) {
    $installed = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($installed) { $DotnetPath = $installed.Source }
    else {
        # Local SDK used during initial development. Prefer a normally installed SDK.
        $localSdk = Join-Path $env:TEMP 'opencode\dotnet\dotnet.exe'
        if (Test-Path -LiteralPath $localSdk) { $DotnetPath = $localSdk }
    }
}
if (-not $DotnetPath -or -not (Test-Path -LiteralPath $DotnetPath)) {
    throw 'Install .NET 10 SDK or provide -DotnetPath C:\path\to\dotnet.exe.'
}

$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
switch ($Mode) {
    'app' { & $DotnetPath run --project (Join-Path $root 'src\OptimusMini.App') -- @ExtraArguments }
    'diagnostic' { & $DotnetPath run --project (Join-Path $root 'src\OptimusMini.Diagnostic') -- @ExtraArguments }
    'test' { & $DotnetPath test (Join-Path $root 'OptimusMini.slnx') @ExtraArguments }
    'build' { & $DotnetPath build (Join-Path $root 'OptimusMini.slnx') @ExtraArguments }
}
exit $LASTEXITCODE
