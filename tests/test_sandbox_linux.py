import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
import uuid
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import MagicMock, patch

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
        with patch.object(sandbox_linux, "resolv_file", return_value=Path("/data/y/resolv/resolv.conf")):
            self.assertNotIn("--unshare-net", sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=True))

    def test_bwrap_args_write_and_read_grants(self):
        p, r = os.path.realpath("/p"), os.path.realpath("/r")  # bound by their real paths ("/p" on Linux)
        found = pairs(sandbox_linux.bwrap_args({"/p": "write", "/r": "read"}, "/p", Path("/t"), network=False))
        self.assertIn(["--bind", p, p], found)
        self.assertIn(["--ro-bind", r, r], found)
        self.assertGreater(found.index(["--bind", p, p]), found.index(["--tmpfs", str(Path.home()), "--tmpfs"]))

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
        for hidden in ("/run", "/mnt", "/media", str(sandbox_linux.APP_ROOT), os.path.realpath("/data/y")):  # /run: /run/user, /run/media
            self.assertIn(hidden, tmpfs)
        self.assertGreater(args.index(os.path.realpath("/mnt/c/p")), args.index("/mnt"))  # a granted folder on a drive stays reachable

    def test_bwrap_args_hides_run_sockets(self):
        # /run/systemd/resolve holds systemd-resolved's io.systemd.Resolve socket: a read-only bind still lets a command
        # connect() to it, network or not (DNS exfiltration). Nothing of /run comes back except the bind target of the
        # generated resolv.conf (the resolved path of /etc/resolv.conf, when it is in /run), and only with the network.
        under_run = lambda args: [a for a in args if a == "/run" or a.startswith(("/run/", "/var/run/"))]
        stub, real_realpath = "/run/systemd/resolve/stub-resolv.conf", os.path.realpath
        for resolv in (None, stub):
            with self.subTest(resolv=resolv), patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": "/data/y"}), \
                    patch.object(sandbox_linux, "APP_ROOT", Path("/opt/ao")), \
                    patch.object(sandbox_linux, "resolv_file", return_value=Path("/data/y/resolv/resolv.conf")), \
                    patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: resolv if resolv and p == "/etc/resolv.conf" else real_realpath(p)):
                off = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=False)
                on = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=True)
            self.assertIn(["--tmpfs", "/run"], [off[i:i + 2] for i in range(len(off) - 1)])
            self.assertEqual(under_run(off), ["/run"])
            self.assertEqual(under_run(on), ["/run"] + ([stub] if resolv else []))
            if resolv:
                self.assertGreater(pairs(on).index(["--ro-bind", "/data/y/resolv/resolv.conf", stub]), on.index("/run"))

    def test_dns_forward_and_generated_resolv_conf(self):
        generated = Path("/data/y/resolv/resolv.conf")
        with patch.object(sandbox_linux, "resolv_file", return_value=generated), \
                patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: "/etc/resolv.conf" if p == "/etc/resolv.conf" else os.path.abspath(p)), \
                patch.object(sandbox_linux.os.path, "isfile", return_value=True):
            on = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=True)
            off = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=False)
        self.assertIn(["--ro-bind", str(generated), "/etc/resolv.conf"], pairs(on))
        self.assertNotIn(str(generated), off)
        self.assertEqual(sandbox_linux.PASTA_DNS[sandbox_linux.PASTA_DNS.index("--dns-forward") + 1], sandbox_linux.DNS_ADDRESS)
        self.assertEqual(sandbox_linux.PASTA_DNS[-1], "--")
        self.assertIn("--no-map-gw", sandbox_linux.PASTA_DNS)
        self.assertNotIn("--dns-forward", sandbox_linux.PASTA)
        with patch.object(sandbox_linux, "bwrap_args", return_value=["bwrap"]), patch.object(sandbox_linux.shutil, "which", return_value="/x"), \
                patch.object(sandbox_linux.subprocess, "Popen", side_effect=RuntimeError) as popen:
            for network in (True, False):
                with self.assertRaises(RuntimeError):
                    sandbox_linux.run("n", "true", "/p", Path(tempfile.gettempdir()), network=network)
        started = [c.args[0] for c in popen.call_args_list]
        self.assertEqual(started[0][:len(sandbox_linux.PASTA_DNS)], sandbox_linux.PASTA_DNS)
        self.assertEqual(started[1][0], "bwrap")

    def test_resolv_file_names_forwarder_and_is_private(self):
        with tempfile.TemporaryDirectory() as data, patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": data}):
            path = sandbox_linux.resolv_file()
            self.assertEqual(path.read_text(encoding="utf-8").splitlines()[0], f"nameserver {sandbox_linux.DNS_ADDRESS}")
            self.assertEqual(stat.S_IMODE(os.lstat(path.parent).st_mode), 0o700)

    def test_bwrap_args_skips_symlinked_git(self):
        # a command makes x/.git -> a hidden folder (home): bwrap would mount the link's target there, readable
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as secret:
            (Path(folder) / "x").mkdir()
            try:
                os.symlink(secret, Path(folder) / "x" / ".git", target_is_directory=True)
            except (OSError, NotImplementedError) as exc:
                self.skipTest(f"cannot make a symlink here ({exc}); the mocked variant covers the logic")
            args = sandbox_linux.bwrap_args({folder: "write"}, folder, Path("/t"), network=False)
        named = {os.path.normcase(a) for a in args}
        self.assertNotIn(os.path.normcase(str(Path(folder) / "x" / ".git")), named)
        self.assertNotIn(os.path.normcase(os.path.realpath(secret)), named)

    def test_bwrap_args_skips_symlinked_git_mocked(self):
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as secret:
            (Path(folder) / "x" / ".git").mkdir(parents=True)
            (Path(folder) / "y" / ".git").mkdir(parents=True)  # a real one, still bound read-only
            real_realpath = os.path.realpath
            linked = lambda p: os.path.normcase(str(p)).endswith(os.path.normcase(os.path.join("x", ".git")))
            with patch.object(sandbox_linux.os.path, "islink", side_effect=linked), \
                    patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: secret if linked(p) else real_realpath(p)):
                args = sandbox_linux.bwrap_args({folder: "write"}, folder, Path("/t"), network=False)
        named = [os.path.normcase(a) for a in args]
        self.assertNotIn(os.path.normcase(str(Path(folder) / "x" / ".git")), named)
        self.assertNotIn(os.path.normcase(secret), named)
        self.assertIn(os.path.normcase(str(Path(folder) / "y" / ".git")), named)

    def test_bwrap_args_skips_grant_linked_from_write_folder(self):
        # a command replaces a nested grant with a link to a hidden folder: neither the link nor its target is bound
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as secret:
            nested = str(Path(folder) / "sub")
            Path(nested).mkdir()
            real_realpath = os.path.realpath
            linked = lambda p: os.path.normcase(str(p)) == os.path.normcase(nested)
            with patch.object(sandbox_linux.os.path, "islink", side_effect=linked), \
                    patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: secret if linked(p) else real_realpath(p)):
                args = sandbox_linux.bwrap_args({folder: "write", nested: "read"}, folder, Path("/t"), network=False)
        named = [os.path.normcase(a) for a in args]
        self.assertNotIn(os.path.normcase(secret), named)
        self.assertNotIn(os.path.normcase(nested), named)
        self.assertIn(os.path.normcase(real_realpath(folder)), named)

    def test_bwrap_args_binds_real_path_of_link_outside_write_folders(self):
        # /home -> /var/home (Fedora Silverblue): a link no command could have made resolves, on both sides of the bind
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as target:
            real_realpath = os.path.realpath
            linked = lambda p: os.path.normcase(str(p)) == os.path.normcase(folder)
            with patch.object(sandbox_linux.os.path, "islink", side_effect=linked), \
                    patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: target if linked(p) else real_realpath(p)):
                args = sandbox_linux.bwrap_args({folder: "read"}, folder, Path("/t"), network=False)
        self.assertIn(["--ro-bind", target, target], pairs(args))

    def test_bwrap_args_write_inside_read_stays_writable(self):
        with tempfile.TemporaryDirectory() as folder:
            inner = Path(folder) / "out"
            inner.mkdir()
            args = sandbox_linux.bwrap_args({str(inner): "write", folder: "read"}, folder, Path("/t"), network=False)
        outer, inner = os.path.realpath(folder), os.path.realpath(inner)
        found = pairs(args)
        self.assertLess(found.index(["--ro-bind", outer, outer]), found.index(["--bind", inner, inner]))

    def test_bwrap_args_drops_write_folder_inside_write_folder(self):
        # the parent's bind already makes it writable; binding it again only opens a window to swap it for a link
        with tempfile.TemporaryDirectory() as folder:
            folder = os.path.realpath(folder)
            sub = os.path.join(folder, "sub")
            Path(sub, ".git").mkdir(parents=True)
            args = sandbox_linux.bwrap_args({folder: "write", sub: "write"}, folder, Path("/t"), network=False)
        found = pairs(args)
        self.assertNotIn(["--bind", sub, sub], found)
        git = [i for i, p in enumerate(found) if p[0] == "--ro-bind" and p[1].endswith(".git")]
        self.assertTrue(git)
        self.assertGreater(git[0], found.index(["--bind", folder, folder]))

    def test_bwrap_args_keeps_write_folder_inside_read_inside_write(self):
        with tempfile.TemporaryDirectory() as folder:
            folder = os.path.realpath(folder)
            read, write = os.path.join(folder, "r"), os.path.join(folder, "r", "w")
            os.makedirs(write)
            found = pairs(sandbox_linux.bwrap_args({folder: "write", read: "read", write: "write"}, folder, Path("/t"), network=False))
        self.assertLess(found.index(["--ro-bind", read, read]), found.index(["--bind", write, write]))

    def test_bwrap_args_rehides_app_and_data_inside_grant(self):
        # a grant holding the data root (project folder = home) must not bring the keys back
        with tempfile.TemporaryDirectory() as folder:
            root = os.path.realpath(folder)
            app, data, skills, temp = (os.path.join(root, *p) for p in (("app",), ("data",), ("data", "skills"), ("data", "sandbox", "tmp")))
            for d in (app, skills, temp):
                os.makedirs(d)
            with patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": data}), patch.object(sandbox_linux, "APP_ROOT", Path(app)):
                found = pairs(sandbox_linux.bwrap_args({root: "write", skills: "read"}, root, Path(temp), network=False))
                held = pairs(sandbox_linux.bwrap_args({data: "read"}, root, Path(temp), network=False))
        last = lambda found, p: max(i for i, t in enumerate(found) if t[:len(p)] == p)
        grant = found.index(["--bind", root, root])
        for hidden in (app, data):
            self.assertGreater(last(found, ["--tmpfs", hidden]), grant)
        self.assertGreater(last(found, ["--ro-bind", skills, skills]), last(found, ["--tmpfs", data]))
        self.assertGreater(last(found, ["--bind", temp, temp]), last(found, ["--tmpfs", data]))
        self.assertGreater(last(held, ["--tmpfs", data]), held.index(["--ro-bind", data, data]))  # held, still hidden
        self.assertEqual(len([t for t in held if t[1:] == [data, data]]), 1)

    def test_bwrap_args_git_link_into_grant_binds_target(self):
        # repo's layout: proj/.git -> ../.repo/projects/proj.git, inside the write folder: its target stays read-only
        with tempfile.TemporaryDirectory() as folder:
            folder = os.path.realpath(folder)
            link, target = os.path.join(folder, "proj", ".git"), os.path.join(folder, ".repo", "projects", "proj.git")
            os.makedirs(link)
            os.makedirs(target)
            real_realpath = os.path.realpath
            linked = lambda p: os.path.normcase(str(p)) == os.path.normcase(link)
            with patch.object(sandbox_linux.os.path, "islink", side_effect=linked), \
                    patch.object(sandbox_linux.os.path, "realpath", side_effect=lambda p: target if linked(p) else real_realpath(p)):
                found = pairs(sandbox_linux.bwrap_args({folder: "write"}, folder, Path("/t"), network=False))
        self.assertGreater(found.index(["--ro-bind", target, target]), found.index(["--bind", folder, folder]))

    def test_bwrap_args_hides_real_data_root_and_home(self):
        real_realpath = os.path.realpath
        with patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": "/link/data"}), \
                patch.object(sandbox_linux.os.path, "isdir", return_value=True), \
                patch.object(sandbox_linux.os.path, "realpath",
                             side_effect=lambda p: "/real/data" if p == "/link/data" else "/real/home" if p == str(Path.home()) else real_realpath(p)):
            args = sandbox_linux.bwrap_args({}, "/p", Path("/t"), network=False)
        tmpfs = [args[i + 1] for i in range(len(args) - 1) if args[i] == "--tmpfs"]
        self.assertIn("/real/data", tmpfs)
        self.assertIn("/real/home", tmpfs)
        self.assertNotIn("/link/data", tmpfs)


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

    def test_sync_grants_keeps_state_in_memory(self):
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as state:
            sandbox_linux.sync_grants("n", "n", {folder: "write"}, Path(state))
            self.assertEqual(os.listdir(state), [])  # nothing on disk another user could plant or read
        self.assertEqual(sandbox_linux._STATE["n"]["grants"], {folder: "write"})

    def test_sync_grants_records_existing_git(self):
        # bwrap_args binds every .git read-only, so only a .git a command makes later is reported to the user
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as state:
            (Path(folder) / ".git").mkdir()
            sandbox_linux.sync_grants("n", "n", {folder: "write"}, Path(state))
            self.assertEqual(sandbox_linux.unprotected_git("n", {folder: "write"}, Path(state)), [])
            (Path(folder) / "made" / ".git").mkdir(parents=True)
            self.assertEqual(len(sandbox_linux.unprotected_git("n", {folder: "write"}, Path(state))), 1)

    def test_risky_git_flags_symlinked_git(self):
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / ".git").mkdir()
            self.assertEqual(sandbox.risky_git(str(Path(folder) / ".git"), posix=True), "")
            with patch.object(sandbox.os.path, "islink", return_value=True):
                self.assertIn("link", sandbox.risky_git(str(Path(folder) / ".git"), posix=True))
                self.assertEqual(sandbox.risky_git(str(Path(folder) / ".git"), posix=False), "")  # Windows unchanged

    def test_private_dir_refuses_foreign_and_closes_own(self):
        # its own group-writable folder (umask 002) is closed to 0700; a link or another user's folder is refused
        with tempfile.TemporaryDirectory() as folder:
            for mode, uid, ok in ((stat.S_IFDIR | 0o700, 1000, True), (stat.S_IFDIR | 0o700, 0, False),
                                  (stat.S_IFDIR | 0o775, 1000, True), (stat.S_IFDIR | 0o777, 0, False),
                                  (stat.S_IFLNK | 0o777, 1000, False)):
                with self.subTest(mode=oct(mode), uid=uid), \
                        patch.object(sandbox_linux.os, "lstat", return_value=SimpleNamespace(st_mode=mode, st_uid=uid)), \
                        patch.object(sandbox_linux.os, "getuid", create=True, return_value=1000), \
                        patch.object(sandbox_linux.os, "chmod") as chmod:
                    if ok:
                        self.assertEqual(sandbox_linux.private_dir(Path(folder) / "home"), Path(folder) / "home")
                        chmod.assert_called_once_with(Path(folder) / "home", 0o700)
                    else:
                        self.assertRaises(sandbox.SandboxError, sandbox_linux.private_dir, Path(folder) / "home")
                        chmod.assert_not_called()

    def run_fake(self, finished):
        read_fd, write_fd = os.pipe()
        os.close(write_fd)
        proc = MagicMock(pid=4321, returncode=0 if finished else None, stdout=os.fdopen(read_fd, "rb"))

        def wait(timeout=None):
            if timeout is not None and not finished:
                raise subprocess.TimeoutExpired("bwrap", timeout)
            return 0
        proc.wait.side_effect = wait
        proc.poll.return_value = 0 if finished else None
        with patch.object(sandbox_linux.shutil, "which", return_value="/usr/bin/bwrap"), \
                patch.object(sandbox_linux.subprocess, "Popen", return_value=proc), \
                patch.object(sandbox_linux, "_kill_group") as kill:
            sandbox_linux.run("n", "echo hi", "/p", Path(tempfile.gettempdir()), timeout=0.05)
        return kill

    def test_run_never_kills_a_reaped_pid(self):
        self.run_fake(finished=True).assert_not_called()  # the pid may be another program's group by now

    def test_run_kills_group_on_timeout(self):
        self.run_fake(finished=False).assert_called_once_with(4321)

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

    @unittest.skipUnless(shutil.which("bwrap") and shutil.which("pasta") and os.name != "nt", "needs bwrap and pasta on Linux")
    def test_real_dns_resolves_and_host_loopback_stays_unreachable(self):
        import socket
        try:
            socket.getaddrinfo("example.com", 443)
        except OSError:
            self.skipTest("no network")
        with socket.socket() as server, tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as home, \
                patch.dict(os.environ, {"AGENT_ORCHESTRATOR_DATA": str(Path(home) / "data")}):
            server.bind(("127.0.0.1", 0))
            server.listen(1)
            port = server.getsockname()[1]
            sandbox_linux.sync_grants("dns", "dns", {folder: "write"}, Path(home) / "grants")
            code, output = sandbox_linux.run("dns", "getent hosts example.com", folder, Path(home) / "tmp", network=True)
            self.assertEqual(code, 0, output)
            self.assertIn("example.com", output)
            code, output = sandbox_linux.run("dns", f"exec 3<>/dev/tcp/127.0.0.1/{port}", folder, Path(home) / "tmp", network=True)
            self.assertNotEqual(code, 0, output)  # the host's loopback is not the sandbox's
            code, output = sandbox_linux.run("dns", "cat /etc/resolv.conf; echo x > /etc/resolv.conf", folder, Path(home) / "tmp", network=True)
            self.assertIn(f"nameserver {sandbox_linux.DNS_ADDRESS}", output)
            self.assertNotEqual(code, 0, output)  # read-only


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
