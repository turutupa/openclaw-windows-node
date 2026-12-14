# PR #2531 Dell (x64) check: one headless --config run of a tray build with Local AI on and no model id,
# with every data path isolated under C:\src\owl-2531-dell. Never opens windows.
# Usage: powershell.exe -NoProfile -NonInteractive -File C:\src\owl-2531-dell.ps1 <fetch|run> [label,pubdir]
param([string]$Mode, [string]$Arg)
$ErrorActionPreference = 'Continue'
$Root = 'C:\src\owl-2531-dell'
New-Item -ItemType Directory -Force $Root | Out-Null

function Redact([string]$t) {
    if ($null -eq $t) { return $t }
    $t = $t -replace [regex]::Escape($env:USERPROFILE), '%USERPROFILE%'
    $t = $t -replace [regex]::Escape($env:USERNAME), '<user>'
    $t -replace 'GPU-[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}', 'GPU-<uuid>'
}

switch ($Mode) {
    'fetch' {
        $zip = Join-Path $Root 'OpenClawTray-2026.12.8-win-x64.zip'
        if (-not (Test-Path $zip)) {
            & curl.exe -fsSL -o $zip https://github.com/openclaw/openclaw-windows-node/releases/download/v2026.12.8/OpenClawTray-2026.12.8-win-x64.zip
        }
        "zip sha256: $((Get-FileHash $zip -Algorithm SHA256).Hash) bytes=$((Get-Item $zip).Length)"
        $dest = Join-Path $Root 'pub-v2026.12.8'
        if (-not (Test-Path $dest)) { Expand-Archive -Path $zip -DestinationPath $dest -Force }
        $exe = Get-ChildItem $dest -Recurse -Filter OpenClaw.Tray.WinUI.exe | Select-Object -First 1
        "exe: $($exe.FullName) sha256 $((Get-FileHash $exe.FullName -Algorithm SHA256).Hash)"
    }
    'engine' {
        # engine <label>,<build folder>: the build's OpenClaw.SetupEngine.dll through its public headless CLI
        # (Program.Main) with --no-rollback-on-failure, so the Local AI receipt outlives the step-12 stop
        # (this laptop's WSL is not in mirrored mode and setup is not given consent to change it).
        $label, $pubName = $Arg.Split(',')
        $pub = Join-Path $Root $pubName
        $up = Join-Path $Root 'upgrade'
        $out = Join-Path $Root "out\$label"
        New-Item -ItemType Directory -Force $out, "$up\roaming", "$up\local", "$up\hf-hub" | Out-Null
        $env:HF_HUB_CACHE = "$up\hf-hub"
        $env:DOTNET_ROOT = 'C:\src\.dotnet'
        $bundled = Join-Path $Root 'pub-v2026.12.8\default-config.json'
        $cfgText = [regex]::Replace((Get-Content $bundled -Raw), '("LocalAi"\s*:\s*\{(?:\s*//[^\n]*\n)*\s*"Enabled"\s*:\s*)false', '${1}true')
        $cfg = Join-Path $out 'setup-config.json'
        Set-Content -Path $cfg -Value $cfgText -Encoding UTF8
        $receipt = "$up\local\LocalAI\state.json"
        function Snap {
            $hub = @(Get-ChildItem "$up\hf-hub" -Recurse -File -ErrorAction SilentlyContinue)
            [pscustomobject]@{
                Receipt = if (Test-Path $receipt) { "$((Get-FileHash $receipt -Algorithm SHA256).Hash) $((Get-Item $receipt).LastWriteTimeUtc.ToString('o'))" } else { 'none' }
                HubBytes = [int64]($hub | Measure-Object Length -Sum).Sum
                HubNewest = ($hub | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).LastWriteTimeUtc
                RxBytes = [int64]((Get-NetAdapterStatistics -ErrorAction SilentlyContinue | Measure-Object ReceivedBytes -Sum).Sum)
            }
        }
        $b = Snap
        "label=$label build=$pubName"
        "config: v2026.12.8 bundled default-config.json with LocalAi.Enabled=true, SelectedModelId=null"
        "receipt before: $($b.Receipt)"
        "hf-hub before: $($b.HubBytes) bytes"
        $engineArgs = @($pub, '--headless', '--no-rollback-on-failure', '--data-dir', "$up\roaming", '--local-data-dir', "$up\local",
            '--distro-name', 'OpenClawGatewayProof2531', '--gateway-port', '18797', '--config', $cfg)
        $console = Join-Path $out 'console.txt'
        $start = Get-Date
        $p = Start-Process -FilePath 'C:\src\owl-2531-enginehost\bin\Release\net10.0-windows\EngineHost.exe' -ArgumentList ($engineArgs | ForEach-Object { "`"$_`"" }) `
            -NoNewWindow -PassThru -RedirectStandardOutput $console -RedirectStandardError (Join-Path $out 'console-stderr.txt')
        $null = $p.Handle
        if (-not $p.WaitForExit(3600000)) { 'timeout after 60 min; stopping'; Stop-Process -Id $p.Id -Force }
        $a = Snap
        "exit=$($p.ExitCode) elapsed=$('{0:N1}' -f ((Get-Date) - $start).TotalSeconds) s"
        "receipt after: $($a.Receipt)"
        if ($b.Receipt -ne 'none') { "receipt unchanged (sha256 and mtime): $($b.Receipt -eq $a.Receipt)" }
        "hf-hub after: $($a.HubBytes) bytes (delta $($a.HubBytes - $b.HubBytes)); newest file $($a.HubNewest.ToString('o')) (before $(if ($b.HubNewest) { $b.HubNewest.ToString('o') } else { 'none' }))"
        "NIC received during run: $('{0:N2}' -f (($a.RxBytes - $b.RxBytes) / 1GB)) GiB (machine-wide)"
        '--- console (redacted) ---'
        $c = Redact (Get-Content $console -Raw)
        $c
        Set-Content -Path (Join-Path $out 'console-redacted.txt') -Value $c -Encoding UTF8
        $err = Get-Content (Join-Path $out 'console-stderr.txt') -Raw
        if ($err) { '--- stderr ---'; Redact $err }
        '--- setup log: Local AI step results ---'
        $jsonl = Get-ChildItem "$up\roaming\Logs\Setup" -Filter 'setup-engine-*.jsonl' | Where-Object { $_.LastWriteTime -ge $start } | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($jsonl) {
            $hits = Select-String -Path $jsonl.FullName -Pattern '"Event":"(completed|pipeline_failed)"' | ForEach-Object { Redact $_.Line }
            $hits
            $hits | Set-Content -Path (Join-Path $out 'setup-log-steps.jsonl') -Encoding UTF8
        }
        '--- receipt (redacted) ---'
        if (Test-Path $receipt) { $r = Redact (Get-Content $receipt -Raw); $r; Set-Content -Path (Join-Path $out 'receipt-redacted.json') -Value $r -Encoding UTF8 }
        "WSL distro OpenClawGatewayProof2531 registered: $([bool](Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Lxss' | Where-Object { (Get-ItemProperty $_.PSPath).DistributionName -eq 'OpenClawGatewayProof2531' }))"
        "llama-server processes: $((Get-Process llama-server -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }) -join ',')"
    }
    'infer' {
        # infer: one fixed prompt through the receipt's llama-server, started with the product's router argv
        $up = Join-Path $Root 'upgrade'
        $out = Join-Path $Root 'out\infer'
        New-Item -ItemType Directory -Force $out | Out-Null
        $localAi = "$up\local\LocalAI"
        $receiptPath = "$localAi\state.json"
        $m = Get-Content $receiptPath -Raw | ConvertFrom-Json
        # Port 0 means setup allocated one and committed it as the receipt's endpoint for later restarts.
        $port = [int]$m.RequestedPort
        if ($port -eq 0) { $port = ([Uri]$m.endpoint).Port }
        $exe = $m.ExecutablePath
        if (-not [IO.Path]::IsPathRooted($exe)) { $exe = Join-Path $localAi $exe }
        $preset = "$localAi\llama-server-models.ini"
        "receipt model=$($m.ModelCatalogId) context=$($m.ContextLength) runtime=$($m.RuntimeId) arch=$($m.Architecture) port=$port"
        "receipt sha256 before: $((Get-FileHash $receiptPath -Algorithm SHA256).Hash)"
        "preset exists: $(Test-Path $preset)"
        $listening = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Select-Object -First 1
        $started = $null
        if ($listening) { "router already listening on 127.0.0.1:$port" }
        else {
            "router not running; starting the receipt's llama-server with the product's router argv (LlamaServerRouterConfiguration)"
            $env:CUDA_VISIBLE_DEVICES = $m.SelectedGpuId
            $rargs = @('--host', '127.0.0.1', '--port', "$port", '--models-preset', "`"$preset`"", '--models-max', '1',
                '--models-autoload', '--no-webui', '--metrics', '--offline', '--cors-origins', 'localhost',
                '--log-verbosity', '4', '--no-log-prefix', '--no-log-timestamps')
            $started = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList $rargs -NoNewWindow -PassThru `
                -RedirectStandardOutput "$out\llama-server.stdout.txt" -RedirectStandardError "$out\llama-server.stderr.txt"
            $deadline = (Get-Date).AddSeconds(180)
            do {
                Start-Sleep -Seconds 2
                try { $ok = (Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$port/health" -TimeoutSec 5).StatusCode -eq 200 } catch { $ok = $false }
            } until ($ok -or (Get-Date) -gt $deadline -or $started.HasExited)
            "router health: $ok"
        }
        try {
            $ids = @((Invoke-RestMethod -Uri "http://127.0.0.1:$port/v1/models" -TimeoutSec 30).data | ForEach-Object { $_.id })
            "GET /v1/models: $($ids -join ', ')"
            $body = @{ model = $ids[0]; messages = @(@{ role = 'user'; content = 'Reply with exactly one word: ready' }); max_tokens = 256; temperature = 0 } | ConvertTo-Json -Depth 5
            "POST /v1/chat/completions model=$($ids[0]) prompt='Reply with exactly one word: ready' max_tokens=256 temperature=0"
            $t0 = Get-Date
            $resp = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/v1/chat/completions" -ContentType 'application/json' -Body $body -TimeoutSec 600
            "HTTP 200 in $('{0:N1}' -f ((Get-Date) - $t0).TotalSeconds) s (includes first-request model load)"
            "response.model: $($resp.model)  finish_reason: $($resp.choices[0].finish_reason)"
            "content: $($resp.choices[0].message.content)"
            if ($resp.choices[0].message.reasoning_content) { "reasoning_content: $($resp.choices[0].message.reasoning_content.Length) chars" }
            "usage: prompt=$($resp.usage.prompt_tokens) completion=$($resp.usage.completion_tokens)"
            if ($resp.timings) { "timings: prompt $('{0:N1}' -f $resp.timings.prompt_per_second) tok/s, generation $('{0:N1}' -f $resp.timings.predicted_per_second) tok/s" }
            $resp | ConvertTo-Json -Depth 6 | Set-Content "$out\response.json" -Encoding UTF8
        } catch { "inference failed: $($_.Exception.Message)" }
        "nvidia-smi: $((& nvidia-smi --query-gpu=name,memory.used,memory.total,driver_version --format=csv,noheader 2>&1) -join ' | ')"
        "receipt sha256 after: $((Get-FileHash $receiptPath -Algorithm SHA256).Hash)"
        if ($started -and -not $started.HasExited) { Stop-Process -Id $started.Id -Force; "stopped the router started by this proof" }
        foreach ($f in 'llama-server.stdout.txt', 'llama-server.stderr.txt') {
            if (Test-Path "$out\$f") { "--- $f (model/CUDA lines) ---"; Select-String -Path "$out\$f" -Pattern 'CUDA|device|model|load|offload|listening|error' | Select-Object -First 40 | ForEach-Object { Redact $_.Line } }
        }
    }
    'run' {
        $label, $pubName = $Arg.Split(',')
        $exe = (Get-ChildItem (Join-Path $Root $pubName) -Recurse -Filter OpenClaw.Tray.WinUI.exe | Select-Object -First 1).FullName
        $runRoot = Join-Path $Root "run-$label"
        $env:OPENCLAW_TRAY_DATA_DIR = Join-Path $runRoot 'roaming'
        $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR = Join-Path $runRoot 'localappdata'
        $env:HF_HUB_CACHE = Join-Path $Root 'hf-hub'
        New-Item -ItemType Directory -Force $env:OPENCLAW_TRAY_DATA_DIR, $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR, $env:HF_HUB_CACHE | Out-Null
        $cfgText = Get-Content (Join-Path (Split-Path $exe) 'default-config.json') -Raw
        $cfgText = [regex]::Replace($cfgText, '("LocalAi"\s*:\s*\{(?:\s*//[^\n]*\n)*\s*"Enabled"\s*:\s*)false', '${1}true')
        $cfg = Join-Path $runRoot 'setup-config.json'
        Set-Content -Path $cfg -Value $cfgText -Encoding UTF8
        "exe: $(Redact $exe)"
        "config LocalAi block: $(([regex]::Match($cfgText, '"LocalAi"\s*:\s*\{[^}]*\}').Value -split "`n" | Where-Object { $_ -notmatch '^\s*//' -and $_.Trim() } | ForEach-Object { $_.Trim() }) -join ' ')"
        $console = Join-Path $runRoot 'console.txt'
        $start = Get-Date
        $p = Start-Process -FilePath $exe -ArgumentList @('--headless-setup', '--config', "`"$cfg`"") -NoNewWindow -PassThru `
            -RedirectStandardOutput $console -RedirectStandardError (Join-Path $runRoot 'console-stderr.txt')
        $null = $p.Handle
        if (-not $p.WaitForExit(900000)) { 'timeout after 15 min; stopping'; Stop-Process -Id $p.Id -Force }
        "exit=$($p.ExitCode) elapsed=$('{0:N1}' -f ((Get-Date) - $start).TotalSeconds) s"
        '--- console (redacted) ---'
        Redact (Get-Content $console -Raw)
        $err = Get-Content (Join-Path $runRoot 'console-stderr.txt') -Raw
        if ($err) { '--- stderr ---'; Redact $err }
        '--- setup log: Local AI hardware entries ---'
        $jsonl = Get-ChildItem (Join-Path $env:OPENCLAW_TRAY_DATA_DIR 'Logs\Setup') -Filter 'setup-engine-*.jsonl' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($jsonl) { Select-String -Path $jsonl.FullName -Pattern 'local-ai|Local AI|driver|Driver|requirements' | Select-Object -First 30 | ForEach-Object { Redact $_.Line } }
        "LocalAI dir exists: $(Test-Path (Join-Path $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR 'OpenClawTray\LocalAI\state.json'))"
        "WSL distro OpenClawGateway registered: $([bool](Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Lxss' | Where-Object { (Get-ItemProperty $_.PSPath).DistributionName -eq 'OpenClawGateway' }))"
    }
}
