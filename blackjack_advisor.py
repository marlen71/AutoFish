"""Human-controlled blackjack advisor. No screen input or game automation."""
from __future__ import annotations

import re
from dataclasses import dataclass
from itertools import product

from blackjack_strategy import Action, HandValue, recommend

LABELS = {
    Action.HIT: 'ЕЩЁ КАРТУ',
    Action.STAND: 'ХВАТИТ',
    Action.DOUBLE: 'УДВОИТЬ',
    Action.SPLIT: 'РАЗБИТЬ ПАРУ',
    None: 'ХОД НЕВОЗМОЖЕН',
}


@dataclass(frozen=True)
class Advice:
    hand: HandValue
    actions: frozenset[Action | None]


def parse_cards(text: str) -> list[str]:
    return [part for part in re.split(r'[\s,;]+', text.strip()) if part]


def advise(cards: list[str], dealer: str, *, can_double: bool | None = None,
           can_split: bool | None = None, das: bool | None = None,
           from_split: bool = False) -> Advice:
    """Return all actions allowed by the explicitly selected or unknown rules."""
    def options(value: bool | None) -> tuple[bool, ...]:
        return (False, True) if value is None else (value,)

    results = [recommend(cards, dealer, can_double=double, can_split=split,
                         double_after_split=after_split, from_split=from_split)
               for double, split, after_split in product(options(can_double), options(can_split), options(das))]
    return Advice(results[0].hand, frozenset(r.action for r in results))


def main() -> None:
    import tkinter as tk
    from tkinter import ttk

    root = tk.Tk()
    root.title('Blackjack — помощник')
    root.geometry('560x610')
    root.minsize(490, 570)
    root.configure(bg='#17191e')
    root.attributes('-topmost', True)

    style = ttk.Style(root)
    style.theme_use('clam')
    style.configure('TFrame', background='#17191e')
    style.configure('TLabel', background='#17191e', foreground='#f2f2f2', font=('Segoe UI', 10))
    style.configure('Title.TLabel', font=('Segoe UI', 16, 'bold'))
    style.configure('Hint.TLabel', foreground='#b8bec8', font=('Segoe UI', 9))
    style.configure('TCheckbutton', background='#17191e', foreground='#f2f2f2')

    frame = ttk.Frame(root, padding=16)
    frame.pack(fill='both', expand=True)
    ttk.Label(frame, text='BLACKJACK · ПОМОЩНИК', style='Title.TLabel').pack(anchor='w')
    ttk.Label(frame, text='Только подсказки — управление игрой остаётся за вами.', style='Hint.TLabel').pack(anchor='w', pady=(2, 12))

    dealer = tk.StringVar()
    cards = tk.StringVar()
    double = tk.StringVar(value='Неизвестно')
    split = tk.StringVar(value='Неизвестно')
    das = tk.StringVar(value='Неизвестно')
    from_split = tk.BooleanVar(value=False)
    topmost = tk.BooleanVar(value=True)
    result = tk.StringVar(value='Выберите открытую карту дилера и добавьте минимум две свои карты.')
    detail = tk.StringVar(value='')

    row = ttk.Frame(frame)
    row.pack(fill='x', pady=3)
    ttk.Label(row, text='Открытая карта дилера', width=25).pack(side='left')
    dealer_box = ttk.Combobox(row, textvariable=dealer, values=('A', *map(str, range(2, 11)), 'J', 'Q', 'K'), state='readonly', width=8)
    dealer_box.pack(side='left')
    ttk.Label(frame, text='Ваши карты (через пробел)', style='TLabel').pack(anchor='w', pady=(10, 2))
    entry = ttk.Entry(frame, textvariable=cards, font=('Segoe UI', 13))
    entry.pack(fill='x')
    buttons = ttk.Frame(frame)
    buttons.pack(fill='x', pady=(5, 5))

    def add_card(rank: str) -> None:
        cards.set(' '.join([*parse_cards(cards.get()), rank]))

    for index, rank in enumerate(('A', *map(str, range(2, 11)), 'J', 'Q', 'K')):
        ttk.Button(buttons, text=rank, width=3, command=lambda r=rank: add_card(r)).grid(row=index // 7, column=index % 7, padx=2, pady=2, sticky='ew')
    ttk.Button(buttons, text='Убрать последнюю', command=lambda: cards.set(' '.join(parse_cards(cards.get())[:-1]))).grid(row=2, column=0, columnspan=4, sticky='ew', padx=2, pady=3)

    def new_hand() -> None:
        cards.set('')
        dealer.set('')
        double.set('Неизвестно')
        split.set('Неизвестно')
        from_split.set(False)

    ttk.Button(buttons, text='Новая раздача', command=new_hand).grid(row=2, column=4, columnspan=3, sticky='ew', padx=2, pady=3)
    options = ('Неизвестно', 'Да', 'Нет')
    for label, var in [('Удвоение доступно?', double), ('Разделение доступно?', split), ('Удвоение после разделения?', das)]:
        row = ttk.Frame(frame)
        row.pack(fill='x', pady=2)
        ttk.Label(row, text=label, width=30).pack(side='left')
        ttk.Combobox(row, textvariable=var, values=options, state='readonly', width=14).pack(side='left')
    ttk.Checkbutton(frame, text='Текущая рука после разделения', variable=from_split).pack(anchor='w', pady=3)

    output = ttk.Frame(frame, padding=(10, 8))
    output.pack(fill='x', pady=(8, 3))
    ttk.Label(output, textvariable=result, wraplength=470, font=('Segoe UI', 14, 'bold')).pack(anchor='w')
    ttk.Label(output, textvariable=detail, wraplength=470, style='Hint.TLabel').pack(anchor='w', pady=(5, 0))
    ttk.Checkbutton(frame, text='Поверх других окон', variable=topmost,
                    command=lambda: root.attributes('-topmost', topmost.get())).pack(anchor='w', pady=(5, 0))
    ttk.Label(frame, text='S17, несколько колод; без страховки и surrender. Прибыль не гарантируется.',
              style='Hint.TLabel', wraplength=490).pack(anchor='w', pady=(4, 0))

    def update(*_args: object) -> None:
        if not dealer.get() or len(parse_cards(cards.get())) < 2:
            result.set('Выберите карту дилера и минимум две свои карты.')
            detail.set('')
            return
        choices = {'Неизвестно': None, 'Да': True, 'Нет': False}
        try:
            advice = advise(parse_cards(cards.get()), dealer.get(), can_double=choices[double.get()],
                            can_split=choices[split.get()], das=choices[das.get()], from_split=from_split.get())
        except ValueError as exc:
            result.set('Проверьте карты')
            detail.set(str(exc))
            return
        value = advice.hand
        state = f'Очки: {value.total} ({"мягкая" if value.soft else "жёсткая"} рука)'
        if value.natural:
            state += ' · Blackjack'
        if len(advice.actions) == 1:
            result.set(LABELS[next(iter(advice.actions))])
            detail.set(state)
        else:
            result.set('Уточните доступные действия и правила')
            detail.set(state + '\nВозможные варианты: ' + ', '.join(sorted(LABELS[a] for a in advice.actions)))

    for var in (dealer, cards, double, split, das, from_split):
        var.trace_add('write', update)
    root.mainloop()


if __name__ == '__main__':
    main()
