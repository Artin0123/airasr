$ErrorActionPreference = "Stop"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
  throw "找不到 csc.exe: $csc"
}

$distDir = Join-Path $PSScriptRoot "dist"
if (-not (Test-Path $distDir)) {
  New-Item -ItemType Directory -Path $distDir | Out-Null
}

$testExe = Join-Path $distDir "airasr-client-tests.exe"
$sources = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Filter "*.cs" |
  Where-Object { $_.Name -ne "Program.cs" } |
  ForEach-Object { $_.FullName }
$testSource = Join-Path $PSScriptRoot "tests\ClientTests.cs"

& $csc `
  /nologo `
  /target:exe `
  /platform:x64 `
  "/out:$testExe" `
  /r:System.dll `
  /r:System.Core.dll `
  /r:System.Drawing.dll `
  /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll `
  /r:System.Net.Http.dll `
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
