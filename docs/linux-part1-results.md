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

## Left for Part 1b

- The host cannot choose a worker's model, set the composer (Lead, Vision, Research, Effort), take API keys, or download
  runtimes: all desktop-only. The checklist's local and online model steps need these, or a Linux desktop app.
- The composer chips fail silently on a 501 (`opts && set(...)`): they should show the error state.
- The phone polls `/api/strata` every 2 s and gets 501 each time.
- The host does not pass `AGENT_ORCHESTRATOR_PROMPTS`, `_PONYTAIL` or `_MULTI_MODEL` to the engine, so the phone's
  Ponytail setting saves but does nothing.
- `nvidia-smi` on this driver prints "CUDA UMD Version", which the asset pickers' regex misses. Harmless here; on a 12.x
  driver it could pick a 13.x build. Affects Windows too.
- `LocalApi` on Linux has the same Host-routing problem: a client calling `http://localhost:<port>` gets 404.
- A send whose engine fails to start saves the message but publishes no `saved`, so a retry stores it twice.
- The phone's Stop kills the engine's whole process tree; the desktop keeps a llama-server it started loaded.
- Windows-drive grant, sd.cpp image generation, the locked-KWallet fallback and an online model are untested.
