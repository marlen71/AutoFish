using System;
using System.Collections.Generic;
using System.Windows.Forms;
using RMacro;

internal static class BlackjackRunner
{
    private static int count;
    private static void Check(bool value, string message)
    { count++; if (!value) throw new Exception("Assertion failed: " + message); }

    [STAThread]
    public static int Main()
    {
        Check(BlackjackStrategy.Recommend(new string[] { "8", "10" }, "Q", true, false, true, false).Action == BlackjackStrategy.Move.Stand, "18 vs 10");
        Check(BlackjackStrategy.Recommend(new string[] { "A", "7" }, "6", true, true, true, false).Action == BlackjackStrategy.Move.Double, "soft 18 double");
        Check(BlackjackStrategy.Recommend(new string[] { "A", "7" }, "6", false, true, true, false).Action == BlackjackStrategy.Move.Stand, "soft 18 fallback");
        Check(BlackjackStrategy.Recommend(new string[] { "8", "8" }, "A", true, true, true, false).Action == BlackjackStrategy.Move.Split, "split 8s");
        Check(BlackjackStrategy.Recommend(new string[] { "2", "2" }, "2", true, true, false, false).Action == BlackjackStrategy.Move.Hit, "no DAS pair");
        BlackjackStrategy.Result ace = BlackjackStrategy.Recommend(new string[] { "A", "A", "9", "K" }, "2", true, true, true, false);
        Check(ace.Total == 21 && !ace.Soft && !ace.Natural, "multiple aces");
        Check(BlackjackStrategy.Recommend(new string[] { "A", "K" }, "5", true, true, true, false).Natural, "natural");
        Check(!BlackjackStrategy.Recommend(new string[] { "A", "K" }, "5", true, true, true, true).Natural, "split not natural");
        Check(BlackjackStrategy.Recommend(new string[] { "K", "Q", "2" }, "4", true, true, true, false).Bust, "bust");
        HashSet<BlackjackStrategy.Move> uncertain = BlackjackStrategy.Possible(new string[] { "A", "7" }, "6", null, null, null, false);
        Check(uncertain.Count == 2 && uncertain.Contains(BlackjackStrategy.Move.Stand) && uncertain.Contains(BlackjackStrategy.Move.Double), "unknown actions must be explicit");
        try { BlackjackStrategy.Recommend(new string[] { "A", "1" }, "5", true, true, true, false); throw new Exception("Invalid rank accepted"); }
        catch (ArgumentException) { count++; }

        bool authorized = true;
        using (BlackjackForm form = new BlackjackForm(delegate { return authorized; }))
        {
            form.Show(); Application.DoEvents();
            ComboBox dealer = (ComboBox)form.Controls.Find("blackjackDealer", false)[0];
            TextBox cards = (TextBox)form.Controls.Find("blackjackCards", false)[0];
            Label advice = (Label)form.Controls.Find("blackjackAdvice", false)[0];
            dealer.SelectedItem = "Q"; cards.Text = "8 10"; Application.DoEvents();
            Check(advice.Text == "ХВАТИТ", "window updates recommendation");
            authorized = false;
            cards.Text = "8 9"; Application.DoEvents();
            Check(advice.Text == "Доступ завершён", "revoked authorization stops calculation");
            form.RevokeAuthorization("test"); Application.DoEvents();
            Check(form.IsDisposed, "revocation closes window");
        }
        Console.WriteLine("Blackjack tests passed: " + count);
        return 0;
    }
}
