param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifest = Join-Path $root 'bin\Release\net10.0-windows\win-x64\Zenith Launcher.deps.json'
$deps = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json
$assets = Get-Content -Raw -LiteralPath (Join-Path $root 'obj\project.assets.json') | ConvertFrom-Json
$packages = $deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' }
$approved = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'licenses\packages.txt')
if (Compare-Object $approved @($packages.Name)) { throw 'Review changed dependencies in installer/licenses/packages.txt' }
if (!$deps.runtimeTarget.name.EndsWith('/win-x64')) { throw 'Expected Windows x64 dependency manifest' }
$runtime = @($deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'runtimepack' })
if ($runtime.Count -ne 1 -or $runtime[0].Name -notlike 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/*') {
    throw 'Review runtime license and notices'
}
$mit = (Get-Content -LiteralPath (Join-Path $root 'LICENSE') -Raw)
$mit = $mit.Substring($mit.IndexOf('Permission is hereby granted'))
$out = Join-Path $Destination 'Licenses'
New-Item -Path $out -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $out 'Zenith.txt')
Copy-Item -Path (Join-Path $root 'Assets\Fonts\*-LICENSE.txt') -Destination $out
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses\Inter.txt') -Destination $out
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses\Artwork.txt') -Destination $out
$index = foreach ($entry in @($packages) + $runtime) {
    $id = $entry.Name -replace '^runtimepack\.', ''
    $name,$version = $id.Split('/')
    $dir = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
        Join-Path $_ $id.ToLowerInvariant()
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$dir) { throw "Missing package $id" }
    $spec = (Get-ChildItem -LiteralPath $dir -Filter '*.nuspec' -File | Select-Object -First 1).FullName
    [xml]$xml = Get-Content -LiteralPath $spec -Raw -Encoding UTF8
    $meta = $xml.package.metadata
    $license = $meta.license.InnerText
    $target = Join-Path $out $name
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $files = Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Name -match '^(license|third.?party.?notices)(\..*)?$' }
    foreach ($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $target }
    if (($name -eq 'Acornima' -and $license -ne 'BSD-3-Clause') -or
        ($name -eq 'Jint' -and $license -ne 'BSD-2-Clause')) { throw "Changed license for $id" }
    if ($name -in 'Acornima','Jint') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "licenses\$name.txt") -Destination $target
    } elseif ($name -eq 'Avalonia.Angle.Windows.Natives' -and (Test-Path -LiteralPath (Join-Path $target 'LICENSE'))) {
        $license = 'ANGLE (see LICENSE)'
    } elseif ($license -eq 'MIT') {
        if (!($files | Where-Object Name -Match '^license')) {
            $owner = if ($meta.copyright) { $meta.copyright } else { $meta.authors }
            if (!$owner) { throw "Missing attribution for $id" }
            @($owner, '', $mit) | Set-Content -LiteralPath (Join-Path $target 'LICENSE.txt') -Encoding UTF8
        }
    } else { throw "Review license for $id ($license)" }
    "$id  $license"
}
$index | Set-Content -LiteralPath (Join-Path $out 'packages.txt') -Encoding UTF8
