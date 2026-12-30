# Safe isolated helper fixture, not a real launcher or installer.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$repo = Split-Path -Parent $PSScriptRoot
$root=Join-Path ([IO.Path]::GetTempPath()) ('zenith-update-helper-fixture-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$key=[Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $src=Join-Path $root 'Fixture.cs'
    [IO.File]::WriteAllText($src,'using System;using System.IO;using System.Reflection;public static class Fixture{public static int Main(string[] args){string n=Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location);File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,n+".ran"),String.Join("|",args));return 0;}}')
    $setup=Join-Path $root 'ZenithLauncher_Setup_v9.9.9.exe'; $relaunch=Join-Path $root 'FixtureRelaunch.exe'
    & (Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:exe "/out:$setup" $src
    if($LASTEXITCODE -ne 0){throw 'Fixture compile failed'}
    Copy-Item -LiteralPath $setup -Destination $relaunch
    # Exercise the same Windows PowerShell subprocess classification used in production,
    # with benign fixture executables rather than mocked status values.
    $trustSource = Get-Content -Raw -LiteralPath (Join-Path $repo 'Services/WindowsUpdateTrust.cs')
    $trustScripts = [regex]::Matches($trustSource, 'psi\.ArgumentList\.Add\("""\s*(.*?)\s*"""\);',[Text.RegularExpressions.RegexOptions]::Singleline)
    if ($trustScripts.Count -ne 2) { throw 'Could not locate both production Windows trust scripts.' }
    function Get-TrustExitCode([string]$code,[string]$launcher,[string]$installer) {
        $info=[Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'))
        $info.UseShellExecute=$false; $info.CreateNoWindow=$true
        $info.Environment['ZENITH_VERIFY_LAUNCHER']=$launcher
        $info.Environment['ZENITH_VERIFY_INSTALLER']=$installer
        foreach($arg in @('-NoProfile','-NonInteractive','-Command',$code)){[void]$info.ArgumentList.Add($arg)}
        $proc=[Diagnostics.Process]::Start($info)
        try {
            if(-not $proc.WaitForExit(20000)){throw 'Windows trust classification timeout'}
            return $proc.ExitCode
        } finally { $proc.Dispose() }
    }
    $legacy=$trustScripts[0].Groups[1].Value; $unsigned=$trustScripts[1].Groups[1].Value
    if((Get-TrustExitCode $legacy $setup $relaunch) -eq 0 -or (Get-TrustExitCode $unsigned $setup $relaunch) -ne 0){
        throw 'Windows trust classification did not distinguish genuinely unsigned executables.'
    }
    $systemExe=Join-Path $env:SystemRoot 'System32/whoami.exe'
    if((Get-AuthenticodeSignature -LiteralPath $systemExe).Status -eq 'Valid' -and (Get-TrustExitCode $unsigned $systemExe $setup) -eq 0){
        throw 'A signed system executable was misclassified as unsigned.'
    }
    Write-Host 'Windows trust subprocess: genuine unsigned accepted, Authenticode-only path rejected it, valid signed system executable was not eligible for unsigned fallback when present.'
    $digest=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    $private=Join-Path $root 'ephemeral-fixture-private.pem';$public=Join-Path $root 'ephemeral-fixture-public.pem'
    [IO.File]::WriteAllText($private,$key.ExportPkcs8PrivateKeyPem());[IO.File]::WriteAllText($public,$key.ExportSubjectPublicKeyInfoPem())
    & (Join-Path $PSScriptRoot 'Sign-UpdateManifest.ps1') -Version '9.9.9' -Installer $setup -PrivateKeyPem $private -PinnedPublicKeyPem $public -OutputDirectory $root
    $bytes=[IO.File]::ReadAllBytes((Join-Path $root 'UpdateManifest.json'));$sig=[IO.File]::ReadAllBytes((Join-Path $root 'UpdateManifest.sig'))
    $pin=$key.ExportSubjectPublicKeyInfo()
    $cs="#nullable enable`n"+(Get-Content -Raw -LiteralPath (Join-Path $repo 'Services/SignedUpdateManifest.cs'))
    $cs+=@"

public static class ManifestFixtureBridge
{
    public static bool Verify(byte[] data, byte[] sig, byte[] pin, string hash, long length) =>
        SignedUpdateManifest.Verify(data, sig, pin, "1.8.6", "9.9.9", "ZenithLauncher_Setup_v9.9.9.exe", length, hash, DateTimeOffset.UtcNow);
}
"@
    Add-Type -TypeDefinition $cs
    if(-not [ZenithLauncher.Services.ManifestFixtureBridge]::Verify($bytes,$sig,$pin,$digest,(Get-Item -LiteralPath $setup).Length)){throw 'Signer/verifier roundtrip failed'}
    $corrupt=[byte[]]$bytes.Clone();$corrupt[9]=$corrupt[9] -bxor 1
    if([ZenithLauncher.Services.ManifestFixtureBridge]::Verify($corrupt,$sig,$pin,$digest,(Get-Item -LiteralPath $setup).Length)){throw 'Mutated manifest passed'}
    $csharp=Get-Content -Raw -LiteralPath (Join-Path $repo 'Services/IUpdateService.cs')
    $marker='internal const string UpdaterHelperScriptBody = """"';$start=$csharp.IndexOf($marker)+$marker.Length; $end=$csharp.IndexOf('"""";',$start)
    if($start -lt $marker.Length -or $end -le $start){throw 'Helper extraction failed'}
    $helperBody=$csharp.Substring($start,$end-$start).Trim()
    function Run-Helper([string]$fixturePath,[string]$hash) {
        $helper=Join-Path $root ('helper-'+[guid]::NewGuid().ToString('N')+'.ps1');[IO.File]::WriteAllText($helper,$helperBody,[Text.UTF8Encoding]::new($true))
        $info=[Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'))
        $info.UseShellExecute=$false;$info.CreateNoWindow=$true;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
        foreach($arg in @('-NoProfile','-NonInteractive','-WindowStyle','Hidden','-ExecutionPolicy','Bypass','-File',$helper,'-WaitPid','2147483647','-InstallerPath',$fixturePath,'-InstallDir',$root,'-RelaunchExePath',$relaunch,'-ExpectedSha256',$hash,'-LogPath',(Join-Path $root 'helper.log'))){[void]$info.ArgumentList.Add($arg)}
        $process=[Diagnostics.Process]::Start($info)
        try{
            $stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
            if(-not $process.WaitForExit(20000)){throw 'Fixture helper timeout'}
            if($process.ExitCode -ne 0 -and $process.ExitCode -ne 2){Write-Host $stderr.Result; if(Test-Path -LiteralPath (Join-Path $root 'helper.log')){Get-Content -LiteralPath (Join-Path $root 'helper.log') | Write-Host}}
            return $process.ExitCode
        }finally{$process.Dispose()}
    }
    $badSetup=Join-Path $root 'TamperedFixture.exe';Copy-Item -LiteralPath $setup -Destination $badSetup
    $badExit=Run-Helper $badSetup ('0' * 64)
    if($badExit -ne 2 -or (Test-Path -LiteralPath (Join-Path $root 'TamperedFixture.ran'))){throw "Bad digest was not blocked: $badExit"}
    $goodExit=Run-Helper $setup $digest
    if($goodExit -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $root 'ZenithLauncher_Setup_v9.9.9.ran')) -or -not (Test-Path -LiteralPath (Join-Path $root 'FixtureRelaunch.ran'))){throw "Valid helper fixture failed: $goodExit"}
    if(Test-Path -LiteralPath $setup){throw 'Helper did not remove completed fixture installer'}
    Write-Host 'Windows helper fixture: signed metadata accepted, altered metadata rejected, wrong digest blocked, valid fixture launched and relaunched, installer removed.'
}finally{
    $key.Dispose()
    $resolved=(Resolve-Path -LiteralPath $root).Path
    if($resolved -ne [IO.Path]::GetFullPath($root) -or -not ([IO.Path]::GetFileName($resolved).StartsWith('zenith-update-helper-fixture-'))){throw 'Fixture cleanup scope invalid'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}