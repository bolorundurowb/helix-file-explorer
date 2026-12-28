param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$DistDirectory
)

$ErrorActionPreference = 'Stop'
$publishPath = (Resolve-Path -LiteralPath $PublishDirectory).Path
if (-not (Test-Path -LiteralPath (Join-Path $publishPath 'HelixExplorer.exe') -PathType Leaf)) {
    throw 'The Windows publish directory does not contain HelixExplorer.exe.'
}

$distPath = (New-Item -ItemType Directory -Path $DistDirectory -Force).FullName
$zipPath = Join-Path $distPath "Helix-Explorer-$Version-windows-x64-portable.zip"
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath
}

# Include the entire self-contained publish output, with the executable at the archive root.
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishPath, $zipPath)
$archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    $existingMarker = $archive.GetEntry('helix-distribution.txt')
    if ($existingMarker) { $existingMarker.Delete() }
    $marker = $archive.CreateEntry('helix-distribution.txt')
    $writer = [System.IO.StreamWriter]::new($marker.Open())
    try { $writer.WriteLine('portable') } finally { $writer.Dispose() }
    if (-not $archive.GetEntry('LICENSE')) {
        $license = Join-Path $PSScriptRoot '../LICENSE'
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $license, 'LICENSE') | Out-Null
    }
    foreach ($file in @('HelixExplorer.exe', 'HelixExplorer.dll', 'HelixExplorer.runtimeconfig.json', 'coreclr.dll')) {
        if (-not $archive.GetEntry($file)) {
            throw "Portable archive is missing $file."
        }
    }
}
finally {
    $archive.Dispose()
}
