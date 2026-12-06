#Requires -Version 7.4
param(
    [Parameter(Mandatory)]
    [string]$App,
    [Parameter(Mandatory)]
    [string]$DeveloperId,
    [Parameter(Mandatory)]
    [string]$NotaryProfile,
    [Parameter(Mandatory)]
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsMacOS) { throw 'Run this release script on a Mac with the Apple signing and notarization tools.' }
if (!$DeveloperId.StartsWith('Developer ID Application: ', [StringComparison]::Ordinal)) {
    throw 'Specify the Developer ID Application identity from your signing keychain.'
}

$source = (Resolve-Path -LiteralPath $App).ProviderPath
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (![IO.Directory]::Exists((Split-Path -Parent $outputPath)) -or [IO.Path]::GetExtension($outputPath) -ine '.zip') {
    throw 'Specify a ZIP file in an existing output directory.'
}
if (Test-Path -LiteralPath $outputPath) { throw "Output already exists: $outputPath" }
$sourceContents = Join-Path $source 'Contents'
$sourceInfo = Join-Path $sourceContents 'Info.plist'
if ((& plutil -extract CFBundleIdentifier raw -o - $sourceInfo) -cne 'app.superterm.desktop' -or
    (& plutil -extract CFBundleExecutable raw -o - $sourceInfo) -cne 'SuperTerm') {
    throw 'Specify the extracted SuperTerm.app from your build.'
}

$work = [IO.Directory]::CreateTempSubdirectory('superterm-release-')
try {
    $appPath = Join-Path $work.FullName 'SuperTerm.app'
    $package = Join-Path $work.FullName 'SuperTerm.zip'
    & ditto --noqtn $source $appPath
    $binaries = Join-Path $appPath 'Contents/MacOS'
    $entitlements = Join-Path $PSScriptRoot 'packaging/ReleaseEntitlements.plist'
    foreach ($binary in Get-ChildItem -LiteralPath $binaries -File) {
        if ($binary.Name -ceq 'SuperTerm') { continue }
        & codesign --force --timestamp --options runtime --sign $DeveloperId $binary.FullName
    }
    & codesign --force --timestamp --options runtime --entitlements $entitlements --sign $DeveloperId $appPath
    & codesign --verify --deep --strict --verbose=2 $appPath

    & ditto -c -k --keepParent $appPath $package
    $result = & xcrun notarytool submit $package --keychain-profile $NotaryProfile --wait --output-format json | ConvertFrom-Json
    if ($result.status -ne 'Accepted') { throw "Apple notarization status is '$($result.status)'. Submission ID: $($result.id)" }
    & xcrun stapler staple $appPath
    & xcrun stapler validate $appPath
    & spctl --assess --type execute --verbose=2 $appPath

    Remove-Item -LiteralPath $package
    & ditto -c -k --keepParent $appPath $package
    [IO.File]::Move($package, $outputPath)
    Get-Item -LiteralPath $outputPath
} finally {
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
