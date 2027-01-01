[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$RepositoryRoot,
    [Parameter(Mandatory)]
    [string]$SourceStagingPath,
    [Parameter(Mandatory)]
    [string]$DestinationPath
)

$ErrorActionPreference = 'Stop'
$repositoryRootPath = [IO.Path]::GetFullPath($RepositoryRoot)
$sourceStagingFullPath = [IO.Path]::GetFullPath($SourceStagingPath)
$destinationFullPath = [IO.Path]::GetFullPath($DestinationPath)
$excludedSegments = @('.git', '.worktrees', '.superpowers', 'artifacts', 'bin', 'obj', 'TestResults', 'node_modules', '.hyperframes', 'renders')
$repositoryPrefix = $repositoryRootPath.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$minimumZipTimestamp = [datetime]'1980-01-01T00:00:00Z'
$maximumZipTimestamp = [datetime]'2107-12-31T23:59:58Z'

if (Test-Path -LiteralPath $sourceStagingFullPath) {
    throw "Source staging path already exists: $sourceStagingFullPath"
}
if (Test-Path -LiteralPath $destinationFullPath) {
    throw "Destination archive already exists: $destinationFullPath"
}

New-Item -ItemType Directory -Path $sourceStagingFullPath | Out-Null
# Only stage the desktop app sources. Do not walk past releases, video
# projects, website downloads or generated build trees just to skip them.
function Get-SourceFiles([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        # In a linked Git worktree .git is a hidden file, not a folder.
        if ($excludedSegments -contains $item.Name -or $item.Name -like 'GitHub-Upload-v*') { continue }
        if ($item.PSIsContainer) {
            if ($Directory -eq $repositoryRootPath -and $item.Name -notin @('src','tests','build','docs','assets','licenses','plugins-sdk')) { continue }
            Get-SourceFiles $item.FullName
        }
        elseif ($item.Extension -ne '.log' -and ($Directory -ne $repositoryRootPath -or
            $item.Name -in @('.gitignore','LICENSE','NuGet.Config') -or $item.Extension -in @('.sln','.md','.txt'))) { $item }
    }
}

foreach ($file in Get-SourceFiles $repositoryRootPath) {
    if ($file.Name.Equals('desktop.ini', [StringComparison]::OrdinalIgnoreCase)) { continue }
    if (-not $file.FullName.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Source file resolved outside repository root: $($file.FullName)"
    }

    $relative = $file.FullName.Substring($repositoryPrefix.Length)
    $destination = Join-Path $sourceStagingFullPath $relative
    $destinationDirectory = Split-Path -Parent $destination
    if (-not (Test-Path -LiteralPath $destinationDirectory)) {
        New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
    }
    Copy-Item -LiteralPath $file.FullName -Destination $destination

    $copiedFile = Get-Item -LiteralPath $destination -Force
    if ($copiedFile.LastWriteTimeUtc -lt $minimumZipTimestamp) {
        $copiedFile.LastWriteTimeUtc = $minimumZipTimestamp
    }
    elseif ($copiedFile.LastWriteTimeUtc -gt $maximumZipTimestamp) {
        $copiedFile.LastWriteTimeUtc = $maximumZipTimestamp
    }
}

Compress-Archive -Path (Join-Path $sourceStagingFullPath '*') -DestinationPath $destinationFullPath -CompressionLevel Optimal
