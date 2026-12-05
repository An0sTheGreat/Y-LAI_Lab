# Linux Part 1 — checklist for the Linux install

Everything below can only be checked on the Linux install (KDE Plasma, Wayland, RTX 5080). Windows-side checks all passed
on branch `linux`. Run these from a clone of the repo on branch `linux`; the host finds `engine/orchestrator.py` by
walking up from where it runs.

## Setup

- A KDE distro with glibc 2.38+ (Kubuntu 24.04+, Fedora 40+, Arch, openSUSE Tumbleweed).
- Packages: `python3` (3.11+), `bubblewrap`, `passt` (provides `pasta`), `libsecret-tools` (provides `secret-tool`),
  NVIDIA driver with CUDA 12.8+ (`nvidia-smi` works), .NET 8 SDK (only to build), Tailscale (for the phone app),
  `nodejs` (only to run the phone app's tests).
- Once: `sudo tailscale set --operator=$USER`, or the host exits with "serve config denied".
- If you share the Windows models folder: mount the NTFS drive read-write (ntfs3) and turn Windows Fast Startup off.

## Build

```bash
git clone <repo> && cd <repo> && git checkout linux && git lfs pull
bash publish-linux.sh            # -> dist-linux/y-lai-lab-host
./dist-linux/y-lai-lab-host --self-test   # expect "self-test passed", exit 0
```

## Engine and sandbox

```bash
python3 -m unittest tests.test_sandbox_linux -v   # expect 0 skipped (the real-bwrap test runs here)
```

- In a chat with command running on: a command can write in the granted project folder but not in `~`
  (e.g. `touch ~/x` succeeds inside but `~/x` never appears outside: `~` is a throwaway tmpfs), cannot see `~/.ssh` or the data root (`~/.local/share/y-lai-lab`), and `ls /run` is empty.
- With network granted for one command: `curl -sI https://example.com` works; `curl http://127.0.0.1:<llama port>` fails.
  Note whether DNS works (systemd-resolved) — report it if not.
- A project folder on the Windows drive (`/run/media/<you>/<drive>/...`) can be granted for writing.
- Stop a running reply: `pgrep -a llama-server` / `pgrep -a bwrap` show nothing left over once it ends.

## Runtimes

- Settings > System > Download llama-server picks a Linux build: CUDA if one fits the driver, else Vulkan.
  Start a local model; `nvidia-smi` shows llama-server on the GPU. If it is Vulkan, note the tokens/s.
- Image Gen downloads a Linux sd.cpp build and makes one picture (later: images are 501 in the interim host).

## Interim host (phone app)

```bash
./dist-linux/y-lai-lab-host      # prints the tailnet URL
```

- Open the URL on the phone: the chat list shows; send a message to a local model and to an online model; Stop works.
- Settings load and save; local and remote model lists show.
- Tabs the host doesn't support yet (images, voice, terminal, browser, Strata, Basalt, memory) show the phone app's
  error state, not a crash.
- Ctrl+C the host: `tailscale serve status` shows nothing left published. Repeat with `kill <pid>` (SIGTERM).
- API keys: save an OpenRouter key from the phone's Settings; `secret-tool lookup service y-lai-lab key <label>` prints it.
  With KWallet closed, saving still works and the file under `~/.local/share/y-lai-lab/secrets/` is mode 600.
- Memory/CPU figures in System Monitoring look right (they come from /proc).

Report anything that fails with what you saw; the Part 1b plan (Linux as the primary) is written after this.
