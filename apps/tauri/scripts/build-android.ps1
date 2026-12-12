#Requires -Version 5.1
<#
.SYNOPSIS
  One-step arm64 Android release build for apps/tauri, working around the Windows
  symlink failure of `tauri android build` (no Developer Mode needed).

.DESCRIPTION
  Steps: npm run sync-ui -> npx tauri android build --apk --target aarch64
  (its final symlink step is allowed to fail) -> copy libmimi_tauri_lib.so into
  jniLibs/arm64-v8a -> gradlew :app:assembleArm64Release -x rustBuildArm64Release
  -> zipalign -p 4 -> apksigner sign.

  Signing values are read from the environment and never written to a file or
  printed:
    MIMI_ANDROID_KEYSTORE           keystore path (a real release key)
    MIMI_ANDROID_KEYSTORE_PASSWORD  keystore password   (prompted when missing)
    MIMI_ANDROID_KEY_ALIAS          key alias           (required with MIMI_ANDROID_KEYSTORE)
    MIMI_ANDROID_KEY_PASSWORD       key password       (defaults to the keystore password)
  When MIMI_ANDROID_KEYSTORE is not set the script signs with a throwaway debug
  keystore and prints a warning that the APK is not a release build.

  Toolchain variables honoured when set: JAVA_HOME, ANDROID_HOME/ANDROID_SDK_ROOT,
  NDK_HOME, GRADLE_USER_HOME. The NDK is auto-detected under the SDK when NDK_HOME
  is unset.

.PARAMETER OutFile
  Signed APK path. Default: out/mimi-tauri-<version>-arm64-<timestamp>.apk

.PARAMETER UnsignedOnly
  Stop after zipalign and keep the unsigned aligned APK (no keystore needed).

.EXAMPLE
  $env:ANDROID_HOME = 'P:\Android\Sdk'
  $env:JAVA_HOME = 'C:\Program Files\Microsoft\jdk-17.0.21.21-hotspot'
  $env:GRADLE_USER_HOME = 'P:\Android\gradle'
  .\scripts\build-android.ps1
#>
param(
  [string]$OutFile,
  [switch]$UnsignedOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Write-Step([string]$Text) {
  Write-Host ''
  Write-Host "==> $Text" -ForegroundColor Cyan
}

function Write-Note([string]$Text) {
  Write-Host "    $Text" -ForegroundColor DarkGray
}

function Assert-LastExit([string]$What) {
  if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE)." }
}

function Read-Secret([string]$Prompt) {
  if ([Console]::IsInputRedirected) {
    throw "$Prompt (no console to prompt on; set the matching MIMI_ANDROID_* variable instead)."
  }
  $secure = Read-Host -Prompt $Prompt -AsSecureString
  $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
  try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
  finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Find-Command([string]$Name, [string[]]$Candidates) {
  foreach ($candidate in $Candidates) {
    if ($candidate -and (Test-Path $candidate)) { return $candidate }
  }
  $command = Get-Command $Name -ErrorAction SilentlyContinue
  if ($command) { return $command.Source }
  return $null
}

# The same closing summary for every mode (signed or -UnsignedOnly): the APK, when it was built and
# the UI hash it was built from, so a build made while packages/ui was changing is never mistaken
# for a releasable one.
function Write-BuildSummary([string]$ApkPath, [string]$Label, [bool]$DebugKey) {
  $finishedAt = Get-Date
  $duration = $finishedAt - $startedAt
  $apkInfo = Get-Item $ApkPath
  $uiHashAfter = if (Test-Path $UiAppJs) { (Get-FileHash -Algorithm SHA256 $UiAppJs).Hash } else { 'missing' }
  Write-Host ''
  Write-Host "Done ($Label)." -ForegroundColor Green
  Write-Host ("  APK:     {0}" -f $apkInfo.FullName)
  Write-Host ("  size:    {0:N0} bytes" -f $apkInfo.Length)
  Write-Host ("  built:   {0:yyyy-MM-dd HH:mm:ss} (took {1:hh\:mm\:ss})" -f $finishedAt, $duration)
  Write-Host ("  ui hash: {0}" -f $uiHashAfter)
  if ($uiHashAfter -ne $uiHash) {
    Write-Warning 'packages/ui/app.js changed during the build; do not treat this APK as a release.'
  }
  if ($DebugKey) {
    Write-Warning 'Signed with a throwaway debug key - NOT a release build.'
  }
}

$startedAt = Get-Date
$AppDir = Split-Path -Parent $PSScriptRoot          # apps/tauri
$RepoRoot = Resolve-Path (Join-Path $AppDir '..\..')
$AndroidDir = Join-Path $AppDir 'src-tauri\gen\android'
$Gradlew = Join-Path $AndroidDir 'gradlew.bat'
$SoPath = Join-Path $AppDir 'src-tauri\target\aarch64-linux-android\release\libmimi_tauri_lib.so'
$JniDir = Join-Path $AndroidDir 'app\src\main\jniLibs\arm64-v8a'
$TauriProperties = Join-Path $AndroidDir 'app\tauri.properties'
$UiAppJs = Join-Path $RepoRoot 'packages\ui\app.js'
$OutDir = Join-Path $AppDir 'out'

# --- toolchain -------------------------------------------------------------
$androidHome = $env:ANDROID_HOME
if (-not $androidHome) { $androidHome = $env:ANDROID_SDK_ROOT }
if (-not $androidHome) {
  $localProperties = Join-Path $AndroidDir 'local.properties'
  if (Test-Path $localProperties) {
    $sdkLine = Get-Content $localProperties | Where-Object { $_ -match '^\s*sdk\.dir\s*=' } | Select-Object -First 1
    if ($sdkLine) {
      $androidHome = ($sdkLine -replace '^\s*sdk\.dir\s*=\s*', '').Trim()
      $androidHome = $androidHome -replace '\\:', ':' -replace '\\\\', '\'
    }
  }
}
if (-not $androidHome -or -not (Test-Path $androidHome)) {
  throw 'Android SDK not found. Set ANDROID_HOME (for example P:\Android\Sdk).'
}
$env:ANDROID_HOME = $androidHome

if (-not $env:NDK_HOME) {
  $ndkRoot = Join-Path $androidHome 'ndk'
  if (Test-Path $ndkRoot) {
    $latestNdk = Get-ChildItem $ndkRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1
    if ($latestNdk) { $env:NDK_HOME = $latestNdk.FullName }
  }
}
if (-not $env:NDK_HOME -or -not (Test-Path $env:NDK_HOME)) {
  throw 'Android NDK not found. Set NDK_HOME (for example P:\Android\Sdk\ndk\27.2.12479018).'
}

if (-not $env:JAVA_HOME) {
  $java = Get-Command java -ErrorAction SilentlyContinue
  if (-not $java) { throw 'Java not found. Set JAVA_HOME to a JDK 17 install.' }
  Write-Note "JAVA_HOME is not set; using $($java.Source)"
}

$buildToolsRoot = Join-Path $androidHome 'build-tools'
if (-not (Test-Path $buildToolsRoot)) { throw "No build-tools under $androidHome." }
$buildTools = Get-ChildItem $buildToolsRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1
if (-not $buildTools) { throw "No build-tools versions under $buildToolsRoot." }
$zipalign = Find-Command 'zipalign' @(
  (Join-Path $buildTools.FullName 'zipalign.exe'),
  (Join-Path $buildToolsRoot '34.0.0\zipalign.exe'))
$apksigner = Find-Command 'apksigner' @(
  (Join-Path $buildTools.FullName 'apksigner.bat'),
  (Join-Path $buildToolsRoot '34.0.0\apksigner.bat'))
if (-not $zipalign) { throw 'zipalign.exe not found in the Android build-tools.' }

if (-not (Test-Path $Gradlew)) { throw "gradlew.bat not found at $Gradlew." }

# The UI hash is recorded so a build made while packages/ui is being edited
# cannot be mistaken for a releasable one.
$uiHash = if (Test-Path $UiAppJs) { (Get-FileHash -Algorithm SHA256 $UiAppJs).Hash } else { 'missing' }
Write-Host "packages/ui/app.js SHA-256: $uiHash" -ForegroundColor Yellow
Write-Host "started: $($startedAt.ToString('yyyy-MM-dd HH:mm:ss'))"

# --- 1. sync-ui ------------------------------------------------------------
Write-Step '1/6 npm run sync-ui'
Push-Location $AppDir
try {
  & npm.cmd run sync-ui
  Assert-LastExit 'sync-ui'
} finally {
  Pop-Location
}

# --- 2. tauri android build (symlink step may fail on Windows) -------------
Write-Step '2/6 tauri android build --apk --target aarch64 (symlink failure tolerated)'
$tauriStart = Get-Date
if (Test-Path $SoPath) {
  # Delete the previous library first: if this build fails before the symlink step, the old .so
  # (with the old UI inside it) must not be copied and reported as if it were new.
  Write-Note ("removing the previous .so (built {0:yyyy-MM-dd HH:mm:ss})" -f (Get-Item $SoPath).LastWriteTime)
  Remove-Item -Force $SoPath
}
$tauriLog = Join-Path $OutDir ("tauri-build-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + ".log")
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
Push-Location $AppDir
$previousEap = $ErrorActionPreference
try {
  # Native stderr through a pipeline becomes an ErrorRecord; with EAP Stop that would abort even
  # for the expected symlink failure. Redirect everything to a log and inspect it afterwards.
  $ErrorActionPreference = 'Continue'
  & npx.cmd tauri android build --apk --target aarch64 *> $tauriLog
  $tauriExit = $LASTEXITCODE
} finally {
  $ErrorActionPreference = $previousEap
  Pop-Location
}
$tauriText = if (Test-Path $tauriLog) { Get-Content -LiteralPath $tauriLog -Raw } else { '' }
if ($tauriText) { Write-Host $tauriText }
$symlinkFailure = $tauriText -match 'Failed to create a symbolic link'
if ($tauriExit -ne 0 -and -not $symlinkFailure) {
  throw "tauri android build failed (exit $tauriExit) for a reason other than the Windows symlink step; see $tauriLog and the output above."
}
if ($tauriExit -ne 0) {
  Write-Warning "tauri android build exited $tauriExit at the symlink step (expected on Windows); continuing with the manual copy."
}
if (-not (Test-Path $SoPath)) {
  throw "Rust library was not produced at $SoPath. The build failed before the symlink step; see the output above."
}
$soInfo = Get-Item $SoPath
if (-not ($soInfo.LastWriteTime -gt $tauriStart)) {
  throw ("The Rust library at {0} is not newer ({1:yyyy-MM-dd HH:mm:ss}) than this build's start ({2:yyyy-MM-dd HH:mm:ss}); refusing to package a stale .so." -f $SoPath, $soInfo.LastWriteTime, $tauriStart)
}
Write-Note ("libmimi_tauri_lib.so: {0:N0} bytes, {1:yyyy-MM-dd HH:mm:ss} (newer than the build start)" -f $soInfo.Length, $soInfo.LastWriteTime)

# --- 3. copy the .so into jniLibs ------------------------------------------
Write-Step '3/6 copy libmimi_tauri_lib.so to jniLibs/arm64-v8a'
New-Item -ItemType Directory -Force -Path $JniDir | Out-Null
$jniSo = Join-Path $JniDir 'libmimi_tauri_lib.so'
if (Test-Path $jniSo) { Remove-Item -Force $jniSo }
Copy-Item -Force $SoPath $jniSo
Write-Note 'copied (a plain file, not a symlink - no Developer Mode needed)'

# --- 4. gradle assemble ----------------------------------------------------
Write-Step '4/6 gradlew :app:assembleArm64Release -x rustBuildArm64Release'
Push-Location $AndroidDir
try {
  & $Gradlew ':app:assembleArm64Release' '-x' 'rustBuildArm64Release'
  Assert-LastExit 'assembleArm64Release'
} finally {
  Pop-Location
}

$unsignedApk = Join-Path $AndroidDir 'app\build\outputs\apk\arm64\release\app-arm64-release-unsigned.apk'
if (-not (Test-Path $unsignedApk)) {
  $unsignedApk = Get-ChildItem (Join-Path $AndroidDir 'app\build\outputs\apk\arm64\release') -Filter '*-unsigned.apk' -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $unsignedApk -or -not (Test-Path $unsignedApk)) { throw 'The unsigned arm64 release APK was not produced.' }
Write-Note ("unsigned APK: {0:N0} bytes" -f (Get-Item $unsignedApk).Length)

# --- 5. zipalign -----------------------------------------------------------
Write-Step '5/6 zipalign -p 4'
$versionName = '0.1.0'
if (Test-Path $TauriProperties) {
  $versionLine = Get-Content $TauriProperties | Where-Object { $_ -match 'tauri\.android\.versionName\s*=' } | Select-Object -First 1
  if ($versionLine -and $versionLine -match '=\s*(.+)') { $versionName = $Matches[1].Trim() }
}
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
if (-not $OutFile) {
  $OutFile = Join-Path $OutDir "mimi-tauri-$versionName-arm64-$timestamp.apk"
} elseif (-not [System.IO.Path]::IsPathRooted($OutFile)) {
  $OutFile = Join-Path $AppDir $OutFile
}
$OutFile = [System.IO.Path]::GetFullPath($OutFile)
$outDirOfFile = Split-Path -Parent $OutFile
if ($outDirOfFile -and -not (Test-Path $outDirOfFile)) { New-Item -ItemType Directory -Force -Path $outDirOfFile | Out-Null }

# The aligned file stays next to the other build output (P:) instead of %TEMP% (C:), and is removed
# in finally whichever way the build ends.
$alignedApk = Join-Path $OutDir ("mimi-tauri-aligned-" + [guid]::NewGuid().ToString('N') + ".apk")
try {
  & $zipalign -f -p 4 $unsignedApk $alignedApk
  Assert-LastExit 'zipalign'
  & $zipalign -c -p 4 $alignedApk
  Assert-LastExit 'zipalign check'

  if ($UnsignedOnly) {
    Move-Item -Force $alignedApk $OutFile
    Write-BuildSummary $OutFile 'unsigned, aligned' $false
    return
  }

  # --- 6. sign ------------------------------------------------------------
  Write-Step '6/6 apksigner sign'
  if (-not $apksigner) { throw 'apksigner.bat not found in the Android build-tools.' }

  $keystore = $env:MIMI_ANDROID_KEYSTORE
  $ksPass = $env:MIMI_ANDROID_KEYSTORE_PASSWORD
  $alias = $env:MIMI_ANDROID_KEY_ALIAS
  $keyPass = $env:MIMI_ANDROID_KEY_PASSWORD
  $usingDebugKey = $false

  if (-not $keystore) {
    $usingDebugKey = $true
    $debugCandidates = @(
      $env:MIMI_ANDROID_DEBUG_KEYSTORE,
      'P:\Android\spike-debug.keystore',
      (Join-Path $env:USERPROFILE '.android\debug.keystore')
    )
    foreach ($candidate in $debugCandidates) {
      if ($candidate -and (Test-Path $candidate)) { $keystore = $candidate; break }
    }
    if (-not $keystore) {
      throw 'No keystore: set MIMI_ANDROID_KEYSTORE / MIMI_ANDROID_KEYSTORE_PASSWORD / MIMI_ANDROID_KEY_ALIAS, or create the debug keystore with a debug build.'
    }
    Write-Warning 'Using a throwaway debug keystore: this APK is NOT a release build and must not be distributed.'
    if (-not $ksPass) { $ksPass = 'android' }
  } else {
    if (-not $ksPass) { $ksPass = Read-Secret 'Keystore password' }
    if (-not $alias) {
      throw 'MIMI_ANDROID_KEYSTORE is set but MIMI_ANDROID_KEY_ALIAS is empty. Set the alias; a real keystore may hold several keys, so the script does not guess.'
    }
  }
  if (-not $alias) {
    # Throwaway keystore: read its one private-key alias with keytool. The password goes through an
    # environment variable (-storepass:env), never through the command line where other processes
    # could read it.
    $keytoolCandidates = @()
    if ($env:JAVA_HOME) { $keytoolCandidates += (Join-Path $env:JAVA_HOME 'bin\keytool.exe') }
    $keytool = Find-Command 'keytool' $keytoolCandidates
    if (-not $keytool) { throw 'keytool not found; set MIMI_ANDROID_KEY_ALIAS.' }
    $env:MIMI_KEYTOOL_STORE_PASS = $ksPass
    try {
      $listOutput = (& $keytool -list -keystore $keystore -storepass:env MIMI_KEYTOOL_STORE_PASS 2>&1) -join "`n"
    } finally {
      Remove-Item Env:MIMI_KEYTOOL_STORE_PASS -ErrorAction SilentlyContinue
    }
    $aliasMatch = [regex]::Match($listOutput, '(?m)^([^,\r\n]+),.*PrivateKeyEntry')
    if (-not $aliasMatch.Success) { throw 'Could not read the keystore (wrong password?). Set MIMI_ANDROID_KEYSTORE_PASSWORD and MIMI_ANDROID_KEY_ALIAS.' }
    $alias = $aliasMatch.Groups[1].Value.Trim()
  }

  $env:MIMI_APKSIGNER_KS_PASS = $ksPass
  $signArgs = @('sign', '--ks', $keystore, '--ks-key-alias', $alias, '--ks-pass', 'env:MIMI_APKSIGNER_KS_PASS')
  try {
    if ($keyPass) {
      $env:MIMI_APKSIGNER_KEY_PASS = $keyPass
      $signArgs += @('--key-pass', 'env:MIMI_APKSIGNER_KEY_PASS')
    }
    $signArgs += @('--out', $OutFile, $alignedApk)
    & $apksigner @signArgs
    Assert-LastExit 'apksigner sign'
  } finally {
    Remove-Item Env:MIMI_APKSIGNER_KS_PASS -ErrorAction SilentlyContinue
    Remove-Item Env:MIMI_APKSIGNER_KEY_PASS -ErrorAction SilentlyContinue
  }

  & $apksigner verify --print-certs $OutFile
  Assert-LastExit 'apksigner verify'
} finally {
  Remove-Item -Force $alignedApk -ErrorAction SilentlyContinue
}

Write-BuildSummary $OutFile 'signed' $usingDebugKey
