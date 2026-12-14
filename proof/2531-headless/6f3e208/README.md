# PR #2531: headless automatic rerun keeps the installed model and its recorded plan

Run: https://github.com/turutupa/openclaw-windows-node/actions/runs/49218119521 (GitHub-hosted `windows-latest`)
Builds: PR head `6f3e208c00265b76b21f1b02b4eb6b281aab54c5`, previous head `20d5e4c3` (contrast) and release `v2026.12.8`.
Workflow: `.github/workflows/proof-2531-headless.yml`. Harness: `proof/2531-headless/Proof2531HeadlessRerun.cs`.
This proof branch is not part of the PR.

## What runs
Each build compiles its own `tests/OpenClaw.SetupEngine.Tests` with the harness added, then:

- **write**: that build's `PreflightLocalAiHardwareStep` makes its automatic pick (no `SelectedModelId`) for the
  tier, and its `LocalAiManifestFactory` + `LocalAiManifestStore` write the install receipt (`LocalAI\state.json`).
- **rerun**: loads `headless-config.json` (Local AI enabled, no `SelectedModelId`) with `SetupConfig.TryLoadFromFile`,
  as `Program` does for `--config`, and runs the Local AI steps in `SetupStepFactory` order:
  `PreflightLocalAiHardwareStep` -> `ReconcileLocalAiInstallationStep` -> `AcquireLocalAiRuntimeStep` ->
  `AcquireLocalAiModelStep` -> `PersistLocalAiManifestStep`.

Stubbed, because a hosted runner has no NVIDIA GPU, CUDA runtime or multi-GB model files: the hardware probe
(fixture hardware below), the llama-server inspection (reports present) and model-file hashing (reports matching).
The runtime and model download steps get acquirers that count and throw if setup asks for a download.
Later setup steps (starting llama-server, inference, WSL, Gateway) are not run.

Fixture hardware: `x64-16gib` = x64, GeForce RTX 5080 16 GiB; `x64-16gib+24gib` = the same PC with a 24 GiB
RTX 4090 added; `spark-32gb` = ARM64 RTX Spark N1X, 30 GiB visible. Disk: `ample` = 500 GiB on separate volumes;
`low` = 20 GiB free with the runtime and model cache on one volume (below Inkling's fresh-install floor of 2 x 12 GiB).

## Results ([summary.md](summary.md))
| Case | Receipt written by | Rerun build | Result |
|---|---|---|---|
| (a) 16 GiB x64, Inkling installed, disk drops to 20 GiB shared | PR head | **PR head** | Inkling 64K kept, receipt reused unchanged, 0 downloads |
| (b) 32 GB Spark, Inkling 128K installed, disk drops to 20 GiB shared | PR head | **PR head** | Inkling 128K kept, receipt reused unchanged, 0 downloads |
| (c) 16 GiB x64, Bonsai installed by v2026.12.8, ample disk | v2026.12.8 | v2026.12.8 | Bonsai kept (baseline) |
| | v2026.12.8 | **PR head** | Bonsai 8K kept, receipt reused unchanged, 0 downloads |
| (d) 16 GiB x64, Inkling 64K installed, then a 24 GiB card added | PR head | **PR head** | Inkling 64K kept on the 16 GiB card, receipt reused unchanged, 0 downloads |
| | PR head | 20d5e4c3 | reselects 128K on the added 24 GiB card; reconciliation rejects the installed Inkling |

At 20d5e4c3, cases (a) to (c) also pass. The earlier run at 20d5e4c3
(`proof/2531-headless/20d5e4c` on branch `proof/2531-20d5e4c`) shows 2255ea99 failing (a) and (c).

The fresh picks are in the `write-console.txt` files: with no install, PR head picks Inkling 2 Mini UD-IQ3_XXS on both
tiers (64K on 16 GiB x64, 128K on the 32 GB Spark); v2026.12.8 picks Bonsai 2 on 16 GiB x64.

Per case and build: `write-console.txt`, `rerun-console.txt`, `rerun-setup-log.jsonl` (setup engine log) and
`receipt.json` (the receipt after the rerun). Runner paths are redacted to `<local-data-root>`, `<runner-temp>` and
`<workspace>`.
