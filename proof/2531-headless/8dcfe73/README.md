# PR #2531: headless rerun keeps the installed model on its recorded plan

Run: https://github.com/turutupa/openclaw-windows-node/actions/runs/49220329574 (GitHub-hosted `windows-latest`)
Builds: PR head `8dcfe733742ff578709e5d37a46a7fafbe02e546`, previous head `6f3e208c` (contrast) and release `v2026.12.8`.
Workflow: `.github/workflows/proof-2531-headless.yml`. Harness: `proof/2531-headless/Proof2531HeadlessRerun.cs`.
This proof branch is not part of the PR.

## What runs
Each build compiles its own `tests/OpenClaw.SetupEngine.Tests` with the harness added, then:

- **write**: that build's `PreflightLocalAiHardwareStep` makes its automatic pick (no `SelectedModelId`) for the
  tier, and its `LocalAiManifestFactory` + `LocalAiManifestStore` write the install receipt (`LocalAI\state.json`).
  Case (f) then rewrites the receipt's GPU ID to the legacy `cuda:<id>` form older builds wrote.
- **rerun**: loads a `--config` file with `SetupConfig.TryLoadFromFile`, as `Program` does, and runs the Local AI
  steps in `SetupStepFactory` order: `PreflightLocalAiHardwareStep` -> `ReconcileLocalAiInstallationStep` ->
  `AcquireLocalAiRuntimeStep` -> `AcquireLocalAiModelStep` -> `PersistLocalAiManifestStep`.
  `headless-config.json` leaves the pick to setup; `headless-config-named.json` names the installed Inkling model.

Stubbed, because a hosted runner has no NVIDIA GPU, CUDA runtime or multi-GB model files: the hardware probe
(fixture hardware below), the llama-server inspection (reports present) and model-file hashing (reports matching).
The runtime and model download steps get acquirers that count and throw if setup asks for a download.
Later setup steps (starting llama-server, inference, WSL, Gateway) are not run.

Fixture hardware: `x64-16gib` = x64, GeForce RTX 5080 16 GiB; `x64-16gib+24gib` = the same PC with a 24 GiB
RTX 4090 added; `spark-32gb` = ARM64 RTX Spark N1X, 30 GiB visible. Disk: `ample` = 500 GiB on separate volumes;
`low` = 20 GiB free with the runtime and model cache on one volume (below Inkling's fresh-install floor of 2 x 12 GiB).

## Results ([summary.md](summary.md))
| Case | Config | Rerun with PR head | Rerun with 6f3e208c |
|---|---|---|---|
| (a) 16 GiB x64, Inkling installed, disk drops to 20 GiB shared | automatic | Inkling 64K kept, receipt unchanged, 0 downloads | kept |
| (b) 32 GB Spark, Inkling 128K installed, disk drops to 20 GiB shared | automatic | Inkling 128K kept, receipt unchanged, 0 downloads | kept |
| (c) 16 GiB x64, Bonsai installed by v2026.12.8 (v2026.12.8 rerun also keeps it) | automatic | Bonsai 8K kept, receipt unchanged, 0 downloads | kept |
| (d) Inkling 64K on the 16 GiB card, then a 24 GiB card added | automatic | Inkling 64K kept on the 16 GiB card, receipt unchanged, 0 downloads | kept |
| (e) as (d) | names Inkling | Inkling 64K kept on the 16 GiB card, receipt unchanged, 0 downloads | reselects 128K on the added card; reconciliation rejects the install |
| (f) as (a), receipt GPU ID `cuda:GPU-discrete` | automatic | Inkling 64K kept; reconciliation migrates the GPU ID to `GPU-discrete` (the only receipt change), 0 downloads | falls through to Bonsai; reconciliation rejects the install |

Earlier runs: 2255ea99 failed (a) and (c) (`proof/2531-headless/20d5e4c` on branch `proof/2531-20d5e4c`); 20d5e4c3
failed (d) (`proof/2531-headless/6f3e208` on branch `proof/2531-6f3e208`).

The fresh picks are in the `write-console.txt` files: with no install, PR head picks Inkling 2 Mini UD-IQ3_XXS on both
tiers (64K on 16 GiB x64, 128K on the 32 GB Spark); v2026.12.8 picks Bonsai 2 on 16 GiB x64.

Per case and build: `write-console.txt`, `rerun-console.txt`, `rerun-setup-log.jsonl` (setup engine log) and
`receipt.json` (the receipt after the rerun). Runner paths are redacted to `<local-data-root>`, `<runner-temp>` and
`<workspace>`.
