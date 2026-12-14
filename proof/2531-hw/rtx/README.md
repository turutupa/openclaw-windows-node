# PR #2531: RTX Spark (ARM64) physical proof at `8dcfe733`

Physical machine: Windows 11 Enterprise build 28000, **ARM64**, **NVIDIA RTX Spark N1X (6144-core Blackwell RTX
GPU)**, driver **621.47** (CUDA driver API 13050), WSL mirrored networking already on. Date: 2026-12-14 (UTC).

**Memory SKU.** nvidia-smi reports 31,232 MiB and Windows 32.2 GB, but the CUDA driver reports
`cuMemGetInfo` total **49,359,347,712 bytes (45.97 GiB)**, which is the reading Local AI uses
(`CudaHostHardwareProbe`; see `RtxSparkInferenceSelector`). That is above the 32/48 GB boundary (39,191,835,884
bytes), so **Local AI classifies this unit as the 48 GB RTX Spark SKU**, not the 32 GB SKU. No 32 GB RTX Spark and no
16 GiB x64 PC was available. The 32 GB Spark and 16 GiB fresh-Inkling-default cases remain covered by tests and the
hosted-runner proof only.

**Build.** `OpenClaw.Tray.WinUI` published on this machine at `8dcfe733742ff578709e5d37a46a7fafbe02e546` with CI's
ARM64 release command (`dotnet publish -c Release -r win-arm64 --self-contained`) plus `-p:DevBuild=true` (the
unpackaged Dev identity: Gateway port 18790, distro `OpenClawGateway-Dev`) and `-p:RequireSignedCleanupHost=false`
(CI embeds a separately signed cleanup host). Exe PE machine 0xAA64, sha256
`35F4E67588A5763D7A97C46009A30B35B05644901A061E5496DB01A0D11C7461`; SetupEngine ProductVersion ends
`Sha.8dcfe733742ff578709e5d37a46a7fafbe02e546`. The Dev identity was needed because the release identity's port
18789 is held by another process on this machine, and the tray's `--headless-setup` always rolls back on failure.

**Every setup run** is the real executable: `OpenClaw.Tray.WinUI.exe --headless-setup --config <cfg>`, where `cfg`
is that build's bundled `default-config.json` with only `LocalAi.Enabled: true` (and, for run 5,
`SelectedModelId`). Data isolated with `OPENCLAW_TRAY_DATA_DIR`, `OPENCLAW_TRAY_LOCALAPPDATA_DIR` and `HF_HUB_CACHE`
under `C:\src\owl-2531-proof`. Runs 2, 4 and 6 add `--force-setup --replace-existing`. Each run went through the full
34-step pipeline: WSL distro, OpenClaw CLI, Gateway, Local AI provider, pairing and keepalive.

| # | Run | Result | Time |
|---|---|---|---|
| 1 | Fresh, no model ID | `Selected Qwen4 35B-A3B (UD-Q4_K_S)` (the 48 GB SKU default, unchanged from `main`); `Installed llama-server b13001`; downloaded 36,182,572,800 bytes; receipt 262,144 context; router healthy; Gateway configured and paired; **SETUP COMPLETE**, exit 0 | 11.5 min |
| 2 | Rerun, no model ID | Qwen4 kept: `Reused the verified managed Local AI installation`; runtime, model and receipt steps **Skipped**; HF cache, runtime and archive-cache deltas **0 bytes**; SETUP COMPLETE, exit 0 | 4.5 min |
| 3 | Inference (Qwen4) | `ready`, HTTP 200, 9.4 s with model load, 61.8 tok/s generation | |
| 4 | Rerun naming Inkling 2 Mini UD-IQ3_XXS while Qwen4 is installed | Refused at reconcile: "The existing managed Local AI installation does not match the selected runtime, GPU, and model recipe. Run uninstall ...". This is the existing headless contract (switching models is a Settings action); nothing changed | 0 s |
| 5 | Fresh root, naming Inkling 2 Mini UD-IQ3_XXS | `Selected Inkling 2 Mini (UD-IQ3_XXS)`; `Installed llama-server b13075` (runtime `b13075-cuda13.5-arm64`, 635,404,557 bytes); `Downloaded Inkling 2 Mini (UD-IQ3_XXS)` (12,009,221,728 bytes); receipt 131,072 context, Q8_0 KV; SETUP COMPLETE, exit 0 | 6.0 min |
| 6 | **Rerun, no model ID** (the fresh default here is Qwen4) | **Inkling kept**: `Selected Inkling 2 Mini (UD-IQ3_XXS)`, `Reused the verified managed Local AI installation`, runtime/model/receipt **Skipped**, all deltas **0 bytes**; SETUP COMPLETE, exit 0 | 3.3 min |
| 7 | Inference (Inkling) | `ready`, HTTP 200, 6.4 s with model load, 29.4 tok/s generation; 15,129 MiB in use per nvidia-smi | |
| 8 | Fresh root, naming **Inkling 2 Mini UD-Q4_K_XL** (the option this PR adds on 48 GB+ Spark) | `Selected Inkling 2 Mini (UD-Q4_K_XL)`; `Installed llama-server b13075`; `Downloaded Inkling 2 Mini (UD-Q4_K_XL)` (18,271,566,496 bytes incl. its `mmproj-BF16.gguf` projector); receipt 131,072 context, Q8_0 KV, `b13075-cuda13.5-arm64`; SETUP COMPLETE, exit 0 | 7.1 min |
| 9 | Rerun, no model ID | UD-Q4_K_XL kept: `Selected Inkling 2 Mini (UD-Q4_K_XL)`, `Reused the verified managed Local AI installation`, model skipped; all deltas 0 bytes; SETUP COMPLETE, exit 0 | 3.6 min |
| 10 | Inference, text and **image** (UD-Q4_K_XL) | Text: `ready`, HTTP 200, 7.7 s with model load. Image: a generated 256x256 PNG (red background, white "7", [image-request.png](rtx-10-infer-q4kxl-image/image-request.png)) sent as an `image_url` with "What is the background color of this image, and which digit is shown? Answer as: color, digit" -> **`red, 7`**, HTTP 200, 1.9 s. The router log shows the preset-spawned instance with `--mmproj ...mmproj-BF16.gguf` and `mtmd_model_loader: has vision encoder` | |

Run 6 is the behavior this PR adds. Before its preflight change, an automatic rerun took the fresh default first
(here Qwen4), and the hosted-runner contrast runs show reconciliation then rejecting the installed model; run 4 shows
that refusal on this hardware.

**Receipt across each rerun** (redacted; `requestedPort` is 0, so each router start commits a newly allocated
loopback port). The only change:
```diff
# run 1 -> run 2
-  "endpoint": "http://127.0.0.1:58455/v1",
+  "endpoint": "http://127.0.0.1:58604/v1",
# run 5 -> run 6
-  "endpoint": "http://127.0.0.1:58724/v1",
+  "endpoint": "http://127.0.0.1:58744/v1",
```
Model, profile, runtime, GPU, asset hashes and `installedAtUtc` are identical. Each inference left the receipt hash
unchanged.

**Inference.** The router that setup starts stops when the setup process exits. Runs 3 and 7 start the receipt's own
`llama-server.exe` with the product's router arguments (`LlamaServerRouterConfiguration`: `--host 127.0.0.1 --port
<receipt endpoint port> --models-preset <the llama-server-models.ini the product wrote> --models-max 1
--models-autoload --no-webui --metrics --offline ...`, `CUDA_VISIBLE_DEVICES` = the receipt's GPU), then send one
request: `GET /v1/models`, then `POST /v1/chat/completions` with "Reply with exactly one word: ready", temperature 0,
max_tokens 256. The router log shows the CUDA device and the preset-spawned model instance.

Files per run: `summary.txt`, `console-redacted.txt`, `setup-log-localai.jsonl`, `receipt-redacted.json`,
`snapshot-before.json`/`snapshot-after.json` (receipt hash, file counts and bytes), `setup-config.json`; inference:
`summary.txt`, `response.json`, `llama-server.stderr.txt`. Scripts: `../rtx.ps1` (each mode ran as a queued job).
Redaction: user profile path, user name and GPU UUID replaced; the product's logger already redacts tokens, device
IDs and pairing request IDs; no `gateways.json`, settings or identity files are included.
