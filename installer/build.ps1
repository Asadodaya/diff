# Builds Diff's installer: installer\out\Diff-Setup-<version>.exe
# Publishes Diff with everything it needs (no separate .NET install on the person's PC), then runs Inno Setup.
param([string]$Version = "0.1.0")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$files = Join-Path $PSScriptRoot "out\files"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"; $env:DOTNET_NOLOGO = "1"
if (Test-Path $files) { Remove-Item $files -Recurse -Force }
# Each program is published on its own as self-contained, into the same folder. The notifier goes first: it uses
# fewer libraries, so the others' newer copies of shared files replace its older ones, never the other way round
# (0.3.17 and the first 0.3.18 build shipped an older System.Diagnostics.EventLog.dll and the service couldn't start).
foreach ($p in "RigDiff.Notifier", "RigDiff.Cli", "RigDiff.App") {
    dotnet publish (Join-Path $root "src\$p") -c Release -r win-x64 --self-contained true -p:Version=$Version -o $files -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "Publishing $p failed." }
}
# Every library each program expects must be in the folder, at least at the version it expects. Where publishing
# left an older copy (the Windows desktop runtime's own), put back the package's copy from the NuGet cache; then check.
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME ".nuget\packages" }
foreach ($fix in 1, 2) {
$wrong = foreach ($deps in Get-ChildItem $files -Filter *.deps.json) {
    $targets = (Get-Content $deps.FullName -Raw | ConvertFrom-Json).targets
    foreach ($target in $targets.PSObject.Properties) {
        foreach ($lib in $target.Value.PSObject.Properties) {
            $runtime = $lib.Value.runtime
            if (-not $runtime) { continue }
            foreach ($file in $runtime.PSObject.Properties) {
                $want = $file.Value.assemblyVersion
                if (-not $want) { continue }
                $path = Join-Path $files (Split-Path $file.Name -Leaf)
                if (-not (Test-Path $path)) { "$($deps.Name): $(Split-Path $file.Name -Leaf) is missing"; continue }
                $have = [Reflection.AssemblyName]::GetAssemblyName($path).Version
                if ($have -lt [Version]$want) {
                    $source = Join-Path $nuget (Join-Path $lib.Name.ToLowerInvariant() $file.Name)
                    if ($fix -eq 1 -and (Test-Path $source)) { Copy-Item $source $path -Force; continue }
                    "$($deps.Name): $(Split-Path $file.Name -Leaf) is $have, needs $want"
                }
            }
        }
    }
}
if ($fix -eq 2 -and $wrong) { throw "Some programs would not start:`n$($wrong -join "`n")" }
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
