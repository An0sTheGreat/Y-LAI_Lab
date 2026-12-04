"""Host-side command sandbox for Linux (bubblewrap): sandbox.py's AppContainer counterpart, which sandbox.py loads on POSIX.

A command sees the file system read-only, with these replaced by empty tmpfs: /tmp, $HOME, /run (its sockets: the
session bus, where systemd-run --user would run commands unconfined, docker.sock, the system bus; only DNS's
/run/systemd/resolve comes back, read-only), the mounted drives (/mnt, /media), the Agent Orchestrator folder and its data
root (keys). The conversation's granted folders are then bound back (write or read, parents first), so a granted folder in
a hidden place stays reachable; every .git in a write folder stays read-only. Only real folders are bound: a link a
command could have made (in a folder it can write) never stands in for a grant, and a .git that is a link is not bound. It runs in its own PID and IPC
namespaces and session, dies with the engine, and has no network unless the network is granted for the command: then
pasta gives it a network namespace of its own with outbound internet, no port forwarding either way, and the host's
loopback never mapped in. sandbox.clean_env drops secret-named variables. Nothing runs unconfined: without bwrap (or
pasta, when the network is asked for) the command is refused.

Known gaps: with the network granted the LAN is reachable too (Windows' internetClient excludes it); DNS through a
loopback resolver (systemd-resolved's 127.0.0.53) inside pasta's namespace is still to be checked on Linux.
"""
from __future__ import annotations

import os
import shutil
import signal
import stat
import subprocess
import threading
import time
from pathlib import Path

APP_ROOT = Path(__file__).resolve().parent.parent  # the folder holding engine/ (orchestrator.ROOT): api_key.txt lives there
PASTA = ["pasta", "--config-net", "--no-map-gw", "--quiet", "-t", "none", "-u", "none", "-T", "none", "-U", "none", "--"]
_STATE: dict[str, dict] = {}  # container name -> {"grants", "git"}: kept in memory, never in a folder another user could plant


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


def private_dir(path: Path) -> Path:
    """`path`, made if missing (0700) and checked: a real folder, not a link, owned by this user and writable by no one
    else, so no other user can swap in what commands get to write (the sandbox's temp folder lives in it)."""
    from sandbox import SandboxError
    path.mkdir(mode=0o700, parents=True, exist_ok=True)
    info = os.lstat(path)
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o022:
        raise SandboxError(f"{path} is a link, another user's folder or writable by others: the sandbox will not use it")
    return path


def sync_grants(name: str, sid: str, wanted: dict[str, str], state_dir: Path) -> None:
    """Records `wanted` ({folder: "write"|"read"}) in memory for run (state_dir is not used). The .git entries of the
    write folders are recorded too: bwrap_args binds them read-only, so unprotected_git reports only those a command
    makes later."""
    from sandbox import find_git
    _STATE[name] = {"grants": dict(wanted), "git": {g for p, access in wanted.items() if access == "write" for g in find_git(p)}}


def unprotected_git(name: str, wanted: dict[str, str], state_dir: Path) -> list[str]:
    """The .git entries in the write folders that sync_grants has not recorded yet (made by a command)."""
    from sandbox import find_git
    known = _STATE.get(name, {}).get("git", set())
    return [g for path, access in wanted.items() if access == "write" for g in find_git(path) if g not in known]


def _inside(path: str, folder: str) -> bool:
    try:
        return os.path.normcase(os.path.commonpath([path, folder])) == os.path.normcase(folder)
    except ValueError:  # different drives (Windows, in tests)
        return False


def _real(path: str, writable: list[str]) -> str | None:
    """`path`'s real path, or None when a link on the way to it lies in a folder commands can write: a command could have
    made it, to get a hidden or ungranted folder bound in the grant's place. Links elsewhere (/home -> /var/home) resolve."""
    parts = Path(os.path.abspath(path)).parts
    for i in range(1, len(parts)):
        here = os.path.join(*parts[:i + 1])
        if os.path.islink(here) and any(_inside(os.path.join(os.path.realpath(os.path.dirname(here)), parts[i]), w) for w in writable):
            return None
    return os.path.realpath(path)


def bwrap_args(grants: dict[str, str], cwd: str, temp: Path, network: bool) -> list[str]:
    from sandbox import find_git
    home, data = os.path.realpath(str(Path.home())), os.path.realpath(data_root())
    args = ["bwrap", "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--tmpfs", home, "--tmpfs", "/run"]
    if os.path.isdir("/var/run") and not os.path.islink("/var/run"):
        args += ["--tmpfs", "/var/run"]  # usually a link to /run, which is hidden already
    args += ["--ro-bind-try", "/run/systemd/resolve", "/run/systemd/resolve"]  # DNS (resolv.conf's target); no sockets
    for hidden in sorted(("/mnt", "/media", str(APP_ROOT), data), key=lambda p: len(Path(p).parts)):  # parents first
        if os.path.isdir(hidden):
            args += ["--tmpfs", hidden]
    args += ["--bind", str(temp), str(temp)]
    writable = [os.path.realpath(p) for p, access in grants.items() if access == "write"] + [os.path.realpath(str(temp))]
    binds = sorted(((real, access) for p, access in grants.items() if (real := _real(p, writable))),
                   key=lambda b: len(Path(b[0]).parts))  # parents first: a write folder inside a read one stays writable
    args += [a for real, access in binds for a in ("--bind" if access == "write" else "--ro-bind", real, real)]
    # ponytail: walks the write trees on every command (find_git's 20000-folder cap), as sync_grants does
    args += [a for real, access in binds if access == "write" for g in find_git(real)  # last: nothing binds over them
             if not os.path.islink(g) and _inside(os.path.realpath(g), real) for a in ("--ro-bind", g, g)]
    args += ["--unshare-pid", "--unshare-ipc", "--die-with-parent", "--new-session", "--chdir", os.path.realpath(cwd)]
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
    grants = _STATE.get(name, {}).get("grants", {})  # nothing synced: only the temp folder is writable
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
        if proc.poll() is None:  # never once reaped: the pid could be another program's by then
            _kill_group(proc.pid)  # its own session (start_new_session), with the command's children
        proc.wait()  # a command that ended took its children along: its PID namespace ends with it
        reader.join(5)
        proc.stdout.close()
    output = b"".join(chunks).decode("utf-8", errors="replace")
    if len(output) > OUTPUT_LIMIT:
        output = output[:OUTPUT_LIMIT // 3] + f"\n... {len(output) - OUTPUT_LIMIT} characters cut ...\n" + output[-2 * OUTPUT_LIMIT // 3:]
    return (proc.returncode if finished else None), output
