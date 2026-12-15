param([string]$WebRoot = (Join-Path $PSScriptRoot '..\dist'))

$ErrorActionPreference = 'Stop'
$WebRoot = (Resolve-Path -LiteralPath $WebRoot).Path
$icon = Join-Path $WebRoot 'art\AirView.ico'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach ($file in @($compiler, $icon, (Join-Path $WebRoot 'index.html'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing: $file" }
}

$version = '1.0.4370.26'
$name = "microsoft.web.webview2.$version.nupkg"
$cache = Join-Path $PSScriptRoot '.cache'
$metadata = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot '..\package.json') | ConvertFrom-Json
if ($metadata.version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a numeric major.minor.patch version.' }
$key = Join-Path $PSScriptRoot 'update-public.xml'
if (!(Test-Path -LiteralPath $key -PathType Leaf)) { throw 'Missing AirView update public key.' }
[IO.Directory]::CreateDirectory($cache) | Out-Null
$assemblyVersion = Join-Path $cache 'AssemblyVersion.cs'
[IO.File]::WriteAllText($assemblyVersion, ('[assembly: System.Reflection.AssemblyVersion("' + $metadata.version + '.0")]'))
$package = Join-Path $cache $name
$sha256 = '1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
if (-not (Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package).Hash -ne $sha256) {
    [IO.Directory]::CreateDirectory($cache) | Out-Null
    & curl.exe --fail --silent --show-error --location --retry 2 --max-time 90 `
        "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/$name" --output $package
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $package).Hash -ne $sha256) {
        throw 'WebView2 package download or integrity check failed.'
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$sdk = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $files = @{
        'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
        'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
        'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.dll'
        'LICENSE.txt' = 'WebView2-LICENSE.txt'
        'NOTICE.txt' = 'WebView2-NOTICE.txt'
    }
    foreach ($src in $files.Keys) {
        $dst = Join-Path $WebRoot $files[$src]
        [IO.Compression.ZipFileExtensions]::ExtractToFile($sdk.GetEntry($src), $dst, $true)
    }
} finally { $sdk.Dispose() }

$target = Join-Path $WebRoot 'AirView.exe'
$installer = Join-Path $WebRoot 'AirView.Update.exe'
& $compiler /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 `
    "/out:$installer" "/win32icon:$icon" "/resource:$key,AirView.UpdateKey" `
    /reference:System.Windows.Forms.dll /reference:System.IO.Compression.dll /reference:System.Core.dll `
    /reference:System.Web.Extensions.dll $assemblyVersion "$PSScriptRoot\UpdateRelease.cs" "$PSScriptRoot\UpdateInstaller.cs"
if ($LASTEXITCODE -ne 0) { throw 'Update installer compilation failed.' }
& $compiler /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 `
    "/out:$target" "/win32icon:$icon" "/win32manifest:$PSScriptRoot\AirView.manifest" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    /reference:System.Web.Extensions.dll /reference:Microsoft.CSharp.dll /reference:System.Core.dll `
    /reference:System.Xml.dll /reference:System.Xml.Linq.dll `
    /reference:System.IO.Compression.dll /reference:System.Security.dll `
    "$PSScriptRoot\AndroidReceiver.cs" "$PSScriptRoot\AndroidIdentity.cs" "$PSScriptRoot\AndroidDecoder.cs" "$PSScriptRoot\UsbMirror.cs" `
    "/resource:$key,AirView.UpdateKey" $assemblyVersion "$PSScriptRoot\UpdateRelease.cs" "$PSScriptRoot\UpdateClient.cs" "$PSScriptRoot\UpdateTransport.cs" `
    "/reference:$WebRoot\Microsoft.Web.WebView2.Core.dll" `
    "/reference:$WebRoot\Microsoft.Web.WebView2.WinForms.dll" "$PSScriptRoot\AirView.cs" "$PSScriptRoot\AirPlayReceiver.cs" "$PSScriptRoot\PairingPrompt.cs" "$PSScriptRoot\LanFirewall.cs" `
    "$PSScriptRoot\MirrorAnalysis.cs" "$PSScriptRoot\MirrorFrames.cs" "$PSScriptRoot\MirrorChrome.cs" "$PSScriptRoot\MirrorViewport.cs" "$PSScriptRoot\MirrorWindow.cs" "$PSScriptRoot\MirrorCrop.cs" `
    "$PSScriptRoot\PhoneHub.cs" "$PSScriptRoot\DlnaReceiver.cs" "$PSScriptRoot\MediaLibrary.cs" "$PSScriptRoot\DesktopOptions.cs" "$PSScriptRoot\PairedDevices.cs" "$PSScriptRoot\UsageStats.cs"
if ($LASTEXITCODE -ne 0) { throw 'AirView compilation failed.' }
Write-Output "Built $target"
