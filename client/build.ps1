# airasr desktop client build script. The mode depends on where it runs:
#   1) One-line install from any folder (download source to temp -> compile -> put only airasr-client.exe in .\airasr\):
#      irm https://raw.githubusercontent.com/Artin0123/airasr/master/client/build.ps1 | iex
#      Re-running updates the exe; local_config.json, cloud_cache.json, clipboard_history.json and logs.jsonl next to it are kept.
#   2) Local build inside the repo (src\ next to this script -> no download), output to client\dist\:
#      .\client\build.ps1
# Encoding: keep this file pure ASCII without BOM. irm | iex breaks on a BOM, and Windows PowerShell 5
# reads BOM-less files in the system code page (e.g. GBK), which corrupts any non-ASCII text.
# Requires Windows 10 1809+ (built-in tar.exe, .NET Framework 4.x csc.exe, and the clipboard history WinRT API).
# svg2ico.cs does not support SVG path commands A/S/T; arcs in public\favicon.svg must be written as C curves.

& {
  $prevProgress = $ProgressPreference
  $prevEAP = $ErrorActionPreference
  $tmp = $null
  try {
    $ProgressPreference = "SilentlyContinue" # the PS 5 progress bar slows Invoke-WebRequest down a lot
    $ErrorActionPreference = "Stop"

    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { throw ".NET Framework 64-bit csc.exe not found: $csc" }

    # svg2ico, the .ico and the downloaded source are only needed while building; they live in temp and are removed at the end
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("airasr-build-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tmp | Out-Null

    if ($PSScriptRoot -and (Test-Path (Join-Path $PSScriptRoot "src"))) {
      $clientDir = $PSScriptRoot
      $outDir = Join-Path $PSScriptRoot "dist"
    }
    else {
      if (-not (Get-Command tar -ErrorAction SilentlyContinue)) { throw "Built-in tar.exe not found (requires Windows 10 1809+)" }
      [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

      $tb = Join-Path $tmp "repo.tgz"
      Invoke-WebRequest -UseBasicParsing "https://codeload.github.com/Artin0123/airasr/tar.gz/refs/heads/master" -OutFile $tb
      tar -xzf $tb -C $tmp
      if ($LASTEXITCODE -ne 0) { throw "Failed to extract the source tarball" }
      $repo = Get-ChildItem -Path $tmp -Directory | Select-Object -First 1
      if (-not $repo -or -not (Test-Path (Join-Path $repo.FullName "client\src"))) { throw "client\src not found in the downloaded source" }

      $clientDir = Join-Path $repo.FullName "client"
      $outDir = Join-Path (Get-Location).Path "airasr"
    }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null

    $iconExe = Join-Path $tmp "svg2ico.exe"
    & $csc /nologo /utf8output /codepage:65001 /platform:x64 /target:exe /optimize+ /r:System.dll /r:System.Drawing.dll /r:System.Xml.dll "/out:$iconExe" (Join-Path $clientDir "svg2ico.cs")
    if ($LASTEXITCODE -ne 0) { throw "csc.exe failed to compile svg2ico.cs" }

    $ico = Join-Path $tmp "airasr.ico"
    & $iconExe (Join-Path $clientDir "..\public\favicon.svg") $ico | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "svg2ico.exe failed to generate airasr.ico" }

    # /win32icon: icon shown by Explorer and shortcuts; /resource: loaded at runtime for the title bar and taskbar (SettingsForm.LoadAppIcon)
    # Clipboard history (Win+V) uses WinRT: reference the metadata that ships with Windows (no SDK needed)
    $winmd = Join-Path $env:WINDIR "System32\WinMetadata"
    $fwDir = Split-Path $csc

    $outExe = Join-Path $outDir "airasr-client.exe"
    $sources = Get-ChildItem -Path (Join-Path $clientDir "src") -Filter "*.cs" | ForEach-Object { $_.FullName }
    & $csc `
      /nologo `
      /utf8output `
      /codepage:65001 `
      /target:winexe `
      /platform:x64 `
      /optimize+ `
      "/win32icon:$ico" `
      "/resource:$ico,AirAsrClient.app.ico" `
      "/out:$outExe" `
      /r:System.dll `
      /r:System.Core.dll `
      /r:System.Drawing.dll `
      /r:System.Windows.Forms.dll `
      /r:System.Web.Extensions.dll `
      /r:System.Net.Http.dll `
      "/r:$winmd\Windows.ApplicationModel.winmd" `
      "/r:$winmd\Windows.Foundation.winmd" `
      "/r:$fwDir\System.Runtime.dll" `
      $sources
    if ($LASTEXITCODE -ne 0) { throw "csc.exe failed to compile airasr-client.exe (close the app first if it is running)" }

    Write-Host "Done: $outExe"
  }
  finally {
    if ($tmp -and (Test-Path $tmp)) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    $ProgressPreference = $prevProgress
    $ErrorActionPreference = $prevEAP
  }
}
