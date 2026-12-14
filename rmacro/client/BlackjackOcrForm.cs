using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RMacro
{
    // The border is non-activating and click-through. It never sends input to
    // GTA. It stays outside the button's own OCR/brightness rectangle.
    internal sealed class BlackjackOcrHighlight : Form
    {
        internal BlackjackOcrHighlight()
        {
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; BackColor = Color.FromArgb(255, 220, 0);
            Opacity = 0.85;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000; // transparent, toolwindow, noactivate
                return p;
            }
        }
        internal void Mark(Rectangle target, int padding, int thickness)
        {
            Rectangle outer = target; outer.Inflate(padding + thickness, padding + thickness);
            Rectangle inner = new Rectangle(padding + thickness - padding, padding + thickness - padding,
                target.Width + padding * 2, target.Height + padding * 2);
            Bounds = outer;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddRectangle(new Rectangle(0, 0, outer.Width, outer.Height));
                path.AddRectangle(inner);
                Region old = Region; Region = new Region(path); if (old != null) old.Dispose();
            }
            if (!Visible) Show(); Invalidate();
        }
    }

    internal sealed class BlackjackOcrForm : Form
    {
        private const int MaxFrameAgeMs = 1500, ScanIntervalMs = 600;
        private readonly Func<bool> authorized;
        private readonly IBlackjackCaptureSource capture;
        private readonly BlackjackOcrTableReader reader;
        private readonly BlackjackOcrAdvisor advisor = new BlackjackOcrAdvisor();
        private readonly BlackjackOcrConfirmation confirmation = new BlackjackOcrConfirmation();
        private readonly ManualResetEvent drained = new ManualResetEvent(true);
        private readonly System.Windows.Forms.Timer timer;
        private readonly CheckBox watching, noSplit, showHighlight, saveHistory, sound;
        private readonly Label status, visibleHand, visibleButtons, answer;
        private readonly BlackjackOcrHighlight highlight;
        private readonly string historyPath, session;
        private int revoked, generation, scanBusy;
        private long lastScanStart, lastFrameStart, lastProcessedStart;
        private bool hadGameFocus, pausedByMinimize;
        private string lastLoggedKey, lastAnnouncedKey;
        private BlackjackForm manualForm;

        internal BlackjackOcrForm(string settingsRoot, Func<bool> authorized)
            : this(settingsRoot, authorized, new WindowsBlackjackCaptureSource(), new WindowsBlackjackOcrTextReader()) { }

        internal BlackjackOcrForm(string settingsRoot, Func<bool> authorized, IBlackjackCaptureSource capture, IBlackjackOcrTextReader textReader)
        {
            if (authorized == null) throw new ArgumentNullException("authorized");
            if (capture == null) throw new ArgumentNullException("capture");
            if (textReader == null) throw new ArgumentNullException("textReader");
            if (String.IsNullOrEmpty(settingsRoot)) throw new ArgumentException("Не задана папка настроек.");
            this.authorized = authorized; this.capture = capture; reader = new BlackjackOcrTableReader(textReader);
            historyPath = Path.Combine(settingsRoot, "BlackjackHelper", "blackjack_log.csv");
            session = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            Text = "BlackJack Helper · OCR"; Name = "blackjackOcrForm";
            StartPosition = FormStartPosition.Manual; ClientSize = new Size(320, 474);
            MinimumSize = new Size(336, 513); BackColor = Color.FromArgb(20, 22, 26); ForeColor = Color.White;
            Font = new Font("Segoe UI", 9F); TopMost = true; AutoScaleMode = AutoScaleMode.Font;
            Label title = AddLabel("BLACKJACK · СОВЕТНИК OCR", 12, 9, 296, 24);
            title.Font = new Font(Font, FontStyle.Bold);
            watching = new CheckBox(); watching.Name = "visionWatching"; watching.Text = "Включить просмотр GTA5";
            watching.SetBounds(12, 36, 295, 26); Controls.Add(watching); watching.CheckedChanged += WatchingChanged;
            status = AddLabel("Просмотр выключен.", 12, 65, 296, 41); status.Name = "ocrStatus";
            visibleHand = AddLabel("Дилер: —\nВаша рука: —", 12, 108, 296, 43); visibleHand.Name = "ocrHand";
            visibleButtons = AddLabel("Ещё/хватит: —; ×2: —; Split: —", 12, 153, 296, 42); visibleButtons.Name = "ocrButtons";
            noSplit = new CheckBox(); noSplit.Name = "visionNoSplit";
            noSplit.Text = "Я проверил: это не рука после разделения";
            noSplit.SetBounds(12, 197, 296, 42); Controls.Add(noSplit);
            noSplit.CheckedChanged += delegate { confirmation.Reset(); advisor.Reset(); HideHighlight(); answer.Text = "Ожидание нового кадра."; };
            answer = AddLabel("Подсказки пока нет.", 12, 242, 296, 64); answer.Name = "visionAdvice";
            answer.Font = new Font("Segoe UI", 14F, FontStyle.Bold); answer.ForeColor = Color.FromArgb(77, 163, 255);
            showHighlight = new CheckBox(); showHighlight.Name = "ocrHighlight"; showHighlight.Text = "Подсвечивать кнопку в игре";
            showHighlight.SetBounds(12, 310, 296, 25); showHighlight.Checked = true; Controls.Add(showHighlight);
            showHighlight.CheckedChanged += delegate { if (!showHighlight.Checked) HideHighlight(); };
            saveHistory = new CheckBox(); saveHistory.Name = "ocrHistory"; saveHistory.Text = "Локальный журнал";
            saveHistory.SetBounds(12, 338, 165, 26); Controls.Add(saveHistory);
            sound = new CheckBox(); sound.Name = "ocrSound"; sound.Text = "Звук";
            sound.SetBounds(188, 338, 110, 26); Controls.Add(sound);
            Button manual = new Button(); manual.Name = "visionManual"; manual.Text = "Ручной ввод";
            manual.ForeColor = Color.Black; manual.SetBounds(12, 373, 145, 32); manual.Click += Manual; Controls.Add(manual);
            CheckBox top = new CheckBox(); top.Text = "Поверх окон"; top.Checked = true; top.SetBounds(171, 377, 130, 25); Controls.Add(top);
            top.CheckedChanged += delegate { TopMost = top.Checked; };
            AddLabel("Сверяйте сумму, дилера и кнопки.\n4–8 колод, S17; Split — вручную.\nПодсказки не гарантируют выигрыш.", 12, 416, 296, 52);
            highlight = new BlackjackOcrHighlight(); AddOwnedForm(highlight);
            timer = new System.Windows.Forms.Timer(); timer.Interval = 200; timer.Tick += Tick;
            Shown += delegate
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                Location = new Point(area.Left + 8, Math.Max(area.Top + 8, area.Bottom - Height - 8));
                timer.Start();
            };
            FormClosing += delegate { StopLive(); if (!highlight.IsDisposed) highlight.Close(); };
        }
        private Label AddLabel(string text, int x, int y, int width, int height)
        { Label c = new Label(); c.Text = text; c.SetBounds(x, y, width, height); Controls.Add(c); return c; }
        private bool HasAccess()
        {
            if (Interlocked.CompareExchange(ref revoked, 0, 0) != 0) return false;
            try { return authorized(); } catch (Exception) { return false; }
        }
        private void HideHighlight() { if (highlight != null && !highlight.IsDisposed && highlight.Visible) highlight.Hide(); }
        private void WatchingChanged(object sender, EventArgs args)
        {
            Interlocked.Increment(ref generation); hadGameFocus = false; noSplit.Checked = false;
            ClearLive(watching.Checked ? "Переключитесь в окно GTA5; оно должно быть видно." : "Просмотр выключен.");
        }
        private void ClearLive(string reason)
        {
            confirmation.Reset(); advisor.Reset(); lastFrameStart = 0; lastLoggedKey = null; lastAnnouncedKey = null;
            HideHighlight(); status.Text = reason; visibleHand.Text = "Дилер: —\nВаша рука: —";
            visibleButtons.Text = "Ещё/хватит: —; ×2: —; Split: —"; answer.Text = "Подсказки пока нет.";
        }
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (hadGameFocus)
            {
                hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false;
                ClearLive("Фокус игры потерян. Переключитесь обратно в GTA5.");
            }
        }
        private static double MillisecondsSince(long start)
        { return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency; }
        private void Tick(object sender, EventArgs args)
        {
            if (!HasAccess()) { noSplit.Checked = false; ClearLive("Доступ завершён."); return; }
            if (!watching.Checked) return;
            if (WindowState == FormWindowState.Minimized)
            {
                if (!pausedByMinimize)
                {
                    pausedByMinimize = true; hadGameFocus = false; noSplit.Checked = false;
                    Interlocked.Increment(ref generation); ClearLive("Окно помощника свёрнуто; просмотр приостановлен.");
                }
                return;
            }
            pausedByMinimize = false;
            string reason;
            if (!capture.Ready(Bounds, out reason))
            {
                if (hadGameFocus) { hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false; }
                ClearLive(reason); return;
            }
            hadGameFocus = true;
            if (lastFrameStart != 0 && MillisecondsSince(lastFrameStart) > MaxFrameAgeMs)
            {
                noSplit.Checked = false; Interlocked.Increment(ref generation);
                ClearLive("Кадр устарел. Ожидание нового изображения.");
            }
            if ((lastScanStart != 0 && MillisecondsSince(lastScanStart) < ScanIntervalMs) ||
                Interlocked.CompareExchange(ref scanBusy, 1, 0) != 0) return;
            Rectangle helper = Bounds, game = Rectangle.Empty;
            IBlackjackCaptureLocation location = capture as IBlackjackCaptureLocation;
            if (location != null && !location.TryGameBounds(helper, out game))
            {
                Interlocked.Exchange(ref scanBusy, 0); noSplit.Checked = false;
                Interlocked.Increment(ref generation); ClearLive("Не удалось проверить положение окна GTA5."); return;
            }
            // Do not let our own yellow border contaminate the screenshot.
            HideHighlight();
            int epoch = Interlocked.CompareExchange(ref generation, 0, 0);
            long started = Stopwatch.GetTimestamp(); lastScanStart = started; drained.Reset();
            bool queued = ThreadPool.QueueUserWorkItem(delegate
            {
                BlackjackOcrObservation observation = null; string message = "Кадр не получен."; bool unavailable = false;
                try
                {
                    if (HasAccess())
                    {
                        Bitmap frame;
                        if (capture.TryCapture(helper, out frame, out message))
                            using (frame)
                            {
                                if (location != null && frame.Size != game.Size) message = "Размер окна изменился во время захвата.";
                                else if (HasAccess()) observation = reader.Read(frame);
                            }
                    }
                }
                catch (BlackjackOcrUnavailableException ex) { message = ex.Message; unavailable = true; }
                catch (TypeLoadException) { message = "Windows OCR недоступен. Используйте ручной ввод."; unavailable = true; }
                catch (FileNotFoundException) { message = "Windows OCR недоступен. Используйте ручной ввод."; unavailable = true; }
                catch (Exception) { message = "Не удалось прочитать кадр. Проверьте стол вручную."; }
                try
                {
                    if (Interlocked.CompareExchange(ref revoked, 0, 0) == 0 && IsHandleCreated && !IsDisposed)
                    {
                        BlackjackOcrObservation result = observation; string note = message; bool missing = unavailable;
                        BeginInvoke((MethodInvoker)delegate { AcceptFrame(epoch, started, helper, game, result, note, missing); });
                    }
                }
                catch (InvalidOperationException) { }
                finally { drained.Set(); Interlocked.Exchange(ref scanBusy, 0); }
            });
            if (!queued) { Interlocked.Exchange(ref scanBusy, 0); drained.Set(); ClearLive("Не удалось запустить просмотр."); }
        }
        private void AcceptFrame(int epoch, long started, Rectangle helper, Rectangle game,
            BlackjackOcrObservation observation, string reason, bool unavailable)
        {
            if (IsDisposed || !watching.Checked || !HasAccess() || epoch != Interlocked.CompareExchange(ref generation, 0, 0) ||
                started <= lastProcessedStart) return;
            lastProcessedStart = started;
            string current; Rectangle gameNow;
            IBlackjackCaptureLocation location = capture as IBlackjackCaptureLocation;
            if (MillisecondsSince(started) > MaxFrameAgeMs || Bounds != helper || !capture.Ready(Bounds, out current) ||
                (location != null && (!location.TryGameBounds(Bounds, out gameNow) || gameNow != game)))
            {
                if (hadGameFocus) { hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false; }
                ClearLive("Кадр устарел, игра потеряла фокус или положение окна изменилось."); return;
            }
            if (unavailable)
            {
                watching.Checked = false; ClearLive(reason); return;
            }
            if (observation == null)
            { noSplit.Checked = false; ClearLive(reason); return; }
            lastFrameStart = started;
            visibleHand.Text = "Дилер: " + (observation.Dealer ?? "?") + "\nВаша рука: " + HandText(observation.Hand);
            visibleButtons.Text = "Ещё: " + State(observation.Hit) + "; хватит: " + State(observation.Stand) +
                "\n×2: " + State(observation.Double) + "; Split: " + State(observation.Split);
            status.Text = observation.Note;
            if (observation.Signature == null || observation.Split != false) noSplit.Checked = false;
            if (noSplit.Checked && !confirmation.Accept(observation))
            {
                noSplit.Checked = false;
                status.Text = "Рука или кнопки изменились. Проверьте и подтвердите снова.";
            }
            HideHighlight();
            BlackjackStrategy.Move move;
            if (advisor.TryRecommend(observation, noSplit.Checked, out move))
            {
                answer.Text = BlackjackStrategy.Label(move); answer.ForeColor = MoveColor(move);
                string key = observation.Signature + "|" + move;
                if (key != lastAnnouncedKey)
                {
                    lastAnnouncedKey = key;
                    if (sound.Checked) try { System.Media.SystemSounds.Beep.Play(); } catch (Exception) { }
                }
                if (saveHistory.Checked && key != lastLoggedKey)
                {
                    lastLoggedKey = key;
                    try { WriteHistory(observation, move); }
                    catch (Exception) { status.Text = "Не удалось записать локальный журнал; проверьте доступ к папке."; }
                }
                if (showHighlight.Checked && location != null && location.TryGameBounds(Bounds, out gameNow) && gameNow == game)
                {
                    Rectangle target = BlackjackOcrLayout.OnScreen(game, BlackjackOcrLayout.ForMove(move));
                    int unit = Math.Max(1, (int)Math.Round(game.Width / 1920.0));
                    highlight.Mark(target, unit, unit);
                }
            }
            else
            {
                answer.ForeColor = Color.FromArgb(170, 179, 190);
                if (observation.Hand != null && observation.Hand.Total == 21) answer.Text = "21 — проверьте результат";
                else if (observation.MultipleHands || observation.Split == true) answer.Text = "Split — вручную";
                else if (observation.Signature == null) answer.Text = "Нет точных данных";
                else if (!noSplit.Checked) answer.Text = "Подтвердите: не Split";
                else if (advisor.AmbiguousSoft) answer.Text = "Уточните тип руки";
                else answer.Text = "Ожидание второго кадра";
            }
        }
        private static string HandText(BlackjackOcrHand hand)
        {
            if (hand == null) return "?";
            return hand.Total + (hand.Soft.HasValue ? (hand.Soft.Value ? " (мягкая)" : " (жёсткая)") : " (тип неясен)");
        }
        private static string State(bool? value) { return !value.HasValue ? "?" : value.Value ? "да" : "нет"; }
        private static Color MoveColor(BlackjackStrategy.Move move)
        {
            return move == BlackjackStrategy.Move.Stand ? Color.FromArgb(53, 199, 89) :
                move == BlackjackStrategy.Move.Double ? Color.FromArgb(255, 204, 51) : Color.FromArgb(77, 163, 255);
        }
        private void WriteHistory(BlackjackOcrObservation observation, BlackjackStrategy.Move move)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(historyPath));
            if (File.Exists(historyPath) && new FileInfo(historyPath).Length >= 2 * 1024 * 1024)
                throw new IOException("Журнал достиг ограничения размера.");
            bool fresh = !File.Exists(historyPath);
            using (StreamWriter writer = new StreamWriter(historyPath, true, new UTF8Encoding(true)))
            {
                if (fresh) writer.WriteLine("time;session;dealer;hand;action;result");
                string soft = !observation.Hand.Soft.HasValue ? "?" : observation.Hand.Soft.Value ? "s" : "h";
                writer.WriteLine(DateTime.Now.ToString("s") + ";" + session + ";" + observation.Dealer + ";" +
                    observation.Dealer + "|" + observation.Hand.Total + soft + ";" + BlackjackStrategy.Label(move) + ";");
            }
        }
        private void Manual(object sender, EventArgs args)
        {
            if (!HasAccess()) return;
            bool resume = watching.Checked; watching.Checked = false;
            using (BlackjackForm form = new BlackjackForm(HasAccess))
            {
                manualForm = form;
                if (HasAccess()) form.ShowDialog(this);
                manualForm = null;
            }
            if (resume && HasAccess()) watching.Checked = true;
        }
        private void StopLive()
        {
            if (timer != null) timer.Stop();
            Interlocked.Increment(ref generation); advisor.Reset(); HideHighlight();
        }
        internal void RevokeAuthorization(string reason)
        {
            Interlocked.Exchange(ref revoked, 1); Interlocked.Increment(ref generation);
            BlackjackForm manual = manualForm; if (manual != null) manual.RevokeAuthorization(reason);
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Close(); }); }
            catch (InvalidOperationException) { }
        }
        internal bool Finish()
        { Interlocked.Exchange(ref revoked, 1); Interlocked.Increment(ref generation); return drained.WaitOne(0); }
    }
}
