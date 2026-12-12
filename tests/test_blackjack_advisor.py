import unittest

from blackjack_advisor import advise, parse_cards
from blackjack_strategy import Action


class AdvisorTests(unittest.TestCase):
    def test_parse(self):
        self.assertEqual(parse_cards('  A,  10; 2 '), ['A', '10', '2'])

    def test_unknown_actions_do_not_assume(self):
        result = advise(['A', '7'], '6')
        self.assertEqual(result.actions, frozenset({Action.STAND, Action.DOUBLE}))
        self.assertEqual(advise(['A', '7'], '6', can_double=False).actions, frozenset({Action.STAND}))
        self.assertEqual(advise(['A', '7'], '6', can_double=True).actions, frozenset({Action.DOUBLE}))

    def test_pair_and_current_hand(self):
        self.assertEqual(advise(['8', '8'], '10').actions, frozenset({Action.HIT, Action.SPLIT}))
        self.assertEqual(advise(['8', '10'], 'Q').actions, frozenset({Action.STAND}))
        self.assertEqual(advise(['K', 'Q', '2'], '5').actions, frozenset({None}))
        self.assertTrue(advise(['A', 'K'], '5').hand.natural)
        self.assertFalse(advise(['A', 'K'], '5', from_split=True).hand.natural)

    def test_invalid_card(self):
        with self.assertRaises(ValueError):
            advise(['8', '1'], 'Q')


if __name__ == '__main__':
    unittest.main()
