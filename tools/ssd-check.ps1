<#
  SSD write check  (Project X - first proof)

  What it does (read-only, changes nothing on your PC):
    1. Finds your NVIDIA driver version.
    2. Measures, while the PC sits idle, how much each app writes
       and how much actually reaches each drive (SSD / HDD).
    3. Watches NVIDIA's log file (nvlog.nvlgstg) to see how often it is rewritten.
    4. Reads your SSD's own health data (wear, temperature).
    5. Prints a plain-language result and saves it to your Desktop.

  How to run (as Administrator):
    powershell -ExecutionPolicy Bypass -File .\ssd-check.ps1
  Optional: -Minutes 20   (default is 10)
#>
param([int]$Minutes = 10)

$ErrorActionPreference = 'SilentlyContinue'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

function Format-Size([double]$bytes) {
    if ($bytes -ge 1GB) { return ('{0:N2} GB' -f ($bytes / 1GB)) }
    if ($bytes -ge 1MB) { return ('{0:N1} MB' -f ($bytes / 1MB)) }
    return ('{0:N0} KB' -f ($bytes / 1KB))
}

function Get-ProcWrites {
    $h = @{}
    Get-CimInstance Win32_Process | ForEach-Object {
        $h[[int]$_.ProcessId] = [pscustomobject]@{ Name = $_.Name; Bytes = [double]$_.WriteTransferCount }
    }
    return $h
}

function Get-DiskWrites {
    $h = @{}
    Get-CimInstance Win32_PerfRawData_PerfDisk_PhysicalDisk |
        Where-Object { $_.Name -ne '_Total' } |
        ForEach-Object { $h[$_.Name] = [double]$_.DiskWriteBytesPersec }
    return $h
}

$desktop = [Environment]::GetFolderPath('Desktop')
$reportPath = Join-Path $desktop ('ssd-check-{0}.txt' -f (Get-Date -Format 'yyyy-MM-dd_HHmm'))
Start-Transcript -Path $reportPath | Out-Null

Write-Host ''
Write-Host '=== SSD write check ===' -ForegroundColor Cyan
Write-Host ('Date: {0}' -f (Get-Date -Format 'dd MMM yyyy HH:mm'))
if (-not $isAdmin) {
    Write-Host 'Not running as Administrator: some apps and the SSD health data will be missing.' -ForegroundColor Yellow
}

# --- 1. NVIDIA driver -------------------------------------------------------
$nvVersion = 'not found'
$gpu = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -like '*NVIDIA*' } | Select-Object -First 1
if ($gpu -and $gpu.DriverVersion) {
    $digits = $gpu.DriverVersion -replace '\.', ''
    if ($digits.Length -ge 5) {
        $last5 = $digits.Substring($digits.Length - 5)
        $nvVersion = $last5.Substring(0, 3) + '.' + $last5.Substring(3, 2)
    }
    Write-Host ('Graphics card: {0}' -f $gpu.Name)
}
Write-Host ('NVIDIA driver: {0}' -f $nvVersion)

# --- 2. Drives ----------------------------------------------------------------
$disks = @(Get-PhysicalDisk | Select-Object DeviceId, FriendlyName, MediaType, Size)

# --- 3. Measure -----------------------------------------------------------
Write-Host ''
Write-Host ('Measuring for {0} minutes. Leave the PC alone (no games, downloads or videos) until it finishes.' -f $Minutes) -ForegroundColor Cyan

$nvlog = Join-Path $env:ProgramData 'NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg'
$nvlogExists = Test-Path $nvlog
$nvlogChanges = 0
$lastStamp = $null

$procBefore = Get-ProcWrites
$diskBefore = Get-DiskWrites
$start = Get-Date
$seconds = $Minutes * 60

while (((Get-Date) - $start).TotalSeconds -lt $seconds) {
    $elapsed = ((Get-Date) - $start).TotalSeconds
    $pct = [math]::Min(100, [int]($elapsed / $seconds * 100))
    Write-Progress -Activity 'Measuring drive writes (leave the PC idle)' -Status ('{0:N1} of {1} minutes' -f ($elapsed / 60), $Minutes) -PercentComplete $pct
    if ($nvlogExists) {
        $item = Get-Item -LiteralPath $nvlog
        if ($item) {
            $stamp = $item.LastWriteTimeUtc
            if ($lastStamp -and $stamp -ne $lastStamp) { $nvlogChanges++ }
            $lastStamp = $stamp
        }
    }
    Start-Sleep -Seconds 5
}
Write-Progress -Activity 'Measuring' -Completed

$procAfter = Get-ProcWrites
$diskAfter = Get-DiskWrites
$hours = ((Get-Date) - $start).TotalHours

# --- 4. Per-app writes ----------------------------------------------------
$rows = foreach ($procId in $procAfter.Keys) {
    $a = $procAfter[$procId]
    $b = $procBefore[$procId]
    $delta = if ($b) { $a.Bytes - $b.Bytes } else { $a.Bytes }
    if ($delta -lt 0) { $delta = 0 }
    [pscustomobject]@{ Name = $a.Name; Bytes = $delta }
}
$byApp = $rows | Group-Object Name | ForEach-Object {
    [pscustomobject]@{ Name = $_.Name; Bytes = ($_.Group | Measure-Object Bytes -Sum).Sum }
} | Sort-Object Bytes -Descending

$nv = $byApp | Where-Object { $_.Name -eq 'NVDisplay.Container.exe' } | Select-Object -First 1
$nvBytes = 0
if ($nv) { $nvBytes = $nv.Bytes }
$nvPerHour = $nvBytes / $hours

# --- 5. Result --------------------------------------------------------------
Write-Host ''
Write-Host '=== RESULT ===' -ForegroundColor Cyan
if (-not $nv) {
    Write-Host 'NVIDIA Display Container is not running, so it is not writing anything.' -ForegroundColor Green
} elseif ($nvPerHour -lt 100MB) {
    Write-Host ('OK: the NVIDIA driver writes about {0} per hour while idle. That is normal.' -f (Format-Size $nvPerHour)) -ForegroundColor Green
} elseif ($nvPerHour -lt 1GB) {
    Write-Host ('WORTH WATCHING: the NVIDIA driver writes about {0} per hour while idle. Higher than normal (healthy drivers: about 0.02 GB per hour).' -f (Format-Size $nvPerHour)) -ForegroundColor Yellow
} else {
    Write-Host ('PROBLEM: the NVIDIA driver writes about {0} per hour while idle. Healthy drivers write about 0.02 GB per hour.' -f (Format-Size $nvPerHour)) -ForegroundColor Red
    Write-Host ('That is roughly {0} per day if the PC idles 8 hours a day.' -f (Format-Size ($nvPerHour * 8))) -ForegroundColor Red
}
if ($nvlogExists) {
    Write-Host ('NVIDIA log file (nvlog.nvlgstg) was rewritten {0} times during the test.' -f $nvlogChanges)
} else {
    Write-Host 'NVIDIA log file (nvlog.nvlgstg) not found on this PC.'
}

Write-Host ''
Write-Host 'Apps that wrote the most (what each app asked Windows to write):' -ForegroundColor Cyan
$byApp | Select-Object -First 10 | ForEach-Object {
    Write-Host ('  {0,-34} {1,12}   (~{2} per hour)' -f $_.Name, (Format-Size $_.Bytes), (Format-Size ($_.Bytes / $hours)))
}

Write-Host ''
Write-Host 'What actually reached each drive:' -ForegroundColor Cyan
foreach ($name in $diskAfter.Keys) {
    $delta = $diskAfter[$name] - $diskBefore[$name]
    if ($delta -lt 0) { $delta = 0 }
    $num = ($name -split ' ')[0]
    $d = $disks | Where-Object { [string]$_.DeviceId -eq $num } | Select-Object -First 1
    $label = $name
    if ($d) { $label = '{0} ({1}, {2:N0} GB, drive {3})' -f $d.FriendlyName, $d.MediaType, ($d.Size / 1GB), $name }
    Write-Host ('  {0}' -f $label)
    Write-Host ('      {0} during the test   (~{1} per hour)' -f (Format-Size $delta), (Format-Size ($delta / $hours)))
}

# --- 6. SSD health ----------------------------------------------------------
Write-Host ''
Write-Host 'Drive health (from the drives themselves):' -ForegroundColor Cyan
if ($isAdmin) {
    Get-PhysicalDisk | ForEach-Object {
        $pd = $_
        $r = $pd | Get-StorageReliabilityCounter
        $wear = 'not reported'
        if ($r -and $r.Wear -ne $null) { $wear = '{0}% used' -f $r.Wear }
        $temp = 'not reported'
        if ($r -and $r.Temperature) { $temp = '{0} C' -f $r.Temperature }
        $hrs = 'not reported'
        if ($r -and $r.PowerOnHours) { $hrs = '{0:N0}' -f $r.PowerOnHours }
        Write-Host ('  {0} ({1}): life used {2}, temperature {3}, hours powered on {4}' -f $pd.FriendlyName, $pd.MediaType, $wear, $temp, $hrs)
    }
} else {
    Write-Host '  Run as Administrator to see this.'
}

Write-Host ''
Write-Host ('Measured for {0:N1} minutes. Numbers per hour are estimates from that window.' -f ($hours * 60))
Stop-Transcript | Out-Null
Write-Host ''
Write-Host ('Saved this report to: {0}' -f $reportPath) -ForegroundColor Cyan
Write-Host 'Paste it back to Claude.'
