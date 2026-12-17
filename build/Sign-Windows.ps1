[CmdletBinding()]
param([Parameter(Mandatory)][string] $Path)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Authenticode signing requires Windows.' }
$file = Get-Item -LiteralPath $Path
$tool = Join-Path $env:RUNNER_TEMP 'sign-tools' 'sign.exe'
& $tool code artifact-signing $file.FullName `
    --azure-credential-type azure-cli `
    --artifact-signing-endpoint $env:ARTIFACT_SIGNING_ENDPOINT `
    --artifact-signing-account $env:ARTIFACT_SIGNING_ACCOUNT `
    --artifact-signing-certificate-profile $env:ARTIFACT_SIGNING_PROFILE `
    --file-digest sha256 `
    --timestamp-url 'http://timestamp.acs.microsoft.com/' `
    --timestamp-digest sha256
if ($LASTEXITCODE -ne 0) { throw "Signing failed for $Path (exit $LASTEXITCODE)." }

$signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode' -or
    !$signature.SignerCertificate -or !$signature.TimeStamperCertificate) {
    throw "Expected a valid timestamped Authenticode signature on $Path. Status: $($signature.Status)"
}
Write-Host "Verified $($file.Name) signed by $($signature.SignerCertificate.Subject)"
