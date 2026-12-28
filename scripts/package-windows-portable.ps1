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
$checksumPath = "$zipPath.sha256"
foreach ($existing in @($zipPath, $checksumPath)) {
    if (Test-Path -LiteralPath $existing) {
        Remove-Item -LiteralPath $existing
    }
}

# Include the entire self-contained publish output, with the executable at the archive root.
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishPath, $zipPath)
$archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    if (-not $archive.GetEntry('LICENSE')) {
        $license = Join-Path $PSScriptRoot '../LICENSE'
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $license, 'LICENSE') | Out-Null
    }

    # The marker is added only to the portable archive so an installed copy keeps the per-user profile.
    if (-not $archive.GetEntry('helix.portable')) {
        $marker = $archive.CreateEntry('helix.portable')
        $writer = New-Object System.IO.StreamWriter($marker.Open())
        try {
            $writer.WriteLine('portable')
        }
        finally {
            $writer.Dispose()
        }
    }

    if (-not $archive.GetEntry('PORTABLE.txt')) {
        $portableReadme = Join-Path $PSScriptRoot '../docs/windows-portable.txt'
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $portableReadme, 'PORTABLE.txt') | Out-Null
    }

    foreach ($file in @('HelixExplorer.exe', 'HelixExplorer.dll', 'HelixExplorer.runtimeconfig.json', 'coreclr.dll', 'helix.portable', 'PORTABLE.txt')) {
        if (-not $archive.GetEntry($file)) {
            throw "Portable archive is missing $file."
        }
    }
}
finally {
    $archive.Dispose()
}

$hash = Get-FileHash -LiteralPath $zipPath -Algorithm SHA256
$zipName = Split-Path -Leaf $zipPath
[System.IO.File]::WriteAllText($checksumPath, "$($hash.Hash.ToLowerInvariant())  $zipName`n")
