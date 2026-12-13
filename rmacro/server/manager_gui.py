"""Eternal Core's portable, owner-operated Windows server application."""
import json
import os
from pathlib import Path
import queue
import sys
import threading
import time
import webbrowser
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

import internet_gateway as gateway
import manager_core as core
import server

BG = "#101522"
PANEL = "#1b2334"
CARD = "#222c40"
TEXT = "#eef3ff"
MUTED = "#aab8d1"
ACCENT = "#6f92ff"
GREEN = "#74dbb0"
WARN = "#ffd389"


class QueueStream:
    """Keep server request logs in the local window, never in a public file."""
    def __init__(self, events):
        self.events = events
        self.pending = ""
        self.lock = threading.Lock()

    def write(self, text):
        with self.lock:
            self.pending += str(text)
            while "\n" in self.pending:
                line, self.pending = self.pending.split("\n", 1)
                if line.strip():
                    try:
                        self.events.put_nowait(("log", line[:1200]))
                    except queue.Full:
                        pass
            if len(self.pending) > 4096:
                self.pending = self.pending[-4096:]
        return len(text)

    def flush(self):
        pass


def preference_path():
    base = os.environ.get("LOCALAPPDATA")
    return Path(base) / "EternalCoreServer" / "manager.json" if base else None


def initial_folder():
    path = preference_path()
    if path and path.is_file():
        try:
            if path.stat().st_size <= 8192:
                info = json.loads(path.read_text(encoding="utf-8"))
                folder = info.get("server_folder") if isinstance(info, dict) else None
                if isinstance(folder, str) and Path(folder).is_absolute() and Path(folder).is_dir():
                    return Path(folder)
        except (OSError, ValueError):
            pass
    return Path(sys.executable).resolve().parent if getattr(sys, "frozen", False) else core.RESOURCE_ROOT


def save_folder_preference(folder):
    path = preference_path()
    if path:
        try:
            gateway.atomic_text(path, json.dumps({"server_folder": str(folder)}, ensure_ascii=True) + "\n")
        except OSError:
            pass  # the visible folder remains usable even if the preference cannot be stored


def open_folder(path):
    if os.name != "nt":
        raise OSError("Открытие папки поддерживается в Windows.")
    os.startfile(str(path))


class ManagerWindow:
    def __init__(self, root, capture_output=True):
        self.root = root
        self.events = queue.Queue(maxsize=2000)
        self.controller = core.ServerController(self._notify)
        self.folder_lock = None
        self.folder = None
        self.ready = False
        self.busy = False
        self.closing = False
        self.current_url = None
        self.client_source = None
        self.last_client = None
        self.mutable = []
        self.mode = tk.StringVar(value="internet")
        self.folder_label = tk.StringVar(value="Папка не выбрана")
        self.client_label = tk.StringVar(value="Встроенный Eternal Core 1.4.0")
        self.public_ip = tk.StringVar()
        self.lan_ip = tk.StringVar(value=core.default_lan_host())
        self.status = tk.StringVar(value="Проверяем встроенные компоненты…")
        self.component_text = tk.StringVar(value="Python, SQLite, веб-панель и Caddy проверяются…")
        self.root.title("Eternal Core · Управление сервером")
        self.root.geometry("1000x720")
        self.root.minsize(860, 630)
        self.root.configure(bg=BG)
        self.root.protocol("WM_DELETE_WINDOW", self.close)
        self._styles()
        self._build()
        if capture_output:
            sys.stdout = QueueStream(self.events)
            sys.stderr = QueueStream(self.events)
        try:
            self.select_folder(initial_folder(), remember=False)
        except Exception as exc:
            self._append_log("Не удалось открыть папку: " + str(exc))
            self.status.set("Выберите доступную папку сервера")
        self._controls()
        self.root.after(100, self._drain)
        self._run_task("Проверка компонентов", lambda: core.verify_components(all_architectures=True),
                       self._components_verified, need_ready=False)

    def _styles(self):
        style = ttk.Style(self.root)
        style.theme_use("clam")
        style.configure("TNotebook", background=BG, borderwidth=0)
        style.configure("TNotebook.Tab", background=PANEL, foreground=MUTED, padding=(20, 9), borderwidth=0,
                        font=("Segoe UI", 10, "bold"))
        style.map("TNotebook.Tab", background=[("selected", CARD)], foreground=[("selected", TEXT)])
        style.configure("TFrame", background=PANEL)
        style.configure("TLabel", background=PANEL, foreground=TEXT, font=("Segoe UI", 10))
        style.configure("Muted.TLabel", background=PANEL, foreground=MUTED, font=("Segoe UI", 9))
        style.configure("Title.TLabel", background=PANEL, foreground=TEXT, font=("Segoe UI", 14, "bold"))
        style.configure("TButton", font=("Segoe UI", 10), padding=(12, 7), background=CARD, foreground=TEXT, borderwidth=0)
        style.map("TButton", background=[("active", "#344362"), ("disabled", "#202838")],
                  foreground=[("disabled", "#69768b")])
        style.configure("Primary.TButton", background="#526fe0", foreground="white", font=("Segoe UI", 10, "bold"))
        style.map("Primary.TButton", background=[("active", "#6884f3"), ("disabled", "#273653")],
                  foreground=[("disabled", "#75829b")])
        style.configure("TRadiobutton", background=PANEL, foreground=TEXT, font=("Segoe UI", 10))
        style.map("TRadiobutton", background=[("active", PANEL)], foreground=[("disabled", "#69768b")])
        style.configure("TEntry", fieldbackground="#101827", foreground=TEXT, insertcolor=TEXT,
                        bordercolor="#40506d", lightcolor="#40506d", darkcolor="#40506d", padding=6)

    def _button(self, parent, text, command, primary=False, mutable=True):
        button = ttk.Button(parent, text=text, command=command, style="Primary.TButton" if primary else "TButton")
        if mutable:
            self.mutable.append(button)
        return button

    def _entry(self, parent, variable, width=40):
        entry = ttk.Entry(parent, textvariable=variable, width=width)
        self.mutable.append(entry)
        return entry

    def _build(self):
        header = tk.Frame(self.root, bg=BG)
        header.pack(fill="x", padx=24, pady=(18, 8))
        tk.Label(header, text="ETERNAL CORE", bg=BG, fg=ACCENT, font=("Segoe UI", 11, "bold")).pack(anchor="w")
        row = tk.Frame(header, bg=BG)
        row.pack(fill="x")
        tk.Label(row, text="Управление сервером", bg=BG, fg=TEXT, font=("Segoe UI", 20, "bold")).pack(side="left")
        tk.Label(row, textvariable=self.status, bg=BG, fg=GREEN, font=("Segoe UI", 10, "bold"), wraplength=400,
                 justify="right").pack(side="right")
        tk.Label(header, textvariable=self.component_text, bg=BG, fg=MUTED, font=("Segoe UI", 9), anchor="w").pack(fill="x", pady=(4, 0))

        folder = tk.Frame(self.root, bg=CARD)
        folder.pack(fill="x", padx=24, pady=(2, 10))
        tk.Label(folder, text="ПАПКА СЕРВЕРА", bg=CARD, fg=MUTED, font=("Segoe UI", 8, "bold")).pack(anchor="w", padx=12, pady=(6, 0))
        folder_row = tk.Frame(folder, bg=CARD)
        folder_row.pack(fill="x", padx=12, pady=(0, 8))
        tk.Label(folder_row, textvariable=self.folder_label, bg=CARD, fg=TEXT, anchor="w",
                 font=("Segoe UI", 10), wraplength=670).pack(side="left", fill="x", expand=True)
        self._button(folder_row, "Выбрать папку…", self.choose_folder).pack(side="right")

        self.tabs = ttk.Notebook(self.root)
        self.tabs.pack(fill="both", expand=True, padx=24)
        start = ttk.Frame(self.tabs, padding=16)
        setup = ttk.Frame(self.tabs, padding=16)
        maintenance = ttk.Frame(self.tabs, padding=16)
        self.tabs.add(start, text="  1  Запуск  ")
        self.tabs.add(setup, text="  2  Настройка подключения  ")
        self.tabs.add(maintenance, text="  3  Обслуживание  ")

        ttk.Label(start, text="Выберите режим работы", style="Title.TLabel").pack(anchor="w")
        ttk.Label(start, text="Интернет: клиенты подключаются через HTTPS, панель доступна только на этом ПК.",
                  style="Muted.TLabel").pack(anchor="w", pady=(4, 10))
        r1 = ttk.Radiobutton(start, text="Интернет · защищённый HTTPS (рекомендуется)", variable=self.mode, value="internet")
        r1.pack(anchor="w", pady=3); self.mutable.append(r1)
        r2 = ttk.Radiobutton(start, text="Локальная сеть · HTTP без шифрования", variable=self.mode, value="lan")
        r2.pack(anchor="w", pady=3); self.mutable.append(r2)
        local = ttk.Frame(start)
        local.pack(fill="x", pady=(5, 2))
        ttk.Label(local, text="Локальный IPv4 для режима LAN:").pack(side="left")
        self._entry(local, self.lan_ip, 22).pack(side="left", padx=10)
        ttk.Label(start, text="HTTP не защищает пароли. Не открывайте LAN-режим в интернет.", style="Muted.TLabel").pack(anchor="w", pady=(1, 12))
        buttons = ttk.Frame(start)
        buttons.pack(fill="x")
        self.start_button = self._button(buttons, "▶   Запустить сервер", self.start_server, primary=True, mutable=False)
        self.start_button.pack(side="left", padx=(0, 8))
        self.stop_button = self._button(buttons, "■   Остановить", self.stop_server, mutable=False)
        self.stop_button.pack(side="left", padx=(0, 8))
        self.panel_button = self._button(buttons, "Открыть админ-панель ↗", self.open_panel, mutable=False)
        self.panel_button.pack(side="left")
        ttk.Label(start, text="Оставьте это окно открытым. Закрытие окна остановит сервер и шлюз.",
                  style="Muted.TLabel").pack(anchor="w", pady=(14, 0))

        ttk.Label(setup, text="Настроить сервер и клиент", style="Title.TLabel").pack(anchor="w")
        ttk.Label(setup, text="1. Укажите публичный IPv4. 2. Создайте настроенный клиент. 3. Запустите сервер.",
                  style="Muted.TLabel").pack(anchor="w", pady=(4, 10))
        form = ttk.Frame(setup)
        form.pack(fill="x")
        ttk.Label(form, text="Публичный IPv4 без порта:").grid(row=0, column=0, sticky="w", pady=5)
        self._entry(form, self.public_ip, 26).grid(row=0, column=1, sticky="w", padx=(12, 0), pady=5)
        ttk.Label(form, text="Исходный клиент:").grid(row=1, column=0, sticky="w", pady=5)
        ttk.Label(form, textvariable=self.client_label, style="Muted.TLabel", wraplength=420).grid(row=1, column=1, sticky="w", padx=(12, 0))
        choose = ttk.Frame(setup)
        choose.pack(fill="x", pady=(3, 10))
        self._button(choose, "Выбрать другой EXE…", self.choose_client).pack(side="left", padx=(0, 8))
        self._button(choose, "Использовать встроенный", self.use_bundled).pack(side="left")
        actions = ttk.Frame(setup)
        actions.pack(fill="x")
        self._button(actions, "Настроить HTTPS и создать клиент", self.configure_internet, primary=True).pack(side="left", padx=(0, 8))
        self._button(actions, "Создать LAN-клиент", self.configure_lan).pack(side="left")
        ttk.Label(setup, text="Новый клиент создаётся отдельно; исходный файл, база и существующий TLS-корень не заменяются.\n"
                              "Для доступа извне настройте TCP 8765 на роутере и в брандмауэре вручную.",
                  style="Muted.TLabel", wraplength=900).pack(anchor="w", pady=(12, 0))
        self.client_folder_button = self._button(setup, "Открыть папку готового клиента", self.open_client_folder, mutable=False)
        self.client_folder_button.pack(anchor="w", pady=(8, 0))

        ttk.Label(maintenance, text="Администратор и данные", style="Title.TLabel").pack(anchor="w")
        ttk.Label(maintenance, text="Если сервер уже работал — сначала выберите его папку с data. Паролей по умолчанию нет.",
                  style="Muted.TLabel", wraplength=900).pack(anchor="w", pady=(4, 12))
        admin = ttk.Frame(maintenance)
        admin.pack(fill="x")
        self._button(admin, "Создать администратора", lambda: self.admin_dialog(False), primary=True).pack(side="left", padx=(0, 8))
        self._button(admin, "Сбросить пароль администратора", lambda: self.admin_dialog(True)).pack(side="left")
        backup = ttk.Frame(maintenance)
        backup.pack(fill="x", pady=(12, 0))
        self._button(backup, "Создать защищённую копию базы и TLS…", self.backup).pack(side="left", padx=(0, 8))
        self._button(backup, "Открыть папку сервера", self.open_server_folder).pack(side="left")
        ttk.Label(maintenance, text="Резервная копия содержит личные данные и закрытые ключи. Не передавайте её клиентам.\n"
                                    "Для копирования остановите сервер, включая старые окна BAT; выбирайте защищённый диск.",
                  style="Muted.TLabel", wraplength=900).pack(anchor="w", pady=(14, 0))
        self._button(maintenance, "Лицензии компонентов", self.show_licenses, mutable=False).pack(anchor="w", pady=(10, 0))

        log_frame = tk.Frame(self.root, bg=BG)
        log_frame.pack(fill="x", padx=24, pady=(10, 14))
        tk.Label(log_frame, text="СОБЫТИЯ · только в этом окне", bg=BG, fg=MUTED, font=("Segoe UI", 8, "bold")).pack(anchor="w")
        self.log_view = tk.Text(log_frame, height=4, bg="#0b111d", fg=MUTED, insertbackground=TEXT,
                                relief="flat", font=("Consolas", 9), wrap="word", state="disabled")
        self.log_view.pack(fill="x", pady=(4, 0))
        self._append_log("Готово к настройке. Данные хранятся в выбранной папке, не внутри временных файлов приложения.")

    def _notify(self, kind, value):
        try:
            self.events.put_nowait((kind, value))
        except queue.Full:
            if kind != "log":
                self.events.put((kind, value))

    def _append_log(self, text):
        text = str(text).replace("\r", " ").replace("\n", " ")[:1400]
        self.log_view.configure(state="normal")
        self.log_view.insert("end", time.strftime("%H:%M:%S") + "  " + text + "\n")
        if int(self.log_view.index("end-1c").split(".")[0]) > 300:
            self.log_view.delete("1.0", "50.0")
        self.log_view.see("end")
        self.log_view.configure(state="disabled")

    def _controls(self):
        enabled = self.ready and self.folder is not None and not self.busy and not self.controller.active() and not self.closing
        for widget in self.mutable:
            try:
                widget.configure(state="normal" if enabled else "disabled")
            except tk.TclError:
                pass
        # Folder choice must remain available if the previous path is invalid.
        if self.ready and not self.busy and not self.controller.active() and not self.closing and self.folder is None:
            for widget in self.mutable:
                if isinstance(widget, ttk.Button) and widget.cget("text") == "Выбрать папку…":
                    widget.configure(state="normal")
        self.start_button.configure(state="normal" if enabled else "disabled")
        self.stop_button.configure(state="normal" if self.controller.active() and not self.closing else "disabled")
        self.panel_button.configure(state="normal" if self.current_url and self.controller.active() else "disabled")
        self.client_folder_button.configure(state="normal" if self.last_client and Path(self.last_client).is_file() else "disabled")

    def _run_task(self, label, work, success, need_ready=True):
        if self.busy or self.controller.active() or (need_ready and (not self.ready or self.folder is None)):
            return
        self.busy = True
        self._append_log(label + "…")
        self._controls()
        def run():
            try:
                self._notify("task_ok", (label, work(), success))
            except Exception as exc:
                self._notify("task_error", (label, str(exc)))
        threading.Thread(target=run, daemon=True).start()

    def _drain(self):
        try:
            for _ in range(150):
                kind, value = self.events.get_nowait()
                if kind == "log":
                    self._append_log(value)
                elif kind == "task_ok":
                    label, result, callback = value
                    self.busy = False
                    self._append_log(label + ": готово.")
                    callback(result)
                elif kind == "task_error":
                    label, detail = value
                    self.busy = False
                    if label == "Проверка компонентов":
                        self.status.set("Компоненты повреждены")
                        self.component_text.set("Переустановите серверное приложение; папку data не удаляйте.")
                    self._append_log(label + ": " + detail)
                    messagebox.showerror(label, detail, parent=self.root)
                elif kind == "state":
                    if value == "starting":
                        self.status.set("Сервер запускается…")
                        self.current_url = None
                    elif value == "stopping":
                        self.status.set("Останавливаем сервер…")
                    elif value == "stopped":
                        self.status.set("Сервер остановлен")
                        self.current_url = None
                        self._append_log("Сервер и управляемый шлюз остановлены.")
                        if self.closing:
                            self._finish_close()
                            return
                elif kind == "ready":
                    self.current_url = value
                    self.status.set("Сервер работает")
                    self._append_log("Сервер готов. Панель: " + value)
                elif kind == "error":
                    self.current_url = None
                    self._append_log("Ошибка сервера: " + value)
                    messagebox.showerror("Сервер не запущен", value, parent=self.root)
                self._controls()
        except queue.Empty:
            pass
        self.root.after(100, self._drain)

    def _components_verified(self, _result):
        self.ready = True
        self.component_text.set("Компоненты готовы: Python и веб-панель встроены; Caddy проверен по SHA-256.")
        self.status.set("Сервер остановлен" if self.folder else "Выберите папку сервера")

    def select_folder(self, folder, remember=True):
        chosen = Path(folder).expanduser().resolve(strict=True)
        if self.folder == chosen:
            return
        new_lock = core.FolderLock(chosen)
        try:
            core.bind_server_folder(chosen)
        except Exception:
            new_lock.close()
            raise
        old_lock = self.folder_lock
        self.folder_lock, self.folder = new_lock, chosen
        if old_lock:
            old_lock.close()
        self.folder_label.set(str(chosen))
        self.last_client = None
        self.public_ip.set("")
        try:
            existing_ip = core.existing_internet_ip()
            if existing_ip:
                self.public_ip.set(existing_ip)
            if gateway.SETTINGS.is_file():
                try:
                    gateway.read_settings()
                except ValueError:
                    self._append_log("Найдены старые настройки HTTPS: повторите настройку в приложении, сохраняя существующие TLS-данные.")
        except ValueError:
            if gateway.SETTINGS.exists():
                self._append_log("Настройки HTTPS повреждены. Не удаляйте data; восстановите TLS-данные из копии.")
        self.lan_ip.set(core.default_lan_host())
        settings = chosen / "data" / "manager-settings.json"
        try:
            if settings.is_file() and settings.stat().st_size <= 8192:
                host = json.loads(settings.read_text(encoding="utf-8")).get("lan_ipv4")
                if host:
                    self.lan_ip.set(core.validate_lan_host(host))
        except (OSError, ValueError, AttributeError):
            self._append_log("Не удалось прочитать локальный адрес; укажите его заново.")
        if remember:
            save_folder_preference(chosen)
        if not server.DEFAULT_DB.is_file():
            self._append_log("В этой папке нет базы. Для прежнего сервера выберите его старую папку с data.")
        else:
            self._append_log("Выбрана существующая база: " + str(server.DEFAULT_DB))
        self._controls()

    def choose_folder(self):
        selected = filedialog.askdirectory(parent=self.root, title="Выберите существующую или новую папку сервера",
                                           initialdir=str(self.folder or initial_folder()), mustexist=True)
        if selected:
            try:
                self.select_folder(selected)
            except Exception as exc:
                messagebox.showerror("Папка сервера", str(exc), parent=self.root)

    def choose_client(self):
        selected = filedialog.askopenfilename(parent=self.root, title="Выберите исходный EternalCore.exe",
                                              filetypes=[("Eternal Core EXE", "*.exe"), ("Все файлы", "*.*")])
        if selected:
            self.client_source = Path(selected)
            self.client_label.set(str(self.client_source))

    def use_bundled(self):
        self.client_source = None
        self.client_label.set("Встроенный Eternal Core 1.4.0")

    def _source(self):
        return self.client_source or (core.DEFAULT_BUNDLE / core.LOADER_NAME)

    def configure_internet(self):
        try:
            ip = gateway.public_ipv4(self.public_ip.get())
            source = gateway.validate_client_source(self._source())
            old = core.existing_internet_ip()
        except Exception as exc:
            messagebox.showerror("Настройка HTTPS", str(exc), parent=self.root)
            return
        if old and old != ip and not messagebox.askyesno("Изменение IP",
                "IP изменится. Существующим пользователям потребуется новый настроенный клиент. "
                "Существующий TLS-корень будет сохранён. Продолжить?", parent=self.root):
            return
        self._run_task("Настройка HTTPS", lambda: core.configure_internet(ip, source), self._client_created)

    def configure_lan(self):
        try:
            host = core.validate_lan_host(self.lan_ip.get())
            source = core.validate_lan_source(self._source())
        except Exception as exc:
            messagebox.showerror("LAN-клиент", str(exc), parent=self.root)
            return
        loopback_note = "\n\n127.0.0.1 работает только на этом компьютере. На других ПК клиент обратится к самому себе." if server.loopback_bind(host) else ""
        if not messagebox.askyesno("Незащищённый LAN",
                "HTTP не шифрует пароли и токены. Используйте только доверенную LAN и не открывайте этот порт в интернет." + loopback_note + "\n\nПродолжить?",
                parent=self.root):
            return
        self._save_lan(host)
        self._run_task("Создание LAN-клиента", lambda: core.configure_lan_client(host, source), self._client_created)

    def _client_created(self, path):
        self.last_client = str(path)
        self._append_log("Настроенный клиент: " + str(path))
        messagebox.showinfo("Клиент готов", "Настроенный EXE создан:\n\n" + str(path) +
            "\n\nПередавайте только его в клиентском комплекте по проверенному каналу. Папку data не раздавайте. "
            "Для интернет-режима настройте TCP 8765 и проверьте вход из другой сети.", parent=self.root)

    def _save_lan(self, host):
        try:
            gateway.atomic_text(self.folder / "data" / "manager-settings.json", json.dumps({"lan_ipv4": host}) + "\n")
        except OSError as exc:
            self._append_log("Адрес не сохранён для следующего запуска: " + str(exc))

    def start_server(self):
        mode = self.mode.get()
        host = ""
        if mode == "lan":
            try:
                host = core.validate_lan_host(self.lan_ip.get())
            except ValueError as exc:
                messagebox.showerror("LAN-сервер", str(exc), parent=self.root)
                return
            loopback_note = "\n\n127.0.0.1 доступен только на этом компьютере, а не из локальной сети." if server.loopback_bind(host) else ""
            if not messagebox.askyesno("Незащищённый LAN",
                    "HTTP не шифрует пароли и токены. Не используйте общедоступную сеть и не пробрасывайте порт в интернет." + loopback_note + "\n\nЗапустить?",
                    parent=self.root):
                return
            self._save_lan(host)
        else:
            try:
                saved_ip, _digest = gateway.read_settings()
            except ValueError:
                messagebox.showinfo("Сначала настройте HTTPS", "Откройте вкладку «Настройка подключения», введите публичный IPv4 "
                    "и нажмите «Настроить HTTPS и создать клиент». Если TLS-данные повреждены, сначала восстановите защищённую копию; не удаляйте data.", parent=self.root)
                self.tabs.select(1)
                return
            if self.public_ip.get().strip() != saved_ip:
                messagebox.showinfo("IP изменён", "В поле указан другой IP, чем в сохранённых настройках. Сначала нажмите «Настроить HTTPS и создать клиент». "
                    "При смене IP пользователям понадобится новый настроенный клиент.", parent=self.root)
                self.tabs.select(1)
                return
        try:
            self.controller.start(mode, host)
            self._controls()
        except Exception as exc:
            messagebox.showerror("Запуск сервера", str(exc), parent=self.root)

    def stop_server(self):
        self.controller.stop()
        self._controls()

    def open_panel(self):
        if self.current_url:
            webbrowser.open(self.current_url)

    def open_client_folder(self):
        if self.last_client:
            try:
                open_folder(Path(self.last_client).parent)
            except OSError as exc:
                messagebox.showerror("Папка клиента", str(exc), parent=self.root)

    def open_server_folder(self):
        try:
            open_folder(self.folder)
        except OSError as exc:
            messagebox.showerror("Папка сервера", str(exc), parent=self.root)

    def admin_dialog(self, reset):
        dialog = tk.Toplevel(self.root)
        dialog.title("Сброс пароля" if reset else "Создать администратора")
        dialog.configure(bg=PANEL)
        dialog.transient(self.root)
        dialog.resizable(False, False)
        dialog.grab_set()
        body = ttk.Frame(dialog, padding=20)
        body.pack(fill="both", expand=True)
        ttk.Label(body, text="Сброс пароля администратора" if reset else "Первый администратор", style="Title.TLabel").grid(row=0, column=0, columnspan=2, sticky="w", pady=(0, 10))
        ttk.Label(body, text="Логин: латинские буквы и цифры. Пароль: не менее 12 символов.",
                  style="Muted.TLabel").grid(row=1, column=0, columnspan=2, sticky="w", pady=(0, 12))
        username, password, repeat = tk.StringVar(), tk.StringVar(), tk.StringVar()
        for index, (label, variable) in enumerate((("Логин", username), ("Пароль", password), ("Повторите пароль", repeat)), 2):
            ttk.Label(body, text=label).grid(row=index, column=0, sticky="w", pady=5)
            entry = ttk.Entry(body, textvariable=variable, width=34, show="•" if index > 2 else "")
            entry.grid(row=index, column=1, padx=(12, 0), pady=5)
            if index == 2:
                entry.focus_set()

        def submit():
            name, secret = username.get().strip(), password.get()
            try:
                server.check_username(name)
                server.check_password(secret, True)
                if secret != repeat.get():
                    raise ValueError("Пароли не совпадают.")
                if reset and not server.DEFAULT_DB.is_file():
                    raise ValueError("База не найдена. Выберите прежнюю папку сервера.")
            except Exception as exc:
                messagebox.showerror("Администратор", str(exc), parent=dialog)
                return
            if not reset and not server.DEFAULT_DB.is_file() and not messagebox.askyesno("Новая база",
                    "В выбранной папке базы нет. Будет создана новая база. Если сервер уже работал, отмените и выберите его старую папку. Продолжить?",
                    parent=dialog):
                return
            if reset and not messagebox.askyesno("Сброс пароля",
                    "Пароль существующего администратора будет изменён, его сессии завершатся. Продолжить?", parent=dialog):
                return
            password.set(""); repeat.set(""); dialog.destroy()
            def work():
                db = server.Database(server.DEFAULT_DB)
                if reset:
                    db.reset_admin(name, secret)
                else:
                    db.init_admin(name, secret)
                return None
            self._run_task("Сброс пароля" if reset else "Создание администратора", work,
                           lambda _result: messagebox.showinfo("Администратор", "Готово. Пароль не сохранён в открытом виде.", parent=self.root))
        row = ttk.Frame(body)
        row.grid(row=5, column=0, columnspan=2, sticky="w", pady=(16, 0))
        ttk.Button(row, text="Сохранить", style="Primary.TButton", command=submit).pack(side="left", padx=(0, 8))
        ttk.Button(row, text="Отмена", command=dialog.destroy).pack(side="left")
        dialog.bind("<Escape>", lambda _event: dialog.destroy())

    def backup(self):
        selected = filedialog.askdirectory(parent=self.root, title="Куда сохранить защищённую копию? Лучше выбрать другой диск.", mustexist=True)
        if not selected:
            return
        if not messagebox.askyesno("Закрытые ключи в копии",
                "Копия содержит базу и закрытые TLS-ключи. Не передавайте её и защитите выбранный диск. "
                "Сервер и старые окна BAT должны быть остановлены. Продолжить?", parent=self.root):
            return
        self._run_task("Резервная копия", lambda: core.create_private_backup(selected), self._backup_created)

    def _backup_created(self, result):
        path, has_tls = result
        note = "TLS-данные включены." if has_tls else "TLS-данные не найдены: сохранена только база."
        self._append_log("Защищённая копия: " + str(path))
        messagebox.showinfo("Резервная копия", str(path) + "\n\n" + note + " Не передавайте эту папку пользователям.", parent=self.root)

    def show_licenses(self):
        path = core.RESOURCE_ROOT / "licenses" / "THIRD-PARTY-LICENSES.txt"
        try:
            content = path.read_text(encoding="utf-8")
        except OSError:
            messagebox.showerror("Лицензии", "Файл лицензий не найден в приложении.", parent=self.root)
            return
        dialog = tk.Toplevel(self.root)
        dialog.title("Лицензии компонентов")
        dialog.geometry("760x500")
        text = tk.Text(dialog, wrap="word")
        text.pack(fill="both", expand=True)
        text.insert("1.0", content)
        text.configure(state="disabled")

    def close(self):
        if self.busy:
            messagebox.showinfo("Дождитесь завершения", "Идёт операция с настройками или данными. Дождитесь её завершения.", parent=self.root)
            return
        if self.controller.active():
            if not messagebox.askyesno("Остановить сервер?", "Закрытие остановит сервер и интернет-шлюз. Продолжить?", parent=self.root):
                return
            self.closing = True
            self.controller.stop()
            self._controls()
        else:
            self._finish_close()

    def _finish_close(self):
        if self.folder_lock:
            self.folder_lock.close()
            self.folder_lock = None
        self.root.destroy()


def main():
    if sys.argv[1:] == ["--self-check"]:
        try:
            core.verify_components(all_architectures=True)
            return 0
        except Exception:
            return 1
    root = tk.Tk()
    ManagerWindow(root)
    root.mainloop()
    return 0


if __name__ == "__main__":
    sys.exit(main())
