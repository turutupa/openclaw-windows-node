# PR #2531: Dell x64 upgrade proof (v2026.12.8 Bonsai 2 kept by the PR head)

Physical machine: Windows 11 Enterprise 10.0.26200, **x64** (Intel Core Ultra 9 285H), **NVIDIA RTX PRO 3000
Blackwell Generation Laptop GPU, 12,227 MiB**, driver **596.98**. This is a 12 GB GPU, not the 16 GiB tier.
Date: 2026-12-14 (UTC). All data paths isolated under `C:\src\owl-2531-dell` (data dir, local data dir, Hugging Face
cache via `HF_HUB_CACHE`); the machine's own OpenClaw data was not used or changed.

## Builds
- **v2026.12.8:** release asset `OpenClawTray-2026.12.8-win-x64.zip` (sha256
  `B01095A1B7083887248029F94F7AF6B81AB27EEC0276955A310C306D3F41E147`), `OpenClaw.SetupEngine.dll` ProductVersion
  `2026.12.8+31a81ad0e1173a2f18687161227a5313ace426b3`.
- **PR head:** `src/OpenClaw.SetupEngine` built (Release) at `8dcfe733742ff578709e5d37a46a7fafbe02e546`.

## Why the engine CLI and not the tray's `--headless-setup` for runs 1 and 2
Run 0 is the shipped v2026.12.8 tray executable, `OpenClaw.Tray.WinUI.exe --headless-setup --config <cfg>` (config =
its bundled `default-config.json` with `LocalAi.Enabled: true`, no `SelectedModelId`). It selected Bonsai 2 27B,
installed llama-server and the model, started the router, then stopped at step 12, **"Local AI requires WSL mirrored
networking"**: this laptop's WSL is in NAT mode and setup was not given consent to switch it (that shuts down every
running WSL distro on the owner's daily-use laptop). The tray always passes `--rollback-on-failure`, so the install was
rolled back. Runs 1 and 2 therefore call the same engine's documented headless CLI, `OpenClaw.SetupEngine.Program.Main`
(the method the tray calls), through a 15-line host (`tools/Program.cs`), with the same config plus
`--no-rollback-on-failure`, an isolated `--data-dir`/`--local-data-dir`, a distro name and port that do not exist on
this machine. Steps 1-11 (all Local AI steps) run exactly as in the tray; step 12 stops the same way in both runs,
before any WSL distro, Gateway or WSL configuration change.

## Runs
| # | Build | Result |
|---|---|---|
| 0 | v2026.12.8 tray `--headless-setup` | Selected **Bonsai 2 27B (PTQ1_0)** for the RTX PRO 3000; downloaded runtime + model; router healthy; step 12 stop (no mirrored WSL); rolled back. [console](0-tray-v2026.12.8/console.txt) |
| 1 | v2026.12.8 engine | Selected **Bonsai 2 27B**; `Installed llama-server prism-b10772-e8fd209`; `Downloaded Bonsai 2 27B` (5,946,648,928 bytes into the empty HF cache, 100.8 s); receipt recorded (8K context, f16 KV); router healthy; step 12 stop, no rollback. [console](1-v2026.12.8-install/console-redacted.txt), [steps](1-v2026.12.8-install/setup-log-steps.jsonl), [receipt](1-v2026.12.8-install/receipt-redacted.json) |
| 2 | **PR head** engine, same data, no model ID | Preflight: **Selected Bonsai 2 27B** (not Inkling); `Reused the verified managed Local AI installation`; runtime, model and receipt steps **Skipped** ("Reusing ..."); HF cache delta **0 bytes**, newest file unchanged; router healthy. Receipt: only `endpoint` changed (the router's freshly allocated loopback port, committed at every router start; `requestedPort` is 0); model, profile, runtime, GPU, assets and `installedAtUtc` identical. [console](2-8dcfe73-rerun/console-redacted.txt), [steps](2-8dcfe73-rerun/setup-log-steps.jsonl), [receipt](2-8dcfe73-rerun/receipt-redacted.json) |
| 3 | inference | The router had stopped with the setup process. Started the receipt's own `llama-server.exe` with the product's router arguments (`LlamaServerRouterConfiguration`: `--models-preset <product-written llama-server-models.ini> --models-max 1 --models-autoload --offline ...`, `CUDA_VISIBLE_DEVICES` = receipt GPU) on the receipt's endpoint port. `GET /v1/models` -> `bonsai-2-27b-ptq1-0`. `POST /v1/chat/completions` "Reply with exactly one word: ready" (temperature 0, max_tokens 256) -> **HTTP 200, content `ready`**, finish `stop`, 18.5 s including model load, prompt 48.7 tok/s, generation 4.6 tok/s, 6,362 MiB GPU in use. Receipt sha256 unchanged by the request. [response](3-inference/response.json), [router log](3-inference/llama-server.stderr.txt) |

Receipt diff, run 1 -> run 2 (redacted):
```diff
-  "endpoint": "http://127.0.0.1:59707/v1",
+  "endpoint": "http://127.0.0.1:64211/v1",
```

Redaction: user profile path, user name and GPU UUID replaced; no tokens, gateways.json or setup codes exist in
these files (no Gateway was created).
