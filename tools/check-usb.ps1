param([string]$Archive)

# Run in a fresh PowerShell process. A loopback ADB fixture on an ephemeral
# port isolates the official Android tools from the real adb server/phones.
$ErrorActionPreference = 'Stop'
$project = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$testRoot = Join-Path $project '.checks'
$job = Join-Path $testRoot ('usb-test-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($job) | Out-Null
$exe = Join-Path $job 'UsbTest.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
try {
    & $compiler /nologo /platform:x64 /codepage:65001 /reference:System.IO.Compression.dll `
        /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$exe" `
        "$project\desktop\UsbMirror.cs" "$project\desktop\UpdateRelease.cs" `
        "$project\desktop\UpdateTransport.cs" "$PSScriptRoot\check-usb.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile USB test.' }
    if ($Archive) { & $exe (Resolve-Path -LiteralPath $Archive).Path }
    else { & $exe }
    if ($LASTEXITCODE -ne 0) { throw 'USB integration test failed.' }
} finally {
    $item = Get-Item -LiteralPath $job
    if ($item.Parent.FullName -eq $testRoot -and $item.Name -match '^usb-test-[a-f0-9]{32}$' -and
            !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}
