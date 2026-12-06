#Requires -Version 7.4
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../..'))

$ErrorActionPreference = 'Stop'
$projectDirectory = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$outputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).ProviderPath
[xml]$project = Get-Content -Raw -LiteralPath (Join-Path $projectDirectory 'SuperTermMac.csproj')
$version = $project.Project.PropertyGroup.Version

$sourcePaths = @(
    'SuperTermMac.csproj', 'build-macos.ps1', 'README.md',
    'native/main.go', 'native/foreground_darwin.go', 'native/go.mod', 'native/go.sum',
    'rdp/Cargo.toml', 'rdp/Cargo.lock', 'packaging/Info.plist',
    'packaging/SuperTermApp.icns', 'packaging/PTY-NOTICE.txt',
    'WindowsSource/THIRD-PARTY-NOTICES.txt'
)
$sourcePaths += $project.Project.ItemGroup.Compile | ForEach-Object Include
foreach ($directory in 'App', 'rdp/src', 'packaging/Mac-Third-Party') {
    $sourcePaths += Get-ChildItem -LiteralPath (Join-Path $projectDirectory $directory) -Recurse -File |
        ForEach-Object { [IO.Path]::GetRelativePath($projectDirectory, $_.FullName).Replace('\', '/') }
}

$destination = Join-Path $outputDirectory 'SuperTermMac-source.zip'
$pending = $destination + '.' + [Guid]::NewGuid().ToString('N') + '.pending'
try {
    $archive = [IO.Compression.ZipFile]::Open($pending, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($relative in ($sourcePaths | Sort-Object -Unique)) {
            $path = Join-Path $projectDirectory $relative
            $entry = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $path, $relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.ExternalAttributes = 0x81A4 -shl 16
        }
        foreach ($target in @{ x64 = 'x86_64-apple-darwin'; arm64 = 'aarch64-apple-darwin' }.GetEnumerator()) {
            $release = Join-Path $outputDirectory "SuperTermMac-$version-monterey-$($target.Key).zip"
            $appArchive = [IO.Compression.ZipFile]::OpenRead($release)
            try {
                $helper = @($appArchive.Entries | Where-Object FullName -clike '*/SuperTerm.app/Contents/MacOS/superterm-rdp')
                if ($helper.Count -ne 1) { throw "Expected one RDP executable in $release." }
                $entry = $archive.CreateEntry("prebuilt-rdp/$($target.Value)/release/superterm-rdp", [IO.Compression.CompressionLevel]::Optimal)
                $entry.ExternalAttributes = 0x81ED -shl 16
                $source = $helper[0].Open()
                try {
                    $stream = $entry.Open()
                    try { $source.CopyTo($stream) } finally { $stream.Dispose() }
                } finally { $source.Dispose() }
            } finally { $appArchive.Dispose() }
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($pending, $destination, $true)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Build-SuperTerm.command') -Destination $outputDirectory -Force
    Get-Item -LiteralPath $destination, (Join-Path $outputDirectory 'Build-SuperTerm.command')
} finally {
    [IO.File]::Delete($pending)
}
