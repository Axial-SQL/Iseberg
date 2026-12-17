param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string] $Runtime,
    [ValidateNotNullOrEmpty()]
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string] $Version,
    [switch] $SignCompact
)

$ErrorActionPreference = 'Stop'
$versionArguments = @()
$name = "Iseberg-$Runtime"
if ($Version) {
    $versionArguments = @("-p:Version=$Version")
    $name = "Iseberg-$Version-$Runtime"
}
$root = Split-Path $PSScriptRoot
$project = Join-Path (Join-Path $root 'src') 'Iseberg'
$destination = Join-Path $root 'publish'
$staging = Join-Path $destination (".staging-$Runtime-" + [guid]::NewGuid().ToString('N'))
$executable = if ($Runtime.StartsWith('win-')) { 'Iseberg.exe' } else { 'Iseberg' }

function New-DistributionArchive([string] $Directory, [string] $Path) {
    $temporary = "$Path.tmp"
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($Directory, $temporary)
        if (-not $Runtime.StartsWith('win-')) {
            $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Update)
            try {
                # Preserve Unix execute permissions when extracting either ZIP.
                $zip.GetEntry($executable).ExternalAttributes = (0x81ed -shl 16)
            }
            finally { $zip.Dispose() }
        }
        Move-Item -LiteralPath $temporary -Destination $Path -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    }
}

New-Item -ItemType Directory -Path $staging -Force | Out-Null
Push-Location $root
try {
    $full = Join-Path $staging 'full'
    $compact = Join-Path $staging 'compact'
    & dotnet publish $project -c Release -r $Runtime --self-contained true -o $full --verbosity minimal @versionArguments
    if ($LASTEXITCODE -ne 0) { throw "Full publish failed with exit code $LASTEXITCODE." }
    & dotnet publish $project -c Release -r $Runtime -p:PublishProfile=Compact -o $compact --verbosity minimal @versionArguments
    if ($LASTEXITCODE -ne 0) { throw "Compact publish failed with exit code $LASTEXITCODE." }

    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $full
    if ($SignCompact) {
        & (Join-Path $PSScriptRoot 'Sign-Windows.ps1') -Path (Join-Path $compact $executable)
    }
    $fullZip = Join-Path $staging "$name.zip"
    $compactZip = Join-Path $staging "$name-compact.zip"
    New-DistributionArchive $full $fullZip
    New-DistributionArchive $compact $compactZip
    & (Join-Path $PSScriptRoot 'Test-Distribution.ps1') -Archive $fullZip
    & (Join-Path $PSScriptRoot 'Test-Distribution.ps1') -Archive $compactZip -Compact
    if ((Get-Item $compactZip).Length -ge (Get-Item $fullZip).Length) {
        throw 'Compact ZIP must be smaller than the bundled PowerShell ZIP.'
    }
    foreach ($archive in @($fullZip, $compactZip)) {
        $target = Join-Path $destination ([IO.Path]::GetFileName($archive))
        Move-Item -LiteralPath $archive -Destination $target -Force -PassThru | Select-Object Name, Length
    }
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
