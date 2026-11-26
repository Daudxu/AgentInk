param([string]$SdkArchive = (Join-Path ([IO.Path]::GetTempPath()) 'eink-webview2-1.0.2903.40.zip'), [string]$OutputDirectory = 'release', [string]$DependencyDirectory = '')
$ErrorActionPreference = 'Stop'
$outDir = Join-Path $PSScriptRoot $OutputDirectory
$webDir = Join-Path $outDir 'web'
$null = New-Item -ItemType Directory -Force $webDir
if ($DependencyDirectory) {
    foreach ($name in @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','WebView2-LICENSE.txt','WebView2-NOTICE.txt')) {
        Copy-Item -LiteralPath (Join-Path $DependencyDirectory $name) -Destination (Join-Path $outDir $name) -Force
    }
} else {
$sdkUrl = 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.2903.40/microsoft.web.webview2.1.0.2903.40.nupkg'
if (!(Test-Path -LiteralPath $SdkArchive)) {
    Invoke-WebRequest -UseBasicParsing -Uri $sdkUrl -OutFile $SdkArchive
}
if ((Get-FileHash -LiteralPath $SdkArchive).Hash -ne 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74') {
    throw 'Unexpected WebView2 SDK archive hash.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($SdkArchive)
try {
    $files = @{
        'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
        'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
        'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.dll'
        'LICENSE.txt' = 'WebView2-LICENSE.txt'
        'NOTICE.txt' = 'WebView2-NOTICE.txt'
    }
    foreach ($entry in $files.GetEnumerator()) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($entry.Key), (Join-Path $outDir $entry.Value), $true)
    }
} finally { $archive.Dispose() }
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$metadata = Join-Path $env:WINDIR 'System32/WinMetadata'
$runtimeFacade = Join-Path $env:WINDIR 'Microsoft.NET/assembly/GAC_MSIL/System.Runtime/v4.0_4.0.0.0__b03f5f7f11d50a3a/System.Runtime.dll'
$exe = Join-Path $outDir 'EInkMonitorManager.exe'
$sourceFiles = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
& (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$exe" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll /reference:System.Security.dll `
    "/reference:$framework/System.Runtime.WindowsRuntime.dll" "/reference:$framework/System.Runtime.InteropServices.WindowsRuntime.dll" "/reference:$metadata/Windows.Devices.winmd" `
    "/reference:$metadata/Windows.Storage.winmd" "/reference:$metadata/Windows.Foundation.winmd" "/reference:$runtimeFacade" "/reference:$outDir/Microsoft.Web.WebView2.WinForms.dll" `
    "/reference:$outDir/Microsoft.Web.WebView2.Core.dll" $sourceFiles
if ($LASTEXITCODE -ne 0) { throw 'Desktop compilation failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ui.html') -Destination (Join-Path $webDir 'ui.html') -Force
Copy-Item -Path (Join-Path $PSScriptRoot 'README*.md') -Destination $outDir -Force
Write-Output $exe


