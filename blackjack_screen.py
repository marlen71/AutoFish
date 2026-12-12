"""Read-only experimental Blackjack UI detector. Never sends inputs to the game."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

from blackjack_strategy import recommend

ASSETS = Path(__file__).resolve().parent / 'blackjack_assets'
WIDTH, HEIGHT = 1568, 882
PLAYER_ROI = (630, 690, 310, 70)
DEALER_ROI = (700, 125, 170, 75)


@dataclass(frozen=True)
class Scan:
    phase: str
    player: tuple[str | None, ...] = ()
    dealer: str | None = None
    note: str = ''


def normalize(image: np.ndarray) -> np.ndarray:
    if image is None or image.size == 0:
        raise ValueError('Не удалось открыть изображение.')
    h, w = image.shape[:2]
    if abs(w / h - 16 / 9) > 0.015:
        raise ValueError('Нужно полноэкранное изображение с соотношением сторон 16:9.')
    return cv2.resize(image, (WIDTH, HEIGHT), interpolation=cv2.INTER_AREA)


def image_template(name: str) -> np.ndarray:
    image = cv2.imread(str(ASSETS / name))
    if image is None:
        raise ValueError(f'Отсутствует шаблон: {name}')
    return image


def button_matches(image: np.ndarray, template: str, box: tuple[int, int, int, int]) -> bool:
    x, y, w, h = box
    roi = image[y:y+h, x:x+w]
    sample = image_template(template)
    if roi.shape[0] < sample.shape[0] or roi.shape[1] < sample.shape[1]:
        return False
    score = cv2.matchTemplate(roi, sample, cv2.TM_CCOEFF_NORMED).max()
    return bool(score >= 0.90)


def card_boxes(image: np.ndarray, box: tuple[int, int, int, int]) -> list[tuple[int, int, int, int]]:
    x, y, w, h = box
    roi = image[y:y+h, x:x+w]
    mask = cv2.inRange(roi, (205, 205, 205), (255, 255, 255))
    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    cards = []
    for contour in contours:
        cx, cy, cw, ch = cv2.boundingRect(contour)
        if 29 <= cw <= 36 and 48 <= ch <= 56 and cv2.contourArea(contour) > 1300:
            cards.append((x + cx, y + cy, cw, ch))
    return sorted(cards)


def rank_of(image: np.ndarray, box: tuple[int, int, int, int]) -> str | None:
    x, y, w, h = box
    card = cv2.resize(image[y:y+h, x:x+w], (32, 52))
    rank = cv2.cvtColor(card[4:25, 3:29], cv2.COLOR_BGR2GRAY)
    scores = []
    for path in sorted(ASSETS.glob('rank_*.png')):
        ref = cv2.imread(str(path), cv2.IMREAD_GRAYSCALE)
        if ref is None or ref.shape != rank.shape:
            raise ValueError(f'Некорректный шаблон: {path.name}')
        score = cv2.matchTemplate(rank, ref, cv2.TM_CCOEFF_NORMED)[0, 0]
        scores.append((float(score), path.stem[5:]))
    scores.sort(reverse=True)
    # A prototype only: high similarity doesn't prove the rank is correct.
    if not scores or scores[0][0] < 0.95:
        return None
    if len(scores) > 1 and scores[0][0] - scores[1][0] < 0.08:
        return None
    return scores[0][1]


def scan(image: np.ndarray) -> Scan:
    image = normalize(image)
    if button_matches(image, 'button_hit.png', (625, 765, 165, 50)):
        player_boxes = card_boxes(image, PLAYER_ROI)
        dealer_boxes = card_boxes(image, DEALER_ROI)
        # UI layout for split hands and hands of 3+ cards is not yet verified.
        if len(player_boxes) != 2 or len(dealer_boxes) != 2:
            return Scan('player_turn', note='Неожиданное расположение карт. Проверить вручную.')
        player = tuple(rank_of(image, box) for box in player_boxes)
        dealer = rank_of(image, dealer_boxes[0])
        return Scan('player_turn', player, dealer,
                    'Экспериментальное распознавание: проверьте каждую карту вручную.')
    if button_matches(image, 'button_bet.png', (660, 790, 245, 65)):
        return Scan('betting', note='Кнопка ставки видна; ставка не делается.')
    return Scan('unknown', note='Ожидание, результат или неизвестный экран.')


def describe(result: Scan) -> str:
    if result.phase != 'player_turn':
        return f'Фаза: {result.phase}. {result.note}'
    player = ' '.join(rank or '?' for rank in result.player) or '?'
    dealer = result.dealer or '?'
    lines = [f'Фаза: ход игрока. Карты: {player}; открытая карта дилера: {dealer}.', result.note]
    if len(result.player) == 2 and all(result.player) and result.dealer:
        # Do not assume whether the game currently allows split/double or DAS.
        actions = {recommend(result.player, result.dealer, can_split=split,
                             can_double=double, double_after_split=das).action
                   for split in (False, True) for double in (False, True)
                   for das in (False, True)}
        if len(actions) == 1:
            action = actions.pop()
            labels = {'hit': 'взять', 'stand': 'хватит', 'double': 'удвоить', 'split': 'разбить пару'}
            lines.append(f'Ориентир: {labels[action.value] if action else "нет хода"}.')
        else:
            lines.append('Совет не рассчитан: доступность действий или правила влияют на решение.')
        lines.append('Правила и карты нужно проверить вручную; это не команда для игры.')
    else:
        lines.append('Совет не рассчитан: не все карты распознаны.')
    return '\n'.join(lines)


def main() -> None:
    parser = argparse.ArgumentParser(description='Только просмотр: экспериментальная диагностика экрана Blackjack.')
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument('--image', help='путь к скриншоту')
    source.add_argument('--screen', action='store_true', help='снять основной монитор один раз')
    args = parser.parse_args()
    try:
        if args.image:
            image = cv2.imread(args.image)
        else:
            try:
                import mss
            except ImportError as exc:
                raise ValueError('Для захвата экрана установите пакет mss.') from exc
            with mss.mss() as capture:
                image = np.array(capture.grab(capture.monitors[1]))[:, :, :3]
        print(describe(scan(image)))
    except (ValueError, IndexError, RuntimeError) as exc:
        parser.exit(2, f'Ошибка: {exc}\n')


if __name__ == '__main__':
    main()
