Runner: GitHub-hosted windows-latest. head=20d5e4c30887c6db9c5075e8133e44522f91d97b old=2255ea993095e5ed0090b1f6d3ba7588550680e4 release=v2026.12.8

| case | build | mode | tier | disk | expected model | result |
|---|---|---|---|---|---|---|
| a-x64-inkling | head | write | x64-16gib | ample |  | pass |
| a-x64-inkling | head | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | pass |
| a-x64-inkling | head | write | x64-16gib | ample |  | pass |
| a-x64-inkling | old | rerun | x64-16gib | low | inkling-2-mini-ud-iq3-xxs | FAIL (exit 1) |
| b-spark-inkling | head | write | spark-32gb | ample |  | pass |
| b-spark-inkling | head | rerun | spark-32gb | low | inkling-2-mini-ud-iq3-xxs | pass |
| b-spark-inkling | head | write | spark-32gb | ample |  | pass |
| b-spark-inkling | old | rerun | spark-32gb | low | inkling-2-mini-ud-iq3-xxs | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | release | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | head | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | pass |
| c-x64-bonsai-upgrade | release | write | x64-16gib | ample |  | pass |
| c-x64-bonsai-upgrade | old | rerun | x64-16gib | ample | bonsai-2-27b-ptq1-0 | FAIL (exit 1) |
