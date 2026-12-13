using System;
using System.Collections.Generic;
using System.Windows.Forms;
using RMacro;

internal static class BlackjackRunner
{
    private static int count;
    private static void Check(bool value, string message)
    { count++; if (!value) throw new Exception("Assertion failed: " + message); }

    private static BlackjackStrategy.Move Move(char value)
    {
        switch (value)
        {
            case 'H': return BlackjackStrategy.Move.Hit;
            case 'S': return BlackjackStrategy.Move.Stand;
            case 'D': return BlackjackStrategy.Move.Double;
            case 'P': return BlackjackStrategy.Move.Split;
            default: throw new ArgumentException("Invalid table fixture");
        }
    }

    private static void CheckTable(string[] hands, string[] rows, bool canSplit)
    {
        string[] upcards = { "2", "3", "4", "5", "6", "7", "8", "9", "10", "A" };
        Check(hands.Length == rows.Length, "strategy table has a row for each hand");
        for (int h = 0; h < hands.Length; h++)
        {
            Check(rows[h].Length == upcards.Length, "strategy table covers all upcards");
            for (int d = 0; d < upcards.Length; d++)
            {
                BlackjackStrategy.Result value = BlackjackStrategy.Recommend(hands[h].Split(' '), upcards[d], true, canSplit, true, false);
                Check(value.Action == Move(rows[h][d]), hands[h] + " vs " + upcards[d]);
            }
        }
    }

    [STAThread]
    public static int Main()
    {
        // Multi-deck S17 reference chart, dealer peeked for blackjack; DAS on.
        CheckTable(new string[] { "2 3", "2 4", "2 5", "3 5", "4 5", "4 6", "5 6", "10 2", "10 3", "10 4", "10 5", "10 6", "10 7", "10 8", "10 9", "10 Q" },
            new string[] { "HHHHHHHHHH", "HHHHHHHHHH", "HHHHHHHHHH", "HHHHHHHHHH", "HDDDDHHHHH", "DDDDDDDDHH", "DDDDDDDDDH", "HHSSSHHHHH", "SSSSSHHHHH", "SSSSSHHHHH", "SSSSSHHHHH", "SSSSSHHHHH", "SSSSSSSSSS", "SSSSSSSSSS", "SSSSSSSSSS", "SSSSSSSSSS" }, false);
        CheckTable(new string[] { "A 2", "A 3", "A 4", "A 5", "A 6", "A 7", "A 8", "A 9" },
            new string[] { "HHHDDHHHHH", "HHHDDHHHHH", "HHDDDHHHHH", "HHDDDHHHHH", "HDDDDHHHHH", "SDDDDSSHHH", "SSSSSSSSSS", "SSSSSSSSSS" }, false);
        CheckTable(new string[] { "2 2", "3 3", "4 4", "5 5", "6 6", "7 7", "8 8", "9 9", "10 10", "A A" },
            new string[] { "PPPPPPHHHH", "PPPPPPHHHH", "HHHPPHHHHH", "DDDDDDDDHH", "PPPPPHHHHH", "PPPPPPHHHH", "PPPPPPPPPP", "PPPPPSPPSS", "SSSSSSSSSS", "PPPPPPPPPP" }, true);

        Check(BlackjackStrategy.Recommend(new string[] { "A", "7" }, "6", false, true, true, false).Action == BlackjackStrategy.Move.Stand, "soft 18 fallback when double unavailable");
        Check(BlackjackStrategy.Recommend(new string[] { "2", "2" }, "2", true, true, false, false).Action == BlackjackStrategy.Move.Hit, "no DAS pair vs 2");
        Check(BlackjackStrategy.Recommend(new string[] { "3", "3" }, "3", true, true, false, false).Action == BlackjackStrategy.Move.Hit, "no DAS pair vs 3");
        Check(BlackjackStrategy.Recommend(new string[] { "3", "3" }, "4", true, true, false, false).Action == BlackjackStrategy.Move.Split, "no DAS pair vs 4");
        Check(BlackjackStrategy.Recommend(new string[] { "4", "4" }, "5", true, true, false, false).Action == BlackjackStrategy.Move.Hit, "no DAS does not split 4s");
        Check(BlackjackStrategy.Recommend(new string[] { "6", "6" }, "2", true, true, false, false).Action == BlackjackStrategy.Move.Hit &&
            BlackjackStrategy.Recommend(new string[] { "6", "6" }, "3", true, true, false, false).Action == BlackjackStrategy.Move.Split, "no DAS 6s threshold");
        Check(BlackjackStrategy.Recommend(new string[] { "A", "7" }, "6", true, true, false, true).Action == BlackjackStrategy.Move.Stand, "no double after split without DAS");
        BlackjackStrategy.Result ace = BlackjackStrategy.Recommend(new string[] { "A", "A", "9", "K" }, "2", true, true, true, false);
        Check(ace.Total == 21 && !ace.Soft && !ace.Natural, "multiple aces");
        BlackjackStrategy.Result natural = BlackjackStrategy.Recommend(new string[] { "A", "K" }, "5", true, true, true, false);
        Check(natural.Natural && natural.Action == BlackjackStrategy.Move.None, "natural blackjack does not prompt a move");
        BlackjackStrategy.Result split21 = BlackjackStrategy.Recommend(new string[] { "A", "K" }, "5", true, true, true, true);
        Check(!split21.Natural && split21.Action == BlackjackStrategy.Move.Stand, "split 21 is not natural");
        Check(BlackjackStrategy.Recommend(new string[] { "K", "Q", "2" }, "4", true, true, true, false).Bust, "bust");
        HashSet<BlackjackStrategy.Move> uncertain = BlackjackStrategy.Possible(new string[] { "A", "7" }, "6", null, null, null, false);
        Check(uncertain.Count == 2 && uncertain.Contains(BlackjackStrategy.Move.Stand) && uncertain.Contains(BlackjackStrategy.Move.Double), "unknown actions must be explicit");
        uncertain = BlackjackStrategy.Possible(new string[] { "A", "7" }, "6", true, false, null, true);
        Check(uncertain.Count == 2 && uncertain.Contains(BlackjackStrategy.Move.Stand) && uncertain.Contains(BlackjackStrategy.Move.Double), "unknown DAS after split cannot silently recommend double");
        try { BlackjackStrategy.Recommend(new string[] { "A", "1" }, "5", true, true, true, false); throw new Exception("Invalid rank accepted"); }
        catch (ArgumentException) { count++; }

        bool authorized = true;
        using (BlackjackForm form = new BlackjackForm(delegate { return authorized; }))
        {
            form.Show(); Application.DoEvents();
            ComboBox dealer = (ComboBox)form.Controls.Find("blackjackDealer", false)[0];
            TextBox cards = (TextBox)form.Controls.Find("blackjackCards", false)[0];
            Label advice = (Label)form.Controls.Find("blackjackAdvice", false)[0];
            ComboBox doubles = (ComboBox)form.Controls.Find("blackjackDouble", false)[0];
            ComboBox das = (ComboBox)form.Controls.Find("blackjackDas", false)[0];
            CheckBox splitHand = (CheckBox)form.Controls.Find("blackjackSplitHand", false)[0];
            dealer.SelectedItem = "Q"; cards.Text = "8 10"; Application.DoEvents();
            Check(advice.Text == "ХВАТИТ", "window updates recommendation");
            cards.Text = "A K"; Application.DoEvents();
            Check(advice.Text.Contains("БЛЭКДЖЕК") && !advice.Text.Contains("ХВАТИТ"), "natural blackjack is not a stand prompt");
            cards.Text = "K Q 2"; Application.DoEvents();
            Check(advice.Text == "ПЕРЕБОР", "a bust is presented clearly");
            dealer.SelectedItem = "6"; cards.Text = "A 7"; splitHand.Checked = true;
            doubles.SelectedIndex = 1; das.SelectedIndex = 2; Application.DoEvents();
            Check(advice.Text.Contains("Уточните"), "contradictory DAS settings require clarification");
            authorized = false;
            cards.Text = "8 9"; Application.DoEvents();
            Check(advice.Text == "Доступ завершён", "revoked authorization stops calculation");
            form.RevokeAuthorization("test"); Application.DoEvents();
            Check(form.IsDisposed, "revocation closes window");
        }
        Console.WriteLine("BlackJack Helper tests passed: " + count);
        return 0;
    }
}
