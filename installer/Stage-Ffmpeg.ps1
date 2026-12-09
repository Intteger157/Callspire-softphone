param(
    [Parameter(Mandatory)]
    [string]$ArchivePath,

    [Parameter(Mandatory)]
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ArchivePath).ProviderPath)
try {
    $binaries = @($archive.Entries | Where-Object { $_.FullName -match '(^|/)bin/ffmpeg\.exe$' })
    if ($binaries.Count -ne 1 -or $binaries[0].Length -eq 0) {
        throw "Expected one ffmpeg.exe in a bin directory in $ArchivePath."
    }

    $binary = $binaries[0]
    $packageRoot = $binary.FullName.Substring(0, $binary.FullName.Length - 'bin/ffmpeg.exe'.Length)
    $license = $archive.GetEntry("${packageRoot}LICENSE.txt") ?? $archive.GetEntry("${packageRoot}LICENSE")
    if (-not $license -or $license.Length -eq 0) {
        throw "FFmpeg license not found in $ArchivePath."
    }

    $destination = New-Item -ItemType Directory -Force -Path $OutputDirectory
    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($binary, (Join-Path $destination.FullName 'ffmpeg.exe'), $true)
    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($license, (Join-Path $destination.FullName 'LICENSE.txt'), $true)
    Write-Host ("Staged FFmpeg from {0} ({1:N1} MiB)" -f $binary.FullName, ($binary.Length / 1MB))
}
finally {
    $archive.Dispose()
}
