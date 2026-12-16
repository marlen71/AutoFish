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

    // Standard Win32 buttons may try to focus themselves on mouse-down even
    // in a non-activating form. Handle only our own controls' mouse messages:
    // never forward a click to the game, synthesize input, or install a hook.
    internal static class BlackjackOverlayPointer
    {
        private const int MouseActivate = 0x0021, LeftDown = 0x0201, LeftUp = 0x0202;
        private const int LeftDoubleClick = 0x0203, CancelMode = 0x001F, CaptureChanged = 0x0215;
        internal static bool Handle(Control control, ref Message message, ref bool pressed, out bool click)
        {
            click = false;
            if (message.Msg == MouseActivate)
            { message.Result = (IntPtr)3; return true; } // MA_NOACTIVATE: deliver the click
            if (message.Msg == LeftDown || message.Msg == LeftDoubleClick)
            {
                pressed = control.Enabled; if (pressed) control.Capture = true;
                message.Result = IntPtr.Zero; return true;
            }
            if (message.Msg == LeftUp)
            {
                long coordinates = message.LParam.ToInt64();
                Point point = new Point(unchecked((short)(coordinates & 0xffff)), unchecked((short)((coordinates >> 16) & 0xffff)));
                click = pressed && control.Enabled && control.ClientRectangle.Contains(point);
                pressed = false; if (control.Capture) control.Capture = false;
                message.Result = IntPtr.Zero; return true;
            }
            if (message.Msg == CancelMode || message.Msg == CaptureChanged) pressed = false;
            return false;
        }
    }
    internal sealed class BlackjackOverlayCheckBox : CheckBox
    {
        private bool pressed;
        internal BlackjackOverlayCheckBox()
        { AutoCheck = false; TabStop = false; SetStyle(ControlStyles.Selectable, false); }
        protected override void WndProc(ref Message message)
        {
            bool click;
            if (BlackjackOverlayPointer.Handle(this, ref message, ref pressed, out click))
            { if (click) { Checked = !Checked; OnClick(EventArgs.Empty); } return; }
            base.WndProc(ref message);
        }
    }
    internal sealed class BlackjackOverlayButton : Button
    {
        private bool pressed;
        internal BlackjackOverlayButton() { TabStop = false; SetStyle(ControlStyles.Selectable, false); }
        protected override void WndProc(ref Message message)
        {
            bool click;
            if (BlackjackOverlayPointer.Handle(this, ref message, ref pressed, out click))
            { if (click) OnClick(EventArgs.Empty); return; }
            base.WndProc(ref message);
        }
    }

    internal sealed class BlackjackOcrForm : Form
    {
        private const int MaxFrameAgeMs = 1500, ScanIntervalMs = 600;
        private const int CompactHeight = 254;
        private readonly Func<bool> authorized;
        private readonly IBlackjackCaptureSource capture;
        private readonly BlackjackOcrTableReader reader;
        private readonly BlackjackOcrAdvisor advisor = new BlackjackOcrAdvisor();
        private readonly BlackjackOcrConfirmation confirmation = new BlackjackOcrConfirmation();
        private readonly ManualResetEvent drained = new ManualResetEvent(true);
        private readonly System.Windows.Forms.Timer timer;
        private readonly CheckBox watching, noSplit, showHighlight, saveHistory, sound, top;
        private readonly Button options;
        private readonly Label status, visibleHand, visibleButtons, answer;
        private readonly BlackjackOcrHighlight highlight;
        private readonly string historyPath, session;
        private int revoked, generation, scanBusy;
        private long lastScanStart, lastFrameStart, lastProcessedStart;
        private bool hadGameFocus, pausedByMinimize;
        private string lastLoggedKey, lastAnnouncedKey;
        private BlackjackForm manualForm;
        private BlackjackOcrObservation currentObservation;
        private Point dragPointer, dragOrigin;
        private bool dragging, optionsExpanded;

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
            StartPosition = FormStartPosition.Manual; FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; ClientSize = new Size(296, CompactHeight);
            BackColor = Color.FromArgb(20, 23, 30); ForeColor = Color.FromArgb(235, 239, 245);
            Font = new Font("Segoe UI", 9F); TopMost = true; AutoScaleMode = AutoScaleMode.Font;
            Opacity = 0.94;

            Label title = AddLabel("BLACKJACK  ·  OCR", 10, 5, 194, 23);
            title.Name = "overlayTitle"; title.Font = new Font(Font, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(104, 198, 255); title.Cursor = Cursors.SizeAll;
            title.MouseDown += StartDrag; title.MouseMove += MoveDrag; title.MouseUp += EndDrag;
            options = AddButton("···", 215, 3, 32, 25); options.Name = "overlayOptions";
            options.Click += delegate { SetOptions(!optionsExpanded); };
            Button close = AddButton("×", 252, 3, 32, 25); close.Name = "overlayClose";
            close.Click += delegate { Close(); };

            watching = AddCheckBox("Просмотр GTA5", 10, 32, 164, 25); watching.Name = "visionWatching";
            watching.CheckedChanged += WatchingChanged;
            Button manual = AddButton("Ручной ввод", 178, 32, 106, 25); manual.Name = "visionManual";
            manual.Click += Manual;
            visibleHand = AddLabel("Дилер: —\nВаша рука: —", 10, 62, 274, 39); visibleHand.Name = "ocrHand";
            visibleButtons = AddLabel("Ещё: —; хватит: —\n×2: —; Split: —", 10, 102, 274, 39); visibleButtons.Name = "ocrButtons";
            noSplit = AddCheckBox("Проверил: рука не после Split", 10, 142, 274, 25);
            noSplit.Name = "visionNoSplit"; noSplit.Enabled = false; noSplit.CheckedChanged += ConfirmChanged;
            answer = AddLabel("Подсказки пока нет.", 10, 171, 274, 34); answer.Name = "visionAdvice";
            answer.Font = new Font("Segoe UI", 12F, FontStyle.Bold); answer.ForeColor = Color.FromArgb(77, 163, 255);
            status = AddLabel("Просмотр выключен.", 10, 207, 274, 44); status.Name = "ocrStatus";
            status.Font = new Font("Segoe UI", 8.5F); status.ForeColor = Color.FromArgb(174, 188, 204);
            status.AutoEllipsis = true;

            showHighlight = AddCheckBox("Рамка на кнопке", 10, 257, 170, 24); showHighlight.Name = "ocrHighlight";
            showHighlight.CheckedChanged += delegate { if (!showHighlight.Checked) HideHighlight(); };
            sound = AddCheckBox("Звук", 190, 257, 94, 24); sound.Name = "ocrSound";
            saveHistory = AddCheckBox("Локальный журнал", 10, 283, 170, 24); saveHistory.Name = "ocrHistory";
            top = AddCheckBox("Поверх", 190, 283, 94, 24); top.Name = "overlayTop";
            top.Checked = true; top.CheckedChanged += delegate { TopMost = top.Checked; };
            SetOptions(false);

            highlight = new BlackjackOcrHighlight(); AddOwnedForm(highlight);
            timer = new System.Windows.Forms.Timer(); timer.Interval = 200; timer.Tick += Tick;
            Shown += delegate
            {
                Screen screen = Screen.FromControl(this);
                Location = DefaultLocation(screen.Bounds, screen.WorkingArea, Size);
                timer.Start();
            };
            FormClosing += delegate { StopLive(); if (!highlight.IsDisposed) highlight.Close(); };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x00000080 | 0x08000000; // tool window, do not activate on clicks
                return p;
            }
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0021) { message.Result = (IntPtr)3; return; } // MA_NOACTIVATE
            base.WndProc(ref message);
        }
        internal static Point DefaultLocation(Rectangle screen, Rectangle working, Size size)
        {
            int left = working.Left + 8, right = Math.Max(working.Left, working.Right - size.Width - 8);
            int topEdge = working.Top + 8, bottom = Math.Max(working.Top, working.Bottom - size.Height - 8);
            Point[] candidates = new Point[] { new Point(left, bottom), new Point(left, topEdge),
                new Point(right, bottom), new Point(right, topEdge) };
            foreach (Point point in candidates)
            {
                Rectangle candidate = new Rectangle(point, size);
                if (working.Contains(candidate) && !BlackjackCapture.OverlapsImportantArea(screen, candidate)) return point;
            }
            // Still allow the user to drag it aside; the capture gate refuses an
            // overlapping location, even when the entire game fills the monitor.
            return candidates[1];
        }
        private void StartDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true; dragPointer = Cursor.Position; dragOrigin = Location; ((Control)sender).Capture = true;
        }
        private void MoveDrag(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point now = Cursor.Position;
            Location = new Point(dragOrigin.X + now.X - dragPointer.X, dragOrigin.Y + now.Y - dragPointer.Y);
        }
        private void EndDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = false; ((Control)sender).Capture = false;
        }
        private Button AddButton(string text, int x, int y, int width, int height)
        {
            Button c = new BlackjackOverlayButton(); c.Text = text; c.SetBounds(x, y, width, height);
            c.FlatStyle = FlatStyle.Flat; c.FlatAppearance.BorderColor = Color.FromArgb(62, 74, 92);
            c.BackColor = Color.FromArgb(36, 43, 55); c.ForeColor = ForeColor; Controls.Add(c); return c;
        }
        private CheckBox AddCheckBox(string text, int x, int y, int width, int height)
        {
            CheckBox c = new BlackjackOverlayCheckBox(); c.Text = text; c.SetBounds(x, y, width, height);
            c.ForeColor = ForeColor; Controls.Add(c); return c;
        }
        private void SetOptions(bool expanded)
        {
            optionsExpanded = expanded;
            showHighlight.Visible = saveHistory.Visible = sound.Visible = top.Visible = expanded;
            options.Text = expanded ? "−" : "···";
            int padding = Math.Max(3, status.Height / 14);
            ClientSize = new Size(ClientSize.Width, (expanded ? Math.Max(saveHistory.Bottom, top.Bottom) : status.Bottom) + padding);
            // The default placement is near the bottom edge; keep the newly
            // expanded options visible instead of putting them below the taskbar.
            if (expanded && IsHandleCreated && Visible)
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                if (Bottom > area.Bottom) Location = new Point(Left, Math.Max(area.Top, Top - (Bottom - area.Bottom)));
            }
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
            currentObservation = null; noSplit.Checked = false; noSplit.Enabled = false;
            confirmation.Reset(); advisor.Reset(); lastFrameStart = 0; lastLoggedKey = null; lastAnnouncedKey = null;
            HideHighlight(); status.Text = reason; visibleHand.Text = "Дилер: —\nВаша рука: —";
            visibleButtons.Text = "Ещё: —; хватит: —\n×2: —; Split: —"; answer.Text = "Подсказки пока нет.";
        }
        private void ConfirmChanged(object sender, EventArgs args)
        {
            // Bind the user's confirmation to the frame they actually saw,
            // not to a different frame that happens to arrive after the click.
            Interlocked.Increment(ref generation); confirmation.Reset(); advisor.Reset(); HideHighlight();
            if (noSplit.Checked)
            {
                string reason;
                if (!watching.Checked || currentObservation == null || lastFrameStart == 0 ||
                    MillisecondsSince(lastFrameStart) > MaxFrameAgeMs || !HasAccess() ||
                    !capture.Ready(Bounds, out reason) || !confirmation.Accept(currentObservation))
                {
                    noSplit.Checked = false; status.Text = "Нет свежих данных. Сначала проверьте стол."; return;
                }
                answer.Text = "Ожидание новых кадров";
            }
            else answer.Text = "Подсказки пока нет.";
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
            string current, invalid = null; Rectangle gameNow;
            IBlackjackCaptureLocation location = capture as IBlackjackCaptureLocation;
            if (MillisecondsSince(started) > MaxFrameAgeMs) invalid = "OCR дольше 1,5 с. Кадр устарел; используйте ручной ввод.";
            else if (Bounds != helper) invalid = "Оверлей перемещён. Ожидание нового кадра.";
            else if (!capture.Ready(Bounds, out current)) invalid = current;
            else if (location != null && (!location.TryGameBounds(Bounds, out gameNow) || gameNow != game))
                invalid = "Окно игры переместилось. Ожидание нового кадра.";
            if (invalid != null)
            {
                if (hadGameFocus) { hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false; }
                ClearLive(invalid); return;
            }
            if (unavailable)
            {
                watching.Checked = false; ClearLive(reason); return;
            }
            if (observation == null)
            { noSplit.Checked = false; ClearLive(reason); return; }
            lastFrameStart = started; currentObservation = observation;
            visibleHand.Text = "Дилер: " + (observation.Dealer ?? "?") + "\nВаша рука: " + HandText(observation.Hand);
            visibleButtons.Text = "Ещё: " + State(observation.Hit) + "; хватит: " + State(observation.Stand) +
                "\n×2: " + State(observation.Double) + "; Split: " + State(observation.Split);
            status.Text = observation.Note;
            noSplit.Enabled = observation.Signature != null && observation.Split == false;
            if (!noSplit.Enabled) noSplit.Checked = false;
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
