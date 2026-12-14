# PR #2531 physical proof on the RTX Spark (ARM64). One script, several modes, each run by one queued job.
# Works only under C:\src\owl-2531-proof. Never opens windows: GUI and console children share the job's
# hidden console (Start-Process -NoNewWindow) with redirected output.
# Usage: powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File rtx.ps1 <mode> [arg]
#   probe                       machine, GPU, disk, WSL and OpenClaw state (read-only)
#   build                       clone/fetch, publish the tray for win-arm64 at the PR head; fetch v2026.12.8's arm64 zip
#   setup <label,pub,root,flags> one headless --config run of <pub>\OpenClaw.Tray.WinUI.exe with Local AI on and no model id
#   infer <root>                one fixed-prompt request through the receipt's managed llama-server router
#   cleanup <root>              unregister the OpenClawGateway distro, only when it lives under <root>
param([string]$Mode = 'probe', [string]$Arg = '')
$ErrorActionPreference = 'Continue'
$Root = 'C:\src\owl-2531-proof'
$Head = '8dcfe733742ff578709e5d37a46a7fafbe02e546'
$HfHub = Join-Path $Root 'hf-hub'
$Distro = 'OpenClawGateway'

function Section([string]$name) { "`n=== $name ===" }
function Stamp { (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK') }

# Removes the user name and machine-identifying values before anything is printed.
function Redact([string]$text) {
    if ($null -eq $text) { return $text }
    $t = $text -replace [regex]::Escape($env:USERPROFILE), '%USERPROFILE%'
    $t = $t -replace [regex]::Escape($env:USERNAME), '<user>'
    $t = $t -replace 'GPU-[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}', 'GPU-<uuid>'
    $t = $t -replace '(?i)("[^"]*(token|secret|password|apikey|api_key|bootstrap)[^"]*"\s*:\s*)"[^"]*"', '$1"<redacted>"'
    $t = $t -replace '(?i)(Bearer\s+)\S+', '$1<redacted>'
    return $t
}

function Get-TreeStats([string]$path) {
    if (-not (Test-Path $path)) { return [pscustomobject]@{ Files = 0; Bytes = 0; Newest = $null } }
    $files = @(Get-ChildItem $path -Recurse -File -Force -ErrorAction SilentlyContinue)
    $bytes = ($files | Measure-Object Length -Sum).Sum
    $newest = $files | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    [pscustomobject]@{
        Files  = $files.Count
        Bytes  = [int64]$bytes
        Newest = if ($newest) { $newest.LastWriteTimeUtc.ToString('o') } else { $null }
    }
}

function Get-Snapshot([string]$localData) {
    $receipt = Join-Path $localData 'LocalAI\state.json'
    $r = $null
    if (Test-Path $receipt) {
        $fi = Get-Item $receipt
        $r = [pscustomobject]@{
            Sha256 = (Get-FileHash $receipt -Algorithm SHA256).Hash
            Bytes  = $fi.Length
            LastWriteUtc = $fi.LastWriteTimeUtc.ToString('o')
        }
    }
    $rx = (Get-NetAdapterStatistics -ErrorAction SilentlyContinue | Measure-Object ReceivedBytes -Sum).Sum
    [pscustomobject]@{
        Taken        = Stamp
        Receipt      = $r
        HfHub        = Get-TreeStats $HfHub
        Engines      = Get-TreeStats (Join-Path $localData 'LocalAI\engines')
        ArchiveCache = Get-TreeStats (Join-Path $localData 'LocalAICache')
        NicRxBytes   = [int64]$rx
    }
}

function Show-Receipt([string]$localData) {
    $receipt = Join-Path $localData 'LocalAI\state.json'
    if (Test-Path $receipt) { Redact (Get-Content $receipt -Raw) } else { '(no receipt)' }
}

function Write-Both([string]$file, [string]$text) {
    $text
    Add-Content -Path $file -Value $text -Encoding UTF8
}

switch ($Mode) {
    'probe' {
        Section 'os'
        $os = Get-CimInstance Win32_OperatingSystem
        "$($os.Caption) build $($os.BuildNumber) arch=$env:PROCESSOR_ARCHITECTURE"
        "RAM total GB: {0:N1}" -f ($os.TotalVisibleMemorySize / 1MB)
        Section 'gpu'
        & nvidia-smi --query-gpu=name,memory.total,driver_version --format=csv 2>&1
        Section 'disk C:'
        "free GiB: {0:N1}" -f ((Get-PSDrive C).Free / 1GB)
        Section 'wsl'
        ((& wsl.exe -l -v 2>&1 | Out-String) -replace "`0", '')
        Section 'listeners 18789/18790'
        Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in 18789, 18790 } |
            ForEach-Object { "$($_.LocalAddress):$($_.LocalPort) pid=$($_.OwningProcess) $((Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName)" }
        Section 'processes'
        Get-Process | Where-Object { $_.ProcessName -match 'OpenClaw|llama' } | ForEach-Object { "$($_.ProcessName) $($_.Id)" }
        Section 'proof root'
        if (Test-Path $Root) { Get-ChildItem $Root -Force | ForEach-Object { "$($_.Mode) $($_.Name)" } }
    }

    'build' {
        New-Item -ItemType Directory -Force (Join-Path $Root 'out') | Out-Null
        $repo = Join-Path $Root 'repo'
        Section "stale build processes from this proof $(Stamp)"
        # Only processes whose command line points into this proof's own folder (a cancelled earlier build).
        Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -like "*$Root\repo*" -and $_.Name -notmatch 'powershell' } |
            ForEach-Object { "stopping $($_.Name) $($_.ProcessId)"; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Get-Process -Name 'Microsoft.UI.Xaml.Markup.Compiler', 'XamlCompiler' -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -like "*$Root*" -or ((Get-CimInstance Win32_Process -Filter "ProcessId=$($_.Id)").CommandLine -like "*$Root*") } |
            ForEach-Object { "stopping $($_.ProcessName) $($_.Id)"; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
        Section "clone/fetch $(Stamp)"
        if (-not (Test-Path (Join-Path $repo '.git'))) {
            & git clone --quiet https://github.com/openclaw/openclaw-windows-node $repo 2>&1
        }
        & git -C $repo fetch --quiet --tags origin 2>&1
        & git -C $repo fetch --quiet https://github.com/turutupa/openclaw-windows-node feat/local-ai-inkling-2-mini 2>&1
        & git -C $repo checkout --quiet --force -B proof-2531-head $Head 2>&1
        & git -C $repo clean -fdxq -e artifacts/reactor-nuget-packages 2>&1
        "HEAD: $(& git -C $repo rev-parse HEAD)"
        "status: $((& git -C $repo status --porcelain | Measure-Object).Count) changed paths"
        Push-Location $repo
        try {
            Section "reactor packages $(Stamp)"
            & .\scripts\Initialize-ReactorPackages.ps1 2>&1
            Section "restore $(Stamp)"
            & dotnet restore src/OpenClaw.Tray.WinUI -r win-arm64 -nologo 2>&1 | Select-Object -Last 5
            Section "publish $(Stamp)"
            # Same command as CI's ARM64 release publish. CI embeds a separately signed cleanup host;
            # this local build embeds the unsigned one built from the same commit. 'build dev' adds
            # DevBuild=true: the unpackaged Dev identity (distro OpenClawGateway-Dev, Gateway port 18790).
            $extra = @('-p:RequireSignedCleanupHost=false')
            $pub = Join-Path $Root 'pub-8dcfe73'
            if ($Arg -eq 'dev') { $extra += '-p:DevBuild=true'; $pub = Join-Path $Root 'pub-8dcfe73-dev' }
            if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
            $log = Join-Path $Root 'out\build-publish.log'
            & dotnet publish src/OpenClaw.Tray.WinUI -c Release -r win-arm64 --self-contained --no-restore -o $pub -nologo @extra *> $log
            "publish exit: $LASTEXITCODE"
            Get-Content $log | Select-String -Pattern 'error|warn.*NU|Build succeeded|->' | Select-Object -Last 15 | ForEach-Object { $_.Line }
        }
        finally { Pop-Location }
        Section "v2026.12.8 arm64 zip $(Stamp)"
        $dl = Join-Path $Root 'dl'
        New-Item -ItemType Directory -Force $dl | Out-Null
        $zip = Join-Path $dl 'OpenClawTray-2026.12.8-win-arm64.zip'
        if (-not (Test-Path $zip)) {
            & curl.exe -fsSL -o $zip https://github.com/openclaw/openclaw-windows-node/releases/download/v2026.12.8/OpenClawTray-2026.12.8-win-arm64.zip 2>&1
        }
        "zip sha256: $((Get-FileHash $zip -Algorithm SHA256).Hash) bytes=$((Get-Item $zip).Length)"
        $old = Join-Path $Root 'pub-v2026.12.8'
        if (-not (Test-Path (Join-Path $old 'OpenClaw.Tray.WinUI.exe'))) {
            Expand-Archive -Path $zip -DestinationPath $old -Force
            $inner = Get-ChildItem $old -Recurse -Filter OpenClaw.Tray.WinUI.exe | Select-Object -First 1
            "extracted exe: $($inner.FullName)"
        }
        Section 'artifacts'
        foreach ($p in @($pub, $old)) {
            $exe = Get-ChildItem $p -Recurse -Filter OpenClaw.Tray.WinUI.exe -ErrorAction SilentlyContinue | Select-Object -First 1
            $dll = Get-ChildItem $p -Recurse -Filter OpenClaw.SetupEngine.dll -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($exe) {
                $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll.FullName)
                "$($exe.FullName)"
                "  exe sha256 $((Get-FileHash $exe.FullName -Algorithm SHA256).Hash)  PE machine: $(& { $b = [IO.File]::ReadAllBytes($exe.FullName); $o = [BitConverter]::ToInt32($b, 60); '0x{0:X4}' -f [BitConverter]::ToUInt16($b, $o + 4) })"
                "  SetupEngine ProductVersion $($v.ProductVersion)"
            } else { "$p : no exe" }
        }
    }

    'setup' {
        $parts = $Arg.Split(',')
        $label = $parts[0]; $pubName = $parts[1]; $rootName = $parts[2]
        $flags = @(); if ($parts.Count -gt 3 -and $parts[3]) { $flags = $parts[3].Split(' ') }
        $modelId = $null; if ($parts.Count -gt 4 -and $parts[4]) { $modelId = $parts[4] }
        $pub = Join-Path $Root $pubName
        $exe = (Get-ChildItem $pub -Recurse -Filter OpenClaw.Tray.WinUI.exe | Select-Object -First 1).FullName
        $runRoot = Join-Path $Root $rootName
        $out = Join-Path $Root "out\$label"
        New-Item -ItemType Directory -Force $out | Out-Null
        $env:OPENCLAW_TRAY_DATA_DIR = Join-Path $runRoot 'roaming'
        $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR = Join-Path $runRoot 'localappdata'
        $env:HF_HUB_CACHE = $HfHub
        $leaf = if ($pubName -like '*-dev') { 'OpenClawTray-Dev' } else { 'OpenClawTray' }
        $localData = Join-Path $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR $leaf
        New-Item -ItemType Directory -Force $env:OPENCLAW_TRAY_DATA_DIR, $env:OPENCLAW_TRAY_LOCALAPPDATA_DIR, $HfHub | Out-Null

        # The run's config is the build's own bundled default-config.json with only LocalAi.Enabled flipped on.
        $bundled = Join-Path (Split-Path $exe) 'default-config.json'
        $cfgText = Get-Content $bundled -Raw
        $cfgText = [regex]::Replace($cfgText, '("LocalAi"\s*:\s*\{(?:\s*//[^\n]*\n)*\s*"Enabled"\s*:\s*)false', '${1}true')
        if ($modelId) { $cfgText = [regex]::Replace($cfgText, '("SelectedModelId"\s*:\s*)null', "`${1}`"$modelId`"") }
        $cfg = Join-Path $out 'setup-config.json'
        Set-Content -Path $cfg -Value $cfgText -Encoding UTF8
        $sum = Join-Path $out 'summary.txt'
        Remove-Item $sum -ErrorAction SilentlyContinue
        Write-Both $sum "label=$label exe=$exe"
        Write-Both $sum "config: bundled default-config.json, LocalAi.Enabled=true, LocalAi.SelectedModelId=$(if ($modelId) { $modelId } else { 'null' })"
        $block = [regex]::Match($cfgText, '"LocalAi"\s*:\s*\{[^}]*\}').Value
        ($block -split "`n") | Where-Object { $_ -notmatch '^\s*//' -and $_.Trim() } | ForEach-Object { Write-Both $sum "  cfg> $($_.Trim())" }
        Write-Both $sum "flags: $($flags -join ' ')"
        $before = Get-Snapshot $localData
        $before | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'snapshot-before.json')
        Write-Both $sum "C: free GiB before: $('{0:N1}' -f ((Get-PSDrive C).Free / 1GB))"
        Write-Both $sum "receipt before: $(if ($before.Receipt) { $before.Receipt.Sha256 + ' ' + $before.Receipt.LastWriteUtc } else { 'none' })"
        Write-Both $sum "hf-hub before: $($before.HfHub.Files) files, $($before.HfHub.Bytes) bytes"

        $console = Join-Path $out 'console.txt'
        $consoleErr = Join-Path $out 'console-stderr.txt'
        $args2 = @('--headless-setup', '--config', "`"$cfg`"") + $flags
        $start = Get-Date
        Write-Both $sum "start $(Stamp)"
        $p = Start-Process -FilePath $exe -ArgumentList $args2 -NoNewWindow -PassThru -RedirectStandardOutput $console -RedirectStandardError $consoleErr
        $null = $p.Handle
        $shown = 0
        while (-not $p.WaitForExit(30000)) {
            if ((Get-Date) - $start -gt [TimeSpan]::FromHours(3)) { 'timeout: 3 h'; break }
            $lines = @(Get-Content $console -ErrorAction SilentlyContinue)
            if ($lines.Count -gt $shown) { $lines[$shown..($lines.Count - 1)] | ForEach-Object { Redact $_ }; $shown = $lines.Count }
        }
        $p.WaitForExit()
        $elapsed = (Get-Date) - $start
        $lines = @(Get-Content $console -ErrorAction SilentlyContinue)
        if ($lines.Count -gt $shown) { $lines[$shown..($lines.Count - 1)] | ForEach-Object { Redact $_ } }
        Write-Both $sum "end $(Stamp) exit=$($p.ExitCode) elapsed=$('{0:N1}' -f $elapsed.TotalMinutes) min"
        $errText = Get-Content $consoleErr -Raw -ErrorAction SilentlyContinue
        if ($errText) { Write-Both $sum "stderr: $(Redact $errText)" }

        $after = Get-Snapshot $localData
        $after | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'snapshot-after.json')
        Write-Both $sum "receipt after: $(if ($after.Receipt) { $after.Receipt.Sha256 + ' ' + $after.Receipt.LastWriteUtc } else { 'none' })"
        if ($before.Receipt -and $after.Receipt) {
            Write-Both $sum "receipt unchanged (sha256 and mtime): $($before.Receipt.Sha256 -eq $after.Receipt.Sha256 -and $before.Receipt.LastWriteUtc -eq $after.Receipt.LastWriteUtc)"
        }
        Write-Both $sum "hf-hub after: $($after.HfHub.Files) files, $($after.HfHub.Bytes) bytes (delta $($after.HfHub.Bytes - $before.HfHub.Bytes)), newest $($after.HfHub.Newest) (before $($before.HfHub.Newest))"
        Write-Both $sum "engines after: $($after.Engines.Files) files, delta bytes $($after.Engines.Bytes - $before.Engines.Bytes), newest $($after.Engines.Newest) (before $($before.Engines.Newest))"
        Write-Both $sum "archive cache after: delta bytes $($after.ArchiveCache.Bytes - $before.ArchiveCache.Bytes)"
        Write-Both $sum "NIC received during run: $('{0:N2}' -f (($after.NicRxBytes - $before.NicRxBytes) / 1GB)) GiB (machine-wide)"
        Write-Both $sum "llama-server processes now: $((Get-Process llama-server -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }) -join ',')"

        Section 'receipt (redacted)'
        $rec = Show-Receipt $localData
        $rec
        Set-Content -Path (Join-Path $out 'receipt-redacted.json') -Value $rec -Encoding UTF8
        Section 'setup log: Local AI entries (redacted)'
        $jsonl = Get-ChildItem (Join-Path $env:OPENCLAW_TRAY_DATA_DIR 'Logs\Setup') -Filter 'setup-engine-*.jsonl' -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -ge $start } | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($jsonl) {
            $hits = Select-String -Path $jsonl.FullName -Pattern 'local-ai|Local AI|LocalAi|llama|Hugging Face|qualified' |
                ForEach-Object { Redact $_.Line } | Where-Object { $_.Length -lt 4000 }
            $hits | Select-Object -First 120
            $hits | Set-Content -Path (Join-Path $out 'setup-log-localai.jsonl') -Encoding UTF8
        } else { '(no setup log found)' }
        Redact (Get-Content $console -Raw) | Set-Content -Path (Join-Path $out 'console-redacted.txt') -Encoding UTF8
        exit $p.ExitCode
    }

    'infer' {
        $rootName, $inferLabel, $inferExtra = $Arg.Split(',')
        if (-not $inferLabel) { $inferLabel = "infer-$rootName" }
        $withImage = $inferExtra -eq 'image'
        $runRoot = Join-Path $Root $rootName
        $localData = (Get-ChildItem (Join-Path $runRoot 'localappdata') -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'LocalAI\state.json') } | Select-Object -First 1).FullName
        $out = Join-Path $Root "out\$inferLabel"
        New-Item -ItemType Directory -Force $out | Out-Null
        $sum = Join-Path $out 'summary.txt'
        Remove-Item $sum -ErrorAction SilentlyContinue
        $receiptPath = Join-Path $localData 'LocalAI\state.json'
        $m = Get-Content $receiptPath -Raw | ConvertFrom-Json
        # Port 0 means setup allocated one and committed it as the receipt's endpoint for later restarts.
        $port = [int]$m.RequestedPort
        if ($port -eq 0) { $port = ([Uri]$m.endpoint).Port }
        $exe = $m.ExecutablePath
        if (-not [IO.Path]::IsPathRooted($exe)) { $exe = Join-Path (Join-Path $localData 'LocalAI') $exe }
        $preset = Join-Path $localData 'LocalAI\llama-server-models.ini'
        Write-Both $sum "receipt model=$($m.ModelCatalogId) context=$($m.ContextLength) runtime=$($m.RuntimeId) arch=$($m.Architecture) port=$port"
        Write-Both $sum "receipt sha256 before: $((Get-FileHash $receiptPath -Algorithm SHA256).Hash)"
        Write-Both $sum "preset exists: $(Test-Path $preset)"
        $listening = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Select-Object -First 1
        $started = $null
        if ($listening) {
            Write-Both $sum "router already listening on 127.0.0.1:$port (pid $($listening.OwningProcess), $((Get-Process -Id $listening.OwningProcess).Path | Split-Path -Leaf))"
        } else {
            # Same argv and CUDA pinning as LlamaServerRouterConfiguration.BuildForVerifiedRuntime, with the
            # preset file the product wrote when setup started the router.
            Write-Both $sum "router not running after setup exited; starting the receipt's llama-server with the product's router argv"
            $env:CUDA_VISIBLE_DEVICES = $m.SelectedGpuId
            $rargs = @('--host', '127.0.0.1', '--port', "$port", '--models-preset', "`"$preset`"", '--models-max', '1',
                '--models-autoload', '--no-webui', '--metrics', '--offline', '--cors-origins', 'localhost',
                '--log-verbosity', '4', '--no-log-prefix', '--no-log-timestamps')
            $started = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList $rargs -NoNewWindow -PassThru `
                -RedirectStandardOutput (Join-Path $out 'llama-server.stdout.txt') -RedirectStandardError (Join-Path $out 'llama-server.stderr.txt')
            $deadline = (Get-Date).AddSeconds(180)
            do {
                Start-Sleep -Seconds 2
                try { $h = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$port/health" -TimeoutSec 5; $ok = $h.StatusCode -eq 200 } catch { $ok = $false }
            } until ($ok -or (Get-Date) -gt $deadline -or $started.HasExited)
            Write-Both $sum "router health: $ok (pid $($started.Id))"
        }
        try {
            $models = Invoke-RestMethod -Uri "http://127.0.0.1:$port/v1/models" -TimeoutSec 30
            $ids = @($models.data | ForEach-Object { $_.id })
            Write-Both $sum "GET /v1/models: $($ids -join ', ')"
            $body = @{
                model = $ids[0]
                messages = @(@{ role = 'user'; content = 'Reply with exactly one word: ready' })
                max_tokens = 256
                temperature = 0
            } | ConvertTo-Json -Depth 5
            Write-Both $sum "POST /v1/chat/completions model=$($ids[0]) prompt='Reply with exactly one word: ready' max_tokens=256 temperature=0"
            $t0 = Get-Date
            $resp = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/v1/chat/completions" -ContentType 'application/json' -Body $body -TimeoutSec 600
            $dt = (Get-Date) - $t0
            $msg = $resp.choices[0].message
            Write-Both $sum "HTTP 200 in $('{0:N1}' -f $dt.TotalSeconds) s (includes first-request model load)"
            Write-Both $sum "response.model: $($resp.model)  finish_reason: $($resp.choices[0].finish_reason)"
            Write-Both $sum "content: $($msg.content)"
            if ($msg.reasoning_content) { Write-Both $sum "reasoning_content: $($msg.reasoning_content.Length) chars" }
            Write-Both $sum "usage: prompt=$($resp.usage.prompt_tokens) completion=$($resp.usage.completion_tokens)"
            if ($resp.timings) { Write-Both $sum "timings: prompt $('{0:N1}' -f $resp.timings.prompt_per_second) tok/s, generation $('{0:N1}' -f $resp.timings.predicted_per_second) tok/s" }
            $resp | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $out 'response.json') -Encoding UTF8
        } catch {
            Write-Both $sum "inference failed: $($_.Exception.Message)"
        }
        if ($withImage) {
            try {
                # A generated 256x256 PNG: red background, white digit 7. Exercises the recipe's vision projector.
                Add-Type -AssemblyName System.Drawing
                $bmp = New-Object System.Drawing.Bitmap 256, 256
                $g = [System.Drawing.Graphics]::FromImage($bmp)
                $g.Clear([System.Drawing.Color]::FromArgb(220, 20, 20))
                $font = New-Object System.Drawing.Font('Arial', 150, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                $fmt = New-Object System.Drawing.StringFormat
                $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
                $g.DrawString('7', $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, 0, 256, 256), $fmt)
                $g.Dispose()
                $png = Join-Path $out 'image-request.png'
                $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
                $b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($png))
                $prompt = 'What is the background color of this image, and which digit is shown? Answer as: color, digit'
                $ibody = @{
                    model = $ids[0]
                    messages = @(@{ role = 'user'; content = @(
                        @{ type = 'text'; text = $prompt },
                        @{ type = 'image_url'; image_url = @{ url = "data:image/png;base64,$b64" } }) })
                    max_tokens = 512
                    temperature = 0
                } | ConvertTo-Json -Depth 8
                Write-Both $sum "POST /v1/chat/completions (image) model=$($ids[0]) image=image-request.png (256x256 PNG, red background, white 7) prompt='$prompt'"
                $t0 = Get-Date
                $iresp = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/v1/chat/completions" -ContentType 'application/json' -Body $ibody -TimeoutSec 600
                Write-Both $sum "HTTP 200 in $('{0:N1}' -f ((Get-Date) - $t0).TotalSeconds) s; finish_reason: $($iresp.choices[0].finish_reason)"
                Write-Both $sum "content: $($iresp.choices[0].message.content)"
                Write-Both $sum "usage: prompt=$($iresp.usage.prompt_tokens) completion=$($iresp.usage.completion_tokens)"
                $iresp | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $out 'response-image.json') -Encoding UTF8
            } catch {
                Write-Both $sum "image request failed: $($_.Exception.Message)"
            }
        }
        Write-Both $sum "nvidia-smi after request: $((& nvidia-smi --query-gpu=name,memory.used,memory.total,driver_version --format=csv,noheader 2>&1) -join ' | ')"
        Write-Both $sum "receipt sha256 after: $((Get-FileHash $receiptPath -Algorithm SHA256).Hash)"
        if ($started -and -not $started.HasExited) {
            Stop-Process -Id $started.Id -Force
            Write-Both $sum "stopped the router started by this proof (pid $($started.Id))"
        }
        foreach ($f in 'llama-server.stdout.txt', 'llama-server.stderr.txt') {
            $fp = Join-Path $out $f
            if (Test-Path $fp) {
                Section "$f (model/CUDA lines, redacted)"
                Select-String -Path $fp -Pattern 'CUDA|device|model|load|ctx|offload|listening|error' | Select-Object -First 60 | ForEach-Object { Redact $_.Line }
            }
        }
    }

    'cuda' {
        # Read-only: the CUDA driver's device name and cuMemGetInfo total/free, the reading the
        # product's CudaHostHardwareProbe uses for RTX Spark SKU classification.
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class CudaProbe {
    [DllImport("nvcuda.dll")] static extern int cuInit(uint flags);
    [DllImport("nvcuda.dll")] static extern int cuDeviceGet(out int dev, int ordinal);
    [DllImport("nvcuda.dll")] static extern int cuDeviceGetName(StringBuilder name, int len, int dev);
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceTotalMem_v2")] static extern int cuDeviceTotalMem(out ulong bytes, int dev);
    [DllImport("nvcuda.dll", EntryPoint = "cuCtxCreate_v2")] static extern int cuCtxCreate(out IntPtr ctx, uint flags, int dev);
    [DllImport("nvcuda.dll", EntryPoint = "cuMemGetInfo_v2")] static extern int cuMemGetInfo(out ulong free, out ulong total);
    [DllImport("nvcuda.dll", EntryPoint = "cuCtxDestroy_v2")] static extern int cuCtxDestroy(IntPtr ctx);
    [DllImport("nvcuda.dll")] static extern int cuDriverGetVersion(out int v);
    public static string Run() {
        int r = cuInit(0); if (r != 0) return "cuInit " + r;
        int ver; cuDriverGetVersion(out ver);
        int dev; cuDeviceGet(out dev, 0);
        var sb = new StringBuilder(256); cuDeviceGetName(sb, 256, dev);
        ulong devTotal; cuDeviceTotalMem(out devTotal, dev);
        IntPtr ctx; r = cuCtxCreate(out ctx, 0, dev); if (r != 0) return "cuCtxCreate " + r;
        ulong free, total; cuMemGetInfo(out free, out total); cuCtxDestroy(ctx);
        return string.Format("device0={0}; CUDA driver API {1}; cuDeviceTotalMem={2} bytes; cuMemGetInfo total={3} bytes ({4:F2} GiB), free={5} bytes ({6:F2} GiB)",
            sb, ver, devTotal, total, total / 1073741824.0, free, free / 1073741824.0);
    }
}
'@
        [CudaProbe]::Run()
        'product SKU boundaries (RtxSparkInferenceSelector, geometric midpoints of decimal GB): 16/32 = 22627416997, 32/48 = 39191835884, 48/64 = 55425625842 bytes'
    }

    'enginehost' {
        # Fallback only: builds the 15-line host (proof/2531-hw/dell/tools) that calls a build's
        # OpenClaw.SetupEngine.Program.Main, so a run can pass --no-rollback-on-failure.
        $hostDir = Join-Path $Root 'enginehost'
        New-Item -ItemType Directory -Force $hostDir | Out-Null
        $sha = $Arg
        foreach ($f in 'Program.cs', 'EngineHost.csproj') {
            & curl.exe -fsSL -o (Join-Path $hostDir $f) "https://raw.githubusercontent.com/turutupa/openclaw-windows-node/$sha/proof/2531-hw/dell/tools/$f"
        }
        & dotnet build (Join-Path $hostDir 'EngineHost.csproj') -c Release -nologo -v q 2>&1 | Select-Object -Last 4
    }

    'cleanup' {
        $runRoot = Join-Path $Root ($Arg.Split(',')[0])
        if ($Arg.Contains(',')) { $Distro = $Arg.Split(',')[1] }
        $key = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Lxss' | Where-Object { (Get-ItemProperty $_.PSPath).DistributionName -eq $Distro } | Select-Object -First 1
        if (-not $key) { "no $Distro distro"; break }
        $base = (Get-ItemProperty $key.PSPath).BasePath
        "distro $Distro base: $(Redact $base)"
        if ($base -notlike "$runRoot*" -and $base -notlike "\\?\$runRoot*") { "refusing: not under $runRoot"; exit 2 }
        ((& wsl.exe --unregister $Distro 2>&1 | Out-String) -replace "`0", '')
        "unregister exit: $LASTEXITCODE"
    }

    default { throw "Unknown mode '$Mode'." }
}
