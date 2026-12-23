$ErrorActionPreference = "Stop"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "找不到 64 位元 .NET Framework csc.exe：$csc" }

$distDir = Join-Path $PSScriptRoot "dist"
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

$testExe = Join-Path $distDir "airasr-client-tests.exe"
$winmd = Join-Path $env:WINDIR "System32\WinMetadata"
$fwDir = Split-Path $csc
$sources = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Filter "*.cs" |
  Where-Object { $_.Name -ne "Program.cs" } |
  ForEach-Object { $_.FullName }
$testSource = Join-Path $PSScriptRoot "tests\ClientTests.cs"

& $csc `
  /nologo `
  /utf8output `
  /codepage:65001 `
  /target:exe `
  /platform:x64 `
  "/out:$testExe" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Drawing.dll `
  /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll `
  /r:System.Net.Http.dll `
  "/r:$winmd\Windows.ApplicationModel.winmd" `
  "/r:$winmd\Windows.Foundation.winmd" `
  "/r:$fwDir\System.Runtime.dll" `
  $sources `
  $testSource

if ($LASTEXITCODE -ne 0) {
  exit $LASTEXITCODE
}

try {
  & $testExe
  $exitCode = $LASTEXITCODE
}
finally {
  if (Test-Path $testExe) {
    Remove-Item -Path $testExe -Force -ErrorAction SilentlyContinue
  }
}

exit $exitCode
