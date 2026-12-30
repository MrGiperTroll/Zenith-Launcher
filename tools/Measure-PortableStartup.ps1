# Run only in a disposable, network-disconnected Windows test session.
[CmdletBinding()] param(
    [Parameter(Mandatory)][string]$PortableExe,
    [ValidateRange(2,10)][int]$Runs = 3,
    [ValidateRange(1,60)][int]$SampleSeconds = 5
)
$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath $PortableExe
if ($exe.PSIsContainer -or $exe.Name -ne 'Zenith Launcher.exe') { throw 'Choose Zenith Launcher.exe from an extracted portable package.' }
function Assert-IdleOffline {
    if (Get-Process -Name 'Zenith Launcher','ZenithLauncher' -ErrorAction SilentlyContinue) { throw 'An existing Zenith session is open; nothing will be closed.' }
    if (@(Get-NetAdapter -IncludeHidden | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceType -ne 24 }).Count) {
        throw 'Use a disposable Windows VM with networking disconnected. This script will not change network settings.'
    }
}
Assert-IdleOffline
$root = Join-Path ([IO.Path]::GetTempPath()) ('Zenith-startup-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
Write-Verbose "Benchmark-owned temporary directory retained for inspection: $root" -Verbose
$results = @()
for ($i = 1; $i -le $Runs; $i++) {
    Assert-IdleOffline
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $exe.FullName
    $info.WorkingDirectory = $exe.DirectoryName
    $info.UseShellExecute = $false
    $info.EnvironmentVariables['ZENITH_APPDATA_DIR'] = $root
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $proc = [Diagnostics.Process]::Start($info)
    try {
        do {
            $proc.Refresh()
            if ($proc.HasExited) { throw 'Launcher exited before showing a main window.' }
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
            if ($timer.Elapsed.TotalSeconds -ge 90) { throw 'Main-window timeout.' }
            Start-Sleep -Milliseconds 25
        } while ($true)
        $windowMs = $timer.Elapsed.TotalMilliseconds
        $cpuStart = $proc.TotalProcessorTime.TotalMilliseconds
        $sampleStart = $timer.Elapsed.TotalMilliseconds
        Start-Sleep -Seconds $SampleSeconds
        $proc.Refresh()
        if ($proc.HasExited) { throw 'Launcher exited during sampling.' }
        $elapsed = $timer.Elapsed.TotalMilliseconds - $sampleStart
        $cpu = $proc.TotalProcessorTime.TotalMilliseconds - $cpuStart
        $counter = Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter ("IDProcess=" + $proc.Id)
        if ($null -eq $counter -or $null -eq $counter.WorkingSetPrivate) { throw 'Private working-set counter unavailable.' }
        $results += [pscustomobject]@{
            run = $i; app_data = $(if ($i -eq 1) { 'fresh' } else { 'reused' })
            window_ms = [math]::Round($windowMs,1); sample_ms = [math]::Round($elapsed,1)
            cpu_ms = [math]::Round($cpu,1); private_working_set_mib = [math]::Round(([double]$counter.WorkingSetPrivate / 1MB),1)
        }
    } finally {
        try {
            if (!$proc.HasExited) {
                if (!$proc.CloseMainWindow() -or !$proc.WaitForExit(20000)) { throw "Close benchmark PID $($proc.Id) manually; no process was forced to exit." }
            }
            if ($proc.ExitCode -ne 0) { throw "Launcher exited with code $($proc.ExitCode)." }
        } finally { $proc.Dispose() }
    }
}
[pscustomobject]@{
    executable_sha256 = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
    file_version = $exe.VersionInfo.FileVersion; windows_build = [Environment]::OSVersion.Version.ToString()
    logical_cpus = [Environment]::ProcessorCount; processor = (Get-CimInstance Win32_Processor | Select-Object -First 1 -ExpandProperty Name)
    machine_ram_gib = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB,1)
    requested_seconds_after_window = $SampleSeconds; samples = $results
} | ConvertTo-Json -Depth 4
