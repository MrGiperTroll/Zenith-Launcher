# Only the disposable GitHub-hosted build runner may install the candidate.
[CmdletBinding(DefaultParameterSetName = 'Candidate')]
param(
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][string]$PublishedLauncher,
    [Parameter(Mandatory, ParameterSetName = 'Bootstrap')][string]$BootstrapPath,
    [Parameter(Mandatory, ParameterSetName = 'Bootstrap')][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$BootstrapVersion,
    [Parameter(Mandatory, ParameterSetName = 'Bootstrap')][ValidatePattern('^[0-9a-f]{64}$')][string]$BootstrapSha256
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
# The disposable build runner has no representative client GPU. Select the application's
# existing software-rendering setting and normal close behavior; never touch user settings.
[IO.File]::WriteAllText((Join-Path $data 'launcher_config.json'),
    '{"HardwareAcceleration":false,"MinimizeToTrayOnClose":false,"DiscordRpcEnabled":false,"UiAnimationsEnabled":false}',
    [Text.UTF8Encoding]::new($false))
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
function Write-ScratchDiagnostics {
    foreach ($name in 'crash.log','launcher.log') {
        $path = Join-Path $data $name
        if (Test-Path -LiteralPath $path) {
            Write-Host "--- fresh runner $name tail ---"
            Get-Content -LiteralPath $path -Tail 30 | ForEach-Object { Write-Host $_ }
        }
    }
}
function Check-And-CloseLauncher([Diagnostics.Process]$Process, [string]$Stage) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $stable = 0
    $lastHandle = [IntPtr]::Zero
    try {
        # Get-Process returns a fresh Process for the helper-launched app. Retain its
        # native handle while alive, or ExitCode may be unavailable after termination.
        $ownedHandle = $Process.SafeHandle
        if ($ownedHandle.IsInvalid -or $ownedHandle.IsClosed) { throw "$Stage could not retain the exact process handle." }
        do {
            $Process.Refresh()
            if ($Process.HasExited) { throw "$Stage launcher exited before requested close, code $($Process.ExitCode)." }
            $handle = $Process.MainWindowHandle
            $title = $Process.MainWindowTitle
            if ($handle -ne [IntPtr]::Zero -and $title -eq 'Zenith Launcher' -and $handle -eq $lastHandle) { $stable++ } else { $stable=0 }
            $lastHandle=$handle
            if ($stable -ge 25) { break }
            if ($timer.Elapsed.TotalSeconds -ge 90) { throw "$Stage no stable main window (last title '$title', handle $handle)." }
            Start-Sleep -Milliseconds 200
        } while ($true)
        $crashPath=Join-Path $data 'crash.log'
        if ((Test-Path -LiteralPath $crashPath) -and (Select-String -LiteralPath $crashPath -Pattern 'DESKTOP STARTUP CRASH|FRAMEWORK INIT EXCEPTION|STARTUP EXCEPTION|CRITICAL UNHANDLED' -Quiet)) {
            throw "$Stage startup logged a fatal error."
        }
        Write-Host "$Stage main-window title=$title handle=$lastHandle responding=$($Process.Responding)"
        # A regular WM_CLOSE only. If the OS refuses delivery to a changing window, bounded retry.
        $closed=$false
        for($attempt=0;$attempt -lt 4;$attempt++){
            $Process.Refresh()
            if($Process.HasExited){throw "$Stage exited without a delivered close request, code $($Process.ExitCode)."}
            if($Process.CloseMainWindow()){$closed=$true;break}
            Start-Sleep -Seconds 1
        }
        if(-not $closed){throw "$Stage CloseMainWindow returned false (handle $($Process.MainWindowHandle), responding $($Process.Responding))."}
        if(-not $Process.WaitForExit(60000)){throw "$Stage launcher did not exit after ordinary close request; no force stop."}
        if($Process.ExitCode -ne 0){throw "$Stage launcher exited after close with code $($Process.ExitCode)."}
        if (-not (Test-Path -LiteralPath $crashPath) -or -not (Select-String -LiteralPath $crashPath -SimpleMatch 'Application lifetime completed cleanly.' -Quiet)) {
            throw "$Stage process exited without recording clean application lifetime completion."
        }
        Write-Host "$Stage main window closed normally (exit 0 and clean application lifetime)."
    } catch {
        Write-ScratchDiagnostics
        throw
    } finally { $Process.Dispose() }
}
$initial = $setup
$targetHash = $expectedApp
if ($BootstrapPath) {
    $initial = (Get-Item -LiteralPath $BootstrapPath).FullName
    if ((Get-FileHash -LiteralPath $initial -Algorithm SHA256).Hash -ne $BootstrapSha256) {
        throw 'Wrong bootstrap installer.'
    }
}
Wait-Exit (Start-ExactProcess $initial @('/VERYSILENT','/SUPPRESSMSGBOXES','/SP-','/NORESTART',"/DIR=$install")) 180000
if ($BootstrapPath) {
    $bootstrapMetadata = (Get-Item -LiteralPath $app).VersionInfo
    $bootstrapNumericVersion = "$($bootstrapMetadata.ProductMajorPart).$($bootstrapMetadata.ProductMinorPart).$($bootstrapMetadata.ProductBuildPart).$($bootstrapMetadata.ProductPrivatePart)"
    if ($bootstrapMetadata.ProductVersion.TrimEnd() -cne $BootstrapVersion -or
        $bootstrapNumericVersion -cne "$BootstrapVersion.0" -or
        (Get-AuthenticodeSignature $app).Status -ne 'NotSigned') { throw 'Wrong installed bootstrap' }
    $expectedApp = (Get-FileHash $app).Hash
}
Check-InstalledApp
Check-And-CloseLauncher (Start-ExactProcess $app @()) "initial install"
$expectedApp = $targetHash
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
Check-And-CloseLauncher $found[0] "helper reinstall"
if ($BootstrapPath) {
    $config = Get-Content -Raw (Join-Path $data 'launcher_config.json') | ConvertFrom-Json
    if ($config.UiAnimationsEnabled -ne $false -or $config.DiscordRpcEnabled -ne $false -or
        [IO.File]::ReadAllText($sentinel) -cne 'preserve this user-data fixture') { throw 'Lost user data after relaunch.' }
    Write-Host "Installed $BootstrapVersion upgraded to the verified candidate with profile data preserved."
}
Write-Host 'Actual Inno installer, registered installation, visible app, normal exit, helper reinstall/relaunch and scratch data retention passed.'