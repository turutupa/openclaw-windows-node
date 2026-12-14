# PR #2531 Inkling 2 Mini tier screenshots

- **Source:** PR head `659e78771a67ea7a42fe8f3052e43d6b5dd9cd01`, checked out exactly (the workflow checks out that
  SHA, not this branch).
- **Host:** GitHub-hosted `windows-latest` runner, run
  https://github.com/turutupa/openclaw-windows-node/actions/runs/49205889244 (artifact `ui-proof-2531`).
- **How:** `.github/workflows/ui-proof-2531.yml` on this branch. It builds `tests/OpenClaw.Tray.UITests`
  (Debug, win-x64), installs the WindowsAppRuntime and sets the CI desktop resolution like `ci.yml`, writes the
  source/build freeze like `scripts/Invoke-LocalAiVisualProof.ps1`, then runs with isolated
  `OPENCLAW_TRAY_DATA_DIR` / `OPENCLAW_TRAY_APPDATA_DIR` / `OPENCLAW_TRAY_LOCALAPPDATA_DIR`, `OPENCLAW_REPO_ROOT`,
  `OPENCLAW_UI_PROOF_DIR`, `OPENCLAW_UI_PROOF_FREEZE_DIR` and `OPENCLAW_UI_PROOF_MANIFEST_SHA256`:

  ```
  dotnet test tests/OpenClaw.Tray.UITests/OpenClaw.Tray.UITests.csproj --no-build -c Debug -r win-x64 --filter
    "FullyQualifiedName~LocalAiHardwareProfileTests.Onboarding_ListsOnlyTheInklingTierModel|
     FullyQualifiedName~LocalAiHardwareProfileTests.LocalAiPage_ListsOnlyTheInklingTierModel|
     FullyQualifiedName~LocalAiHardwareProfileTests.LocalAiPage_KeepsAnInstalledBonsaiOnThe16GiBTier"
  ```
- **Result:** 10 passed, 0 failed; 10 frames (PrintWindow, OCR labels verified by the test).
  Freeze manifest SHA-256 `386891B087AFB6429487CAD52DDDDC40C0E124A5C1EFCF79B70CA2614B999FE9`.

| Frame | Model list recorded by the test |
|---|---|
| `inkling-tier-onboarding-Discrete16GiB-{Light,Dark}` | Inkling 2 Mini (12 GB, 64K, Q8_0 KV) (Recommended) |
| `inkling-tier-onboarding-Spark32Gb-{Light,Dark}` | Inkling 2 Mini (12 GB, 128K, Q8_0 KV) (Recommended) |
| `inkling-tier-settings-Discrete16GiB-{Light,Dark}` | Inkling 2 Mini (UD-IQ3_XXS) (11.2 GB, 64K context, Q8_0 KV) (current) |
| `inkling-tier-settings-Spark32Gb-{Light,Dark}` | Inkling 2 Mini (UD-IQ3_XXS) (11.2 GB, 128K context, Q8_0 KV) (current) |
| `inkling-tier-settings-Discrete16GiB-bonsai-kept-{Light,Dark}` | Bonsai 2 27B (PTQ1_0, experimental) (5.5 GB, 8K context, F16 KV) (current); Inkling 2 Mini (UD-IQ3_XXS) (11.2 GB, 64K context, Q8_0 KV) (recommended) |

Hardware is synthetic (16 GiB "Synthetic RTX 5080"; 32 GB RTX Spark with 30 GiB CUDA-visible). The llama-server
shown is the test fixture.
