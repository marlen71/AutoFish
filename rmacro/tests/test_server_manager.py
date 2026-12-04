"""Safety and integration tests for the single-file server manager."""
import base64
import contextlib
import hashlib
import json
import os
from pathlib import Path
import queue
import socket
import sqlite3
import struct
import sys
import tempfile
import time
import unittest
from unittest import mock
import urllib.request
import zipfile

SERVER_DIR = Path(__file__).resolve().parents[1] / "server"
if str(SERVER_DIR) not in sys.path:
    sys.path.insert(0, str(SERVER_DIR))
import manager_core as manager
import internet_gateway as gateway
import server


def loader_fixture(path):
    data = (b"MZ" + server.LOADER_CONFIG_MAGIC.decode("ascii").encode("utf-16le") +
            server.LOADER_PINNED_CONFIG_MAGIC.decode("ascii").encode("utf-16le") + b"fixture")
    path.write_bytes(data)
    return data


def free_tcp_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def wait_event(events, expected, timeout=10):
    deadline = time.monotonic() + timeout
    observed = []
    while time.monotonic() < deadline:
        try:
            event = events.get(timeout=0.2)
        except queue.Empty:
            continue
        observed.append(event)
        if event[0] == expected:
            return event[1]
        if event[0] == "error" and expected != "error":
            raise AssertionError("Server controller failed: " + str(event[1]))
    raise AssertionError("No %s event. Observed: %r" % (expected, observed))


class ManagerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="eternal-manager-test-")
        self.root = Path(self.temp.name) / "owner's сервер"
        self.root.mkdir()
        manager.bind_server_folder(self.root, SERVER_DIR / "static")
        self.bundle = Path(self.temp.name) / "bundle"
        self.bundle.mkdir()
        self.loader = self.bundle / "EternalCore.exe"
        self.original = loader_fixture(self.loader)
        self.archive = self.bundle / "fixture.zip"
        with zipfile.ZipFile(self.archive, "w") as bundle:
            bundle.writestr("caddy.exe", b"verified executable fixture")
        self.digest = hashlib.sha256(self.archive.read_bytes()).hexdigest()

    def tearDown(self):
        self.temp.cleanup()

    def test_verified_cache_is_installed_automatically_and_never_accepts_bad_bundle(self):
        with mock.patch.object(gateway, "archive_for_platform", return_value=(self.archive.name, self.digest)):
            cached = manager.prepare_caddy_archive(self.bundle)
            self.assertEqual(cached.read_bytes(), self.archive.read_bytes())
            cached.write_bytes(b"bad old cache")
            manager.prepare_caddy_archive(self.bundle)
            self.assertEqual(cached.read_bytes(), self.archive.read_bytes())
            cached.write_bytes(b"keep on failure")
            self.archive.write_bytes(b"corrupt bundled archive")
            with self.assertRaisesRegex(ValueError, "Caddy"):
                manager.prepare_caddy_archive(self.bundle)
            self.assertEqual(cached.read_bytes(), b"keep on failure")
            self.assertFalse(list(cached.parent.glob(".manager-caddy-*")))

    def test_configuration_reuses_public_root_and_never_overwrites_old_db_or_client(self):
        db = self.root / "data" / "rmacro.db"
        db.parent.mkdir()
        db.write_bytes(b"existing database untouched")
        root = b"public DER fixture"
        with mock.patch.object(gateway, "archive_for_platform", return_value=(self.archive.name, self.digest)), \
                mock.patch.object(gateway, "provision_authority", return_value=root) as provision, \
                mock.patch.object(manager, "ensure_internet_ports_idle") as idle:
            first = manager.configure_internet("8.8.8.8", self.loader, self.bundle)
            second = manager.configure_internet("8.8.8.8", self.loader, self.bundle)
        self.assertNotEqual(first, second)
        self.assertEqual(self.loader.read_bytes(), self.original)
        self.assertEqual(db.read_bytes(), b"existing database untouched")
        self.assertEqual(gateway.read_settings(), ("8.8.8.8", hashlib.sha256(root).hexdigest()))
        self.assertEqual(provision.call_count, 2)
        self.assertEqual(idle.call_count, 2)
        for output in (first, second):
            image = output.read_bytes()
            marker = server.LOADER_PINNED_CONFIG_MAGIC
            size = struct.unpack("<I", image[-len(marker)-4:-len(marker)])[0]
            self.assertEqual(image[-len(marker)-4-size:-len(marker)-4],
                             b"https://8.8.8.8:8765\n" + base64.b64encode(root))
            self.assertNotIn(b"existing database", image)

    def test_invalid_inputs_and_busy_ports_do_not_change_previous_tls_settings(self):
        gateway.STATE.mkdir(parents=True)
        original = b'{"version":2,"ipv4":"8.8.8.8","ca_sha256":"' + b"a" * 64 + b'"}'
        gateway.SETTINGS.write_bytes(original)
        with self.assertRaises(ValueError):
            manager.configure_internet("192.168.1.1", self.loader, self.bundle)
        bad = self.bundle / "bad.exe"
        bad.write_bytes(b"MZ" + server.LOADER_PINNED_CONFIG_MAGIC.decode("ascii").encode("utf-16le"))
        with self.assertRaises(ValueError):
            manager.configure_internet("1.1.1.1", bad, self.bundle)
        with mock.patch.object(manager, "ensure_internet_ports_idle", side_effect=ValueError("occupied")):
            with self.assertRaisesRegex(ValueError, "occupied"):
                manager.configure_internet("1.1.1.1", self.loader, self.bundle)
        self.assertEqual(gateway.SETTINGS.read_bytes(), original)
        self.assertFalse((self.root / "configured-client").exists())

    def test_legacy_v1_address_is_read_for_migration_without_creating_a_new_ca(self):
        gateway.STATE.mkdir(parents=True)
        old = {"version": 1, "ipv4": "8.8.8.8"}
        gateway.SETTINGS.write_text(json.dumps(old), encoding="utf-8")
        self.assertEqual(manager.existing_internet_ip(), "8.8.8.8")
        self.assertEqual(json.loads(gateway.SETTINGS.read_text(encoding="utf-8")), old)
        self.assertFalse(gateway.authority_record_path().exists())
        gateway.SETTINGS.write_text('{"version":1,"ipv4":"8.8.8.8","unknown":true}', encoding="utf-8")
        with self.assertRaises(ValueError):
            manager.existing_internet_ip()
        self.assertFalse(gateway.authority_record_path().exists())

    def test_lan_rejects_public_hosts_and_creates_separate_client(self):
        for value in ("8.8.8.8", "0.0.0.0", "https://192.168.1.1", "192.168.1.1:8765"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                manager.validate_lan_host(value)
        self.assertEqual(manager.validate_lan_host("localhost"), "127.0.0.1")
        result = manager.configure_lan_client("192.168.1.20", self.loader)
        self.assertNotEqual(result, self.loader)
        self.assertEqual(self.loader.read_bytes(), self.original)
        self.assertTrue(result.read_bytes().endswith(server.LOADER_CONFIG_MAGIC))
        self.assertIn(b"http://192.168.1.20:8765", result.read_bytes())

    def test_folder_lock_stops_two_managers_but_does_not_delete_data(self):
        first = manager.FolderLock(self.root)
        try:
            sentinel = self.root / "data" / "keep.txt"
            sentinel.write_text("keep", encoding="utf-8")
            with self.assertRaises(ValueError):
                manager.FolderLock(self.root)
            self.assertEqual(sentinel.read_text(encoding="utf-8"), "keep")
        finally:
            first.close()
        second = manager.FolderLock(self.root)
        second.close()

    def test_backup_contains_consistent_db_and_tls_under_private_acl_without_overwrite(self):
        database = server.Database(server.DEFAULT_DB)
        database.init_admin("owner", "a strong secret password")
        gateway.STATE.mkdir(parents=True)
        (gateway.STATE / "settings.json").write_text('{"fixture":"old settings"}', encoding="utf-8")
        key = gateway.STATE / "caddy-data" / "caddy" / "pki" / "root.key"
        key.parent.mkdir(parents=True)
        key.write_bytes(b"private key fixture")
        old_archive = gateway.STATE / "cache.zip"
        old_archive.write_bytes(b"not copied")
        destination = Path(self.temp.name) / "backups"
        destination.mkdir()
        with mock.patch.object(manager, "ensure_internet_ports_idle"):
            backup, has_tls = manager.create_private_backup(destination)
            again, _ = manager.create_private_backup(destination)
        self.assertTrue(has_tls)
        self.assertNotEqual(backup, again)
        self.assertEqual((backup / "internet-gateway" / "caddy-data" / "caddy" / "pki" / "root.key").read_bytes(), b"private key fixture")
        self.assertFalse((backup / "internet-gateway" / "cache.zip").exists())
        self.assertEqual(key.read_bytes(), b"private key fixture")
        with contextlib.closing(sqlite3.connect(str(backup / "rmacro.db"))) as db:
            self.assertEqual(db.execute("SELECT username FROM admins").fetchone()[0], "owner")
        self.assertNotIn(b"a strong secret password", (backup / "rmacro.db").read_bytes())
        if os.name != "nt":
            self.assertEqual(backup.stat().st_mode & 0o077, 0)
            self.assertEqual((backup / "rmacro.db").stat().st_mode & 0o077, 0)
        with mock.patch.object(manager, "ensure_internet_ports_idle", side_effect=ValueError("busy")):
            with self.assertRaisesRegex(ValueError, "busy"):
                manager.create_private_backup(destination)
        with self.assertRaises(ValueError):
            manager.create_private_backup(gateway.STATE)

    @unittest.skipIf(os.name == "nt", "Windows symlinks require developer privileges")
    def test_backup_rejects_links_without_following_or_creating_copy(self):
        server.Database(server.DEFAULT_DB).init_admin("owner", "a strong secret password")
        state = gateway.STATE / "caddy-data"
        state.mkdir(parents=True)
        (state / "secret-link").symlink_to(self.loader)
        destination = Path(self.temp.name) / "backup-parent"
        destination.mkdir()
        with mock.patch.object(manager, "ensure_internet_ports_idle"):
            with self.assertRaises(ValueError):
                manager.create_private_backup(destination)
        self.assertEqual(list(destination.iterdir()), [])

    def test_actual_lan_server_can_start_serve_and_stop(self):
        server.Database(server.DEFAULT_DB).init_admin("owner", "a strong secret password")
        port = free_tcp_port()
        events = queue.Queue()
        controller = manager.ServerController(lambda kind, value: events.put((kind, value)), self.bundle)
        with mock.patch.object(gateway, "PUBLIC_PORT", port):
            try:
                controller.start("lan", "127.0.0.1")
                self.assertEqual(wait_event(events, "ready"), "http://127.0.0.1:%d/admin/" % port)
                with urllib.request.urlopen("http://127.0.0.1:%d/api/health" % port, timeout=3) as response:
                    self.assertTrue(json.load(response)["ok"])
                with urllib.request.urlopen("http://127.0.0.1:%d/admin/" % port, timeout=3) as response:
                    self.assertEqual(response.status, 200)
                controller.stop()
                deadline = time.monotonic() + 8
                while controller.active() and time.monotonic() < deadline:
                    time.sleep(0.05)
                self.assertFalse(controller.active())
            finally:
                controller.stop()
        with socket.socket() as sock:
            sock.settimeout(1)
            self.assertNotEqual(sock.connect_ex(("127.0.0.1", port)), 0)
        self.assertTrue(server.Database(server.DEFAULT_DB).has_admin())

    def test_busy_port_does_not_terminate_or_replace_other_service(self):
        server.Database(server.DEFAULT_DB).init_admin("owner", "a strong secret password")
        events = queue.Queue()
        with socket.socket() as other:
            other.bind(("127.0.0.1", 0))
            other.listen()
            port = other.getsockname()[1]
            with self.assertRaisesRegex(ValueError, "TCP"):
                manager._check_free(port, socket.SOCK_STREAM)
            controller = manager.ServerController(lambda kind, value: events.put((kind, value)), self.bundle)
            with mock.patch.object(gateway, "PUBLIC_PORT", port):
                controller.start("lan", "127.0.0.1")
                detail = wait_event(events, "error")
                self.assertTrue(detail)
                deadline = time.monotonic() + 5
                while controller.active() and time.monotonic() < deadline:
                    time.sleep(0.05)
                self.assertFalse(controller.active())
                with socket.create_connection(("127.0.0.1", port), timeout=2):
                    pass


if __name__ == "__main__":
    unittest.main()
