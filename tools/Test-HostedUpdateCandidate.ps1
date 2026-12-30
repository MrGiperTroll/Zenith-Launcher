# Only the disposable GitHub-hosted build runner may install the candidate.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][string]$PublishedLauncher
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ne 'MrGiperTroll/Zenith-Launcher' -or $env:GITHUB_REF -ne 'refs/heads/main') {
    throw 'This smoke test may run only in the disposable reviewed GitHub-hosted main build.'
}
if (Get-Process -Name 'Zenith Launcher','ZenithLauncher' -ErrorAction SilentlyContinue) {
    throw 'Unexpected existing launcher session. Nothing was closed.'
}
$root = Join-Path $env:RUNNER_TEMP ('zenith-install-smoke-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$install = Join-Path $root 'install'
$data = Join-Path $root 'data'
[void][IO.Directory]::CreateDirectory($data)
$env:ZENITH_APPDATA_DIR = $data
$setup = (Get-Item -LiteralPath $SetupPath).FullName
$app = Join-Path $install 'Zenith Launcher.exe'
$expectedApp = (Get-FileHash -LiteralPath $PublishedLauncher -Algorithm SHA256).Hash
$expectedSetup = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
function Start-ExactProcess([string]$File, [string[]]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = (Split-Path -Parent $File)
    foreach ($arg in $Arguments) { [void]$info.ArgumentList.Add($arg) }
    return [Diagnostics.Process]::Start($info)
}
function Wait-Exit([Diagnostics.Process]$Process, [int]$TimeoutMilliseconds) {
    try {
        if (-not $Process.WaitForExit($TimeoutMilliseconds)) { throw "Timed out waiting for test PID $($Process.Id)." }
        if ($Process.ExitCode -ne 0) { throw "Test process exit code $($Process.ExitCode)." }
    } finally { $Process.Dispose() }
}
function Check-InstalledApp {
    if ((Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash -ne $expectedApp) { throw 'Installed executable differs from reviewed build.' }
    $registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E7A3F1-7D2C-4A8E-9F0B-3C6D5E8A1F2B}_is1'
    $registration = Get-ItemProperty -LiteralPath $registry
    if ([IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($registration.InstallLocation)) -ne [IO.Path]::GetFullPath($install)) {
        throw 'Install registration points to a different path.'
    }
}
function Check-And-CloseLauncher([Diagnostics.Process]$Process) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        do {
            $Process.Refresh()
            if ($Process.HasExited) { throw 'Launcher exited before opening a main window.' }
            if ($Process.MainWindowHandle -ne [IntPtr]::Zero) { break }
            if ($timer.Elapsed.TotalSeconds -ge 90) { throw 'No main window in disposable runner.' }
            Start-Sleep -Milliseconds 100
        } while ($true)
        if (-not $Process.CloseMainWindow() -or -not $Process.WaitForExit(20000) -or $Process.ExitCode -ne 0) {
            throw 'Launcher did not close normally. Test does not force-close processes.'
        }
    } finally { $Process.Dispose() }
}
Wait-Exit (Start-ExactProcess $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/SP-','/NORESTART',"/DIR=$install")) 180000
Check-InstalledApp
Check-And-CloseLauncher (Start-ExactProcess $app @())
$profilePath = Join-Path $data 'instances'
[void][IO.Directory]::CreateDirectory($profilePath)
$sentinel = Join-Path $profilePath 'smoke-data-sentinel.txt'
[IO.File]::WriteAllText($sentinel,'preserve this user-data fixture')

# Exercise the exact embedded Windows helper with the reviewed real Inno installer.
$repo = Split-Path -Parent $PSScriptRoot
$csharp = Get-Content -Raw -LiteralPath (Join-Path $repo 'Services/IUpdateService.cs')
$marker = 'internal const string UpdaterHelperScriptBody = """"'
$start = $csharp.IndexOf($marker)+$marker.Length
$end = $csharp.IndexOf('"""";',$start)
if ($start -lt $marker.Length -or $end -le $start) { throw 'Helper extraction failed.' }
$helper = Join-Path $root 'real-update-helper.ps1'
[IO.File]::WriteAllText($helper,$csharp.Substring($start,$end-$start).Trim(),[Text.UTF8Encoding]::new($true))
$copy = Join-Path $root ([IO.Path]::GetFileName($setup))
Copy-Item -LiteralPath $setup -Destination $copy
$log = Join-Path $root 'helper.log'
Wait-Exit (Start-ExactProcess (Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe') @(
    '-NoProfile','-NonInteractive','-WindowStyle','Hidden','-ExecutionPolicy','Bypass','-File',$helper,
    '-WaitPid','2147483647','-InstallerPath',$copy,'-InstallDir',$install,'-RelaunchExePath',$app,
    '-ExpectedSha256',$expectedSetup,'-LogPath',$log)) 180000
if (Test-Path -LiteralPath $copy) { throw 'Helper did not clean its installer copy.' }
Check-InstalledApp
if ([IO.File]::ReadAllText($sentinel) -cne 'preserve this user-data fixture') { throw 'Upgrade changed scratch profile data.' }
$found = @(Get-Process -Name 'Zenith Launcher' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app })
if ($found.Count -ne 1) { throw 'Helper did not relaunch exactly one installed launcher.' }
Check-And-CloseLauncher $found[0]
Write-Host 'Actual Inno installer, registered installation, visible app, normal exit, helper reinstall/relaunch and scratch data retention passed.'