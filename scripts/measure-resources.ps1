# measure-resources.ps1 - samples Mimi's RAM/GPU while you use the app.
#
# Run it, then use the app in the scenario you want to measure (for WP4: open a chat in 2D
# mode first, leave it, then try 3D / minimized / Workspace). Every sample is one CSV row per
# process: working set, private bytes, CPU%, GPU 3D utilization and dedicated GPU memory.
#
#   powershell -ExecutionPolicy Bypass -File scripts/measure-resources.ps1 `
#     -Label 2d-chat -Note "chat open, 2D stage" -Seconds 120 -OutFile docs/perf-2d.csv
#
# GPU numbers come from the Windows GPU performance counters (aggregated per process id);
# they are read through CIM so a Thai/other localized Windows still works. If the counters
# are unavailable the run continues with RAM/CPU only and says so.

[CmdletBinding()]
param(
  [int]$Seconds = 120,
  [int]$IntervalSeconds = 2,
  [string]$OutFile = '',
  [string]$Label = 'measure',
  [string]$Note = '',
  [string[]]$ProcessNames = @('Mimi', 'msedgewebview2', 'node', 'firefox'),
  [switch]$NoGpu,
  [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

if (-not $OutFile) {
  $OutFile = Join-Path (Get-Location) ("perf-{0}-{1}.csv" -f $Label, (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$OutDir = Split-Path -Parent $OutFile
if (-not $OutDir) { $OutDir = (Get-Location).Path }
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

$Fields = @('Time', 'ElapsedSeconds', 'Label', 'Note', 'Tree', 'Process', 'Role', 'Pid', 'WorkingSetMB', 'PrivateMB', 'CpuPercent', 'Gpu3DPercent', 'GpuDedicatedMB', 'MimiPath', 'MimiVersion')
$Rows = [System.Collections.Generic.List[object]]::new()
$CmdLines = @{}
$Parents = @{}
$PreviousCpu = @{}
$PreviousAt = $null
$Start = Get-Date
$Deadline = $Start.AddSeconds($Seconds)
$Writer = [System.IO.StreamWriter]::new((Join-Path (Resolve-Path -LiteralPath $OutDir).Path (Split-Path -Leaf $OutFile)), $false)
$Writer.WriteLine(($Fields -join ','))

function Get-Role([string]$processName, [int]$processId) {
  Ensure-ProcessInfo $processId
  if ($processName -eq 'msedgewebview2') {
    $cmd = [string]$CmdLines[$processId]
    if ($cmd -match '--type=([A-Za-z0-9-]+)') { return $Matches[1] }
    return 'browser'
  }
  if ($processName -eq 'node') {
    # The parent may have exited between the snapshot and now: its id can be null/unknown.
    $parentId = $Parents[$processId]
    $parent = ''
    if ($parentId) {
      Ensure-ProcessInfo $parentId
      $parent = [string]$CmdLines[$parentId]
    }
    if ($parent -match 'Mimi') { return 'pc-agent' }
    return 'node'
  }
  if ($processName -eq 'Mimi') { return 'app' }
  if ($processName -eq 'firefox') { return 'browser' }
  return $processName
}

# Command lines and parents are cached per process id; they only matter for naming a role
# and for saying whether a process belongs to Mimi's tree or to another app (e.g. SearchHost).
function Ensure-ProcessInfo([int]$processId) {
  if ($CmdLines.ContainsKey($processId)) { return }
  $info = Get-CimInstance Win32_Process -Filter "ProcessId=$processId" -ErrorAction SilentlyContinue
  if ($info) {
    $CmdLines[$processId] = [string]$info.CommandLine
    $Parents[$processId] = [int]$info.ParentProcessId
  } else {
    $CmdLines[$processId] = ''
    $Parents[$processId] = 0
  }
}

function Test-MimiTree([int]$processId, [hashtable]$mimiPids) {
  $seen = @{}
  $current = $processId
  while ($current -gt 4 -and -not $seen.ContainsKey($current)) {
    if ($mimiPids.ContainsKey($current)) { return $true }
    $seen[$current] = $true
    Ensure-ProcessInfo $current
    $parent = $Parents[$current]
    if (-not $parent -or $parent -eq $current) { break }
    $current = $parent
  }
  return $false
}

function Read-Gpu() {
  $result = @{ utilization = @{}; memory = @{}; ok = $false }
  if ($NoGpu) { return $result }
  try {
    foreach ($row in Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -ErrorAction Stop) {
      if ($row.Name -notmatch 'pid_(\d+)') { continue }
      $processId = [int]$Matches[1]
      if ($row.Name -notmatch 'engtype_3D') { continue }
      $result.utilization[$processId] = [double]($result.utilization[$processId]) + [double]$row.UtilizationPercentage
    }
    foreach ($row in Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory -ErrorAction Stop) {
      if ($row.Name -notmatch 'pid_(\d+)') { continue }
      $processId = [int]$Matches[1]
      $result.memory[$processId] = [double]($result.memory[$processId]) + [double]$row.DedicatedUsage
    }
    $result.ok = $true
  } catch {
    if (-not $Quiet) { Write-Warning "GPU counters unavailable: $($_.Exception.Message)" }
  }
  return $result
}

function Csv-Cell($value) {
  $text = [string]$value
  if ($text -match '[",\r\n]') { return '"' + $text.Replace('"', '""') + '"' }
  return $text
}

if (-not $Quiet) {
  Write-Host "measuring $($ProcessNames -join ', ') for $Seconds s every $IntervalSeconds s -> $OutFile"
  Write-Host 'use the app now; Ctrl+C still keeps the rows written so far'
}

$sample = 0
try {
  while ((Get-Date) -lt $Deadline) {
    $sampleStart = Get-Date
    $gpu = Read-Gpu

    # One snapshot per round: roles and Mimi's tree are read from the same list, so a short-lived
    # process cannot be in one and missing from the other.
    $processes = @(Get-Process -Name $ProcessNames -ErrorAction SilentlyContinue | Sort-Object ProcessName, Id)
    $mimiPids = @{}
    foreach ($process in $processes) {
      Ensure-ProcessInfo $process.Id
      if ($process.ProcessName -eq 'Mimi') { $mimiPids[$process.Id] = $true }
    }
    # Which Mimi.exe these numbers belong to (path and version), kept with every row.
    $mimiPaths = @($processes | Where-Object { $_.ProcessName -eq 'Mimi' } | ForEach-Object { try { $_.Path } catch { $null } } | Where-Object { $_ } | Select-Object -Unique)
    $MimiPath = $mimiPaths -join '; '
    $MimiVersion = @($mimiPaths | ForEach-Object { try { (Get-Item -LiteralPath $_).VersionInfo.ProductVersion } catch { '?' } }) -join '; '

    $elapsed = ((Get-Date) - $Start).TotalSeconds
    $at = Get-Date
    foreach ($process in $processes) {
      try {
        $role = Get-Role $process.ProcessName $process.Id
        $tree = if (Test-MimiTree $process.Id $mimiPids) { 'mimi' } else { 'other' }
        $cpuPercent = ''
        if ($PreviousAt -and $PreviousCpu.ContainsKey($process.Id)) {
          $deltaSeconds = ($at - $PreviousAt).TotalSeconds
          if ($deltaSeconds -gt 0) { $cpuPercent = [math]::Round((($process.CPU - $PreviousCpu[$process.Id]) / $deltaSeconds) * 100, 1) }
        }
        $PreviousCpu[$process.Id] = $process.CPU
        $gpu3d = if ($gpu.ok) { [math]::Round([double]($gpu.utilization[$process.Id]), 1) } else { '' }
        $gpuMem = if ($gpu.ok) { [math]::Round([double]($gpu.memory[$process.Id]) / 1MB, 1) } else { '' }

        $row = [pscustomobject]@{
          Time                = $at.ToString('yyyy-MM-dd HH:mm:ss')
          ElapsedSeconds      = [math]::Round($elapsed, 1)
          Label               = $Label
          Note                = $Note
          Tree                = $tree
          Process             = $process.ProcessName
          Role                = $role
          Pid                 = $process.Id
          WorkingSetMB        = [math]::Round($process.WorkingSet64 / 1MB, 1)
          PrivateMB           = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
          CpuPercent          = $cpuPercent
          Gpu3DPercent        = $gpu3d
          GpuDedicatedMB      = $gpuMem
          MimiPath            = $MimiPath
          MimiVersion         = $MimiVersion
        }
        $Rows.Add($row)
        $Writer.WriteLine((($Fields | ForEach-Object { Csv-Cell $row.$_ }) -join ','))
      } catch {
        # A process that exited between the snapshot and the read must not end the whole run.
        if (-not $Quiet) { Write-Warning "skipped $($process.ProcessName) $($process.Id): $($_.Exception.Message)" }
      }
    }
    $Writer.Flush()
    $PreviousAt = $at
    $sample += 1

    $spent = ((Get-Date) - $sampleStart).TotalSeconds
    $wait = $IntervalSeconds - $spent
    if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]($wait * 1000)) }
  }
} finally {
  $Writer.Dispose()

  # Summary from the samples just taken (peaks, and the last total) - printed even after Ctrl+C.
  $summary = @{}
  foreach ($row in $Rows) {
    $key = "$($row.Tree)/$($row.Process)/$($row.Role)"
    if (-not $summary.ContainsKey($key)) {
      $summary[$key] = [pscustomobject]@{ Tree = $row.Tree; Process = $row.Process; Role = $row.Role; PeakPrivateMB = 0; PeakGpu3D = 0; PeakGpuMB = 0; LastPrivateMB = 0 }
    }
    $entry = $summary[$key]
    $entry.PeakPrivateMB = [math]::Max($entry.PeakPrivateMB, $row.PrivateMB)
    if ($row.Gpu3DPercent -ne '') { $entry.PeakGpu3D = [math]::Max($entry.PeakGpu3D, [double]$row.Gpu3DPercent) }
    if ($row.GpuDedicatedMB -ne '') { $entry.PeakGpuMB = [math]::Max($entry.PeakGpuMB, [double]$row.GpuDedicatedMB) }
    $entry.LastPrivateMB = $row.PrivateMB
  }
  $last = ($Rows | Group-Object ElapsedSeconds | Sort-Object { [double]$_.Name } | Select-Object -Last 1).Group
  if (-not $Quiet) {
    Write-Host ''
    if ($last) {
      $total = $last | Measure-Object PrivateMB -Sum
      $mimiTotal = $last | Where-Object Tree -eq 'mimi' | Measure-Object PrivateMB -Sum
      Write-Host ("{0}: {1} samples, {2} rows, {3:N1} MB private at the end ({4:N1} MB in Mimi's tree)" -f $Label, $sample, $Rows.Count, [double]$total.Sum, [double]$mimiTotal.Sum)
    } else {
      Write-Host ("{0}: no samples" -f $Label)
    }
    Write-Host ("Mimi: {0} (version {1})" -f ($(if ($MimiPath) { $MimiPath } else { 'not running' })), $(if ($MimiVersion) { $MimiVersion } else { '-' }))
    $summary.Values | Sort-Object Tree, Process, Role | Format-Table Tree, Process, Role, LastPrivateMB, PeakPrivateMB, PeakGpu3D, PeakGpuMB -AutoSize | Out-String | Write-Host
  }
}
