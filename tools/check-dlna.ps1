param([string]$Exe = (Join-Path $PSScriptRoot '..\dist\AirView.exe'))

# LAN integration test. Use a disposable copy and profile; never start the
# regular app, change firewall settings or reuse the user's media library.
$ErrorActionPreference = 'Stop'
$build = (Get-Item -LiteralPath $Exe).Directory.FullName
$checks = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.checks'))
$job = Join-Path $checks ('dlna-recheck-' + [Guid]::NewGuid().ToString('N'))
$assets = Join-Path $job 'app'
$runner = Join-Path $job 'DlnaTest.exe'
if (Get-NetTCPConnection -ErrorAction Stop | Where-Object { $_.LocalPort -eq 7191 -and $_.State -notin 'TimeWait','Closed' }) {
    throw 'Port 7191 is already in use. Stop the active DLNA receiver first.'
}
[IO.Directory]::CreateDirectory($assets) | Out-Null
try {
    Copy-Item -LiteralPath $Exe -Destination (Join-Path $job 'AirView.exe')
    foreach ($library in 'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll') {
        Copy-Item -LiteralPath (Join-Path $build $library) -Destination $job
    }
    foreach ($file in 'index.html','airview.js','airview.css','art','icons','lucide') {
        Copy-Item -LiteralPath (Join-Path $build $file) -Destination $assets -Recurse
    }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:x64 `
        /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
        /reference:System.Xml.Linq.dll "/reference:$job\Microsoft.Web.WebView2.Core.dll" `
        "/reference:$job\Microsoft.Web.WebView2.WinForms.dll" "/out:$runner" "$PSScriptRoot\check-dlna.cs"
    if ($LASTEXITCODE -ne 0) { throw 'DLNA test compilation failed.' }
    & $runner
    if ($LASTEXITCODE -ne 0) { throw 'DLNA integration test failed.' }
} finally {
    $item = Get-Item -LiteralPath $job
    if ($item.Parent.FullName -eq $checks -and $item.Name -match '^dlna-recheck-[a-f0-9]{32}$' -and
        !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        # WebView2 can hold the profile briefly after the host exits.
        for ($i=0; $i -lt 12; $i++) {
            try {
                Remove-Item -LiteralPath $item.FullName -Recurse -Force
                break
            } catch {
                if ($i -eq 11) { throw 'Test profile is still in use.' }
                Start-Sleep -Milliseconds 250
            }
        }
    }
}
