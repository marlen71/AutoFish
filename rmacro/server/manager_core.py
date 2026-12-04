"""Portable server-manager operations, shared by the GUI and its tests.

The frozen program contains the runtime, admin website, official loader and
pinned Caddy archives. Only owner-selected server state is writable. None of
these operations changes the Windows trust store, router, firewall or PATH.
"""
import contextlib
import datetime as dt
import ipaddress
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import ssl
import subprocess
import tempfile
import threading
import time
import uuid

import internet_gateway as gateway
import server

MANAGER_VERSION = "1.0.0"
LOADER_VERSION = "1.4.0"
LOADER_NAME = "EternalCore.exe"
LOADER_SHA256 = "6475626f65df20a3b0eb9814cd73a741a3de31886cd0e1ec16ef964c5decc10f"
RESOURCE_ROOT = Path(__file__).resolve().parent
DEFAULT_BUNDLE = RESOURCE_ROOT / "bundle"


def bind_server_folder(folder, static_directory=None):
    """Point both existing server modules at one explicit persistent folder.

    The GUI may call this only when no operation/server thread is running.
    Static UI assets stay embedded; existing files are never overwritten.
    """
    root = Path(folder).expanduser().resolve(strict=True)
    if not root.is_dir():
        raise ValueError("Выберите существующую папку сервера.")
    static = Path(static_directory or (RESOURCE_ROOT / "static"))
    if not (static / "index.html").is_file():
        raise ValueError("В приложении отсутствуют файлы панели. Скачайте приложение заново.")
    server.ROOT = root
    server.DEFAULT_DB = root / "data" / "rmacro.db"
    server.STATIC = static
    gateway.ROOT = root
    gateway.STATE = root / "data" / "internet-gateway"
    gateway.SETTINGS = gateway.STATE / "settings.json"
    gateway.CONFIG = gateway.STATE / "Caddyfile"
    return root


def _verified_file(path, expected, maximum):
    path = Path(path)
    return (path.is_file() and 0 < path.stat().st_size <= maximum and
            gateway.sha256_file(path) == expected)


def verify_components(bundle=None, all_architectures=False):
    """Verify bundled components before setup; never execute an unchecked file."""
    bundle = Path(bundle or DEFAULT_BUNDLE)
    if not _verified_file(bundle / LOADER_NAME, LOADER_SHA256, gateway.MAX_EXECUTABLE):
        raise ValueError("Встроенный клиент повреждён. Скачайте серверное приложение заново.")
    archives = list(gateway.ARCHIVES.values()) if all_architectures else [gateway.archive_for_platform()]
    for filename, expected in archives:
        if not _verified_file(bundle / filename, expected, gateway.MAX_ARCHIVE):
            raise ValueError("Встроенный Caddy повреждён или отсутствует. Скачайте серверное приложение заново.")
    for name in ("index.html", "app.js", "style.css", "logo.png", "mark.png", "favicon.ico"):
        if not (RESOURCE_ROOT / "static" / name).is_file():
            raise ValueError("Встроенная веб-панель неполная. Скачайте серверное приложение заново.")
    with contextlib.closing(sqlite3.connect(":memory:")) as db:
        if db.execute("SELECT 1").fetchone()[0] != 1:
            raise ValueError("Встроенный SQLite не работает.")
    ssl.create_default_context()
    return True


def prepare_caddy_archive(bundle=None):
    """Repair a missing/corrupt cache atomically from the pinned embedded ZIP."""
    bundle = Path(bundle or DEFAULT_BUNDLE)
    name, expected = gateway.archive_for_platform()
    cached = gateway.STATE / name
    if _verified_file(cached, expected, gateway.MAX_ARCHIVE):
        return cached
    source = Path(bundle) / name
    if not _verified_file(source, expected, gateway.MAX_ARCHIVE):
        raise ValueError("Встроенный Caddy отсутствует или повреждён; скачайте приложение заново. TLS-данные не менялись.")
    gateway.STATE.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with source.open("rb") as input_file, tempfile.NamedTemporaryFile(
                "wb", dir=str(gateway.STATE), prefix=".manager-caddy-", delete=False) as output:
            temporary = output.name
            shutil.copyfileobj(input_file, output, length=1024 * 1024)
        if not _verified_file(temporary, expected, gateway.MAX_ARCHIVE):
            raise ValueError("Не удалось проверить встроенный Caddy после копирования.")
        os.replace(temporary, str(cached))
        return cached
    finally:
        if temporary and os.path.exists(temporary):
            os.unlink(temporary)


def validate_lan_host(value):
    value = (value or "").strip()
    if value.lower() == "localhost":
        return "127.0.0.1"
    try:
        host = str(ipaddress.IPv4Address(value))
    except ipaddress.AddressValueError as exc:
        raise ValueError("Введите локальный IPv4 сервера, например 192.168.1.20, без порта.") from exc
    if not server.lan_http_address(host):
        raise ValueError("HTTP разрешён только для localhost или частной сети 10.x, 172.16–31.x и 192.168.x.")
    return host


def default_lan_host():
    try:
        addresses = socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET, socket.SOCK_STREAM)
        for item in addresses:
            ip = item[4][0]
            if server.lan_http_address(ip) and not server.loopback_bind(ip):
                return ip
    except OSError:
        pass
    return "127.0.0.1"


def validate_lan_source(source):
    path = Path(source).expanduser()
    if not path.is_file() or not 0 < path.stat().st_size <= gateway.MAX_EXECUTABLE:
        raise ValueError("Выберите существующий EternalCore.exe подходящего размера.")
    image = path.read_bytes()
    if not image.startswith(b"MZ") or server.LOADER_CONFIG_MAGIC.decode("ascii").encode("utf-16le") not in image:
        raise ValueError("Выберите EternalCore.exe с поддержкой настройки адреса.")
    return path


def _windows_tcp_listening(port):
    """Check real IPv4 listeners, not harmless TIME_WAIT sockets after stop."""
    import ctypes
    from ctypes import wintypes

    class Row(ctypes.Structure):
        _fields_ = [(name, wintypes.DWORD) for name in
                    ("state", "local_addr", "local_port", "remote_addr", "remote_port", "pid")]

    api = ctypes.WinDLL("iphlpapi", use_last_error=True).GetExtendedTcpTable
    api.argtypes = (ctypes.c_void_p, ctypes.POINTER(wintypes.ULONG), wintypes.BOOL,
                    wintypes.ULONG, ctypes.c_int, wintypes.ULONG)
    api.restype = wintypes.ULONG
    size = wintypes.ULONG(0)
    result = api(None, ctypes.byref(size), False, socket.AF_INET, 3, 0)  # OWNER_PID_LISTENER
    if result not in (0, 122) or size.value < 4 or size.value > 16 * 1024 * 1024:
        raise OSError("Не удалось проверить занятые TCP-порты Windows (код %s)." % result)
    # The table can grow between the size query and read. Retry boundedly.
    for _ in range(3):
        buffer = ctypes.create_string_buffer(size.value)
        result = api(buffer, ctypes.byref(size), False, socket.AF_INET, 3, 0)
        if result != 122:
            break
        if size.value > 16 * 1024 * 1024:
            raise OSError("Список TCP-портов слишком велик.")
    if result != 0:
        raise OSError("Не удалось прочитать список TCP-портов Windows (код %s)." % result)
    count = wintypes.DWORD.from_buffer_copy(buffer.raw[:4]).value
    if 4 + count * ctypes.sizeof(Row) > len(buffer):
        raise OSError("Некорректный список TCP-портов Windows.")
    rows = (Row * count).from_buffer_copy(buffer, 4)
    return any(socket.ntohs(row.local_port & 0xffff) == port for row in rows)


def _check_free(port, kind, address="0.0.0.0"):
    try:
        if os.name == "nt" and kind == socket.SOCK_STREAM:
            if _windows_tcp_listening(port):
                raise OSError("Обнаружен другой TCP-сервер.")
            return
        with socket.socket(socket.AF_INET, kind) as sock:
            if os.name == "nt" and hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            elif kind == socket.SOCK_STREAM:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            sock.bind((address, port))
    except OSError as exc:
        protocol = "TCP" if kind == socket.SOCK_STREAM else "UDP"
        raise ValueError("Порт %s %d занят или недоступен. Остановите старый сервер/шлюз и проверьте права. (%s)" %
                         (protocol, port, exc)) from exc


def ensure_internet_ports_idle():
    # Also detect old BAT-based instances before changing settings or copying
    # the CA. HTTP/3 uses UDP in addition to the public TCP port.
    _check_free(gateway.PUBLIC_PORT, socket.SOCK_STREAM)
    _check_free(gateway.PUBLIC_PORT, socket.SOCK_DGRAM)
    _check_free(gateway.BACKEND_PORT, socket.SOCK_STREAM, "127.0.0.1")


def existing_internet_ip():
    """Read legacy V1 for safe migration; V2 still uses its strict validator."""
    if not gateway.SETTINGS.is_file():
        return None
    try:
        info = json.loads(gateway.SETTINGS.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        raise ValueError("Настройки HTTPS повреждены. Восстановите data/internet-gateway из защищённой копии.") from exc
    if isinstance(info, dict) and info.get("version") == 1 and set(info) == {"version", "ipv4"}:
        return gateway.public_ipv4(info["ipv4"])
    return gateway.read_settings()[0]


def configure_internet(ip, source, bundle=None):
    ip = gateway.public_ipv4(ip)
    source = gateway.validate_client_source(source)
    ensure_internet_ports_idle()
    prepare_caddy_archive(bundle)
    return gateway.configure_with_verified_archive(ip, source, server.configure_loader)


def configure_lan_client(host, source):
    host = validate_lan_host(host)
    source = validate_lan_source(source)
    destination = server.ROOT / "configured-client" / ("lan-" + uuid.uuid4().hex[:12]) / LOADER_NAME
    return server.configure_loader(source, destination, "http://%s:%d" % (host, gateway.PUBLIC_PORT))


def _safe_tree(source):
    """Reject links/reparse points rather than copying outside the private tree."""
    source = Path(source)
    if source.is_symlink():
        raise ValueError("В TLS-данных обнаружена ссылка. Создайте обычную локальную копию и повторите резервирование.")
    if not source.exists():
        return
    paths = [source]
    if source.is_dir():
        for root, directories, files in os.walk(str(source), followlinks=False):
            paths.extend(Path(root) / name for name in directories + files)
    for path in paths:
        info = path.lstat()
        attributes = getattr(info, "st_file_attributes", 0)
        if path.is_symlink() or attributes & 0x400:  # FILE_ATTRIBUTE_REPARSE_POINT
            raise ValueError("В TLS-данных обнаружена ссылка или облачный placeholder. Создайте обычную локальную копию и повторите резервирование.")


def create_private_backup(parent):
    """Back up SQLite and CA to a new DACL-protected folder while stopped.

    Caddy's verified binary/archive can be restored from the application and is
    deliberately excluded. Private keys must never be put into a public ZIP.
    """
    parent = Path(parent).expanduser().resolve(strict=True)
    if not parent.is_dir():
        raise ValueError("Выберите существующую папку для резервной копии.")
    state = gateway.STATE.resolve()
    if parent == state or state in parent.parents:
        raise ValueError("Папка копии не должна находиться внутри data/internet-gateway.")
    db_path = server.DEFAULT_DB
    if not db_path.is_file():
        raise ValueError("База ещё не создана. Сначала выберите правильную папку сервера.")
    ensure_internet_ports_idle()
    names = ("settings.json", "authority.json", "Caddyfile", "caddy-data", "caddy-config")
    _safe_tree(gateway.STATE)
    for name in names:
        _safe_tree(gateway.STATE / name)
    destination = parent / ("EternalCore-backup-" + dt.datetime.now().strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:8])
    destination.mkdir(mode=0o700)  # unique; never overwrite an existing backup
    try:
        # Restrict the empty directory before writing a database or any key.
        gateway.protect_private_directory(destination)
        db_copy = destination / "rmacro.db"
        with contextlib.closing(sqlite3.connect(db_path.resolve().as_uri() + "?mode=ro", uri=True)) as original, \
                contextlib.closing(sqlite3.connect(str(db_copy))) as backup:
            original.backup(backup)
        has_tls = False
        for name in names:
            source = gateway.STATE / name
            if not source.exists():
                continue
            has_tls = True
            target = destination / "internet-gateway" / name
            target.parent.mkdir(parents=True, exist_ok=True)
            if source.is_dir():
                shutil.copytree(source, target)
            else:
                shutil.copyfile(source, target)
        manifest = {"format": 1, "manager_version": MANAGER_VERSION, "database": "rmacro.db",
                    "tls_state_included": has_tls,
                    "note": "Private database and TLS keys. Never share. Caddy is supplied by the application."}
        (destination / "backup-info.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        # Verify inherited DACLs on every created child, failing closed.
        gateway.protect_private_directory(destination)
        return destination, has_tls
    except Exception:
        try:
            shutil.rmtree(destination)
        except OSError as cleanup_error:
            raise RuntimeError("Не удалось удалить неполную защищённую копию: %s. Удалите только эту новую папку вручную." % destination) from cleanup_error
        raise


class FolderLock:
    """Cross-process lock, held for as long as this app owns the server folder."""
    def __init__(self, root):
        directory = Path(root) / "data"
        directory.mkdir(parents=True, exist_ok=True)
        self.file = open(directory / ".server-manager.lock", "a+b")
        try:
            if self.file.seek(0, os.SEEK_END) == 0:
                self.file.write(b"0")
                self.file.flush()
            self.file.seek(0)
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(self.file.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(self.file.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except Exception as exc:
            self.file.close()
            raise ValueError("Эта папка уже открыта другим окном управления сервером или недоступна.") from exc

    def close(self):
        if self.file is None:
            return
        try:
            self.file.seek(0)
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(self.file.fileno(), msvcrt.LK_UNLCK, 1)
            else:
                import fcntl
                fcntl.flock(self.file.fileno(), fcntl.LOCK_UN)
        finally:
            self.file.close()
            self.file = None


class KillOnCloseJob:
    """Windows closes the gateway even if the manager is force-terminated."""
    def __init__(self):
        self.handle = None
        if os.name != "nt":
            return
        import ctypes
        from ctypes import wintypes

        class BasicLimits(ctypes.Structure):
            _fields_ = [("PerProcessUserTimeLimit", ctypes.c_int64), ("PerJobUserTimeLimit", ctypes.c_int64),
                        ("LimitFlags", wintypes.DWORD), ("MinimumWorkingSetSize", ctypes.c_size_t),
                        ("MaximumWorkingSetSize", ctypes.c_size_t), ("ActiveProcessLimit", wintypes.DWORD),
                        ("Affinity", ctypes.c_size_t), ("PriorityClass", wintypes.DWORD), ("SchedulingClass", wintypes.DWORD)]

        class IoCounters(ctypes.Structure):
            _fields_ = [(name, ctypes.c_uint64) for name in ("ReadOperationCount", "WriteOperationCount", "OtherOperationCount",
                                                            "ReadTransferCount", "WriteTransferCount", "OtherTransferCount")]

        class ExtendedLimits(ctypes.Structure):
            _fields_ = [("BasicLimitInformation", BasicLimits), ("IoInfo", IoCounters),
                        ("ProcessMemoryLimit", ctypes.c_size_t), ("JobMemoryLimit", ctypes.c_size_t),
                        ("PeakProcessMemoryUsed", ctypes.c_size_t), ("PeakJobMemoryUsed", ctypes.c_size_t)]

        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.CreateJobObjectW.argtypes = (ctypes.c_void_p, wintypes.LPCWSTR)
        kernel.CreateJobObjectW.restype = wintypes.HANDLE
        kernel.SetInformationJobObject.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD)
        kernel.SetInformationJobObject.restype = wintypes.BOOL
        kernel.AssignProcessToJobObject.argtypes = (wintypes.HANDLE, wintypes.HANDLE)
        kernel.AssignProcessToJobObject.restype = wintypes.BOOL
        kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
        kernel.CloseHandle.restype = wintypes.BOOL
        handle = kernel.CreateJobObjectW(None, None)
        if not handle:
            raise ctypes.WinError(ctypes.get_last_error())
        limits = ExtendedLimits()
        limits.BasicLimitInformation.LimitFlags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if not kernel.SetInformationJobObject(handle, 9, ctypes.byref(limits), ctypes.sizeof(limits)):
            error = ctypes.get_last_error()
            kernel.CloseHandle(handle)
            raise ctypes.WinError(error)
        self.kernel, self.handle = kernel, handle

    def assign(self, process):
        if self.handle is None:
            return
        import ctypes
        if not self.kernel.AssignProcessToJobObject(self.handle, int(process._handle)):
            raise ctypes.WinError(ctypes.get_last_error())

    def close(self):
        if self.handle is not None:
            self.kernel.CloseHandle(self.handle)
            self.handle = None


def _https_health(ip, port, root_der):
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.load_verify_locations(cadata=ssl.DER_cert_to_PEM_cert(root_der))
    with socket.create_connection(("127.0.0.1", port), timeout=1.0) as raw:
        with context.wrap_socket(raw, server_hostname=ip) as tls:
            request = ("GET /api/health HTTP/1.1\r\nHost: %s:%d\r\nConnection: close\r\n\r\n" % (ip, port)).encode("ascii")
            tls.sendall(request)
            data = bytearray()
            while len(data) < 65536:
                chunk = tls.recv(min(4096, 65536 - len(data)))
                if not chunk:
                    break
                data.extend(chunk)
    header, sep, body = bytes(data).partition(b"\r\n\r\n")
    if not sep or not header.startswith(b"HTTP/1.1 200 "):
        raise ValueError("Шлюз не подтвердил проверку /api/health.")
    if not json.loads(body.decode("utf-8")).get("ok"):
        raise ValueError("Сервер не подтвердил готовность.")


class ServerController:
    """Own the in-process backend and, for HTTPS, exactly one Caddy child."""
    def __init__(self, notify, bundle=None):
        self.notify = notify
        self.bundle = Path(bundle or DEFAULT_BUNDLE)
        self.lock = threading.Lock()
        self.thread = None
        self.stop_event = None

    def active(self):
        with self.lock:
            return self.thread is not None

    def start(self, mode, host=""):
        if mode not in ("internet", "lan"):
            raise ValueError("Выберите интернет или локальную сеть.")
        if mode == "lan":
            host = validate_lan_host(host)
        with self.lock:
            if self.thread is not None:
                raise ValueError("Сервер уже запущен или останавливается.")
            self.stop_event = threading.Event()
            self.thread = threading.Thread(target=self._run, args=(mode, host, self.stop_event), daemon=True)
            self.notify("state", "starting")
            self.thread.start()

    def stop(self):
        with self.lock:
            event = self.stop_event
        if event is not None:
            event.set()
            self.notify("state", "stopping")

    def _run(self, mode, host, stop):
        httpd = None
        worker = None
        process = None
        job = None
        tail = []
        try:
            if not server.DEFAULT_DB.is_file():
                raise ValueError("База не найдена. Выберите папку прежнего сервера или создайте администратора.")
            database = server.Database(server.DEFAULT_DB)
            if not database.has_admin():
                raise ValueError("Сначала создайте администратора в разделе «Обслуживание».")
            if mode == "internet":
                ip, expected = gateway.read_settings()
                ensure_internet_ports_idle()
                prepare_caddy_archive(self.bundle)
                gateway.restrict_authority()
                root = gateway.load_authority(expected)
                filename, digest = gateway.archive_for_platform()
                executable = gateway.STATE / "bin" / "caddy.exe"
                gateway.extract_verified_archive(gateway.STATE / filename, digest, executable)
                gateway.atomic_text(gateway.CONFIG, gateway.caddyfile(ip, gateway.PUBLIC_PORT, gateway.BACKEND_PORT))
                httpd = server.Server(("127.0.0.1", gateway.BACKEND_PORT), database,
                                      ["localhost", "127.0.0.1", "::1", ip],
                                      lan_http_only=True, trusted_local_gateway=True)
            else:
                # An old BAT server can bind a different local interface on
                # the same port; do not run two backends against one database.
                ensure_internet_ports_idle()
                httpd = server.Server((host, gateway.PUBLIC_PORT), database,
                                      ["localhost", "127.0.0.1", "::1", host], lan_http_only=True)
            if stop.is_set():
                return
            worker = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.2}, daemon=True)
            worker.start()
            if mode == "internet":
                job = KillOnCloseJob()
                process = subprocess.Popen([str(executable), "run", "--config", str(gateway.CONFIG), "--adapter", "caddyfile"],
                                           cwd=str(server.ROOT), env=gateway.caddy_environment(),
                                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                           creationflags=gateway.subprocess_flags())
                try:
                    job.assign(process)
                except Exception:
                    process.terminate()
                    process.wait(timeout=10)
                    raise

                def collect():
                    for raw in iter(process.stdout.readline, b""):
                        text = raw.decode("utf-8", errors="replace").strip()
                        if text:
                            tail.append(text[-1000:])
                            del tail[:-20]
                    process.stdout.close()
                threading.Thread(target=collect, daemon=True).start()
                deadline = time.monotonic() + 30
                last_error = None
                while not stop.is_set() and time.monotonic() < deadline:
                    if process.poll() is not None:
                        raise ValueError("Caddy остановился при запуске (код %s). %s" %
                                         (process.returncode, tail[-1] if tail else "Проверьте порты 8765 и журнал."))
                    try:
                        _https_health(ip, gateway.PUBLIC_PORT, root)
                        break
                    except (OSError, ssl.SSLError, ValueError, json.JSONDecodeError) as exc:
                        last_error = exc
                        stop.wait(0.25)
                else:
                    if stop.is_set():
                        return
                    raise ValueError("Защищённый шлюз не подтвердил запуск: %s. %s" %
                                     (last_error, tail[-1] if tail else "Проверьте порты и журнал."))
                if stop.is_set():
                    return
                self.notify("ready", "http://127.0.0.1:%d/admin/" % gateway.BACKEND_PORT)
            else:
                self.notify("ready", "http://%s:%d/admin/" % (host, gateway.PUBLIC_PORT))
            while not stop.wait(0.25):
                if worker is not None and not worker.is_alive():
                    raise ValueError("Сервер остановился неожиданно.")
                if process is not None and process.poll() is not None:
                    raise ValueError("Caddy остановился неожиданно (код %s). %s" %
                                     (process.returncode, tail[-1] if tail else "Проверьте журнал."))
        except Exception as exc:
            self.notify("error", str(exc))
        finally:
            try:
                if process is not None and process.poll() is None:
                    try:
                        process.terminate()
                        process.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait(timeout=5)
                    except OSError:
                        if process.poll() is None:
                            raise
            except (OSError, subprocess.TimeoutExpired) as exc:
                self.notify("error", "Не удалось остановить шлюз: " + str(exc))
            finally:
                if job is not None:
                    job.close()  # Windows also kills any remaining child here.
            try:
                if worker is not None and worker.is_alive():
                    httpd.shutdown()
                    worker.join(timeout=5)
                if httpd is not None:
                    httpd.server_close()
            except OSError as exc:
                self.notify("error", "Ошибка остановки сервера: " + str(exc))
            finally:
                with self.lock:
                    self.thread = None
                    self.stop_event = None
                self.notify("state", "stopped")
