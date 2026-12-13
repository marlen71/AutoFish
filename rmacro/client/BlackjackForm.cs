using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace RMacro
{
    // Read-only advisor. No input hooks, capture, worker threads or game control.
    internal sealed class BlackjackForm : Form
    {
        private readonly Func<bool> authorized;
        private int revoked;
        private readonly ComboBox dealer, doubleBox, splitBox, dasBox;
        private readonly TextBox cards;
        private readonly CheckBox splitHand;
        private readonly Label answer, detail;

        internal BlackjackForm(Func<bool> authorized)
        {
            if (authorized == null) throw new ArgumentNullException("authorized");
            this.authorized = authorized;
            Text = "Eternal Core — BlackJack Helper";
            Name = "blackjackForm"; StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(530, 665); MinimumSize = new Size(546, 704);
            BackColor = Color.FromArgb(23, 25, 30); ForeColor = Color.White;
            Font = new Font("Segoe UI", 10F); TopMost = true; AutoScaleMode = AutoScaleMode.Font;
            Label title = NewLabel("BLACKJACK HELPER", 18, 13, 490, 29);
            title.Font = new Font(Font, FontStyle.Bold);
            NewLabel("Только подсказки — играете и принимаете решения вы.", 18, 43, 490, 25);
            NewLabel("Открытая карта дилера:", 18, 82, 210, 26);
            dealer = NewCombo(238, 82, 95, new string[] { "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" });
            dealer.Name = "blackjackDealer";
            NewLabel("Ваши карты (через пробел):", 18, 120, 330, 24);
            cards = new TextBox(); cards.Name = "blackjackCards"; cards.SetBounds(18, 147, 490, 27); Controls.Add(cards);
            string[] ranks = { "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" };
            for (int i = 0; i < ranks.Length; i++)
            {
                string rank = ranks[i]; Button button = NewButton(rank, 18 + (i % 7) * 67, 185 + (i / 7) * 34, 61, 29);
                button.Click += delegate { cards.Text = (cards.Text.Trim() + " " + rank).Trim(); };
            }
            Button undo = NewButton("Убрать последнюю", 18, 257, 180, 29);
            undo.Click += delegate { string[] values = ParseCards(); if (values.Length > 0) cards.Text = String.Join(" ", values, 0, values.Length - 1); };
            Button reset = NewButton("Новая раздача", 205, 257, 160, 29);
            reset.Click += delegate { cards.Clear(); dealer.SelectedIndex = -1; doubleBox.SelectedIndex = splitBox.SelectedIndex = 0; splitHand.Checked = false; };
            NewLabel("Удвоение доступно?", 18, 299, 265, 25);
            NewLabel("Разделение доступно?", 18, 334, 265, 25);
            NewLabel("Удвоение после разделения?", 18, 369, 265, 25);
            string[] choices = { "Неизвестно", "Да", "Нет" };
            doubleBox = NewCombo(300, 299, 150, choices); doubleBox.Name = "blackjackDouble";
            splitBox = NewCombo(300, 334, 150, choices); splitBox.Name = "blackjackSplit";
            dasBox = NewCombo(300, 369, 150, choices); dasBox.Name = "blackjackDas";
            doubleBox.SelectedIndex = splitBox.SelectedIndex = dasBox.SelectedIndex = 0;
            splitHand = new CheckBox(); splitHand.Name = "blackjackSplitHand"; splitHand.Text = "Рука после разделения"; splitHand.SetBounds(18, 405, 300, 26); Controls.Add(splitHand);
            answer = NewLabel("Выберите карту дилера и свои карты.", 18, 442, 490, 40);
            answer.Name = "blackjackAdvice"; answer.Font = new Font(Font, FontStyle.Bold);
            detail = NewLabel("", 18, 486, 490, 54); detail.Name = "blackjackDetail";
            CheckBox top = new CheckBox(); top.Text = "Поверх других окон"; top.Checked = true; top.SetBounds(18, 544, 250, 25); Controls.Add(top);
            top.CheckedChanged += delegate { TopMost = top.Checked; };
            NewLabel("4–8 колод · S17 · дилер проверил Blackjack", 18, 572, 490, 22);
            NewLabel("Без страховки и сдачи; сплит тузов проверьте отдельно.", 18, 598, 490, 24);
            NewLabel("Правила стола могут отличаться. Прибыль не гарантируется.", 18, 625, 490, 24);
            dealer.SelectedIndexChanged += UpdateAdvice; cards.TextChanged += UpdateAdvice;
            doubleBox.SelectedIndexChanged += UpdateAdvice; splitBox.SelectedIndexChanged += UpdateAdvice;
            dasBox.SelectedIndexChanged += UpdateAdvice; splitHand.CheckedChanged += UpdateAdvice;
        }
        private Label NewLabel(string text, int x, int y, int width, int height)
        { Label c = new Label(); c.Text = text; c.SetBounds(x, y, width, height); Controls.Add(c); return c; }
        private Button NewButton(string text, int x, int y, int width, int height)
        { Button c = new Button(); c.Text = text; c.SetBounds(x, y, width, height); c.ForeColor = Color.Black; Controls.Add(c); return c; }
        private ComboBox NewCombo(int x, int y, int width, string[] values)
        { ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Items.AddRange(values); c.SetBounds(x, y, width, 28); Controls.Add(c); return c; }
        private string[] ParseCards() { return cards.Text.Split(new char[] { ' ', ',', ';', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries); }
        private static bool? Choice(ComboBox box) { return box.SelectedIndex == 1 ? (bool?)true : box.SelectedIndex == 2 ? (bool?)false : null; }
        private void UpdateAdvice(object sender, EventArgs args)
        {
            if (Interlocked.CompareExchange(ref revoked, 0, 0) != 0 || !authorized())
            { answer.Text = "Доступ завершён"; detail.Text = ""; return; }
            string[] hand = ParseCards();
            if (dealer.SelectedItem == null || hand.Length < 2)
            { answer.Text = "Выберите карту дилера и минимум две свои карты."; detail.Text = ""; return; }
            if (splitHand.Checked && Choice(doubleBox) == true && Choice(dasBox) == false)
            {
                answer.Text = "Уточните правила удвоения";
                detail.Text = "Удвоение указано доступным, но после разделения оно запрещено.";
                return;
            }
            try
            {
                string up = (string)dealer.SelectedItem;
                BlackjackStrategy.Result value = BlackjackStrategy.Recommend(hand, up, false, false, false, splitHand.Checked);
                HashSet<BlackjackStrategy.Move> moves = BlackjackStrategy.Possible(hand, up, Choice(doubleBox), Choice(splitBox), Choice(dasBox), splitHand.Checked);
                string state = "Очки: " + value.Total + (value.Soft ? " (мягкая рука)" : " (жёсткая рука)") + (value.Natural ? " · Blackjack" : "");
                if (value.Bust)
                { answer.Text = "ПЕРЕБОР"; detail.Text = state; return; }
                if (value.Natural)
                { answer.Text = "БЛЭКДЖЕК · ХОД ОБЫЧНО НЕ НУЖЕН"; detail.Text = state + "\nПроверьте результат и правила стола."; return; }
                if (moves.Count == 1)
                { foreach (BlackjackStrategy.Move move in moves) answer.Text = BlackjackStrategy.Label(move); detail.Text = state; }
                else
                {
                    answer.Text = "Уточните доступные действия и правила";
                    List<string> labels = new List<string>();
                    foreach (BlackjackStrategy.Move move in moves) labels.Add(BlackjackStrategy.Label(move));
                    labels.Sort(); detail.Text = state + "\nВарианты: " + String.Join(", ", labels.ToArray());
                }
            }
            catch (ArgumentException ex) { answer.Text = "Проверьте карты"; detail.Text = ex.Message; }
        }
        // May be called on the lease thread. Disable further calculations immediately,
        // then close the form on its own thread if the handle exists.
        internal void RevokeAuthorization(string reason)
        {
            Interlocked.Exchange(ref revoked, 1);
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Close(); }); }
            catch (InvalidOperationException) { }
        }
    }
}
