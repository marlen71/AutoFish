import unittest
from pathlib import Path

try:
    import cv2
    import numpy as np
    import blackjack_screen as screen
except ImportError:
    cv2 = None


@unittest.skipIf(cv2 is None, 'Для проверки экрана нужны opencv-python и numpy')
class ScreenTests(unittest.TestCase):
    fixtures = Path(__file__).parent / 'fixtures'

    def image(self, number):
        return cv2.imread(str(self.fixtures / f'frame_{number}.png'))

    def test_provided_phases(self):
        self.assertEqual(screen.scan(self.image(4)).phase, 'betting')
        self.assertEqual(screen.scan(self.image(5)).phase, 'unknown')
        self.assertEqual(screen.scan(self.image(7)).phase, 'unknown')
        result = screen.scan(self.image(6))
        self.assertEqual(result.phase, 'player_turn')
        self.assertEqual(result.player, ('8', '10'))
        self.assertEqual(result.dealer, 'Q')
        self.assertIn('хватит', screen.describe(result))

    def test_unrecognised_card_has_no_recommendation(self):
        image = self.image(6)
        # Blank out the rank while retaining the white card boundary.
        image[703:724, 752:777] = 255
        result = screen.scan(image)
        self.assertIsNone(result.player[0])
        self.assertIn('не все карты распознаны', screen.describe(result))

    def test_unexpected_card_count_and_aspect_ratio(self):
        image = self.image(6)
        image[699:752, 749:782] = 0
        result = screen.scan(image)
        self.assertIn('Неожиданное', result.note)
        self.assertIn('не все карты распознаны', screen.describe(result))
        with self.assertRaises(ValueError):
            screen.scan(np.zeros((100, 100, 3), dtype=np.uint8))

    def test_unknown_action_availability_does_not_guess(self):
        result = screen.Scan('player_turn', ('A', '7'), '6')
        self.assertIn('Совет не рассчитан', screen.describe(result))


if __name__ == '__main__':
    unittest.main()
