using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using RMacro;

internal static class BlackjackVisionRunner
{
    private sealed class FixtureCapture : IBlackjackCaptureSource, IDisposable
    {
        private readonly object gate = new object();
        private Bitmap frame;
        internal volatile bool Enabled;
        internal volatile int DelayMs;
        internal int Calls;
        internal FixtureCapture(string path) { frame = new Bitmap(path); }
        internal void Set(Bitmap next)
        { lock (gate) { Bitmap previous = frame; frame = new Bitmap(next); previous.Dispose(); } }
        public bool Ready(Rectangle helper, out string reason)
        { reason = Enabled ? "fixture ready" : "fixture focus lost"; return Enabled; }
        public bool TryCapture(Rectangle helper, out Bitmap value, out string reason)
        {
            Interlocked.Increment(ref Calls); int delay = DelayMs;
            if (delay > 0) Thread.Sleep(delay);
            reason = Enabled ? "fixture ready" : "fixture focus lost"; value = null;
            if (!Enabled) return false;
            lock (gate) value = new Bitmap(frame);
            return true;
        }
        public void Dispose() { lock (gate) frame.Dispose(); }
    }
    private static int count;
    private static void Check(bool value, string message)
    { count++; if (!value) throw new Exception("Assertion failed: " + message); }
    private static BlackjackObservation Observe(string fixture, BlackjackRankLibrary library)
    { using (Bitmap frame = new Bitmap(fixture)) return BlackjackVision.Read(frame, library); }
    private static BlackjackObservation ValidObservation()
    {
        return new BlackjackObservation { IsPlayerTurn = true, Recognized = true, LibraryComplete = true,
            Dealer = "Q", Player = new string[] { "8", "10" }, CanDouble = true, CanSplit = false };
    }
    private static void Paint(Bitmap image, int x, int y, int width, int height, Color color)
    { using (Graphics graphics = Graphics.FromImage(image)) using (Brush brush = new SolidBrush(color)) graphics.FillRectangle(brush, x, y, width, height); }
    private static void GateTests()
    {
        BlackjackLiveAdvisor advisor = new BlackjackLiveAdvisor(); string advice;
        BlackjackObservation good = ValidObservation();
        BlackjackVisionConfirmation confirmation = new BlackjackVisionConfirmation();
        Check(!confirmation.Accept(null), "confirmation is not valid without a frame");
        Check(confirmation.Accept(good) && confirmation.Accept(good), "confirmation belongs to an unchanged hand");
        BlackjackObservation changed = ValidObservation(); changed.Dealer = "6";
        Check(!confirmation.Accept(changed), "a changed hand invalidates the no-split confirmation");
        confirmation.Reset(); Check(confirmation.Accept(changed), "a new hand requires a new confirmation");
        BlackjackObservation obscured = ValidObservation(); obscured.CanDouble = null;
        Check(!confirmation.Accept(obscured), "unknown buttons invalidate the no-split confirmation");
        confirmation.Reset(); Check(confirmation.Accept(good), "confirmation can be re-armed after uncertainty");
        Check(!advisor.TryRecommend(good, false, out advice) && advice == null, "no advice without no-split attestation");
        Check(!advisor.TryRecommend(good, true, out advice), "one frame does not produce advice");
        Check(advisor.TryRecommend(good, true, out advice) && advice == "ХВАТИТ", "two stable complete frames produce conditional advice");
        Check(!advisor.TryRecommend(null, true, out advice) && advice == null, "lost frame clears advice");
        Check(!advisor.TryRecommend(good, true, out advice), "a lost frame invalidates previous stability");
        BlackjackObservation incomplete = ValidObservation(); incomplete.LibraryComplete = false;
        Check(!advisor.TryRecommend(incomplete, true, out advice) && advice == null, "incomplete training blocks auto advice");
        BlackjackObservation unknown = ValidObservation(); unknown.Recognized = false; unknown.Player[0] = null;
        Check(!advisor.TryRecommend(unknown, true, out advice), "unknown rank blocks auto advice");
        BlackjackObservation unknownDouble = ValidObservation(); unknownDouble.CanDouble = null;
        Check(!advisor.TryRecommend(unknownDouble, true, out advice), "unknown double availability blocks even otherwise obvious advice");
        BlackjackObservation unknownSplit = ValidObservation(); unknownSplit.CanSplit = null;
        Check(!advisor.TryRecommend(unknownSplit, true, out advice), "unknown split availability blocks advice");
        BlackjackObservation split = ValidObservation(); split.CanSplit = true;
        Check(!advisor.TryRecommend(split, true, out advice), "possible split blocks advice");
        Check(!advisor.TryRecommend(good, true, out advice), "split invalidates stability");
        good.Player = new string[] { "A", "K" };
        Check(!advisor.TryRecommend(good, true, out advice), "new hand needs a second frame");
        Check(advisor.TryRecommend(good, true, out advice) && advice.Contains("BLACKJACK"), "natural is not a stand action");
        good.Player = new string[] { "A", "1" };
        Check(!advisor.TryRecommend(good, true, out advice) && !advisor.TryRecommend(good, true, out advice), "invalid ranks fail closed");
        good.Player = new string[] { "8", "10", "2" };
        Check(!advisor.TryRecommend(good, true, out advice), "three-card observations are not live advice");
    }
    private static void ImageTests(string fixtureDir, string assetsDir, string temp)
    {
        BlackjackRankLibrary library = new BlackjackRankLibrary(temp);
        Check(library.KnownCount == 3 && !library.IsComplete && library.Missing().Contains("A"), "only three provided ranks are initially known");
        foreach (int number in new int[] { 4, 5, 7 })
            Check(!Observe(Path.Combine(fixtureDir, "frame_" + number + ".png"), library).IsPlayerTurn, "non-turn fixture " + number + " has no action");
        string path = Path.Combine(fixtureDir, "frame_6.png");
        BlackjackObservation first = Observe(path, library);
        Check(first.IsPlayerTurn && first.Recognized, "provided turn is recognized");
        Check(first.Dealer == "Q" && first.Player[0] == "8" && first.Player[1] == "10", "provided ranks match the redacted frame");
        Check(first.CanDouble == true && first.CanSplit == false, "the two supplied button states are recognized");
        Check(first.Glyphs != null && first.Glyphs.Length == 3 && !first.LibraryComplete, "training receives only three rank crops");
        string advice; BlackjackLiveAdvisor gate = new BlackjackLiveAdvisor();
        Check(!gate.TryRecommend(first, true, out advice) && !gate.TryRecommend(first, true, out advice), "three templates alone do not authorize live advice");
        using (Bitmap unknown = new Bitmap(path))
        {
            Paint(unknown, 752, 703, 25, 21, Color.White);
            BlackjackObservation result = BlackjackVision.Read(unknown, library);
            Check(result.IsPlayerTurn && !result.Recognized && result.Player[0] == null, "blank rank stays unknown");
            Check(!gate.TryRecommend(result, true, out advice), "blank rank has no advice");
        }
        using (Bitmap missing = new Bitmap(path))
        {
            Paint(missing, 749, 699, 33, 53, Color.Black);
            BlackjackObservation result = BlackjackVision.Read(missing, library);
            Check(result.IsPlayerTurn && !result.Recognized && result.Glyphs == null, "missing player card fails closed");
        }
        using (Bitmap extra = new Bitmap(path))
        using (Bitmap original = new Bitmap(path))
        {
            for (int y = 0; y < 53; y++) for (int x = 0; x < 33; x++) extra.SetPixel(710 + x, 699 + y, original.GetPixel(749 + x, 699 + y));
            BlackjackObservation result = BlackjackVision.Read(extra, library);
            Check(result.IsPlayerTurn && !result.Recognized && result.Glyphs == null, "three visible cards are unsupported");
        }
        using (Bitmap covered = new Bitmap(path))
        {
            Paint(covered, 640, 816, 140, 31, Color.Black);
            Check(!BlackjackVision.Read(covered, library).CanDouble.HasValue, "covered double is unknown, not disabled");
        }
        using (Bitmap covered = new Bitmap(path))
        {
            Paint(covered, 789, 816, 140, 31, Color.Black);
            Check(!BlackjackVision.Read(covered, library).CanSplit.HasValue, "covered split is unknown, not disabled");
        }
        using (Bitmap possibleSplit = new Bitmap(path))
        {
            Paint(possibleSplit, 794, 819, 130, 9, Color.Red);
            Check(BlackjackVision.Read(possibleSplit, library).CanSplit == true, "red split region blocks automatic advice");
        }
        using (Bitmap covered = new Bitmap(path))
        {
            Paint(covered, 789, 776, 140, 31, Color.Black);
            Check(!BlackjackVision.Read(covered, library).IsPlayerTurn, "covered stand control blocks a turn");
        }
        using (Bitmap square = new Bitmap(1300, 1300))
        {
            bool rejected = false;
            try { BlackjackVision.Read(square, library); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "unsupported aspect ratio rejected");
        }
        using (Bitmap builtin = new Bitmap(Path.Combine(assetsDir, "rank_Q.png")))
        {
            bool rejected = false;
            try { library.Add("7", BlackjackVision.Gray(builtin, new Rectangle(0, 0, builtin.Width, builtin.Height))); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "same sample cannot be taught as a different rank");
        }
        Random random = new Random(12345);
        foreach (string rank in BlackjackRankLibrary.Ranks)
        {
            if (rank == "8" || rank == "10" || rank == "Q") continue;
            byte[] fake = new byte[BlackjackRankLibrary.SampleSize]; random.NextBytes(fake); library.Add(rank, fake);
        }
        Check(library.IsComplete, "explicitly supplied test patterns fill the library");
        library.Save();
        string saved = Path.Combine(temp, "BlackjackHelper", "vision-ranks-v1.txt");
        Check(File.Exists(saved) && new FileInfo(saved).Length < 100000, "only small rank samples are saved");
        BlackjackRankLibrary restored = new BlackjackRankLibrary(temp);
        Check(restored.IsComplete && restored.KnownCount == 13, "samples survive a reload");
        BlackjackObservation completed = Observe(path, restored); gate.Reset();
        Check(completed.Recognized && completed.LibraryComplete && !gate.TryRecommend(completed, true, out advice), "complete test library still requires stability");
        Check(gate.TryRecommend(completed, true, out advice) && advice == "ХВАТИТ", "end-to-end fixture with synthetic training");
        File.WriteAllText(saved, "broken file");
        BlackjackRankLibrary corrupt = new BlackjackRankLibrary(temp);
        Check(!corrupt.CanSave && !corrupt.IsComplete && !String.IsNullOrEmpty(corrupt.Warning), "corrupted user samples are not trusted or overwritten");
        bool saveBlocked = false; try { corrupt.Save(); } catch (InvalidOperationException) { saveBlocked = true; }
        Check(saveBlocked && File.ReadAllText(saved) == "broken file", "corrupt user file is preserved");
    }
    private static void PumpUntil(Func<bool> predicate, int timeoutMs, string message)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!predicate() && clock.ElapsedMilliseconds < timeoutMs) { Application.DoEvents(); Thread.Sleep(20); }
        Check(predicate(), message);
    }
    private static void LiveFormTests(string fixtureDir, string temp)
    {
        string settings = Path.Combine(temp, "live-ui");
        BlackjackRankLibrary trained = new BlackjackRankLibrary(settings);
        Random random = new Random(4321);
        foreach (string rank in BlackjackRankLibrary.Ranks)
        {
            if (rank == "8" || rank == "10" || rank == "Q") continue;
            byte[] fake = new byte[BlackjackRankLibrary.SampleSize]; random.NextBytes(fake); trained.Add(rank, fake);
        }
        trained.Save();
        string path = Path.Combine(fixtureDir, "frame_6.png"); bool access = true;
        using (FixtureCapture capture = new FixtureCapture(path))
        using (BlackjackVisionForm form = new BlackjackVisionForm(settings, delegate { return access; }, capture))
        {
            form.Show(); Application.DoEvents();
            CheckBox watch = (CheckBox)form.Controls.Find("visionWatching", false)[0];
            CheckBox notSplit = (CheckBox)form.Controls.Find("visionNoSplit", false)[0];
            Label answer = (Label)form.Controls.Find("visionAdvice", false)[0];
            Label cards = (Label)form.Controls.Find("visionCards", false)[0];
            capture.Enabled = true; watch.Checked = true; notSplit.Checked = true;
            PumpUntil(delegate { return answer.Text.Contains("ОРИЕНТИР: ХВАТИТ"); }, 12000, "two fixture frames appear in the live UI");
            using (Bitmap unknown = new Bitmap(path))
            {
                Paint(unknown, 752, 703, 25, 21, Color.White); capture.Set(unknown);
            }
            PumpUntil(delegate { return cards.Text.Contains("?") && !answer.Text.Contains("ОРИЕНТИР") && !notSplit.Checked; }, 8000,
                "unknown live rank clears the advice and confirmation");
            using (Bitmap original = new Bitmap(path)) capture.Set(original);
            PumpUntil(delegate { return cards.Text.Contains("8 10"); }, 8000, "the original hand is visible again");
            Check(!answer.Text.Contains("ОРИЕНТИР"), "recognition alone does not restore the previous confirmation");
            notSplit.Checked = true;
            PumpUntil(delegate { return answer.Text.Contains("ОРИЕНТИР: ХВАТИТ"); }, 12000, "re-confirmed new frames must again agree");
            capture.Enabled = false;
            PumpUntil(delegate { return !notSplit.Checked && !answer.Text.Contains("ОРИЕНТИР") && cards.Text.Contains("—"); }, 5000, "focus loss clears the hand and split confirmation");
            capture.Enabled = true; capture.DelayMs = 1800; notSplit.Checked = true;
            int prior = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            PumpUntil(delegate { return Interlocked.CompareExchange(ref capture.Calls, 0, 0) > prior; }, 4000, "delayed fixture capture began");
            PumpUntil(delegate { return !notSplit.Checked; }, 6000, "stale capture requires a fresh confirmation");
            Check(!answer.Text.Contains("ОРИЕНТИР"), "a stale frame never restores advice");
            watch.Checked = false; capture.DelayMs = 0; Application.DoEvents();
            Thread.Sleep(300); Application.DoEvents();
            prior = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            Thread.Sleep(450); Application.DoEvents();
            Check(Interlocked.CompareExchange(ref capture.Calls, 0, 0) == prior, "stopping prevents new captures");
            capture.DelayMs = 500; watch.Checked = true;
            prior = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            PumpUntil(delegate { return Interlocked.CompareExchange(ref capture.Calls, 0, 0) > prior; }, 4000, "capture is in flight before revocation");
            access = false; form.RevokeAuthorization("test");
            PumpUntil(delegate { return form.IsDisposed; }, 4000, "revocation closes a live screen advisor");
            PumpUntil(delegate { return form.Finish(); }, 6000, "revocation drains an in-flight read-only capture");
        }
    }
    private static void FormTests(string fixtureDir, string temp)
    {
        string settings = Path.Combine(temp, "gui");
        BlackjackRankLibrary library = new BlackjackRankLibrary(settings);
        BlackjackObservation sample = Observe(Path.Combine(fixtureDir, "frame_6.png"), library);
        using (BlackjackTrainingForm form = new BlackjackTrainingForm(library, sample.Glyphs, DateTime.Now, delegate { return true; }))
        {
            form.Show(); Application.DoEvents();
            ((ComboBox)form.Controls.Find("trainingRank0", false)[0]).SelectedItem = "Q";
            ((CheckBox)form.Controls.Find("trainingConfirmed", false)[0]).Checked = true;
            ((Button)form.Controls.Find("trainingSave", false)[0]).PerformClick(); Application.DoEvents();
            Check(form.TrainedLibrary != null && File.Exists(Path.Combine(settings, "BlackjackHelper", "vision-ranks-v1.txt")), "explicit training saves labelled crops");
        }
        bool access = true;
        using (BlackjackVisionForm form = new BlackjackVisionForm(Path.Combine(temp, "vision-ui"), delegate { return access; }))
        {
            form.Show(); Application.DoEvents();
            Check(!((CheckBox)form.Controls.Find("visionWatching", false)[0]).Checked, "capture is opt-in");
            Check(form.Controls.Find("visionManual", false).Length == 1, "manual fallback is visible");
            Check(!((CheckBox)form.Controls.Find("visionNoSplit", false)[0]).Checked, "no split is not assumed");
            access = false; form.RevokeAuthorization("test"); Application.DoEvents();
            Check(form.IsDisposed && form.Finish(), "revocation closes the screen advisor and drains work");
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Repository root required.");
        string temp = Path.Combine(Path.GetTempPath(), "blackjack-vision-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string fixtures = Path.Combine(args[0], "rmacro", "tests", "fixtures", "blackjack");
            string assets = Path.Combine(args[0], "rmacro", "blackjack", "assets");
            GateTests(); ImageTests(fixtures, assets, temp); FormTests(fixtures, temp); LiveFormTests(fixtures, temp);
            Console.WriteLine("BlackJack vision tests passed: " + count + "; one real redacted turn, other ranks synthetic; no GTA5 tested.");
            return 0;
        }
        finally { Directory.Delete(temp, true); }
    }
}
