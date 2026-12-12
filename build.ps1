# Builds the Windows app and its installer with the C# compiler that ships with Windows (.NET Framework 4.8).
# No SDK or Visual Studio needed.
#   app\LaptopWidget.exe             the widget (runs from here too, for development)
#   dist\LaptopWidget-Setup.exe      one-file installer for the app (it downloads PawnIO's official installer when run)
#   .\build.ps1 -NoInstaller         build only the app
#
# Third-party files are not stored in the public repository. When they are missing, this script downloads them
# from their official GitHub releases and refuses to continue unless every file matches the SHA-256 pinned below.
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw   = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out  = Join-Path $root 'app'
New-Item -ItemType Directory -Force $out | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# ---- pinned third-party downloads ----
# LibreHardwareMonitor 0.9.6 (.NET Framework build), MPL-2.0: the release zip's SHA-256 is the one GitHub publishes for it
$lhmUrl  = 'https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.zip'
$lhmZipSha = '086D9F1B5A99E643EDC2CFAAAC16051685B551E4C5AC0B32A57C58C0E529C001'
# PawnIO 2.2.0 installer, signed by its author (namazso). NOT bundled: the Laptop Widget installer downloads it at install
# time from this address and refuses to run it unless it matches this SHA-256 and the author's signature.
$pawnUrl = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe'
$pawnSha = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'

function Get-Pinned([string]$url, [string]$dest, [string]$sha) {
    if (Test-Path $dest) {
        if ((Get-FileHash $dest).Hash -eq $sha) { return }
        throw "$dest does not match its pinned SHA-256 - delete it to download the official file again"
    }
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    "downloading $url"
    Invoke-WebRequest -UseBasicParsing $url -OutFile "$dest.part"
    $h = (Get-FileHash "$dest.part").Hash
    if ($h -ne $sha) { Remove-Item "$dest.part" -Force; throw "downloaded file $url has SHA-256 $h, expected $sha" }
    Move-Item "$dest.part" $dest -Force
}

# the LibreHardwareMonitor DLLs the app uses, each pinned in lib\lhm.sha256
$lhmDir = Join-Path $root 'lib\lhm'
$pins = @{}
foreach ($line in Get-Content (Join-Path $root 'lib\lhm.sha256')) { if ($line -match '^([0-9A-F]{64})\s+(\S+)$') { $pins[$Matches[2]] = $Matches[1] } }
$missing = $pins.Keys | Where-Object { -not (Test-Path (Join-Path $lhmDir $_)) }
if ($missing) {
    $zipPath = Join-Path $root 'build\download\LibreHardwareMonitor-0.9.6.zip'
    Get-Pinned $lhmUrl $zipPath $lhmZipSha
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Force $lhmDir | Out-Null
    $z = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($name in $pins.Keys) {
            $entry = $z.Entries | Where-Object { $_.Name -eq $name } | Select-Object -First 1
            if (-not $entry) { throw "$name is not in the LibreHardwareMonitor release" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $lhmDir $name), $true)
        }
    } finally { $z.Dispose() }
}
foreach ($name in $pins.Keys) {
    $h = (Get-FileHash (Join-Path $lhmDir $name)).Hash
    if ($h -ne $pins[$name]) { throw "lib\lhm\$name has SHA-256 $h, expected $($pins[$name]) (lib\lhm.sha256)" }
}

# app icon (thermometer), used for the exe, shortcuts and the tray
$ico = Join-Path $root 'installer\app.ico'
if (-not (Test-Path $ico)) { & (Join-Path $root 'installer\make-icon.ps1') -Out $ico }

# the app's files: the exe plus LibreHardwareMonitor and its dependencies (copy only what changed:
# a running widget keeps its DLLs locked)
foreach ($name in $pins.Keys) {
    $src = Join-Path $lhmDir $name; $dest = Join-Path $out $name
    if (-not (Test-Path $dest) -or (Get-FileHash $dest).Hash -ne $pins[$name]) { Copy-Item $src $dest -Force }
}
# a running widget locks its exe, but Windows allows renaming it: move it aside so the new build can be written
Get-ChildItem $out -Filter 'LaptopWidget.exe.old*' | ForEach-Object { try { Remove-Item $_.FullName -Force -ErrorAction Stop } catch {} }
$exe = Join-Path $out 'LaptopWidget.exe'
if (Test-Path $exe) { Move-Item $exe "$exe.old$([DateTime]::Now.Ticks)" -Force }

$refs = @(
    "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll", "$fw\System.Xaml.dll",
    "$fw\System.Management.dll", "$fw\System.ServiceProcess.dll", "$fw\System.Core.dll", "$fw\System.dll",
    "$fw\System.Device.dll", "$fw\System.Web.Extensions.dll", "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll",
    (Join-Path $out 'LibreHardwareMonitorLib.dll')
) | ForEach-Object { "/reference:`"$_`"" }

# /debug- : no debug information, so no build paths end up inside the exe
& "$fw\csc.exe" /nologo /target:winexe /optimize+ /debug- /platform:x64 /codepage:65001 /warnaserror- `
    "/out:$exe" "/win32manifest:$(Join-Path $root 'src\app.manifest')" "/win32icon:$ico" `
    $refs (Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { "`"$($_.FullName)`"" })
if ($LASTEXITCODE -ne 0) { throw "build failed" }
Copy-Item (Join-Path $root 'src\LaptopWidget.exe.config') $out -Force
"built: $exe"
if ($NoInstaller) { return }

# ---- installer ----
$build = Join-Path $root 'build'; New-Item -ItemType Directory -Force $build | Out-Null
# where the installer downloads PawnIO from, and the SHA-256 it must match before it runs with admin rights
$buildInfo = Join-Path $build 'BuildInfo.cs'
Set-Content -Encoding UTF8 $buildInfo "namespace LaptopWidget.Setup { static class BuildInfo { public const string PawnIoUrl = `"$pawnUrl`"; public const string PawnIoSha256 = `"$pawnSha`"; } }"

$payload = Join-Path $build 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($payload, 'Create')
try {
    $files = @('LaptopWidget.exe', 'LaptopWidget.exe.config') + $pins.Keys
    foreach ($n in $files) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $out $n), $n, 'Optimal') }
    foreach ($n in 'THIRD-PARTY-NOTICES.md', 'LICENSE') { $p = Join-Path $root $n; if (Test-Path $p) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $p, $n, 'Optimal') } }
} finally { $zip.Dispose() }

$dist = Join-Path $root 'dist'; New-Item -ItemType Directory -Force $dist | Out-Null
$setup = Join-Path $dist 'LaptopWidget-Setup.exe'
$srefs = @("$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll", "$fw\System.Xaml.dll",
           "$fw\System.ServiceProcess.dll", "$fw\System.Core.dll", "$fw\System.dll",
           "$fw\System.IO.Compression.dll", "$fw\System.IO.Compression.FileSystem.dll") | ForEach-Object { "/reference:`"$_`"" }
& "$fw\csc.exe" /nologo /target:winexe /optimize+ /debug- /platform:anycpu /codepage:65001 `
    "/out:$setup" "/win32manifest:$(Join-Path $root 'installer\setup.manifest')" "/win32icon:$ico" `
    "/resource:$payload,payload.zip" `
    $srefs "`"$(Join-Path $root 'installer\Setup.cs')`"" "`"$(Join-Path $root 'src\Tasks.cs')`"" "`"$(Join-Path $root 'src\Settings.cs')`"" `
    "`"$(Join-Path $root 'src\AppInfo.cs')`"" "`"$buildInfo`""
if ($LASTEXITCODE -ne 0) { throw "installer build failed" }
"built: $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
"SHA-256: $((Get-FileHash $setup).Hash)"
