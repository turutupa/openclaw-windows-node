# PR #2531 physical proof on the RTX Spark (ARM64). One script, several modes, run by queued jobs.
# Works only under C:\src\owl-2531-proof. Never opens windows; every child process is hidden or console-less.
# Usage: powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File rtx.ps1 <mode> [arg]
#   probe   prints machine, GPU, disk, WSL and OpenClaw state (read-only)
param([string]$Mode = 'probe', [string]$Arg = '')
$ErrorActionPreference = 'Continue'
$Root = 'C:\src\owl-2531-proof'

function Section([string]$name) { "`n=== $name ===" }

switch ($Mode) {
    'probe' {
        Section 'os'
        $os = Get-CimInstance Win32_OperatingSystem
        "$($os.Caption) build $($os.BuildNumber) arch=$env:PROCESSOR_ARCHITECTURE"
        "RAM total GB: {0:N1}" -f ($os.TotalVisibleMemorySize / 1MB)
        Section 'gpu'
        & nvidia-smi --query-gpu=name,memory.total,driver_version --format=csv 2>&1
        Section 'disk C:'
        $d = Get-PSDrive C
        "free GiB: {0:N1}  used GiB: {1:N1}" -f ($d.Free / 1GB), ($d.Used / 1GB)
        Section 'wsl'
        $wsl = (& wsl.exe -l -v 2>&1 | Out-String) -replace "`0", ''
        $wsl
        Section '.wslconfig networking'
        $wc = Join-Path $env:USERPROFILE '.wslconfig'
        if (Test-Path $wc) { Select-String -Path $wc -Pattern 'networkingMode|^\[' | ForEach-Object { $_.Line } } else { '(no .wslconfig)' }
        Section 'processes'
        Get-Process | Where-Object { $_.ProcessName -match 'OpenClaw|llama' } | Select-Object ProcessName, Id | Format-Table -AutoSize | Out-String
        Section 'app data'
        foreach ($base in @($env:LOCALAPPDATA, $env:APPDATA)) {
            foreach ($n in @('OpenClawTray', 'OpenClawTray-Dev')) {
                $p = Join-Path $base $n
                if (Test-Path $p) {
                    "$p :"
                    Get-ChildItem $p -Force | ForEach-Object { "   $($_.Name)" }
                    $la = Join-Path $p 'LocalAI'
                    if (Test-Path $la) { Get-ChildItem $la -Force | ForEach-Object { "   LocalAI\$($_.Name)" } }
                }
            }
        }
        Section 'hf cache'
        $hf = Join-Path $env:USERPROFILE '.cache\huggingface\hub'
        if ($env:HF_HUB_CACHE) { "HF_HUB_CACHE set" }
        if (Test-Path $hf) { Get-ChildItem $hf -Directory | ForEach-Object { $_.Name } } else { '(no hub cache)' }
        Section 'installed OpenClaw'
        Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -match 'OpenClaw' } | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" }
        Get-AppxPackage -Name '*OpenClaw*' -ErrorAction SilentlyContinue | ForEach-Object { "appx $($_.Name) $($_.Version)" }
        Section 'tools'
        & dotnet --list-sdks 2>&1
        & git --version 2>&1
        & gh --version 2>&1 | Select-Object -First 1
        Section 'proof root'
        if (Test-Path $Root) { Get-ChildItem $Root -Force | ForEach-Object { "$($_.Mode) $($_.Name)" } } else { '(missing)' }
    }
    default { throw "Unknown mode '$Mode'." }
}
