# Executes only the project's own, freshly built ZIPs. Never point this at an untrusted download.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Archive,
    [switch] $Compact
)

$ErrorActionPreference = 'Stop'
$executable = if ($IsWindows) { 'Iseberg.exe' } else { 'Iseberg' }

function Test-IsebergRuntime([string] $Path, [switch] $MissingPowerShell) {
    $start = [Diagnostics.ProcessStartInfo]::new($Path)
    $start.WorkingDirectory = Split-Path -LiteralPath $Path
    $start.ArgumentList.Add('--check-runtime')
    if ($MissingPowerShell) {
        $start.Environment['ISEBERG_PSHOME'] = Join-Path $start.WorkingDirectory 'missing-powershell'
    }
    $expected = if ($MissingPowerShell) { 'ISEBERG_PSHOME' } else { 'Iseberg runtime check passed:' }
    & (Join-Path $PSScriptRoot 'Invoke-IsebergCheck.ps1') -StartInfo $start -Name 'Published runtime' -ExpectedText $expected -ExpectFailure:$MissingPowerShell
}

$extracted = [IO.Directory]::CreateTempSubdirectory('Iseberg verification ').FullName
try {
    $zip = (Get-Item -LiteralPath $Archive).FullName
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
    $required = @($executable)
    if ($Compact) {
        $files = @(Get-ChildItem -LiteralPath $extracted -Recurse -Force -File)
        if ($files.Count -ne 1) { throw "The compact ZIP must contain exactly one file. Found $($files.Count)." }
    }
    else {
        $required += @('Iseberg.dll', 'Iseberg.Core.dll', 'Iseberg.Editor.dll', 'Iseberg.runtimeconfig.json',
                       'Iseberg.deps.json', 'LICENSE')
        if ($IsWindows) { $required += 'pwsh_ise.cmd' }
    }
    foreach ($name in $required) {
        $file = [IO.FileInfo]::new((Join-Path $extracted $name))
        if (-not $file.Exists -or $file.Length -eq 0) {
            throw "Missing or empty distribution file '$name' in $Archive."
        }
    }
    $app = Join-Path $extracted $executable
    Test-IsebergRuntime -Path $app
    if ($Compact) { Test-IsebergRuntime -Path $app -MissingPowerShell }
    Write-Host "Verified extracted distribution $([IO.Path]::GetFileName($zip))"
}
finally {
    Remove-Item -LiteralPath $extracted -Force -Recurse
}
