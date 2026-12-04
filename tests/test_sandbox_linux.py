import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import uuid
from pathlib import Path
from unittest.mock import patch

import sandbox
import sandbox_linux


def pairs(args):
    return [args[i:i + 3] for i in range(len(args) - 2)]


class BwrapArgsTests(unittest.TestCase):
    def test_bwrap_args_no_network_unshares_net(self):
        args = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=False)
        self.assertEqual(args[0], "bwrap")
        self.assertIn("--unshare-net", args)

    def test_bwrap_args_network_leaves_net_to_pasta(self):
        self.assertNotIn("--unshare-net", sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=True))

    def test_bwrap_args_write_and_read_grants(self):
        found = pairs(sandbox_linux.bwrap_args({"/p": "write", "/r": "read"}, "/p", Path("/t"), network=False))
        self.assertIn(["--bind", "/p", "/p"], found)
        self.assertIn(["--ro-bind", "/r", "/r"], found)
        self.assertGreater(found.index(["--bind", "/p", "/p"]), found.index(["--tmpfs", str(Path.home()), "--tmpfs"]))

    def test_bwrap_args_git_read_only(self):
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / ".git").mkdir()
            args = sandbox_linux.bwrap_args({folder: "write"}, folder, Path("/t"), network=False)
        bind = [i for i in range(len(args) - 1) if args[i] == "--bind" and args[i + 1] == folder]
        git = [i for i in range(len(args) - 1) if args[i] == "--ro-bind" and args[i + 1].endswith(".git")]
        self.assertTrue(bind and git)
        self.assertGreater(git[0], bind[0])

    def test_bwrap_args_die_with_parent(self):
        args = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=False)
        self.assertIn("--die-with-parent", args)
        self.assertIn("--unshare-pid", args)

    def test_bwrap_args_hides_drives_session_and_app(self):
        with patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": "/data/y"}), \
                patch.object(sandbox_linux.os.path, "isdir", return_value=True):
            args = sandbox_linux.bwrap_args({"/mnt/c/p": "write"}, "/mnt/c/p", Path("/t"), network=False)
        tmpfs = [args[i + 1] for i in range(len(args) - 1) if args[i] == "--tmpfs"]
        for hidden in ("/run/user", "/mnt", "/media", "/run/media", str(sandbox_linux.APP_ROOT), "/data/y"):
            self.assertIn(hidden, tmpfs)
        self.assertGreater(args.index("/mnt/c/p"), args.index("/mnt"))  # a granted folder on a drive stays reachable


class RunTests(unittest.TestCase):
    def test_run_without_bwrap_names_package(self):
        with patch.object(sandbox_linux.shutil, "which", return_value=None), \
                patch.object(sandbox_linux.subprocess, "Popen") as popen:
            code, text = sandbox_linux.run("n", "echo hi", "/p", Path(tempfile.gettempdir()))
        self.assertEqual(code, 1)
        self.assertIn("bubblewrap", text)
        popen.assert_not_called()

    def test_run_network_without_pasta_names_package(self):
        with patch.object(sandbox_linux.shutil, "which", side_effect=lambda n: None if n == "pasta" else "/usr/bin/" + n), \
                patch.object(sandbox_linux.subprocess, "Popen") as popen:
            code, text = sandbox_linux.run("n", "echo hi", "/p", Path(tempfile.gettempdir()), network=True)
        self.assertEqual(code, 1)
        self.assertIn("passt", text)
        popen.assert_not_called()

    def test_sync_grants_writes_state(self):
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as state:
            sandbox_linux.sync_grants("n", "n", {folder: "write"}, Path(state))
            saved = json.loads((Path(state) / "n.json").read_text(encoding="utf-8"))
        self.assertEqual(saved["grants"], {str(Path(folder).resolve()): "write"})

    def test_sync_grants_records_existing_git(self):
        # bwrap_args binds every .git read-only, so only a .git a command makes later is reported to the user
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as state:
            (Path(folder) / ".git").mkdir()
            sandbox_linux.sync_grants("n", "n", {folder: "write"}, Path(state))
            self.assertEqual(sandbox.unprotected_git("n", {folder: "write"}, Path(state)), [])

    def test_secret_values_without_winreg(self):
        with patch.dict(sys.modules, {"winreg": None}):
            self.assertIn("abcdefghijkl", sandbox.secret_values(["abcdefghijkl"]))

    @unittest.skipUnless(shutil.which("bwrap") and os.name != "nt", "Linux only")
    def test_real_bwrap_blocks_home(self):
        probe = Path.home() / f".ao-sandbox-probe-{uuid.uuid4().hex}"
        probe.write_text("host-secret-text", encoding="utf-8")
        try:
            with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as home:
                sandbox_linux.sync_grants("probe", "probe", {folder: "write"}, Path(home) / "grants")
                _, output = sandbox_linux.run("probe", f"cat {probe}; echo x > {probe}.w; echo ok > {folder}/out", folder,
                                              Path(home) / "tmp")
                self.assertNotIn("host-secret-text", output)  # home is hidden
                self.assertFalse(Path(f"{probe}.w").exists())  # and a write there never reaches it
                self.assertEqual((Path(folder) / "out").read_text(encoding="utf-8").strip(), "ok")
        finally:
            probe.unlink(missing_ok=True)
            Path(f"{probe}.w").unlink(missing_ok=True)


class ImportTests(unittest.TestCase):
    def test_sandbox_imports_without_wintypes(self):
        engine = str(Path(__file__).resolve().parent.parent / "engine")
        code = chr(10).join([
            "import sys, os, pathlib, subprocess, threading, json, re, base64, ctypes, time, shutil, signal, types, typing",
            "class Block:",
            "    def find_spec(self, name, path=None, target=None):",
            "        if name == 'ctypes.wintypes': raise ImportError('blocked')",
            "sys.meta_path.insert(0, Block())",
            "sys.modules.pop('ctypes.wintypes', None)",
            f"sys.path.insert(0, {engine!r})",
            "import sandbox_linux  # its Path use needs the real os.name; sandbox's own module level is what is under test",
            "os.name = 'posix'",
            "import sandbox",
            "print('ok')"])
        proc = subprocess.run([sys.executable, "-c", code], capture_output=True, text=True)
        self.assertIn("ok", proc.stdout, proc.stderr)


if __name__ == "__main__":
    unittest.main()
