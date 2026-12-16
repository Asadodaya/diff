# Builds Diff's installer: installer\out\Diff-Setup-<version>.exe
# Publishes Diff with everything it needs (no separate .NET install on the person's PC), then runs Inno Setup.
param([string]$Version = "0.1.0")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$files = Join-Path $PSScriptRoot "out\files"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"; $env:DOTNET_NOLOGO = "1"
if (Test-Path $files) { Remove-Item $files -Recurse -Force }
# Each program is published on its own as self-contained, into the same folder.
foreach ($p in "RigDiff.Cli", "RigDiff.App", "RigDiff.Notifier") {
    dotnet publish (Join-Path $root "src\$p") -c Release -r win-x64 --self-contained true -p:Version=$Version -o $files -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "Publishing $p failed." }
}
dotnet build-server shutdown | Out-Null
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
# The beta terms and privacy notice still need a contact address before the beta.
if (Select-String -Path (Join-Path $PSScriptRoot "legal\*.txt") -Pattern "TO BE FILLED IN" -Quiet) {
    Write-Warning "The beta terms or privacy notice still have no contact address (TO BE FILLED IN). Fill it in before giving this setup to testers."
}
& $iscc /Q "/DAppVersion=$Version" (Join-Path $PSScriptRoot "Diff.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }
Get-Item (Join-Path $PSScriptRoot "out\Diff-Setup-$Version.exe") | Select-Object Name, @{n="MB";e={[math]::Round($_.Length/1MB,1)}}
