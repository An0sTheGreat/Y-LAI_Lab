# Linux Part 1 — results

Run on 2026-12-05 against [linux-part1-checklist.md](linux-part1-checklist.md), on CachyOS (KDE Plasma 6.8, Wayland, glibc
2.44), an RTX 5080 (driver 620.73, CUDA 13.5), Python 3.14, .NET SDK 8.0.133. Branch `linux`.

## Setup

- `passt`, `dotnet-sdk-8.0`, `tailscale` and `nodejs` had to be installed; bwrap, secret-tool and git-lfs were present.
- `tailscale serve` needs `sudo tailscale set --operator=$USER` once, or the host exits with "serve config denied". Add it to
  the checklist's Setup.
- Tailscale's health check warns that systemd-resolved and NetworkManager are wired together incorrectly (MagicDNS on this
  PC). Not fixed; it did not affect the phone.

## Results

| Check | Result |
|---|---|
| Build (`publish-linux.sh`) | Pass after a fix (SDK 8 compile error) |
| `--self-test` | Pass after porting the Windows-only checks |
| Sandbox unit tests | Pass, 0 skipped |
| Sandbox file isolation (`~`, data root, app folder, `/run`) | Pass. `touch ~/x` exits 0 but lands in a throwaway tmpfs; `~/x` never appears. Reword the checklist |
| Sandbox network: HTTPS out, host loopback blocked | Pass |
| Sandbox DNS (systemd-resolved) | Pass after a fix |
| Windows-drive grant | Not run (no NTFS partition mounted) |
| llama-server download picks a Linux build | Pass after a fix (CUDA 13.5 build plus its cudart archive) |
| Local model on the GPU | Pass: Qwen3.5-4B Q4_K_M, all layers on CUDA0, 3.7 GB VRAM. Not Vulkan, so no tokens/s noted |
| Image Gen (sd.cpp) | Not run: images are 501 in the interim host |
| Phone app loads over the tailnet | Pass after a fix |
| Chat list, local-model chat | Pass after a fix (runtime env) |
| Online-model chat | Not run: the host cannot pick a model or take an API key yet |
| Stop | Pass after three fixes |
| No processes left after a reply ends | Pass (no engine or bwrap left); llama-server stays loaded by design |
| Settings load and save | Pass |
| Unsupported tabs show an error state | Pass, except the composer chips (see below) |
| Ctrl+C / SIGTERM: Serve cleared | Pass |
| Ctrl+C / SIGTERM: llama-server stopped | Pass after a fix |
| API key through the phone | Not possible: the phone app has no key field (desktop only) |
| Keyring (`secret-tool`) | Pass through the app's `SecretStore` with a test value. The locked-KWallet fallback was not run |
| System Monitoring from /proc | Pass after a fix |

## Bugs fixed on `linux`

1. **Build on SDK 8.** `ImageGen.cs` `Split(['\r','\n'], …)` is ambiguous to C# 12. Now an explicit `char[]`.
2. **Self-test on Linux.** Its checks used Windows paths and case rules. Ported per OS; Windows inputs unchanged. Three
   real Linux fixes came with it: local `.gguf` paths are recognised in `DescribeModel`, image-model folders split on `/`,
   and the workflow-root write guard stays case-insensitive.
3. **Sandbox DNS.** With `resolv.conf` naming only `127.0.0.53`, every lookup failed. pasta now forwards DNS
   (`--dns-forward 169.254.0.53`) and the sandbox gets a generated read-only `resolv.conf`.
4. **Phone app 404 on Linux.** .NET's managed HttpListener routes on the Host header, so `tailscale serve`'s
   `Host: <pc>.ts.net` got 404. Linux binds `http://*:<port>/`; every non-loopback connection still gets 403.
5. **Engine runtime env.** The host never told the engine where llama-server and the models folder are.
6. **llama.cpp asset pick.** The Linux picker chose the `cudart-*` runtime archive as the build. It now picks the server
   archive and pairs it with its matching runtime.
7. **Run state.** The host sent no `state` events, so the phone kept showing Stop after a reply ended.
8. **System Monitoring.** `/api/system` was a 501 stub; it now returns this PC's figures (and other tailnet PCs').
9. **Stop on iOS.** Safari cancels a tap while the chat auto-scrolls a fast stream, so Stop sent nothing. Stop now acts
   on touch `pointerdown`, once per press, and ignores a disabled button. Shared with the Windows desktop.
10. **Stopped replies kept nothing.** The host collected `kind == "answer"` deltas, which the engine never sends. It now
    keeps the answer stage's text plus "(Stopped before the reply finished.)", as the desktop does.
11. **llama-server outlived the host.** Shutdown now stops the servers recorded in the engine's state file, never others.

## Follow-up fixes (same day, on `linux`)

All of the first run's leftovers that need no second PC are fixed, each reviewed:

- The phone chooses a worker's model on the host (local GGUF, Remote API service, primary PC), saved to
  `<data root>/worker-config.json`; the tracked `engine/config.json` is never written.
- The composer works on the host (Lead, Effort, Vision, Research, Search, Tools, skills), and a chat carries those choices,
  skills named in the message (`$name`) included. Image options stay unsupported.
- API keys from a terminal: `y-lai-lab-host --keys`, `--set-key ENV [label]` (key on stdin or a hidden prompt, never
  argv), `--select-key`, `--remove-key`. The host applies the active keys at startup; restart it after a change. Without
  a keyring the key goes to a mode-600 file, and the command says so.
- The engine gets the prompts folder, Ponytail and multi-model settings.
- A failed engine start leaves no message, conversation or run folder behind; a retry stores one copy.
- Stop keeps the engine's llama-server loaded; host shutdown stops it.
- Phone: composer chips and Strata say "Not available on this PC yet" after a 501 (tied to the PC that answered) and
  stop polling.
- nvidia-smi's "CUDA UMD Version" header is read by every asset picker (Windows too).
- `LocalApi` accepts `Host: localhost:<port>` on Linux; non-loopback callers get 403.

Online model, end to end: passed. The key was added with `--set-key`, the Lead was switched from the phone to
OpenRouter `z-ai/glm-5.3-flash`, and a chat from the phone got its reply.

## Still open

- Worker option editing from the phone (save, vram, rename, remove, presets) and custom workers: 501 on the host; the
  desktop's `ModelOptions` would have to move to Core first.
- Image generation (sd.cpp) on the host, and the composer's image options.
- The host scans the models folder and Hugging Face cache on its UI loop for worker requests (slow with a large cache).
- Untested: Windows-drive grant and the locked-KWallet fallback on the real wallet.
- Everything Linux-to-Windows (Part 1b proper) waits for a second PC.
