# PR #2531: Settings switch on the RTX Spark (ARM64)

The app at the PR's product code (`99a6a672`; later commits change tests and one docs sentence only), dev build for
win-arm64, after a fresh headless setup that installed Inkling 2 Mini UD-IQ3_XXS at 128K context on the standard
`b13075-cuda13-arm64` runtime.

The app ran on a private Windows desktop driven through UI Automation (nothing on the user's screen). The red
"desktop lobster" toast comes from that private desktop, which has no tray or desktop overlay.

1. `1-local-ai-before.png`: Settings > Local AI with the IQ3 install running.
2. `2-picker-open.png`: the model picker lists UD-Q4_K_XL next to the other qualifying models.
3. `3-picked.png`: UD-Q4_K_XL picked; Switch model enabled.
4. `3b-switching.png`: the switch verifies the UD-Q4_K_XL weights.
5. `4-after-switch.png`: "Starting the new model"; the install now shows UD-Q4_K_XL, 128K context.
6. `5-router-running.png`: router Running, UD-Q4_K_XL "Loaded on GPU".

The install receipt changed from `inkling-2-mini-ud-iq3-xxs` to `inkling-2-mini-ud-q4-k-xl` (128K context, same
runtime). A text request and an image request (256x256 PNG, red background, white 7) to the receipt's endpoint then
answered `ready` (HTTP 200 in 1.5 s, generation 45.4 tok/s) and `red, 7` (HTTP 200 in 3.7 s).
