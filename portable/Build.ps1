param([string]$OutputPath = (Join-Path $PSScriptRoot 'WirelessDeviceBatteryMonitor-Bloody-Hellyberry.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (!(Test-Path $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
}
$executable = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (!(Test-Path $compiler)) { throw 'The .NET Framework C# compiler is required.' }
$wpf = Join-Path (Split-Path -Parent $compiler) 'WPF'
$automationReferences = @('WindowsBase', 'UIAutomationClient', 'UIAutomationTypes' | ForEach-Object {
    '/reference:' + (Join-Path $wpf ($_ + '.dll'))
})

& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$executable" `
    "/win32manifest:$PSScriptRoot\Monitor.manifest" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll @automationReferences `
    (Join-Path $PSScriptRoot 'DeviceBattery.cs') (Join-Path $PSScriptRoot 'Tray.cs') `
    (Join-Path $PSScriptRoot 'BatteryPopup.cs') (Join-Path $PSScriptRoot 'TaskbarStrip.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
