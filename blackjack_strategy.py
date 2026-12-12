"""Basic blackjack strategy for a multi-deck, dealer-stands-on-soft-17 game.

This module makes recommendations only. It does not read the screen or play.
"""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from enum import Enum
from typing import Sequence


class Action(str, Enum):
    HIT = "hit"
    STAND = "stand"
    DOUBLE = "double"
    SPLIT = "split"


# Ten-value ranks must remain distinct: some tables only allow identical ranks
# to be split. The caller must pass whether splitting is actually permitted.
RANKS = {str(n) for n in range(2, 11)} | {"A", "J", "Q", "K"}


def normalize_rank(rank: str) -> str:
    value = str(rank).strip().upper()
    if value not in RANKS:
        raise ValueError(f"Неизвестная карта: {rank!r}. Используйте A, 2–10, J, Q, K.")
    return value


def card_value(rank: str) -> int:
    rank = normalize_rank(rank)
    return 11 if rank == "A" else 10 if rank in {"10", "J", "Q", "K"} else int(rank)


@dataclass(frozen=True)
class HandValue:
    total: int
    soft: bool
    bust: bool
    natural: bool


def evaluate_hand(cards: Sequence[str], *, from_split: bool = False) -> HandValue:
    if len(cards) < 2:
        raise ValueError("Для оценки нужны хотя бы две карты игрока.")
    ranks = [normalize_rank(card) for card in cards]
    total = sum(card_value(rank) for rank in ranks)
    aces_as_eleven = ranks.count("A")
    while total > 21 and aces_as_eleven:
        total -= 10
        aces_as_eleven -= 1
    return HandValue(total, aces_as_eleven > 0, total > 21,
                     len(ranks) == 2 and total == 21 and not from_split)


@dataclass(frozen=True)
class Recommendation:
    action: Action | None
    hand: HandValue
    reason: str


def recommend(cards: Sequence[str], dealer: str, *, can_double: bool = True,
              can_split: bool = True, double_after_split: bool = True,
              from_split: bool = False) -> Recommendation:
    """Recommend S17 multi-deck basic strategy without surrender or insurance.

    `can_double` and `can_split` must reflect the currently available game
    actions. A split is only suggested for identical ranks; no assumptions are
    made about the game's permission to split different ten-value cards.
    """
    ranks = [normalize_rank(card) for card in cards]
    hand = evaluate_hand(ranks, from_split=from_split)
    upcard = card_value(dealer)
    if hand.bust:
        return Recommendation(None, hand, "Перебор: ход невозможен.")
    if hand.total == 21:
        return Recommendation(Action.STAND, hand, "21 очко: дополнительные карты не нужны.")

    pair = ranks[0] if len(ranks) == 2 and ranks[0] == ranks[1] else None
    # These pair decisions assume double after split where noted. If DAS is
    # unavailable, use the corresponding no-DAS split table instead.
    split = False
    if can_split and pair:
        if pair in {"A", "8"}:
            split = True
        elif pair in {"2", "3"}:
            split = 2 <= upcard <= 7 if double_after_split else 4 <= upcard <= 7
        elif pair == "4":
            split = double_after_split and upcard in {5, 6}
        elif pair == "6":
            split = 2 <= upcard <= 6 if double_after_split else 3 <= upcard <= 6
        elif pair == "7":
            split = 2 <= upcard <= 7
        elif pair == "9":
            split = upcard in {2, 3, 4, 5, 6, 8, 9}
    if split:
        return Recommendation(Action.SPLIT, hand, "Базовая стратегия: разделить пару.")

    total = hand.total
    double = False
    if hand.soft:
        if total in {13, 14}:
            double = upcard in {5, 6}
        elif total in {15, 16}:
            double = upcard in {4, 5, 6}
        elif total == 17:
            double = upcard in {3, 4, 5, 6}
        elif total == 18:
            double = upcard in {3, 4, 5, 6}
        fallback = Action.STAND if total >= 19 or (total == 18 and upcard in {2, 7, 8}) else Action.HIT
        # Soft 18 versus 3–6 is a stand if doubling is unavailable.
        if total == 18 and double:
            fallback = Action.STAND
    else:
        if total == 9:
            double = upcard in {3, 4, 5, 6}
        elif total == 10:
            double = 2 <= upcard <= 9
        elif total == 11:
            double = 2 <= upcard <= 10
        fallback = Action.STAND if total >= 17 or (13 <= total <= 16 and 2 <= upcard <= 6) or (total == 12 and 4 <= upcard <= 6) else Action.HIT

    if double and len(ranks) == 2 and can_double:
        return Recommendation(Action.DOUBLE, hand, "Базовая стратегия: удвоить и взять одну карту.")
    return Recommendation(fallback, hand, "Базовая стратегия: взять карту." if fallback == Action.HIT else "Базовая стратегия: остановиться.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Ручной расчёт стратегии Blackjack (S17, несколько колод). Ничего не нажимает в игре.")
    parser.add_argument("dealer", help="Открытая карта дилера: A, 2–10, J, Q, K")
    parser.add_argument("cards", nargs="+", help="Карты игрока, например A 7")
    parser.add_argument("--no-double", action="store_true", help="Удвоение недоступно")
    parser.add_argument("--no-split", action="store_true", help="Разделение недоступно")
    parser.add_argument("--no-das", action="store_true", help="После разделения нельзя удваивать")
    parser.add_argument("--from-split", action="store_true", help="Рука получена разделением")
    args = parser.parse_args()
    try:
        result = recommend(args.cards, args.dealer, can_double=not args.no_double,
                           can_split=not args.no_split, double_after_split=not args.no_das,
                           from_split=args.from_split)
    except ValueError as exc:
        parser.error(str(exc))
    labels = {Action.HIT: "ВЗЯТЬ", Action.STAND: "СТОП", Action.DOUBLE: "УДВОИТЬ", Action.SPLIT: "РАЗДЕЛИТЬ", None: "НЕТ ХОДА"}
    print(f"Очки: {result.hand.total} {'(мягкая рука)' if result.hand.soft else '(жёсткая рука)'}")
    if result.hand.natural:
        print("Блэкджек: первые две карты дают 21.")
    print(f"Решение: {labels[result.action]}. {result.reason}")


if __name__ == "__main__":
    main()
