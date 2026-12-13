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
            created = db.create_product('owner', 'blackjack', 'BlackJack Helper', 'gta5')
            self.assertEqual(created['status'], 'OUTDATED')  # administrator chooses the public status
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'blackjack')
            db.change_user('owner', user['uid'], 'grant', {'product': 'blackjack', 'seconds': 3600})
            self.assertEqual(db.authorize(user['uid'], 'blackjack')['code'], 'blackjack')
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'rmfish')
            db.change_user('owner', user['uid'], 'grant', {'product': 'rmfish', 'seconds': 7200})
            db.change_user('owner', user['uid'], 'revoke', {'product': 'blackjack'})
            with self.assertRaises(srv.ApiError):
                db.authorize(user['uid'], 'blackjack')
            self.assertEqual(db.authorize(user['uid'], 'rmfish')['code'], 'rmfish')
            # Reopening an existing database does not replace the custom product,
            # grant access again, or change the separate RMFish subscription.
            reopened = srv.Database(Path(tmp) / 'test.db')
            with self.assertRaises(srv.ApiError):
                reopened.authorize(user['uid'], 'blackjack')
            self.assertEqual(reopened.authorize(user['uid'], 'rmfish')['code'], 'rmfish')
            with reopened.connect() as connection:
                row = connection.execute("SELECT name, status, game_code FROM products WHERE code='blackjack'").fetchone()
                self.assertEqual(tuple(row), ('BlackJack Helper', 'OUTDATED', 'gta5'))


if __name__ == '__main__':
    unittest.main()
