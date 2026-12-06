#Requires -Version 7.4
param(
    [ValidateSet('arm64', 'x64')]
    [string[]]$Architecture = @('arm64', 'x64'),
    [string]$Dotnet = 'dotnet',
    [string]$Go = 'go',
    [string]$CodeSigner = 'rcodesign',
    [string]$RdpTargetDirectory,
    [switch]$Monterey,
    [switch]$Zip,
    [switch]$AppOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$project = Join-Path $PSScriptRoot 'SuperTermMac.csproj'
$buildOptions = @('-p:_EnableMacOSCodeSign=false')
$minimumSystem = '15.0'
$archiveSuffix = ''
if (!$IsMacOS) {
    $CodeSigner = (Get-Command $CodeSigner -CommandType Application -ErrorAction Stop).Source
}
if ($Monterey) {
    $goVersion = & $Go version
    if ($goVersion -notmatch '\bgo1\.(23|24|25|26)\.\d+\b') {
        throw 'The Monterey build requires Go 1.23–1.26. Go 1.27 requires macOS 13 or later.'
    }
    $buildOptions += '-p:SuperTermMonterey=true'
    $minimumSystem = '12.0'
    $archiveSuffix = '-monterey'
}
$version = (& $Dotnet msbuild $project -nologo -getProperty:Version @buildOptions).Trim()
$dist = Join-Path $PSScriptRoot 'dist'
if (!$AppOnly) { Add-Type -AssemblyName System.Formats.Tar }

foreach ($arch in $Architecture) {
    $runtime = "osx-$arch"
    $stage = Join-Path $dist ($runtime + '-' + [Guid]::NewGuid().ToString('N'))
    $app = Join-Path $stage 'SuperTerm.app'
    $contents = Join-Path $app 'Contents'
    $resources = Join-Path $contents 'Resources'
    $binaries = Join-Path $contents 'MacOS'
    [void](New-Item -ItemType Directory -Path $resources, $binaries)
    $rdpTarget = if ($arch -eq 'x64') { 'x86_64-apple-darwin' } else { 'aarch64-apple-darwin' }
    if (!$RdpTargetDirectory) {
        if (!$IsMacOS) { throw 'Supply -RdpTargetDirectory with the cross-compiled RDP executables for each requested architecture.' }
        $env:MACOSX_DEPLOYMENT_TARGET = $minimumSystem
        & cargo build --locked --release --manifest-path (Join-Path $PSScriptRoot 'rdp/Cargo.toml') --target $rdpTarget
    }
    $rdpBuilds = if ($RdpTargetDirectory) { $RdpTargetDirectory } else { Join-Path $PSScriptRoot 'rdp/target' }
    Copy-Item -LiteralPath (Join-Path $rdpBuilds "$rdpTarget/release/superterm-rdp") -Destination $binaries

    # Publish outside the incomplete .app so older SDKs can sign the host as a standalone executable.
    $publish = Join-Path $stage 'publish'
    & $Dotnet publish $project -c Release -r $runtime --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $publish @buildOptions
    Get-ChildItem -LiteralPath $publish -Force | Move-Item -Destination $binaries
    [IO.Directory]::Delete($publish)
    $vars = @{
        GOOS = $env:GOOS
        GOARCH = $env:GOARCH
        CGO_ENABLED = $env:CGO_ENABLED
    }
    Push-Location (Join-Path $PSScriptRoot 'native')
    try {
        $env:GOOS = 'darwin'
        $env:GOARCH = if ($arch -eq 'x64') { 'amd64' } else { 'arm64' }
        $env:CGO_ENABLED = '0'
        & $Go build -mod=readonly -trimpath -o (Join-Path $binaries 'superterm-pty') .
    } finally {
        foreach ($key in $vars.Keys) {
            [Environment]::SetEnvironmentVariable($key, $vars[$key])
        }
        Pop-Location
    }
    $plist = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'packaging/Info.plist'))
    $plist.SelectSingleNode("/plist/dict/key[.='LSMinimumSystemVersion']/following-sibling::*[1]").InnerText = $minimumSystem
    $plist.SelectSingleNode("/plist/dict/key[.='CFBundleShortVersionString']/following-sibling::*[1]").InnerText = $version
    $plist.SelectSingleNode("/plist/dict/key[.='CFBundleVersion']/following-sibling::*[1]").InnerText = $version
    $plistPath = Join-Path $contents 'Info.plist'
    $xmlSettings = [Xml.XmlWriterSettings]::new()
    $xmlSettings.Encoding = [Text.UTF8Encoding]::new($false)
    $xmlSettings.Indent = $true
    $xmlSettings.NewLineChars = "`n"
    $writer = [Xml.XmlWriter]::Create($plistPath, $xmlSettings)
    try {
        # XmlDocument.Save writes an empty DTD subset that CoreFoundation can reject.
        $doctype = $plist.DocumentType
        $writer.WriteStartDocument()
        $writer.WriteDocType($doctype.Name, $doctype.PublicId, $doctype.SystemId, [NullString]::Value)
        $plist.DocumentElement.WriteTo($writer)
        $writer.WriteEndDocument()
    } finally {
        $writer.Dispose()
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'packaging/SuperTermApp.icns') -Destination $resources
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WindowsSource/THIRD-PARTY-NOTICES.txt') -Destination $resources
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'packaging/PTY-NOTICE.txt') -Destination $resources
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'packaging/Mac-Third-Party') -Destination $resources -Recurse
    if ($IsMacOS) {
        & plutil -lint $plistPath
        & chmod +x (Join-Path $binaries 'SuperTerm') (Join-Path $binaries 'superterm-pty') (Join-Path $binaries 'superterm-rdp')
        & codesign --force --deep --sign - $app
        & codesign --verify --deep --strict $app
    } else {
        & $CodeSigner sign $app
        foreach ($binary in Get-ChildItem -LiteralPath $binaries -File) {
            if ($binary.Extension -eq '.dylib' -or $binary.Name -in 'SuperTerm','superterm-pty','superterm-rdp','createdump') {
                & $CodeSigner extract code-directory $binary.FullName | Out-Null
            }
        }
    }
    if (!(Test-Path -LiteralPath (Join-Path $contents '_CodeSignature/CodeResources') -PathType Leaf)) {
        throw "Missing resource seal for $app."
    }
    if ($AppOnly) {
        Get-Item -LiteralPath $app
        continue
    }

    $archiveName = "SuperTermMac-$version$archiveSuffix-$arch"
    $archive = Join-Path $dist ($archiveName + $(if ($Zip) { '.zip' } else { '.tar.gz' }))
    $pending = "$archive.pending"
    $tarPath = if ($Zip) { Join-Path $stage 'delivery.tar' } else { $pending }
    $file = [IO.File]::Create($tarPath)
    try {
        $payload = if ($Zip) { $file } else {
            [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionLevel]::Optimal, $true)
        }
        try {
            $tar = [System.Formats.Tar.TarWriter]::new($payload, [System.Formats.Tar.TarEntryFormat]::Pax, $true)
            try {
                if ($Zip) {
                    $folder = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, $archiveName)
                    $folder.Mode = [IO.UnixFileMode]493
                    $tar.WriteEntry($folder)
                }
                foreach ($item in @((Get-Item -LiteralPath $app)) + @(Get-ChildItem -LiteralPath $app -Recurse -Force | Sort-Object FullName)) {
                    $relativePath = [IO.Path]::GetRelativePath($stage, $item.FullName).Replace('\', '/')
                    if ($Zip) { $relativePath = "$archiveName/$relativePath" }
                    $kind = if ($item.PSIsContainer) { 'Directory' } else { 'RegularFile' }
                    $entry = [System.Formats.Tar.PaxTarEntry]::new($kind, $relativePath)
                    $executable = $item.PSIsContainer -or $item.Name -in 'SuperTerm','superterm-pty','superterm-rdp','createdump'
                    $entry.Mode = if ($executable) { [IO.UnixFileMode]493 } else { [IO.UnixFileMode]420 }
                    if ($item.PSIsContainer) { $tar.WriteEntry($entry); continue }
                    $stream = [IO.File]::OpenRead($item.FullName)
                    try { $entry.DataStream = $stream; $tar.WriteEntry($entry) }
                    finally { $stream.Dispose() }
                }
            } finally { $tar.Dispose() }
        } finally { if (!$Zip) { $payload.Dispose() } }
    } finally { $file.Dispose() }
    if ($Zip) {
        # Convert directly from TAR to preserve Unix permission bits when building on Windows.
        & tar --format zip -cf $pending "@$tarPath"
        Remove-Item -LiteralPath $tarPath
    }
    Move-Item -LiteralPath $pending -Destination $archive -Force
    Get-Item -LiteralPath $archive
}
