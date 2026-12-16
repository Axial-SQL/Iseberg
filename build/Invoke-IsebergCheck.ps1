# A GUI process may return zero without ever reaching the end of its smoke test.
# Require the expected output as well as the exit status and time out hangs.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [Diagnostics.ProcessStartInfo] $StartInfo,
    [Parameter(Mandatory)] [string] $Name,
    [Parameter(Mandatory)] [string] $ExpectedText,
    [switch] $ExpectFailure,
    [ValidateRange(1, 300)] [int] $TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
$StartInfo.UseShellExecute = $false
$StartInfo.RedirectStandardOutput = $true
$StartInfo.RedirectStandardError = $true
$process = [Diagnostics.Process]::Start($StartInfo)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        $process.Kill($true)
        [void] $process.WaitForExit(5000)
        throw "$Name did not finish within $TimeoutSeconds seconds."
    }
    $text = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
    if (($process.ExitCode -ne 0) -ne $ExpectFailure.IsPresent -or -not $text.Contains($ExpectedText)) {
        throw "$Name failed (exit $($process.ExitCode)). $text"
    }
    if ($ExpectFailure) { Write-Host "$Name rejected the invalid configuration as expected." }
    else { Write-Host $text.Trim() }
}
finally { $process.Dispose() }
