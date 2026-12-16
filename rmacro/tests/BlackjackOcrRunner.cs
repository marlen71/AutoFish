using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using RMacro;

internal static class BlackjackOcrRunner
{
    private static int count;
    private static void Check(bool value, string message)
    { count++; if (!value) throw new Exception("Assertion failed: " + message); }
    private static BlackjackOcrObservation Good(int total, bool? soft, string dealer, bool? canDouble, bool? canSplit)
    {
        return new BlackjackOcrObservation { Dealer = dealer, Hand = new BlackjackOcrHand { Total = total, Soft = soft },
            Hit = true, Stand = true, Double = canDouble, Split = canSplit, Note = "fixture" };
    }
    private static bool Advice(BlackjackOcrObservation item, out BlackjackStrategy.Move move)
    {
        BlackjackOcrAdvisor gate = new BlackjackOcrAdvisor();
        Check(!gate.TryRecommend(item, true, out move), "first OCR observation cannot give advice");
        return gate.TryRecommend(item, true, out move);
    }
    private static void ParserTests()
    {
        string dealer;
        Check(BlackjackOcrParser.Dealer("Рука дилера: 10", out dealer) == BlackjackOcrParser.ParseState.Found && dealer == "10", "dealer ten");
        Check(BlackjackOcrParser.Dealer("Рука дилера: 11", out dealer) == BlackjackOcrParser.ParseState.Found && dealer == "A", "dealer ace total");
        Check(BlackjackOcrParser.Dealer("Дилер: А", out dealer) == BlackjackOcrParser.ParseState.Found && dealer == "A", "Cyrillic ace");
        Check(BlackjackOcrParser.Dealer("Дилер: Q", out dealer) == BlackjackOcrParser.ParseState.Found && dealer == "10", "face card");
        Check(BlackjackOcrParser.Dealer("Дилер: 10\nДилер: 8", out dealer) == BlackjackOcrParser.ParseState.Ambiguous && dealer == null, "conflicting dealer values");
        Check(BlackjackOcrParser.Dealer("Рука дилера: 18", out dealer) == BlackjackOcrParser.ParseState.Ambiguous && dealer == null, "out-of-range dealer value does not fall back");
        Check(BlackjackOcrParser.Dealer("Дилер: 10/20", out dealer) == BlackjackOcrParser.ParseState.Ambiguous && dealer == null, "multi-value dealer is not an upcard");
        Check(BlackjackOcrParser.Dealer("no label", out dealer) == BlackjackOcrParser.ParseState.Missing, "missing dealer is distinct from conflicting dealer");
        bool multiple;
        BlackjackOcrHand hand = BlackjackOcrParser.Hand("Ваша рука: 9 / 19\nСтавка: 500", out multiple);
        Check(hand != null && !multiple && hand.Total == 19 && hand.Soft == true, "dual score identifies soft hand");
        hand = BlackjackOcrParser.Hand("Ваша рука: 19 Ставка: 500", out multiple);
        Check(hand != null && hand.Total == 19 && !hand.Soft.HasValue, "a single score does not prove hard or soft");
        hand = BlackjackOcrParser.Hand("Рука: 18 (жёсткая)", out multiple);
        Check(hand != null && hand.Total == 18 && hand.Soft == false, "explicit hard hand");
        hand = BlackjackOcrParser.Hand("Рука: 10", out multiple);
        Check(hand != null && hand.Soft == false, "total below twelve cannot be soft");
        Check(BlackjackOcrParser.Hand("Рука: 11/13", out multiple) == null, "inconsistent soft scores rejected");
        Check(BlackjackOcrParser.Hand("Рука: 8/", out multiple) == null, "incomplete score rejected");
        Check(BlackjackOcrParser.Hand("Рука: 18 19", out multiple) == null, "multiple numbers on hand line rejected");
        Check(BlackjackOcrParser.Hand("левая рука: 18", out multiple) == null && multiple, "one visible split hand is not trusted");
        Check(BlackjackOcrParser.Hand("левая рука: 18\nправая рука: 18", out multiple) == null && multiple, "multiple hands rejected even when equal");
        Check(BlackjackOcrParser.HasResult("Выигрыш") && !BlackjackOcrParser.HasResult("Blackjack Helper"), "result detection does not confuse a title with a result");
        Check(BlackjackOcrParser.Dealer("Рука дилера:\n6", out dealer) != BlackjackOcrParser.ParseState.Found, "a number on another line is not the dealer value");
        Check(BlackjackOcrParser.Hand("Ваша рука:\n5", out multiple) == null, "a number on another line is not the player total");
        Check(BlackjackOcrParser.Hand("Ваша рука: 25", out multiple) == null && BlackjackOcrParser.HasHandLabel("Ваша рука: 25"), "bust stays invalid rather than retrying as five");
        Check(BlackjackOcrParser.TruncatedHandPrefix("аша рука: 1") == "1" &&
            BlackjackOcrParser.TruncatedHandPrefix("рука: 25") == null &&
            BlackjackOcrParser.TruncatedHandPrefix("рука: 1/") == null, "only a single incomplete digit can be retried");
        Check(BlackjackOcrParser.Hand("Ваша рука: 13\nРука: ?", out multiple) == null && multiple,
            "an additional unreadable hand label blocks advice");
        Check(BlackjackOcrParser.HasResult("Дилер открывает карты") && BlackjackOcrParser.HasResult("Ставки открыты") &&
            BlackjackOcrParser.HasResult("Сделать ставку") && BlackjackOcrParser.HasResult("Подсчёт"), "known non-turn phases block advice");
        Check(!BlackjackOcrParser.HasResult("Ваша рука: 13\nСтавка: 5\nВаш ход"), "ordinary stake text does not suppress a player turn");
    }
    private static void AdvisorTests()
    {
        BlackjackStrategy.Move move;
        BlackjackOcrObservation item = Good(18, true, "6", false, false);
        Check(Advice(item, out move) && move == BlackjackStrategy.Move.Stand, "soft 18 vs 6 without double stands");
        item.Double = true;
        Check(Advice(item, out move) && move == BlackjackStrategy.Move.Double, "soft 18 vs 6 with double doubles");
        item = Good(18, true, "10", false, false);
        Check(Advice(item, out move) && move == BlackjackStrategy.Move.Hit, "soft 18 vs 10 hits");
        item = Good(18, null, "10", false, false);
        BlackjackOcrAdvisor uncertain = new BlackjackOcrAdvisor();
        Check(!uncertain.TryRecommend(item, true, out move) && !uncertain.TryRecommend(item, true, out move) && uncertain.AmbiguousSoft,
            "unknown hard or soft with conflicting actions is never guessed");
        item = Good(19, null, "10", false, false);
        Check(Advice(item, out move) && move == BlackjackStrategy.Move.Stand, "unknown softness is allowed only when both actions agree");
        item = Good(12, null, "4", false, false);
        Check(!Advice(item, out move), "unknown soft 12 vs hard 12 is ambiguous");
        item = Good(11, false, "A", true, false);
        Check(Advice(item, out move) && move == BlackjackStrategy.Move.Hit, "existing S17 strategy is used for 11 vs ace");
        item = Good(21, true, "10", false, false);
        Check(!Advice(item, out move) && move == BlackjackStrategy.Move.None, "21 is not silently treated as a non-natural stand");
        item = Good(19, false, "10", false, true);
        Check(!Advice(item, out move), "available split blocks advice");
        item.Split = null;
        Check(!Advice(item, out move), "unknown split blocks advice");
        item.Split = false; item.Double = null;
        Check(!Advice(item, out move), "unknown double blocks advice");
        item.Double = false; item.MultipleHands = true;
        Check(!Advice(item, out move), "multiple hands block advice");
        item.MultipleHands = false; item.Stand = null;
        Check(!Advice(item, out move), "unknown stand blocks advice");
        item.Stand = true;
        BlackjackOcrAdvisor gate = new BlackjackOcrAdvisor();
        Check(!gate.TryRecommend(item, false, out move) && !gate.TryRecommend(item, true, out move) && gate.TryRecommend(item, true, out move),
            "no-split confirmation and two new matching frames required");
        item.Hand.Total = 18;
        Check(!gate.TryRecommend(item, true, out move), "changed score invalidates stability");
        item.Hand.Total = 19;
        Check(!gate.TryRecommend(item, true, out move), "old score cannot reuse an earlier frame");
        Check(!gate.TryRecommend(null, true, out move) && !gate.TryRecommend(item, true, out move), "missing frame clears stability");
        BlackjackOcrConfirmation confirm = new BlackjackOcrConfirmation();
        Check(confirm.Accept(item) && confirm.Accept(item), "confirmation binds to a complete observation");
        item.Double = true;
        Check(!confirm.Accept(item), "button change invalidates confirmation");
        confirm.Reset(); Check(confirm.Accept(item), "explicit re-confirmation binds to new observation");
        item.Split = null;
        Check(!confirm.Accept(item), "uncertainty clears confirmation");
    }
    private static void Paint(Graphics g, Rectangle area, Color color)
    { using (Brush brush = new SolidBrush(color)) g.FillRectangle(brush, area); }
    private static Rectangle WordBox(string name)
    {
        // Word boxes were measured on the anonymized 1920×1080 screenshots.
        if (name == "hit") return new Rectangle(824, 961, 37, 18);
        if (name == "stand") return new Rectangle(1021, 961, 61, 15);
        if (name == "double") return new Rectangle(832, 1009, 73, 18);
        return new Rectangle(994, 1009, 70, 15);
    }
    private static Bitmap Frame(bool splitOn)
    {
        Bitmap bitmap = new Bitmap(1920, 1080, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            foreach (Rectangle rect in new Rectangle[] { BlackjackOcrLayout.Hit, BlackjackOcrLayout.Stand, BlackjackOcrLayout.Double, BlackjackOcrLayout.Split })
                Paint(g, rect, Color.FromArgb(150, 0, 0));
            foreach (string name in new string[] { "hit", "stand", "double", "split" })
            {
                Rectangle r = WordBox(name);
                Color ink = name == "split" && !splitOn ? Color.FromArgb(145, 145, 145) : Color.White;
                for (int i = 3; i < r.Width - 2; i += 5) Paint(g, new Rectangle(r.X + i, r.Y + 2, 2, r.Height - 4), ink);
            }
        }
        return bitmap;
    }
    private sealed class FakeTextReader : IBlackjackOcrTextReader
    {
        internal volatile string Dealer = "Рука дилера: 10", Hand = "Ваша рука: 19";
        internal volatile string BrightDealer = "", BrightHand = "", FocusedHand = "";
        internal volatile bool MissingSplit, Unavailable;
        public BlackjackOcrDocument Recognize(Bitmap bitmap, Rectangle area, int scale, BlackjackOcrPreprocess preprocess)
        {
            if (Unavailable) throw new BlackjackOcrUnavailableException("fixture OCR language missing");
            BlackjackOcrDocument doc = new BlackjackOcrDocument();
            if (area == BlackjackOcrLayout.DealerText)
                doc.Text = preprocess == BlackjackOcrPreprocess.BrightText ? BrightDealer : Dealer;
            else if (area == BlackjackOcrLayout.HandFocus) doc.Text = FocusedHand;
            else if (area == BlackjackOcrLayout.HandText || preprocess == BlackjackOcrPreprocess.Contrast)
            {
                doc.Text = preprocess == BlackjackOcrPreprocess.BrightText ? BrightHand : Hand;
                foreach (string name in new string[] { "hit", "stand", "double", "split" })
                {
                    if (name == "split" && MissingSplit) continue;
                    string text = name == "hit" ? "Ещё" : name == "stand" ? "Хватит" : name == "double" ? "Удвоить" : "Разбить";
                    Rectangle word = WordBox(name);
                    if (area.Contains(word)) doc.Words.Add(new BlackjackOcrWord { Text = text, Bounds = word });
                }
            }
            return doc;
        }
    }
    private sealed class FakeCapture : IBlackjackCaptureSource, IBlackjackCaptureLocation, IDisposable
    {
        private readonly object sync = new object();
        private Bitmap frame = Frame(false);
        internal volatile bool Enabled;
        internal volatile int DelayMs;
        internal int Calls;
        public bool Ready(Rectangle helper, out string reason)
        { reason = Enabled ? "fixture ready" : "fixture focus lost"; return Enabled; }
        public bool TryGameBounds(Rectangle helper, out Rectangle bounds)
        { bounds = new Rectangle(0, 0, 1920, 1080); return Enabled; }
        public bool TryCapture(Rectangle helper, out Bitmap result, out string reason)
        {
            Interlocked.Increment(ref Calls); int delay = DelayMs; if (delay > 0) Thread.Sleep(delay);
            reason = Enabled ? "fixture ready" : "fixture focus lost"; result = null;
            if (!Enabled) return false;
            lock (sync) result = new Bitmap(frame);
            return true;
        }
        internal void Set(Bitmap next) { lock (sync) { Bitmap old = frame; frame = new Bitmap(next); old.Dispose(); } }
        public void Dispose() { lock (sync) frame.Dispose(); }
    }
    private static void ImageAndReadTests()
    {
        Check(BlackjackCapture.IsGameProcess("GTA5") && BlackjackCapture.IsGameProcess("gta5_enhanced"), "both exact GTA process names are allowed");
        Check(!BlackjackCapture.IsGameProcess("GTA5_other") && !BlackjackCapture.IsGameProcess("RMRP") && !BlackjackCapture.IsGameProcess(null), "window titles and unrelated processes are not trusted");
        Rectangle game = new Rectangle(-1920, 10, 1920, 1080);
        Check(BlackjackOcrLayout.OnScreen(game, BlackjackOcrLayout.Hit) == new Rectangle(-1140, 958, 180, 44), "relative layout supports negative monitor coordinates");
        Check(BlackjackCapture.OverlapsImportantArea(new Rectangle(0, 0, 1920, 1080), new Rectangle(1100, 50, 100, 60)), "helper covering dealer OCR is blocked");
        Check(BlackjackCapture.OverlapsImportantArea(new Rectangle(0, 0, 1920, 1080), new Rectangle(1300, 850, 100, 60)), "helper covering hand OCR is blocked");
        Check(!BlackjackCapture.OverlapsImportantArea(new Rectangle(0, 0, 1920, 1080), new Rectangle(10, 600, 300, 400)), "helper beside OCR is permitted");
        foreach (Size overlay in new Size[] { new Size(296, 254), new Size(444, 381) })
        {
            Rectangle screen = new Rectangle(-1280, 0, 1280, 720), work = new Rectangle(-1280, 0, 1280, 680);
            Point location = BlackjackOcrForm.DefaultLocation(screen, work, overlay);
            Rectangle placed = new Rectangle(location, overlay);
            Check(work.Contains(placed) && !BlackjackCapture.OverlapsImportantArea(screen, placed),
                "default overlay position avoids OCR at 1280x720, including larger DPI and negative monitors");
        }
        FakeTextReader text = new FakeTextReader(); BlackjackOcrTableReader reader = new BlackjackOcrTableReader(text);
        using (Bitmap frame = Frame(false))
        {
            BlackjackOcrObservation o = reader.Read(frame);
            Check(o.Dealer == "10" && o.Hand != null && o.Hand.Total == 19 && !o.Hand.Soft.HasValue, "OCR data parsed without rank training");
            Check(o.Hit == true && o.Stand == true && o.Double == true && o.Split == false, "bright and dim labels are classified separately");
            BlackjackOcrWord word = new BlackjackOcrWord { Text = "Разбить", Bounds = WordBox("split") };
            using (Graphics g = Graphics.FromImage(frame)) Paint(g, word.Bounds, Color.White);
            Check(!BlackjackOcrButtons.Brightness(frame, word, BlackjackOcrLayout.Split).HasValue, "uniform white occlusion cannot be an active button");
        }
        using (Bitmap frame = Frame(false))
        {
            text.MissingSplit = true;
            BlackjackOcrObservation o = reader.Read(frame);
            Check(!o.Split.HasValue && o.Signature == null, "an unreadable dim split label is unknown, not disabled");
            text.MissingSplit = false;
        }
        using (Bitmap frame = Frame(true))
        {
            BlackjackOcrObservation o = reader.Read(frame);
            Check(o.Split == true && !Advice(o, out _move), "bright split blocks an automatic recommendation");
        }
        using (Bitmap bad = new Bitmap(1300, 1300))
        {
            bool rejected = false; try { reader.Read(bad); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "unsupported aspect ratio is rejected");
        }
    }
    private static void PhaseAndFallbackTests()
    {
        FakeTextReader text = new FakeTextReader();
        BlackjackOcrTableReader reader = new BlackjackOcrTableReader(text);
        using (Bitmap frame = Frame(false))
        {
            // The enhanced text pass is allowed only when the unmodified scan
            // contains no labelled value. Its output still requires the same
            // button, split, confirmation and stability checks.
            text.Dealer = "noise"; text.BrightDealer = "Рука дилера: 10";
            text.Hand = "noise"; text.BrightHand = "Ваша рука: 13"; text.FocusedHand = "Ваша рука: 13";
            BlackjackOcrObservation found = reader.Read(frame); BlackjackStrategy.Move move;
            Check(found.Dealer == "10" && found.Hand != null && found.Hand.Total == 13,
                "enhanced text can recover missing labelled totals");
            Check(Advice(found, out move) && move == BlackjackStrategy.Move.Hit,
                "three-card total 13 versus 10 conditionally hits when hard and soft agree");
            text.Dealer = "Рука дилера: 10"; text.Hand = "аша рука: 1";
            found = reader.Read(frame);
            Check(found.Hand != null && found.Hand.Total == 13, "a partial digit can be recovered only by two agreeing views");
            text.BrightHand = "Ваша рука: 12";
            Check(reader.Read(frame).Hand == null, "disagreement between recovery views blocks a hand");
            text.BrightHand = "Ваша рука: 20"; text.FocusedHand = "Ваша рука: 20";
            Check(reader.Read(frame).Hand == null, "recovered total must start with the observed incomplete digit");
            text.BrightHand = "Ваша рука: 13"; text.FocusedHand = "Ваша рука: 13"; text.Hand = "Ваша рука: 1/";
            Check(reader.Read(frame).Hand == null, "an incomplete soft total is not rescued as a hard hand");

            text.Dealer = "Рука дилера: 18"; text.BrightDealer = "Рука дилера: 10";
            Check(reader.Read(frame).Dealer == null, "enhanced OCR cannot override a conflicting dealer total");
            text.Dealer = "Рука дилера: 10"; text.Hand = "Ваша рука: 25"; text.BrightHand = "Ваша рука: 5";
            BlackjackOcrObservation bust = reader.Read(frame);
            Check(bust.Hand == null && !Advice(bust, out move), "a bust cannot be rescued as a valid hand");

            text.Hand = "Ваша рука: 13";
            text.Dealer = "Рука дилера: 10\nДилер открывает карты";
            Check(!Advice(reader.Read(frame), out move), "dealer reveal blocks even spurious bright action labels");
            text.Dealer = "Рука дилера: 10\nСтавки открыты";
            Check(!Advice(reader.Read(frame), out move), "betting-open phase blocks even spurious action labels");
            text.Dealer = "Рука дилера: 10"; text.Hand = "Ваша рука: 13\nСделать ставку";
            Check(!Advice(reader.Read(frame), out move), "bet-entry phase blocks even spurious action labels");
            text.Dealer = "Рука дилера: 20\nПодсчёт"; text.Hand = "Ваша рука: 13\nВы проиграли";
            Check(!Advice(reader.Read(frame), out move), "settlement blocks even spurious action labels");

            text.Dealer = "00:06"; text.BrightDealer = ""; text.Hand = "Ваша рука: 13";
            BlackjackOcrObservation missingDealer = reader.Read(frame);
            Check(missingDealer.Dealer == null, "a countdown is never used as an unlabelled dealer card");
            Check(missingDealer.Note.Contains("дилера"), "status identifies the missing dealer specifically");
            text.Dealer = "Рука дилера: 10"; text.Hand = "noise"; text.BrightHand = ""; text.FocusedHand = "";
            BlackjackOcrObservation missingHand = reader.Read(frame);
            Check(missingHand.Hand == null && missingHand.Note.Contains("сумма руки"), "status identifies the missing player total");
            text.Dealer = "noise";
            Check(reader.Read(frame).Note.Contains("дилер и сумма"), "status distinguishes two missing values");
        }
    }
    private static void MaskedFixturePixelTests(string fixtureDir)
    {
        string[] names = new string[] { "hit", "stand", "double", "split" };
        string[] labels = new string[] { "Ещё", "Хватит", "Удвоить", "Разбить" };
        Rectangle[] areas = new Rectangle[] { BlackjackOcrLayout.Hit, BlackjackOcrLayout.Stand,
            BlackjackOcrLayout.Double, BlackjackOcrLayout.Split };
        foreach (string file in new string[] { "turn_13.png", "dealing.png" })
        using (Bitmap input = new Bitmap(Path.Combine(fixtureDir, file)))
        using (Bitmap frame = BlackjackOcrLayout.Normalize(input))
        {
            BlackjackOcrDocument doc = new BlackjackOcrDocument();
            for (int i = 0; i < names.Length; i++)
                doc.Words.Add(new BlackjackOcrWord { Text = labels[i], Bounds = WordBox(names[i]) });
            for (int i = 0; i < names.Length; i++)
            {
                BlackjackOcrWord word = BlackjackOcrButtons.Find(doc, names[i], areas[i]);
                Check(word != null, file + ": measured " + names[i] + " label is inside its corrected area");
                bool? value = BlackjackOcrButtons.Brightness(frame, word, areas[i]);
                if (file == "turn_13.png")
                    Check(value.HasValue && value.Value == (i < 2), file + ": real button brightness " + names[i]);
                else
                    Check(value != true, file + ": dim button is never active " + names[i]);
            }
        }
        using (Bitmap frame = new Bitmap(Path.Combine(fixtureDir, "turn_13.png")))
        {
            FakeTextReader text = new FakeTextReader(); text.Hand = "Ваша рука: 13";
            BlackjackOcrObservation seen = new BlackjackOcrTableReader(text).Read(frame);
            BlackjackStrategy.Move move;
            Check(seen.Hit == true && seen.Stand == true && seen.Double == false && seen.Split == false,
                "active screenshot pixels plus supplied OCR words preserve all four states");
            Check(Advice(seen, out move) && move == BlackjackStrategy.Move.Hit,
                "active screenshot pixels and supplied OCR text pass the two-frame gate");
        }
        using (Bitmap frame = new Bitmap(Path.Combine(fixtureDir, "dealing.png")))
        {
            FakeTextReader text = new FakeTextReader(); text.Hand = "Ваша рука: 5";
            // Even an erroneously supplied dealer value cannot make the dim
            // initial-dealing buttons into an active player turn.
            BlackjackOcrObservation seen = new BlackjackOcrTableReader(text).Read(frame);
            BlackjackStrategy.Move move;
            Check(!seen.IsPlayerTurn && !Advice(seen, out move), "initial dealing remains non-actionable with a spurious dealer");
        }
    }
    private static BlackjackStrategy.Move _move;
    private static void PumpUntil(Func<bool> condition, int timeout, string message)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < timeout) { Application.DoEvents(); Thread.Sleep(20); }
        Check(condition(), message);
    }
    private static void HighlightTests()
    {
        using (BlackjackOcrHighlight border = new BlackjackOcrHighlight())
        {
            Rectangle target = new Rectangle(250, 200, 140, 40);
            border.Mark(target, 1, 1); Application.DoEvents();
            Rectangle outer = target; outer.Inflate(2, 2);
            Check(border.Visible && border.Bounds == outer, "highlight surrounds the requested button");
            Check(border.Region.IsVisible(0, 0) && !border.Region.IsVisible(outer.Width / 2, outer.Height / 2),
                "highlight is a border and leaves the button itself uncovered");
            PropertyInfo property = typeof(BlackjackOcrHighlight).GetProperty("CreateParams", BindingFlags.Instance | BindingFlags.NonPublic);
            CreateParams cp = (CreateParams)property.GetValue(border, null);
            Check((cp.ExStyle & 0x20) != 0 && (cp.ExStyle & 0x08000000) != 0, "highlight is click-through and non-activating");
            Check(Form.ActiveForm != border, "showing a highlight does not activate it");
            border.Hide(); Check(!border.Visible, "highlight can be removed immediately");
        }
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
    private static void OverlayClick(Control control)
    {
        Check(SendMessage(control.Handle, 0x0021, IntPtr.Zero, IntPtr.Zero) == (IntPtr)3,
            control.Name + " requests delivery without activation");
        IntPtr inside = (IntPtr)((Math.Max(1, control.Height / 2) << 16) | 8);
        SendMessage(control.Handle, 0x0201, (IntPtr)1, inside);
        SendMessage(control.Handle, 0x0202, IntPtr.Zero, inside);
        Application.DoEvents();
    }
    private static bool PhysicalOverlayClick(Control control, Form game)
    {
        // Optional real desktop interaction on the CI runner only. The
        // foreground window is our own dummy form, and the click is sent only
        // if the exact control HWND is under the pointer. No GTA input exists.
        if (Environment.GetEnvironmentVariable("BLACKJACK_TEST_MOUSE") != "1" || GetForegroundWindow() != game.Handle) return false;
        Point original = Cursor.Position, point = control.PointToScreen(new Point(8, control.Height / 2));
        try
        {
            if (!SetCursorPos(point.X, point.Y) || WindowFromPoint(point) != control.Handle || GetForegroundWindow() != game.Handle)
                throw new Exception("The mouse test could not target the overlay control safely.");
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            Application.DoEvents();
            Check(GetForegroundWindow() == game.Handle, control.Name + " real click leaves the dummy game foreground");
            return true;
        }
        finally { SetCursorPos(original.X, original.Y); }
    }
    private static void ExerciseManualDialog(BlackjackOcrForm form, CheckBox watching, CheckBox noSplit, bool resumes)
    {
        bool opened = false, correct = false, paused = false; int ticks = 0;
        using (System.Windows.Forms.Timer closeManual = new System.Windows.Forms.Timer())
        {
            closeManual.Interval = 100;
            closeManual.Tick += delegate
            {
                if (++ticks > 100) { closeManual.Stop(); form.Close(); return; }
                foreach (Form open in Application.OpenForms)
                {
                    BlackjackForm manual = open as BlackjackForm;
                    if (manual == null) continue;
                    opened = true; paused = !watching.Checked && !noSplit.Checked; closeManual.Stop();
                    ((ComboBox)manual.Controls.Find("blackjackDealer", false)[0]).SelectedItem = "Q";
                    ((TextBox)manual.Controls.Find("blackjackCards", false)[0]).Text = "8 10";
                    correct = ((Label)manual.Controls.Find("blackjackAdvice", false)[0]).Text == "ХВАТИТ";
                    manual.Close(); break;
                }
            };
            closeManual.Start(); OverlayClick(form.Controls.Find("visionManual", false)[0]);
        }
        Check(opened && correct && paused, "manual dialog opens, pauses capture and calculates from entered cards");
        Check(watching.Checked == resumes && !noSplit.Checked, "manual dialog restores observation without the old confirmation");
    }
    private static void FormTests(string temp)
    {
        bool authorized = true; FakeTextReader text = new FakeTextReader();
        using (Form game = new Form())
        using (FakeCapture capture = new FakeCapture())
        using (BlackjackOcrForm form = new BlackjackOcrForm(temp, delegate { return authorized; }, capture, text))
        {
            game.Text = "Dummy game for overlay test"; game.Show(); game.Activate(); Application.DoEvents();
            bool focused = SetForegroundWindow(game.Handle) && GetForegroundWindow() == game.Handle;
            if (Environment.GetEnvironmentVariable("BLACKJACK_TEST_MOUSE") == "1" && !focused)
                Console.WriteLine("Real pointer/foreground test skipped: this runner has no focusable interactive desktop. Message-level overlay tests still run.");
            form.Show(); Application.DoEvents();
            if (focused) Check(GetForegroundWindow() == game.Handle, "showing the overlay does not activate it");
            CheckBox watching = (CheckBox)form.Controls.Find("visionWatching", false)[0];
            CheckBox noSplit = (CheckBox)form.Controls.Find("visionNoSplit", false)[0];
            CheckBox highlight = (CheckBox)form.Controls.Find("ocrHighlight", false)[0];
            CheckBox history = (CheckBox)form.Controls.Find("ocrHistory", false)[0];
            Label answer = (Label)form.Controls.Find("visionAdvice", false)[0];
            Label status = (Label)form.Controls.Find("ocrStatus", false)[0];
            Check(!watching.Checked && !noSplit.Checked && !noSplit.Enabled && !history.Checked && !highlight.Checked,
                "capture, confirmation, highlight and history are opt-in; confirmation needs a frame");
            Check(form.Controls.Find("visionManual", false).Length == 1, "manual fallback remains available");
            Check(form.FormBorderStyle == FormBorderStyle.None && !form.ShowInTaskbar && form.TopMost &&
                form.ClientSize.Width <= 320 && form.ClientSize.Height <= 270, "compact borderless topmost overlay");
            PropertyInfo cpProperty = typeof(BlackjackOcrForm).GetProperty("CreateParams", BindingFlags.Instance | BindingFlags.NonPublic);
            CreateParams cp = (CreateParams)cpProperty.GetValue(form, null);
            Check((cp.ExStyle & 0x08000000) != 0 && (cp.ExStyle & 0x20) == 0,
                "overlay does not activate and controls are not click-through into the game");
            Check(SendMessage(form.Handle, 0x0021, IntPtr.Zero, IntPtr.Zero) == (IntPtr)3, "overlay returns MA_NOACTIVATE");
            Button settings = (Button)form.Controls.Find("overlayOptions", false)[0];
            int compactHeight = form.Height;
            OverlayClick(settings);
            Check(form.Height > compactHeight && history.Visible && highlight.Visible, "options expand inside the overlay");
            Check(form.Bottom <= Screen.FromControl(form).WorkingArea.Bottom, "expanded options stay above the taskbar");
            OverlayClick(settings);
            Check(form.Height == compactHeight && !history.Visible, "options collapse back to compact mode");
            if (focused) Check(GetForegroundWindow() == game.Handle, "operating overlay settings preserves foreground");
            OverlayClick(noSplit);
            Check(!noSplit.Checked, "a disabled confirmation cannot be clicked before a fresh frame");
            ExerciseManualDialog(form, watching, noSplit, false);
            if (focused) { game.Activate(); SetForegroundWindow(game.Handle); Application.DoEvents(); }
            history.Checked = true; highlight.Checked = true; capture.Enabled = true;
            if (!PhysicalOverlayClick(watching, game)) OverlayClick(watching);
            Check(watching.Checked, "non-activating click starts observation");
            PumpUntil(delegate { return noSplit.Enabled && ((Label)form.Controls.Find("ocrHand", false)[0]).Text.Contains("19"); },
                15000, "a fresh complete frame enables confirmation");
            if (!PhysicalOverlayClick(noSplit, game)) OverlayClick(noSplit);
            Check(noSplit.Checked, "non-activating click confirms the displayed hand");
            if (focused) Check(GetForegroundWindow() == game.Handle, "confirming does not take the game focus");
            PumpUntil(delegate { return answer.Text == "ХВАТИТ"; }, 15000, "two fresh OCR observations produce an advisory stand");
            string screenshots = Environment.GetEnvironmentVariable("RMACRO_UI_SCREENSHOTS");
            if (!String.IsNullOrEmpty(screenshots))
            {
                Directory.CreateDirectory(screenshots);
                using (Bitmap image = new Bitmap(form.Width, form.Height))
                { form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(screenshots, "blackjack-overlay.png")); }
            }
            Check(highlight.Checked && form.OwnedForms.Length == 1 && form.OwnedForms[0].Visible, "a stable advice shows the highlight");
            string log = Path.Combine(temp, "BlackjackHelper", "blackjack_log.csv");
            Check(File.Exists(log) && File.ReadAllLines(log).Length == 2, "opt-in history records one advice without screenshots");
            Thread.Sleep(900); Application.DoEvents();
            Check(File.ReadAllLines(log).Length == 2, "unchanged advice is not repeatedly logged");
            ExerciseManualDialog(form, watching, noSplit, true);
            PumpUntil(delegate { return noSplit.Enabled; }, 15000, "fresh frame after returning from manual input");
            noSplit.Checked = true;
            PumpUntil(delegate { return answer.Text == "ХВАТИТ"; }, 15000, "manual input requires fresh confirmation");
            text.Hand = "Ваша рука: 18";
            PumpUntil(delegate { return !noSplit.Checked && answer.Text != "ХВАТИТ"; }, 10000, "a changed hand clears advice and confirmation");
            text.Hand = "Ваша рука: 19";
            PumpUntil(delegate { return ((Label)form.Controls.Find("ocrHand", false)[0]).Text.Contains("19"); }, 10000, "the next hand is visible");
            Check(answer.Text != "ХВАТИТ", "an old confirmation cannot be reused");
            // The user sees 19 and confirms it, but the next observed hand is
            // 18. It must not silently bind the confirmation to that new hand.
            text.Hand = "Ваша рука: 18"; noSplit.Checked = true;
            PumpUntil(delegate { return !noSplit.Checked && ((Label)form.Controls.Find("ocrHand", false)[0]).Text.Contains("18"); },
                15000, "confirmation is bound to the displayed frame, not a later changed hand");
            Check(answer.Text != "ХВАТИТ", "a changed hand cannot use the previous confirmation");
            text.Hand = "Ваша рука: 19";
            PumpUntil(delegate { return noSplit.Enabled && ((Label)form.Controls.Find("ocrHand", false)[0]).Text.Contains("19"); },
                15000, "replacement hand is displayed before confirmation");
            noSplit.Checked = true;
            PumpUntil(delegate { return answer.Text == "ХВАТИТ"; }, 15000, "re-confirmed hand requires two fresh frames");
            capture.Enabled = false;
            PumpUntil(delegate { return !noSplit.Checked && answer.Text != "ХВАТИТ"; }, 5000, "focus loss clears advice");
            Check(!form.OwnedForms[0].Visible, "focus loss hides the highlight");
            capture.Enabled = true; capture.DelayMs = 0;
            PumpUntil(delegate { return noSplit.Enabled; }, 15000, "fresh frame after returning to the game");
            noSplit.Checked = true;
            PumpUntil(delegate { return answer.Text == "ХВАТИТ"; }, 15000, "new confirmation after focus loss");
            capture.DelayMs = 1800;
            int calls = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            PumpUntil(delegate { return Interlocked.CompareExchange(ref capture.Calls, 0, 0) > calls; }, 5000, "slow capture began");
            PumpUntil(delegate { return !noSplit.Checked; }, 8000, "stale capture clears confirmation");
            Check(answer.Text != "ХВАТИТ", "stale frames never become advice");
            watching.Checked = false; capture.DelayMs = 0; Application.DoEvents();
            Thread.Sleep(400); Application.DoEvents(); calls = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            Thread.Sleep(700); Application.DoEvents();
            Check(Interlocked.CompareExchange(ref capture.Calls, 0, 0) == calls, "turning off capture prevents new scans");
            text.Unavailable = true; watching.Checked = true;
            PumpUntil(delegate { return !watching.Checked && status.Text.Contains("missing"); }, 10000, "missing OCR language stops capture and preserves manual fallback");
            text.Unavailable = false; capture.DelayMs = 700; watching.Checked = true;
            calls = Interlocked.CompareExchange(ref capture.Calls, 0, 0);
            PumpUntil(delegate { return Interlocked.CompareExchange(ref capture.Calls, 0, 0) > calls; }, 5000, "capture began before revocation");
            authorized = false; form.RevokeAuthorization("test");
            PumpUntil(delegate { return form.IsDisposed; }, 4000, "revocation closes OCR form");
            PumpUntil(delegate { return form.Finish(); }, 6000, "revocation drains the read-only worker");
        }
    }
    private static void WindowsOcrSmoke()
    {
        using (Bitmap image = new Bitmap(440, 100, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(image))
            using (Font font = new Font("Arial", 38, FontStyle.Bold))
            { g.Clear(Color.White); g.DrawString("12345", font, Brushes.Black, 8, 8); }
            try
            {
                BlackjackOcrDocument doc = new WindowsBlackjackOcrTextReader("en-US").Recognize(image, new Rectangle(0, 0, 440, 100), 1, BlackjackOcrPreprocess.None);
                Check(doc.Text.Replace(" ", "").Contains("12345"), "real Windows OCR reads a generated number in memory");
                Console.WriteLine("Windows OCR synthetic English smoke: passed.");
            }
            catch (BlackjackOcrUnavailableException ex)
            { Console.WriteLine("Windows OCR synthetic smoke skipped (language/runtime unavailable): " + ex.Message); }
        }
    }
    private static void RussianOcrSmoke()
    {
        using (Bitmap image = new Bitmap(640, 100, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(image))
            using (Font font = new Font("Arial", 30, FontStyle.Bold))
            { g.Clear(Color.White); g.DrawString("Рука дилера: 10", font, Brushes.Black, 8, 8); }
            try
            {
                BlackjackOcrDocument doc = new WindowsBlackjackOcrTextReader("ru-RU").Recognize(image, new Rectangle(0, 0, 640, 100), 1, BlackjackOcrPreprocess.None);
                string dealer;
                Check(BlackjackOcrParser.Dealer(doc.Text, out dealer) == BlackjackOcrParser.ParseState.Found && dealer == "10",
                    "real Russian Windows OCR reads a generated dealer line");
                Console.WriteLine("Windows OCR synthetic Russian smoke: passed.");
            }
            catch (BlackjackOcrUnavailableException ex)
            {
                if (Environment.GetEnvironmentVariable("BLACKJACK_REQUIRE_RUSSIAN_OCR") == "1") throw;
                Console.WriteLine("Windows OCR synthetic Russian smoke skipped (language/runtime unavailable): " + ex.Message);
            }
        }
    }
    private static void RussianMaskedFixtureTests(string fixtureDir)
    {
        WindowsBlackjackOcrTextReader ocr = new WindowsBlackjackOcrTextReader("ru-RU");
        BlackjackOcrTableReader reader = new BlackjackOcrTableReader(ocr);
        try
        {
            using (Bitmap frame = new Bitmap(Path.Combine(fixtureDir, "turn_13.png")))
            {
                Stopwatch elapsed = Stopwatch.StartNew();
                BlackjackOcrObservation turn = reader.Read(frame);
                Console.WriteLine("Masked Russian player turn: dealer=" + (turn.Dealer ?? "?") + ", hand=" +
                    (turn.Hand == null ? "?" : turn.Hand.Total.ToString()) + ", hit=" + turn.Hit + ", stand=" + turn.Stand +
                    ", double=" + turn.Double + ", split=" + turn.Split + ", elapsed=" + elapsed.ElapsedMilliseconds + "ms.");
                if (turn.Dealer != "10" || turn.Hand == null || turn.Hand.Total != 13 || turn.Hit != true ||
                    turn.Stand != true || turn.Double != false || turn.Split != false)
                {
                    BlackjackOcrDocument top = ocr.Recognize(frame, BlackjackOcrLayout.DealerText, 3, BlackjackOcrPreprocess.None);
                    BlackjackOcrDocument bottom = ocr.Recognize(frame, BlackjackOcrLayout.HandText, 2, BlackjackOcrPreprocess.None);
                    Console.WriteLine("Masked top OCR: " + top.Text.Replace('\n', '|'));
                    Console.WriteLine("Masked bottom OCR: " + bottom.Text.Replace('\n', '|'));
                    BlackjackOcrDocument light = ocr.Recognize(frame, BlackjackOcrLayout.HandText, 2, BlackjackOcrPreprocess.BrightText);
                    Console.WriteLine("Masked bright bottom OCR: " + light.Text.Replace('\n', '|'));
                    foreach (Rectangle area in new Rectangle[] { new Rectangle(780, 760, 364, 320),
                        new Rectangle(850, 760, 220, 90), new Rectangle(850, 870, 220, 90) })
                    foreach (BlackjackOcrPreprocess mode in new BlackjackOcrPreprocess[] { BlackjackOcrPreprocess.None, BlackjackOcrPreprocess.BrightText })
                    {
                        BlackjackOcrDocument focused = ocr.Recognize(frame, area, 3, mode);
                        Console.WriteLine("Masked focused OCR " + area + " " + mode + ": " + focused.Text.Replace('\n', '|'));
                    }
                }
                Check(turn.Dealer == "10" && turn.Hand != null && turn.Hand.Total == 13,
                    "Russian Windows OCR reads the masked active screenshot totals");
                Check(turn.Hit == true && turn.Stand == true && turn.Double == false && turn.Split == false,
                    "Russian Windows OCR and original masked pixels read active and disabled buttons");
                BlackjackStrategy.Move move;
                Check(Advice(turn, out move) && move == BlackjackStrategy.Move.Hit,
                    "masked three-card screenshot produces only a conditional hit");
            }
            using (Bitmap frame = new Bitmap(Path.Combine(fixtureDir, "turn_13_background.png")))
            {
                BlackjackOcrObservation turn = reader.Read(frame);
                Console.WriteLine("Russian OCR with retained background: dealer=" + (turn.Dealer ?? "?") + ", hand=" +
                    (turn.Hand == null ? "?" : turn.Hand.Total.ToString()) + ", hit=" + turn.Hit + ", stand=" + turn.Stand +
                    ", double=" + turn.Double + ", split=" + turn.Split + ".");
                if (turn.Dealer != "10" || turn.Hand == null || turn.Hand.Total != 13 || turn.Hit != true ||
                    turn.Stand != true || turn.Double != false || turn.Split != false)
                {
                    foreach (Rectangle area in new Rectangle[] { BlackjackOcrLayout.DealerText, BlackjackOcrLayout.HandText, BlackjackOcrLayout.HandFocus,
                        BlackjackOcrLayout.Hit, BlackjackOcrLayout.Stand, BlackjackOcrLayout.Double, BlackjackOcrLayout.Split })
                    foreach (BlackjackOcrPreprocess mode in new BlackjackOcrPreprocess[] { BlackjackOcrPreprocess.None, BlackjackOcrPreprocess.BrightText, BlackjackOcrPreprocess.Contrast })
                    {
                        BlackjackOcrDocument diagnostic = ocr.Recognize(frame, area, area == BlackjackOcrLayout.HandText ? 2 : 3, mode);
                        Console.WriteLine("Background fixture " + area + " " + mode + ": " + diagnostic.Text.Replace('\n', '|'));
                    }
                }
                Check(turn.Dealer == "10" && turn.Hand != null && turn.Hand.Total == 13,
                    "Russian OCR reads dealer and player total with the original surrounding pixels");
                Check(turn.Hit == true && turn.Stand == true && turn.Double == false && turn.Split == false,
                    "Russian OCR locates the active and disabled buttons with the original surrounding pixels");
                BlackjackStrategy.Move move;
                Check(Advice(turn, out move) && move == BlackjackStrategy.Move.Hit,
                    "retained-background active frame produces only a conditional hit");
            }
            foreach (string name in new string[] { "betting_open.png", "betting_entry.png", "dealing.png",
                "dealer_reveal.png", "settlement.png", "bust.png" })
            using (Bitmap frame = new Bitmap(Path.Combine(fixtureDir, name)))
            {
                BlackjackOcrObservation observation = reader.Read(frame); BlackjackStrategy.Move move;
                Check(!Advice(observation, out move), "Russian Windows OCR: no advice for masked " + name);
            }
            Console.WriteLine("Russian Windows OCR on anonymized text/button fixtures: passed; this is not a live GTA test.");
        }
        catch (BlackjackOcrUnavailableException ex)
        {
            if (Environment.GetEnvironmentVariable("BLACKJACK_REQUIRE_RUSSIAN_OCR") == "1") throw;
            Console.WriteLine("Russian Windows OCR fixtures skipped (language/runtime unavailable): " + ex.Message);
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        string temp = Path.Combine(Path.GetTempPath(), "blackjack-ocr-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            if (args.Length != 1 || !Directory.Exists(args[0])) throw new ArgumentException("Anonymized OCR fixture directory is required.");
            ParserTests(); AdvisorTests(); ImageAndReadTests(); PhaseAndFallbackTests(); MaskedFixturePixelTests(args[0]);
            WindowsOcrSmoke(); RussianOcrSmoke(); RussianMaskedFixtureTests(args[0]); HighlightTests(); FormTests(temp);
            Console.WriteLine("PASS: " + count + " OCR, strategy, freshness, UI and authorization assertions. GTA5 was not tested.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(temp, true); } catch (Exception) { } }
    }
}
