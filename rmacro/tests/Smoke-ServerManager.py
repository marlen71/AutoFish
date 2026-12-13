"""Windows-only GUI + real Caddy integration with isolated fixture data."""
import base64
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
from pathlib import Path
import socket
import ssl
import struct
import subprocess
import sys
import tempfile
import time
import tkinter as tk
from tkinter import ttk
import urllib.request

SERVER = Path(__file__).resolve().parents[1] / "server"
sys.path.insert(0, str(SERVER))
import internet_gateway as gateway
import manager_core as core
import manager_gui as gui
import server


def free_port_both():
    for _ in range(40):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as tcp:
            tcp.bind(("127.0.0.1", 0))
            port = tcp.getsockname()[1]
            try:
                with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as udp:
                    udp.bind(("127.0.0.1", port))
                    return port
            except OSError:
                pass
    raise RuntimeError("Could not find a free TCP/UDP test port")


def descendants(widget):
    result = []
    for child in widget.winfo_children():
        result.append(child)
        result.extend(descendants(child))
    return result


def check_job_closes_child(directory):
    pidfile = directory / "job-child.pid"
    code = r'''
import os, pathlib, subprocess, sys
sys.path.insert(0, sys.argv[1])
from manager_core import KillOnCloseJob
job = KillOnCloseJob()
p = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(120)'], creationflags=0x08000000)
try:
    job.assign(p)
except Exception:
    p.terminate()
    p.wait()
    raise
pathlib.Path(sys.argv[2]).write_text(str(p.pid), encoding='ascii')
os._exit(0)
'''
    result = subprocess.run([sys.executable, "-c", code, str(SERVER), str(pidfile)], timeout=20, capture_output=True)
    if result.returncode != 0 or not pidfile.is_file():
        raise RuntimeError("Could not test Windows job cleanup: " + result.stderr.decode(errors="replace"))
    pid = int(pidfile.read_text(encoding="ascii"))
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    handle = kernel.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
    if not handle:
        return  # already exited and reaped
    try:
        if kernel.WaitForSingleObject(handle, 5000) != 0:
            # Ensure an unsuccessful test does not leave a sleeper behind.
            subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True, timeout=10)
            raise AssertionError("The child survived the manager's forced exit")
    finally:
        kernel.CloseHandle(handle)


def main(bundle):
    if os.name != "nt":
        raise RuntimeError("This test requires Windows")
    core.DEFAULT_BUNDLE = Path(bundle).resolve()
    errors, infos = [], []
    gui.messagebox.showerror = lambda title, text, **kwargs: errors.append((title, text))
    gui.messagebox.showinfo = lambda title, text, **kwargs: infos.append((title, text))
    gui.messagebox.askyesno = lambda *args, **kwargs: True
    old_public, old_backend = gateway.PUBLIC_PORT, gateway.BACKEND_PORT
    gateway.PUBLIC_PORT = free_port_both()
    gateway.BACKEND_PORT = free_port_both()
    while gateway.BACKEND_PORT == gateway.PUBLIC_PORT:
        gateway.BACKEND_PORT = free_port_both()
    with tempfile.TemporaryDirectory(prefix="eternal-manager-ui-") as temporary:
        temp = Path(temporary)
        owner = temp / "Owner's сервер"
        owner.mkdir()
        backup_dir = temp / "private backups"
        backup_dir.mkdir()
        gui.initial_folder = lambda: owner
        gui.preference_path = lambda: temp / "prefs" / "manager.json"
        gui.filedialog.askdirectory = lambda **kwargs: str(backup_dir)
        check_job_closes_child(temp)
        root = tk.Tk()
        app = None
        try:
            app = gui.ManagerWindow(root, capture_output=False)
            def pump(condition, description, timeout=90):
                deadline = time.monotonic() + timeout
                while time.monotonic() < deadline:
                    root.update()
                    if errors:
                        raise AssertionError("GUI error while %s: %r" % (description, errors))
                    if condition():
                        return
                    time.sleep(0.05)
                raise AssertionError("Timed out " + description + "; status=" + app.status.get())

            pump(lambda: app.ready and not app.busy, "checking bundled dependencies")
            assert app.folder == owner.resolve()
            assert not server.DEFAULT_DB.exists(), "Opening the GUI created an unexpected database"
            app.admin_dialog(False)
            dialogs = [item for item in root.winfo_children() if isinstance(item, tk.Toplevel)]
            assert len(dialogs) == 1
            controls = descendants(dialogs[0])
            entries = [item for item in controls if isinstance(item, ttk.Entry)]
            assert len(entries) == 3
            for entry, value in zip(entries, ("fixture_owner", "fixture strong admin password", "fixture strong admin password")):
                entry.insert(0, value)
            buttons = [item for item in controls if isinstance(item, ttk.Button) and item.cget("text") == "Сохранить"]
            assert len(buttons) == 1
            buttons[0].invoke()
            pump(lambda: not app.busy and server.DEFAULT_DB.is_file(), "creating administrator")
            assert server.Database(server.DEFAULT_DB).has_admin()
            assert "fixture strong admin password" not in app.log_view.get("1.0", "end")

            app.public_ip.set("8.8.8.8")
            app.configure_internet()
            pump(lambda: not app.busy and app.last_client is not None, "configuring HTTPS")
            first = Path(app.last_client)
            assert first.is_file()
            configured = first.read_bytes()
            marker = server.LOADER_PINNED_CONFIG_MAGIC
            assert configured.endswith(marker)
            size = struct.unpack("<I", configured[-len(marker)-4:-len(marker)])[0]
            payload = configured[-len(marker)-4-size:-len(marker)-4]
            address, root_b64 = payload.split(b"\n", 1)
            assert address == ("https://8.8.8.8:%d" % gateway.PUBLIC_PORT).encode("ascii")
            root_der = base64.b64decode(root_b64, validate=True)
            ip, expected = gateway.read_settings()
            assert ip == "8.8.8.8" and expected == hashlib.sha256(root_der).hexdigest()
            ca = gateway.authority_directory()
            before = {name: hashlib.sha256((ca / name).read_bytes()).hexdigest()
                      for name in ("root.crt", "root.key", "intermediate.crt", "intermediate.key")}
            assert (core.DEFAULT_BUNDLE / core.LOADER_NAME).read_bytes() != configured
            assert core._verified_file(core.DEFAULT_BUNDLE / core.LOADER_NAME, core.LOADER_SHA256, gateway.MAX_EXECUTABLE)
            assert (ca / "root.key").read_bytes() not in configured
            assert (ca / "intermediate.key").read_bytes() not in configured

            # Repeat setup with the same existing CA; the previous configured
            # client and database must remain, without a new trust root.
            app.configure_internet()
            pump(lambda: not app.busy and app.last_client != str(first), "reusing HTTPS certificate")
            assert first.is_file() and Path(app.last_client).is_file()
            for name, digest in before.items():
                assert hashlib.sha256((ca / name).read_bytes()).hexdigest() == digest, name
            assert gateway.load_authority(expected) == root_der

            app.public_ip.set("1.1.1.1")
            app.start_server()
            assert not app.controller.active(), "The server silently started using an outdated IP"
            assert any(title == "IP изменён" for title, _text in infos)
            app.public_ip.set("8.8.8.8")
            app.start_server()
            pump(lambda: app.current_url is not None, "starting actual HTTPS server", 100)
            assert app.status.get() == "Сервер работает"
            with urllib.request.urlopen(app.current_url, timeout=5) as response:
                assert response.status == 200 and b"html" in response.read(500).lower()
            core._https_health("8.8.8.8", gateway.PUBLIC_PORT, root_der)
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
            context.load_verify_locations(cadata=ssl.DER_cert_to_PEM_cert(root_der))
            with socket.create_connection(("127.0.0.1", gateway.PUBLIC_PORT), timeout=3) as raw:
                with context.wrap_socket(raw, server_hostname="8.8.8.8") as tls:
                    tls.sendall(("GET /admin/ HTTP/1.1\r\nHost: 8.8.8.8:%d\r\nConnection: close\r\n\r\n" % gateway.PUBLIC_PORT).encode("ascii"))
                    assert tls.recv(2048).startswith(b"HTTP/1.1 404 "), "Admin panel was exposed through the gateway"
            app.stop_server()
            pump(lambda: not app.controller.active() and app.current_url is None, "stopping server")
            for port in (gateway.PUBLIC_PORT, gateway.BACKEND_PORT):
                with socket.socket() as sock:
                    sock.settimeout(1)
                    assert sock.connect_ex(("127.0.0.1", port)) != 0, "A listener remained after stop"
                manager_address = "127.0.0.1" if port == gateway.BACKEND_PORT else "0.0.0.0"
                core._check_free(port, socket.SOCK_STREAM, manager_address)

            app.backup()
            pump(lambda: not app.busy and any(backup_dir.iterdir()), "creating protected backup", 120)
            backups = list(backup_dir.iterdir())
            assert len(backups) == 1
            saved_ca = backups[0] / "internet-gateway" / "caddy-data" / "caddy" / "pki" / "authorities" / "local"
            assert hashlib.sha256((saved_ca / "root.key").read_bytes()).hexdigest() == before["root.key"]
            assert (backups[0] / "rmacro.db").is_file()
            assert json.loads((backups[0] / "backup-info.json").read_text(encoding="utf-8"))["tls_state_included"]
            assert server.Database(server.DEFAULT_DB).has_admin()
            app.close()
            app = None
            lock = core.FolderLock(owner)
            lock.close()
            print("::notice title=Server Manager GUI::PASS: real GUI admin creation, bundled Caddy setup/reuse, "
                  "HTTPS health and private admin, start/stop, protected DB+TLS backup and forced-exit job cleanup. "
                  "No actual router, firewall or external user network tested.")
        finally:
            if app is not None:
                app.controller.stop()
                deadline = time.monotonic() + 15
                while app.controller.active() and time.monotonic() < deadline:
                    try:
                        root.update()
                    except tk.TclError:
                        break
                    time.sleep(0.05)
                if app.folder_lock:
                    app.folder_lock.close()
                try:
                    root.destroy()
                except tk.TclError:
                    pass
    gateway.PUBLIC_PORT, gateway.BACKEND_PORT = old_public, old_backend


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: Smoke-ServerManager.py <bundle directory>")
    main(sys.argv[1])
