import unittest

from blackjack_strategy import Action, evaluate_hand, recommend


class HandTests(unittest.TestCase):
    def test_aces_and_naturals(self):
        self.assertEqual(evaluate_hand(['A', 'A', '9']).total, 21)
        self.assertTrue(evaluate_hand(['A', 'A', '9']).soft)
        self.assertEqual(evaluate_hand(['A', 'A', '9', 'K']).total, 21)
        self.assertFalse(evaluate_hand(['A', 'A', '9', 'K']).soft)
        self.assertTrue(evaluate_hand(['a', 'K']).natural)
        self.assertFalse(evaluate_hand(['a', 'K'], from_split=True).natural)
        self.assertTrue(evaluate_hand(['K', 'Q', '2']).bust)

    def test_invalid_input(self):
        for cards in ([], ['A'], ['A', '1'], ['A', '']):
            with self.subTest(cards=cards), self.assertRaises(ValueError):
                evaluate_hand(cards)
        with self.assertRaises(ValueError):
            recommend(['A', '2'], '0')


class StrategyTests(unittest.TestCase):
    def check(self, cards, dealer, expected, **kwargs):
        self.assertEqual(recommend(cards, dealer, **kwargs).action, expected)

    def test_hard_hands(self):
        for cards, dealer, expected in [
            (['10', '6'], '10', Action.HIT), (['10', '6'], '6', Action.STAND),
            (['10', '2'], '3', Action.HIT), (['10', '2'], '4', Action.STAND),
            (['5', '6'], '10', Action.DOUBLE), (['5', '6'], 'A', Action.HIT),
            (['10', '7'], 'A', Action.STAND), (['K', 'Q', '2'], '4', None),
        ]:
            with self.subTest(cards=cards, dealer=dealer):
                self.check(cards, dealer, expected)
        self.check(['5', '6'], '6', Action.HIT, can_double=False)
        self.check(['2', '3', '6'], '6', Action.HIT)

    def test_soft_hands(self):
        self.check(['A', '7'], '6', Action.DOUBLE)
        self.check(['A', '7'], '6', Action.STAND, can_double=False)
        self.check(['A', '7'], '2', Action.STAND)
        self.check(['A', '7'], '9', Action.HIT)
        self.check(['A', '8'], '6', Action.STAND)
        self.check(['A', '2'], '5', Action.DOUBLE)

    def test_pairs_and_rules(self):
        self.check(['8', '8'], 'A', Action.SPLIT)
        self.check(['A', 'A'], '10', Action.SPLIT)
        self.check(['9', '9'], '7', Action.STAND)
        self.check(['4', '4'], '5', Action.SPLIT)
        self.check(['4', '4'], '5', Action.HIT, double_after_split=False)
        self.check(['2', '2'], '2', Action.SPLIT)
        self.check(['2', '2'], '2', Action.HIT, double_after_split=False)
        self.check(['8', '8'], '6', Action.STAND, can_split=False)
        self.check(['10', 'K'], '6', Action.STAND)


if __name__ == '__main__':
    unittest.main()
