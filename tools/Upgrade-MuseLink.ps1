<#
.SYNOPSIS
  Upgrade MuseLink in place (default: to 0.7.0) and restart it, preserving
  pairing where possible. Created by Ivan Shaw with Deadalus (Muse).

.DESCRIPTION
  What it does, in order:
    1. Verifies the installer SHA-256 and refuses to run on mismatch.
    2. Backs up %APPDATA%\MuseLink\config.json (timestamped, next to the
       original). The token is never printed or logged.
    3. Records rotate-on-startup / trusted mode / approved roots.
       If rotate-on-startup is ON, it is turned OFF in config.json before
       the new version first starts, so the existing token, trusted mode
       and roots survive and NO re-pair is needed. This change is reported
       plainly; re-tick "Rotate token on startup" in MuseLink afterwards
       if you want rotation back (that will force a re-pair next restart).
    4. Stops the running MuseLink (its window close only hides to tray,
       so after a graceful attempt the process is ended; config is already
       saved on every change by the app, and trusted mode persists).
    5. Runs the installer silently: MuseLink-Setup.exe /silent
       (alias /S). No dialogs, no Ollama offer, no launch prompt; exit
       code checked, log at %TEMP%\MuseLink-Setup.log. Per-user install
       to %LOCALAPPDATA%\Programs\MuseLink: no admin/UAC should be
       needed. If Windows asks, Shaun decides; never bypass UAC.
    6. Starts the new MuseLink, runs `tailscale serve --bg 8765`
       (Tailscale is required and never bundled), and polls
       http://127.0.0.1:8765/health until the expected version answers.
    7. Compares a hash of the stored (DPAPI-protected) token before/after
       to report honestly whether pairing survived. Token value itself
       is never shown.

  Idempotent: running it again when already on the expected version
  verifies hash + health and exits without reinstalling (use -Force to
  reinstall anyway).

  -WhatIf: dry run. Reports every step it WOULD take, changes nothing.

  -Detach: relaunch a detached copy of this script (log file beside it)
  and return immediately. REQUIRED when Deadalus runs this through
  MuseLink itself, because step 4 stops MuseLink and would otherwise
  kill the script mid-upgrade. Also auto-detaches if the parent process
  is MuseLink.

  Rollback: on failure after the old app was stopped, the script restores
  the backed-up config.json and tries to start MuseLink again. To roll
  back manually: stop MuseLink, copy the timestamped
  config.json.bak-<stamp> over config.json, reinstall the previous
  MuseLink-Setup.exe, start MuseLink, run `tailscale serve --bg 8765`.
  User data in %APPDATA%\MuseLink is never deleted by this script.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File E:\workspace\muselink-upgrade\Upgrade-MuseLink.ps1 -WhatIf
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File E:\workspace\muselink-upgrade\Upgrade-MuseLink.ps1
.EXAMPLE
  # Deadalus via MuseLink (detached so stopping MuseLink cannot kill it):
  powershell -ExecutionPolicy Bypass -File E:\workspace\muselink-upgrade\Upgrade-MuseLink.ps1 -Detach
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallerPath,
    [string]$ExpectedSha256 = 'f9f67f1b82e0358ebe6c1cb7be7b5db385f7266661083be52fd88a13f5cb025d',
    [string]$ExpectedVersion = '0.7.0',
    [int]$HealthTimeoutSec = 90,
    [switch]$Force,
    [switch]$Detach,
    [switch]$NoPreservePairing
)

$ErrorActionPreference = 'Stop'
$script:LogFile = $null

function Write-Step([string]$Message) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $Message
    Write-Host $line
    if ($script:LogFile) { Add-Content -LiteralPath $script:LogFile -Value $line }
}

# --- Detach handling (must happen before anything that stops MuseLink) ---
$parentIsMuseLink = $false
try {
    $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$PID" -ErrorAction Stop
    if ($parent.ParentProcessId) {
        $parentProc = Get-Process -Id $parent.ParentProcessId -ErrorAction SilentlyContinue
        if ($parentProc -and $parentProc.ProcessName -eq 'MuseLink') { $parentIsMuseLink = $true }
    }
} catch { }

if (($Detach -or ($parentIsMuseLink -and $env:MUSELINK_UPGRADE_DETACHED -ne '1')) -and -not $WhatIfPreference) {
    $log = Join-Path $PSScriptRoot ("Upgrade-MuseLink-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $args = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($InstallerPath) { $args += @('-InstallerPath', "`"$InstallerPath`"") }
    if ($Force) { $args += '-Force' }
    if ($NoPreservePairing) { $args += '-NoPreservePairing' }
    $env:MUSELINK_UPGRADE_DETACHED = '1'
    $env:MUSELINK_UPGRADE_LOG = $log
    Start-Process powershell.exe -ArgumentList $args -WindowStyle Hidden | Out-Null
    Write-Host "Detached upgrade started. Log: $log"
    Write-Host "MuseLink will stop and restart; Deadalus reconnects when /health answers $ExpectedVersion."
    exit 0
}
if ($env:MUSELINK_UPGRADE_LOG) { $script:LogFile = $env:MUSELINK_UPGRADE_LOG }

$DataDir    = Join-Path $env:APPDATA 'MuseLink'
$ConfigPath = Join-Path $DataDir 'config.json'
$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\MuseLink'
$ExePath    = Join-Path $InstallDir 'MuseLink.exe'
$HealthUrl  = 'http://127.0.0.1:8765/health'

function Get-Health {
    try {
        return Invoke-RestMethod -Uri $HealthUrl -TimeoutSec 3 -ErrorAction Stop
    } catch { return $null }
}

function Get-ConfigSummary {
    # Returns non-secret facts only. Never returns/prints the token.
    if (-not (Test-Path -LiteralPath $ConfigPath)) { return $null }
    $cfg = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
    $tokenHash = $null
    if ($cfg.TokenProtected) {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$cfg.TokenProtected)
        $tokenHash = ([System.BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '')
    }
    [pscustomobject]@{
        RotateOnStartup = [bool]$cfg.RotateTokenOnStartup
        TrustedMode     = [bool]$cfg.TrustedMode
        Roots           = @($cfg.ApprovedRoots | ForEach-Object { $_.Path })
        TokenHash       = $tokenHash
        Raw             = $cfg
    }
}

# --- Locate installer ---
if (-not $InstallerPath) {
    $candidates = @(
        (Join-Path $PSScriptRoot 'MuseLink-Setup.exe'),
        'E:\workspace\muselink-upgrade\MuseLink-Setup.exe',
        (Join-Path $env:USERPROFILE 'Downloads\MuseLink-Setup.exe')
    )
    $InstallerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $InstallerPath -or -not (Test-Path -LiteralPath $InstallerPath)) {
    Write-Step "ERROR: MuseLink-Setup.exe not found. Put it beside this script or pass -InstallerPath."
    exit 2
}

Write-Step "MuseLink upgrade to $ExpectedVersion"
Write-Step "Installer: $InstallerPath"

# --- 1. Verify installer hash (also in -WhatIf: read-only; .NET directly
# because Get-FileHash honours -WhatIf and returns nothing) ---
$sha256 = [System.Security.Cryptography.SHA256]::Create()
$fs = [System.IO.File]::OpenRead($InstallerPath)
try { $actualHash = ([System.BitConverter]::ToString($sha256.ComputeHash($fs))).Replace('-', '').ToLowerInvariant() }
finally { $fs.Dispose(); $sha256.Dispose() }
if ($actualHash -ne $ExpectedSha256.ToLowerInvariant()) {
    Write-Step "ERROR: installer SHA-256 mismatch. Refusing to run it."
    Write-Step "  expected: $ExpectedSha256"
    Write-Step "  actual:   $actualHash"
    exit 3
}
Write-Step "Installer SHA-256 verified."

$healthBefore = Get-Health
if ($healthBefore) { Write-Step "Currently running: MuseLink $($healthBefore.version)" }
else { Write-Step "MuseLink health endpoint not answering (not running, or Serve/app down)." }

if ($healthBefore -and $healthBefore.version -eq $ExpectedVersion -and -not $Force) {
    Write-Step "Already on $ExpectedVersion and healthy. Nothing to do (use -Force to reinstall)."
    exit 0
}

$before = Get-ConfigSummary
if ($before) {
    Write-Step ("Config: rotateOnStartup={0} trustedMode={1} roots=[{2}]" -f `
        $before.RotateOnStartup, $before.TrustedMode, ($before.Roots -join '; '))
    if ($before.RotateOnStartup -and -not $NoPreservePairing) {
        Write-Step "Rotate-on-startup is ON: it will be turned OFF before first start of the new version so pairing/trusted/roots survive (no re-pair). Re-tick it in MuseLink later if wanted."
    } elseif ($before.RotateOnStartup) {
        Write-Step "WARNING: rotate-on-startup is ON and -NoPreservePairing was given: token WILL rotate, trusted mode will turn off, re-pair will be needed."
    } else {
        Write-Step "Rotate-on-startup is OFF: existing token/trusted/roots should survive, no re-pair expected."
    }
} else {
    Write-Step "No existing config.json found (fresh install): pairing will be needed after install."
}

if ($WhatIfPreference) {
    Write-Step "WHATIF: would back up $ConfigPath (timestamped)"
    Write-Step "WHATIF: would stop MuseLink process(es), run installer silently: `"$InstallerPath`" /silent"
    Write-Step "WHATIF: would start $ExePath, run 'tailscale serve --bg 8765', poll $HealthUrl for version $ExpectedVersion (timeout ${HealthTimeoutSec}s)"
    Write-Step "WHATIF: no changes made."
    exit 0
}

# --- 2. Backup config ---
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupPath = $null
if (Test-Path -LiteralPath $ConfigPath) {
    $backupPath = "$ConfigPath.bak-$stamp"
    Copy-Item -LiteralPath $ConfigPath -Destination $backupPath
    Write-Step "Config backed up: $backupPath"
}

$stoppedOld = $false
try {
    # --- 3. Stop old MuseLink ---
    $procs = Get-Process -Name 'MuseLink' -ErrorAction SilentlyContinue
    if ($procs) {
        if ($PSCmdlet.ShouldProcess('MuseLink process', 'Stop')) {
            foreach ($p in $procs) { try { $p.CloseMainWindow() | Out-Null } catch { } }
            Start-Sleep -Seconds 2
            # Window close only hides to tray; end the process. Config is
            # saved by the app on every change, trusted mode persists.
            Get-Process -Name 'MuseLink' -ErrorAction SilentlyContinue |
                Stop-Process -Force -ErrorAction SilentlyContinue
            # Wait until process is gone AND exe is unlocked (max 30s).
            $waitDeadline = (Get-Date).AddSeconds(30)
            while ((Get-Date) -lt $waitDeadline) {
                $still = Get-Process -Name 'MuseLink' -ErrorAction SilentlyContinue
                $locked = $false
                if (Test-Path -LiteralPath $ExePath) {
                    try { $fs = [System.IO.File]::Open($ExePath,'Open','ReadWrite','None'); $fs.Dispose() }
                    catch { $locked = $true }
                }
                if (-not $still -and -not $locked) { break }
                if ($still) { $still | Stop-Process -Force -ErrorAction SilentlyContinue }
                Start-Sleep -Seconds 1
            }
            $stoppedOld = $true
            Write-Step "Old MuseLink stopped."
        }
    } else {
        Write-Step "No running MuseLink process found."
    }

    # --- 4. Preserve pairing: disable rotate-on-startup in config ---
    if ($before -and $before.RotateOnStartup -and -not $NoPreservePairing) {
        $cfg = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
        $cfg.RotateTokenOnStartup = $false
        ($cfg | ConvertTo-Json -Depth 10) | Set-Content -LiteralPath $ConfigPath -Encoding UTF8
        Write-Step "Rotate-on-startup turned OFF in config.json to preserve pairing (backup kept)."
    }

    # --- 5. Install silently (/silent, per-user, no UAC expected) ---
    Write-Step "Running installer silently..."
    $install = Start-Process -FilePath $InstallerPath -ArgumentList '/silent' -Wait -PassThru
    if ($install.ExitCode -ne 0) { throw "Installer exited with code $($install.ExitCode)." }
    if (-not (Test-Path -LiteralPath $ExePath)) { throw "Installed exe not found at $ExePath." }
    Write-Step "Installer finished."

    # --- 6. Start new MuseLink + Tailscale Serve ---
    Start-Process -FilePath $ExePath | Out-Null
    Write-Step "MuseLink started; waiting for health..."
    $tailscale = Get-Command tailscale -ErrorAction SilentlyContinue
    if ($tailscale) {
        & tailscale serve --bg 8765 2>&1 | ForEach-Object { Write-Step "tailscale: $_" }
    } else {
        Write-Step "WARNING: tailscale not on PATH. Run manually: tailscale serve --bg 8765"
    }

    $deadline = (Get-Date).AddSeconds($HealthTimeoutSec)
    $health = $null
    while ((Get-Date) -lt $deadline) {
        $health = Get-Health
        if ($health -and $health.version -eq $ExpectedVersion) { break }
        Start-Sleep -Seconds 2
    }
    if (-not $health -or $health.version -ne $ExpectedVersion) {
        throw "Health check did not report version $ExpectedVersion within ${HealthTimeoutSec}s (got: $($health.version))."
    }

    # --- 7. Honest pairing report ---
    $after = Get-ConfigSummary
    Write-Step "UPGRADED: MuseLink $($health.version) is running and healthy."
    if ($after) {
        Write-Step ("Config now: rotateOnStartup={0} trustedMode={1} roots=[{2}]" -f `
            $after.RotateOnStartup, $after.TrustedMode, ($after.Roots -join '; '))
    }
    if ($before -and $after -and $before.TokenHash -and $before.TokenHash -eq $after.TokenHash) {
        Write-Step "PAIRING PRESERVED: token unchanged. No re-pair needed; Deadalus should reconnect as-is."
    } elseif ($before -and $after -and $before.TokenHash -ne $after.TokenHash) {
        Write-Step "TOKEN ROTATED: re-pair required. In MuseLink click 'Copy token', then paste it ONLY into the secure connector page Deadalus sends in chat. Never paste the token into chat."
        if ($before.TrustedMode -and -not $after.TrustedMode) {
            Write-Step "Trusted mode was turned OFF by the rotation; re-enable it in MuseLink after re-pairing."
        }
    } else {
        Write-Step "Pairing state could not be compared (no prior config). If Deadalus gets 401, re-pair via the secure connector page only."
    }
    if ($backupPath) { Write-Step "Backup kept: $backupPath" }
    exit 0
}
catch {
    Write-Step "ERROR: $($_.Exception.Message)"
    # Rollback: restore config, try to start MuseLink again. No deletes.
    if ($backupPath -and (Test-Path -LiteralPath $backupPath)) {
        try {
            Copy-Item -LiteralPath $backupPath -Destination $ConfigPath -Force
            Write-Step "Rolled back config.json from $backupPath"
        } catch { Write-Step "Rollback of config failed: $($_.Exception.Message)" }
    }
    if ($stoppedOld -and (Test-Path -LiteralPath $ExePath)) {
        try {
            Start-Process -FilePath $ExePath | Out-Null
            Write-Step "Restarted MuseLink after failure. Check its version in the window/tray."
        } catch { Write-Step "Could not restart MuseLink: $($_.Exception.Message)" }
    }
    Write-Step "Manual rollback: stop MuseLink, copy '$backupPath' over '$ConfigPath', reinstall the previous MuseLink-Setup.exe, start MuseLink, run: tailscale serve --bg 8765"
    exit 1
}
