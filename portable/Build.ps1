param([string]$OutputPath = (Join-Path $PSScriptRoot 'WirelessDeviceBatteryMonitor-Bloody-Hellyberry.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (!(Test-Path $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
}
$executable = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (!(Test-Path $compiler)) { throw 'The .NET Framework C# compiler is required.' }

& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$executable" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    (Join-Path $PSScriptRoot 'DeviceBattery.cs') (Join-Path $PSScriptRoot 'Tray.cs') `
    (Join-Path $PSScriptRoot 'BatteryPopup.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
