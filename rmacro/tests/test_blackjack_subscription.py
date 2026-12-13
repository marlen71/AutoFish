"""The existing catalog accepts the new product without changing existing data."""
import importlib.util
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('blackjack_server', Path(__file__).resolve().parents[1] / 'server' / 'server.py')
srv = importlib.util.module_from_spec(spec)
spec.loader.exec_module(srv)


class BlackjackSubscriptionTests(unittest.TestCase):
    def test_product_access_is_independent_and_revocable(self):
        with tempfile.TemporaryDirectory() as tmp:
            db = srv.Database(Path(tmp) / 'test.db')
            db.init_admin('owner', 'administrator password')
            user = db.create_user('owner', 'blackjack_player', 'long test password')
            db.create_product('owner', 'blackjack', 'Blackjack — помощник', 'gta5')
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'blackjack')
            db.change_user('owner', user['uid'], 'grant', {'product': 'blackjack', 'seconds': 3600})
            self.assertEqual(db.authorize(user['uid'], 'blackjack')['code'], 'blackjack')
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'rmfish')
            db.change_user('owner', user['uid'], 'revoke', {'product': 'blackjack'})
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'blackjack')


if __name__ == '__main__':
    unittest.main()
