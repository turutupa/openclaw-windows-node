Runner: GitHub-hosted windows-latest. head=8dcfe733742ff578709e5d37a46a7fafbe02e546 old=6f3e208c00265b76b21f1b02b4eb6b281aab54c5 release=v2026.12.8

| case | build | mode | tier | disk | expected model | result |
|---|---|---|---|---|---|---|
| a-x64-inkling | head | write | x64-16gib | ample |  | pass |
| a-x64-inkling | head | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | pass |
| a-x64-inkling | head | write | x64-16gib | ample |  | pass |
| a-x64-inkling | old | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | pass |
| b-spark-inkling | head | write | spark-32gb | ample |  | pass |
| b-spark-inkling | head | rerun | spark-32gb | low | inkling-2-mini-ud-iq3-xxs | pass |
| b-spark-inkling | head | write | spark-32gb | ample |  | pass |
| b-spark-inkling | old | rerun | spark-32gb | low | inkling-2-mini-ud-iq3-xxs | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | release | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | head | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | old | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | pass |
| d-x64-gpu-added | head | write | x64-16gib | ample |  | pass |
| d-x64-gpu-added | head | rerun | x64-16gib+24gib | ample | inkling-2-mini-ud-iq3-xxs | pass |
| d-x64-gpu-added | head | write | x64-16gib | ample |  | pass |
| d-x64-gpu-added | old | rerun | x64-16gib+24gib | ample | inkling-2-mini-ud-iq3-xxs | pass |
| e-x64-gpu-added-named | head | write | x64-16gib | ample |  | pass |
| e-x64-gpu-added-named | head | rerun | x64-16gib+24gib | ample | inkling-2-mini-ud-iq3-xxs | pass |
| e-x64-gpu-added-named | head | write | x64-16gib | ample |  | pass |
| e-x64-gpu-added-named | old | rerun | x64-16gib+24gib | ample | inkling-2-mini-ud-iq3-xxs | FAIL (exit 1) |
| f-x64-legacy-gpu-id | head | write | x64-16gib | ample |  | pass |
| f-x64-legacy-gpu-id | head | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | pass |
| f-x64-legacy-gpu-id | head | write | x64-16gib | ample |  | pass |
| f-x64-legacy-gpu-id | old | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | FAIL (exit 1) |
