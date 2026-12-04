"""Host-side command sandbox for Linux (bubblewrap): sandbox.py's AppContainer counterpart, which sandbox.py loads on POSIX.

A command sees the file system read-only, with these replaced by empty tmpfs: /tmp, $HOME, /run/user (the session bus:
systemd-run --user would run commands unconfined), the mounted drives (/mnt, /media, /run/media), the Agent Orchestrator
folder and its data root (keys). The conversation's granted folders are then bound back (write or read), so a granted
folder in a hidden place stays reachable; every .git in a write folder stays read-only. It runs in its own PID and IPC
namespaces and session, dies with the engine, and has no network unless the network is granted for the command: then
pasta gives it a network namespace of its own with outbound internet, no port forwarding either way, and the host's
loopback never mapped in. sandbox.clean_env drops secret-named variables. Nothing runs unconfined: without bwrap (or
pasta, when the network is asked for) the command is refused.

Known gaps: with the network granted the LAN is reachable too (Windows' internetClient excludes it); DNS through a
loopback resolver (systemd-resolved's 127.0.0.53) inside pasta's namespace is still to be checked on Linux.
"""
from __future__ import annotations

import json
import os
import shutil
import signal
import subprocess
import threading
import time
from pathlib import Path

APP_ROOT = Path(__file__).resolve().parent.parent  # the folder holding engine/ (orchestrator.ROOT): api_key.txt lives there
PASTA = ["pasta", "--config-net", "--no-map-gw", "--quiet", "-t", "none", "-u", "none", "-T", "none", "-U", "none", "--"]
_STATE: dict[str, Path] = {}  # container name -> the state_dir sync_grants used


def container_sid(name: str) -> tuple[None, str]:
    return None, name


def setup_done() -> bool:
    return True


def environment_protected() -> bool:
    return False


def environment_secrets() -> list[str]:
    return []  # no HKCU\Environment here; clean_env drops secret-named variables


def list_ancestors(folder: str) -> None:
    pass  # the root is bound read-only: every ancestor already lists


def final_path(path: str) -> str:
    return os.path.realpath(path)


def data_root() -> str:
    """The app's data root on Linux (the launcher's PlatformPaths.DataRoot)."""
    return os.environ.get("AGENT_ORCHESTRATOR_DATA") or os.path.join(
        os.environ.get("XDG_DATA_HOME") or os.path.join(str(Path.home()), ".local", "share"), "y-lai-lab")


def sync_grants(name: str, sid: str, wanted: dict[str, str], state_dir: Path) -> None:
    """Records `wanted` ({folder: "write"|"read"}) in <state_dir>/<name>.json for run. The .git entries of the write
    folders are recorded too: bwrap_args binds every one read-only, so sandbox.unprotected_git reports only those a
    command makes later."""
    from sandbox import find_git
    state_dir.mkdir(parents=True, exist_ok=True)
    grants = {str(Path(p).resolve()): access for p, access in wanted.items()}
    git = {g: "ro-bind" for p, access in wanted.items() if access == "write" for g in find_git(p)}
    (state_dir / f"{name}.json").write_text(json.dumps({"grants": grants, "git": git}), encoding="utf-8")
    _STATE[name] = state_dir


def bwrap_args(grants: dict[str, str], cwd: str, temp: Path, network: bool) -> list[str]:
    from sandbox import find_git
    args = ["bwrap", "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--tmpfs", str(Path.home())]
    for hidden in ("/run/user", "/mnt", "/media", "/run/media", str(APP_ROOT), data_root()):  # parents before children
        if os.path.isdir(hidden):
            args += ["--tmpfs", hidden]
    args += ["--bind", str(temp), str(temp)]
    args += [a for p, access in grants.items() if access == "write" for a in ("--bind", p, p)]
    args += [a for p, access in grants.items() if access == "read" for a in ("--ro-bind", p, p)]
    # ponytail: walks the write trees on every command (find_git's 20000-folder cap), as sync_grants does
    args += [a for p, access in grants.items() if access == "write" for g in find_git(p) for a in ("--ro-bind", g, g)]
    args += ["--unshare-pid", "--unshare-ipc", "--die-with-parent", "--new-session", "--chdir", cwd]
    return args + ([] if network else ["--unshare-net"])


def _kill_group(pid: int) -> None:
    try:
        os.killpg(pid, signal.SIGKILL)  # the child's own session (start_new_session): never the engine's group
    except ProcessLookupError:
        pass


def run(name: str, command: str, cwd: str, temp: Path, *, shell: str = "bash", network: bool = False,
        timeout: float = 120.0, stop: threading.Event | None = None) -> tuple[int | None, str]:
    """Runs `command` under bubblewrap with the grants sync_grants recorded for `name`; returns (exit code, or None on
    timeout or `stop`, combined output clipped to OUTPUT_LIMIT), as sandbox.run does."""
    from sandbox import OUTPUT_LIMIT, clean_env
    if not shutil.which("bwrap"):
        return 1, "The command sandbox needs bubblewrap: install the 'bubblewrap' package. Commands never run without it."
    if network and not shutil.which("pasta"):
        return 1, "Network access in the command sandbox needs pasta: install the 'passt' package (it provides pasta)."
    try:
        grants = json.loads((_STATE[name] / f"{name}.json").read_text(encoding="utf-8"))["grants"]
    except (KeyError, OSError, ValueError, TypeError):
        grants = {}  # nothing synced: only the temp folder is writable
    temp.mkdir(parents=True, exist_ok=True)
    args = (PASTA if network else []) + bwrap_args(grants, cwd, temp, network) + [shell, "-lc", command]
    proc = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            env=clean_env(temp), start_new_session=True)
    chunks: list[bytes] = []
    reader = threading.Thread(target=lambda: chunks.extend(iter(lambda: os.read(proc.stdout.fileno(), 65536), b"")), daemon=True)
    reader.start()
    deadline, finished = time.monotonic() + timeout, False
    try:
        while not finished and time.monotonic() < deadline and not (stop and stop.is_set()):
            try:
                proc.wait(min(0.25, max(0.001, deadline - time.monotonic())))
                finished = True
            except subprocess.TimeoutExpired:
                pass
    finally:
        _kill_group(proc.pid)  # the command's children too, finished or not (--die-with-parent ends the sandbox's tree)
        proc.wait()
        reader.join(5)
        proc.stdout.close()
    output = b"".join(chunks).decode("utf-8", errors="replace")
    if len(output) > OUTPUT_LIMIT:
        output = output[:OUTPUT_LIMIT // 3] + f"\n... {len(output) - OUTPUT_LIMIT} characters cut ...\n" + output[-2 * OUTPUT_LIMIT // 3:]
    return (proc.returncode if finished else None), output
