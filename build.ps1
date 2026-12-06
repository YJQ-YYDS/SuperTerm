param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'SuperTerm.exe'),
    [string]$FrameworkReferences,
    [string]$PackagesDirectory = (Join-Path $env:TEMP 'SuperTerm-nuget\packages')
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework 4.x C# compiler is required.'
}

$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$manifest = Join-Path $PSScriptRoot 'src\app.manifest'
$icon = Join-Path $PSScriptRoot 'src\SuperTerm.ico'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$compilerArgs = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001',
    '/utf8output',
    "/win32manifest:$manifest", "/win32icon:$icon", "/resource:$icon,SuperTerm.SuperTerm.ico", "/out:$output"
)
if ($FrameworkReferences) {
    $compilerArgs += '/noconfig', '/nostdlib+'
    foreach ($reference in @('mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'Accessibility', 'Microsoft.CSharp',
        'System.Runtime.Serialization', 'System.Xml', 'System.IO.Compression', 'System.Security')) {
        $compilerArgs += '/reference:' + (Join-Path $FrameworkReferences "$reference.dll")
    }
    $compilerArgs += '/reference:' + (Join-Path $FrameworkReferences 'Facades/netstandard.dll')
} else {
    $compilerArgs += '/reference:System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.Serialization.dll,System.IO.Compression.dll,System.Security.dll,Microsoft.CSharp.dll'
    $compilerArgs += '/reference:' + (Join-Path (Split-Path $compiler) 'netstandard.dll')
}
$dependencies = @{
    'SSH.NET.2026.0.1' = 'net462'
    'BouncyCastle.Cryptography.2.7.0' = 'net461'
    'Microsoft.Bcl.AsyncInterfaces.8.0.0' = 'net462'
    'Microsoft.Bcl.Cryptography.10.0.15' = 'net462'
    'Microsoft.Extensions.DependencyInjection.Abstractions.8.0.2' = 'net462'
    'Microsoft.Extensions.Logging.Abstractions.8.0.3' = 'net462'
    'System.Buffers.4.6.1' = 'net462'
    'System.Formats.Asn1.10.0.15' = 'net462'
    'System.Memory.4.6.3' = 'net462'
    'System.Numerics.Vectors.4.6.1' = 'net462'
    'System.Runtime.CompilerServices.Unsafe.6.1.2' = 'net462'
    'System.Threading.Tasks.Extensions.4.5.4' = 'net461'
    'System.ValueTuple.4.6.2' = 'net462'
    'SharpZipLib.1.4.2' = 'netstandard2.0'
    'ZXing.Net.0.16.11' = 'net47'
}
if (!(Test-Path -LiteralPath (Join-Path $PackagesDirectory 'SSH.NET.2026.0.1'))) {
    $nuget = Get-Command nuget.exe -ErrorAction SilentlyContinue
    if (!$nuget) {
        throw 'Restore SSH.NET 2026.0.1 with nuget install SSH.NET -Version 2026.0.1 -Framework net462 -OutputDirectory <PackagesDirectory>.'
    }
    & $nuget.Source install SSH.NET -Version 2026.0.1 -Framework net462 -OutputDirectory $PackagesDirectory -Source https://api.nuget.org/v3/index.json -NonInteractive
    if ($LASTEXITCODE -ne 0) { throw 'SSH.NET restore failed.' }
}
if (!(Test-Path -LiteralPath (Join-Path $PackagesDirectory 'SharpZipLib.1.4.2'))) {
    $nuget = Get-Command nuget.exe -ErrorAction SilentlyContinue
    if (!$nuget) { throw 'Restore SharpZipLib 1.4.2 with nuget install SharpZipLib -Version 1.4.2 -OutputDirectory <PackagesDirectory>.' }
    & $nuget.Source install SharpZipLib -Version 1.4.2 -OutputDirectory $PackagesDirectory -Source https://api.nuget.org/v3/index.json -NonInteractive
    if ($LASTEXITCODE -ne 0) { throw 'SharpZipLib restore failed.' }
}
if (!(Test-Path -LiteralPath (Join-Path $PackagesDirectory 'ZXing.Net.0.16.11/lib/net47/zxing.dll'))) {
    $nuget = Get-Command nuget.exe -ErrorAction SilentlyContinue
    if (!$nuget) { throw 'Restore ZXing.Net 0.16.11 with nuget install ZXing.Net -Version 0.16.11 -OutputDirectory <PackagesDirectory>.' }
    & $nuget.Source install ZXing.Net -Version 0.16.11 -Framework net47 -OutputDirectory $PackagesDirectory -Source https://api.nuget.org/v3/index.json -NonInteractive
    if ($LASTEXITCODE -ne 0) { throw 'ZXing.Net restore failed.' }
}
foreach ($package in $dependencies.Keys) {
    $lib = Join-Path $PackagesDirectory (Join-Path $package ('lib\' + $dependencies[$package]))
    $assembly = Get-ChildItem -LiteralPath $lib -Filter '*.dll'
    if ($package -like 'ZXing.Net.*') { $assembly = $assembly | Where-Object Name -eq 'zxing.dll' }
    if (@($assembly).Count -eq 0) { throw "Missing dependency $package." }
    foreach ($dll in $assembly) {
        $compilerArgs += "/resource:$($dll.FullName),SuperTerm.Dependencies.$($dll.Name)"
        if ($dll.Name -in @('Renci.SshNet.dll', 'ICSharpCode.SharpZipLib.dll', 'BouncyCastle.Cryptography.dll', 'zxing.dll')) {
            $compilerArgs += "/reference:$($dll.FullName)"
        }
    }
}
$notices = Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt'
if (Test-Path -LiteralPath $notices) { $compilerArgs += "/resource:$notices,SuperTerm.ThirdPartyNotices.txt" }
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdkInclude = Get-ChildItem -LiteralPath (Join-Path $sdkRoot 'Include') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'cppwinrt\winrt\windows.graphics.capture.h') } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!$sdkInclude -or !(Test-Path -LiteralPath $vswhere)) {
    throw 'Visual C++ Build Tools and a Windows SDK with C++/WinRT are required.'
}
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) { throw 'Visual C++ Build Tools for x86 and x64 are required.' }
$vc = Get-ChildItem -LiteralPath (Join-Path $visualStudio 'VC\Tools\MSVC') -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdkInclude -or !$vc) { throw 'Visual C++ Build Tools and a Windows SDK with C++/WinRT are required.' }
$sdkLib = Join-Path (Join-Path $sdkRoot 'Lib') $sdkInclude.Name
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('SuperTerm-build-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $scratch)
try {
    foreach ($architecture in @('x86', 'x64')) {
        $nativeCompiler = Join-Path $vc.FullName "bin\Hostx64\$architecture\cl.exe"
        $library = Join-Path $scratch "WindowCapture-$architecture.dll"
        $nativeArgs = @('/nologo', '/std:c++17', '/EHsc', '/MT', '/O2', '/LD', '/W4',
            ('/I' + (Join-Path $vc.FullName 'include')))
        foreach ($folder in @('um', 'shared', 'ucrt', 'cppwinrt', 'winrt')) {
            $nativeArgs += '/I' + (Join-Path $sdkInclude.FullName $folder)
        }
        $nativeArgs += @("/Fo$scratch\WindowCapture-$architecture.obj", (Join-Path $PSScriptRoot 'src\WindowCapture.cpp'),
            '/link', "/out:$library", "/implib:$scratch\WindowCapture-$architecture.lib", '/MANIFEST:NO', 'd3d11.lib', 'windowsapp.lib',
            ('/libpath:' + (Join-Path $vc.FullName "lib\$architecture")),
            ('/libpath:' + (Join-Path $sdkLib "um\$architecture")),
            ('/libpath:' + (Join-Path $sdkLib "ucrt\$architecture")))
        & $nativeCompiler @nativeArgs | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Window capture compilation failed for $architecture." }
        $compilerArgs += "/resource:$library,SuperTerm.WindowCapture-$architecture.dll"
    }
    & $compiler @compilerArgs @sources
    if ($LASTEXITCODE -ne 0) { throw 'SuperTerm compilation failed.' }
} finally {
    if (Test-Path -LiteralPath $scratch) {
        Get-ChildItem -LiteralPath $scratch -File | Remove-Item
        Remove-Item -LiteralPath $scratch
    }
}
Write-Output $output
