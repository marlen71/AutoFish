using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace RMacro
{
    // Optional, read-only preview. The compact window can stay beside the
    // game; it never sends input or reads process memory. Manual mode is the
    // existing product form, not a second strategy implementation.
    internal sealed class BlackjackVisionForm : Form
    {
        private const int MaxFrameAgeMs = 1500;
        private readonly Func<bool> authorized;
        private readonly IBlackjackCaptureSource capture;
        private int revoked, generation, scanBusy;
        private readonly ManualResetEvent drained = new ManualResetEvent(true);
        private readonly System.Windows.Forms.Timer timer;
        private readonly CheckBox watching, noSplit;
        private readonly Label status, visibleCards, visibleButtons, answer, libraryInfo;
        private readonly BlackjackLiveAdvisor advisor = new BlackjackLiveAdvisor();
        private readonly BlackjackVisionConfirmation confirmation = new BlackjackVisionConfirmation();
        private BlackjackRankLibrary library;
        private BlackjackObservation trainingSnapshot;
        private DateTime trainingTime;
        private long lastFrameStart, lastProcessedStart;
        private bool hadGameFocus, pausedByMinimize;
        private BlackjackForm manualForm;

        internal BlackjackVisionForm(string settingsRoot, Func<bool> authorized)
            : this(settingsRoot, authorized, new WindowsBlackjackCaptureSource()) { }

        internal BlackjackVisionForm(string settingsRoot, Func<bool> authorized, IBlackjackCaptureSource capture)
        {
            if (authorized == null) throw new ArgumentNullException("authorized");
            if (capture == null) throw new ArgumentNullException("capture");
            this.authorized = authorized; this.capture = capture;
            library = new BlackjackRankLibrary(settingsRoot);
            Text = "BlackJack Helper — просмотр"; Name = "blackjackVisionForm";
            StartPosition = FormStartPosition.Manual; ClientSize = new Size(430, 502);
            MinimumSize = new Size(446, 541); BackColor = Color.FromArgb(23, 25, 30); ForeColor = Color.White;
            Font = new Font("Segoe UI", 10F); TopMost = true; AutoScaleMode = AutoScaleMode.Font;
            Label title = AddLabel("BLACKJACK · ЭКРАН (ЭКСПЕРИМЕНТ)", 14, 10, 400, 27);
            title.Font = new Font(Font, FontStyle.Bold);
            AddLabel("Только чтение. Никаких нажатий и ставок.", 14, 39, 400, 23);
            watching = new CheckBox(); watching.Name = "visionWatching"; watching.Text = "Включить просмотр окна GTA5";
            watching.SetBounds(14, 69, 395, 27); Controls.Add(watching); watching.CheckedChanged += WatchingChanged;
            status = AddLabel("Просмотр выключен.", 14, 99, 400, 43); status.Name = "visionStatus";
            visibleCards = AddLabel("Дилер: —     Ваши карты: —", 14, 145, 400, 26); visibleCards.Name = "visionCards";
            visibleButtons = AddLabel("Взять/Хватит: —; ×2: —; Сплит: —", 14, 173, 400, 27); visibleButtons.Name = "visionButtons";
            noSplit = new CheckBox(); noSplit.Name = "visionNoSplit";
            noSplit.Text = "Я проверил: это не рука после разделения";
            noSplit.SetBounds(14, 203, 400, 31); Controls.Add(noSplit);
            noSplit.CheckedChanged += delegate { confirmation.Reset(); advisor.Reset(); answer.Text = "Ожидание нового кадра."; };
            answer = AddLabel("Подсказки пока нет.", 14, 240, 400, 45); answer.Name = "visionAdvice";
            answer.Font = new Font(Font, FontStyle.Bold);
            libraryInfo = AddLabel("", 14, 292, 400, 43); libraryInfo.Name = "visionLibrary";
            Button train = AddButton("Обучить по кадру", 14, 342, 188, 32); train.Name = "visionTrain"; train.Click += Train;
            Button manual = AddButton("Ручной ввод", 211, 342, 188, 32); manual.Name = "visionManual"; manual.Click += Manual;
            CheckBox top = new CheckBox(); top.Text = "Поверх окон"; top.Checked = true; top.SetBounds(14, 383, 180, 26); Controls.Add(top);
            top.CheckedChanged += delegate { TopMost = top.Checked; };
            AddLabel("Сверяйте все карты и кнопки. Split и 3+ карты — вручную.\n4–8 колод, S17, дилер заранее проверил Blackjack.\nПравила стола могут отличаться; выигрыш не гарантирован.", 14, 416, 405, 76);
            timer = new System.Windows.Forms.Timer(); timer.Interval = 300; timer.Tick += Tick;
            Shown += delegate
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                Location = new Point(Math.Max(area.Left, area.Right - Width - 12), area.Top + 12);
                RefreshLibrary(); timer.Start();
            };
            FormClosing += delegate { StopLive(); };
        }
        private Label AddLabel(string text, int x, int y, int width, int height)
        { Label label = new Label(); label.Text = text; label.SetBounds(x, y, width, height); Controls.Add(label); return label; }
        private Button AddButton(string text, int x, int y, int width, int height)
        { Button button = new Button(); button.Text = text; button.ForeColor = Color.Black; button.SetBounds(x, y, width, height); Controls.Add(button); return button; }
        private bool HasAccess() { return Interlocked.CompareExchange(ref revoked, 0, 0) == 0 && authorized(); }
        private void RefreshLibrary()
        {
            libraryInfo.Text = !String.IsNullOrEmpty(library.Warning) ? library.Warning :
                "Обучено номиналов: " + library.KnownCount + "/13. " +
                (library.IsComplete ? "Проверьте каждую карту." : "Не хватает: " + library.Missing());
        }
        private void WatchingChanged(object sender, EventArgs args)
        {
            Interlocked.Increment(ref generation); hadGameFocus = false; noSplit.Checked = false;
            ClearLive(watching.Checked ? "Переключитесь в окно GTA5; оно должно быть видно." : "Просмотр выключен.");
        }
        private void ClearLive(string reason)
        {
            confirmation.Reset(); advisor.Reset(); lastFrameStart = 0;
            status.Text = reason; visibleCards.Text = "Дилер: —     Ваши карты: —";
            visibleButtons.Text = "Взять/Хватит: —; ×2: —; Сплит: —"; answer.Text = "Подсказки пока нет.";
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
            if (!HasAccess()) { ClearLive("Доступ завершён."); return; }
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
                if (hadGameFocus)
                { hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false; }
                ClearLive(reason); return;
            }
            hadGameFocus = true;
            if (lastFrameStart != 0 && MillisecondsSince(lastFrameStart) > MaxFrameAgeMs)
            {
                noSplit.Checked = false; Interlocked.Increment(ref generation);
                ClearLive("Кадр устарел. Ожидание нового изображения.");
            }
            if (Interlocked.CompareExchange(ref scanBusy, 1, 0) != 0) return;
            int epoch = Interlocked.CompareExchange(ref generation, 0, 0);
            Rectangle helper = Bounds; BlackjackRankLibrary rankSnapshot = library.Clone();
            long started = Stopwatch.GetTimestamp(); drained.Reset();
            bool queued = ThreadPool.QueueUserWorkItem(delegate
            {
                BlackjackObservation observation = null; string message = "Кадр не получен.";
                try
                {
                    if (HasAccess())
                    {
                        Bitmap frame;
                        if (capture.TryCapture(helper, out frame, out message))
                            using (frame) { if (HasAccess()) observation = BlackjackVision.Read(frame, rankSnapshot); }
                    }
                }
                catch (Exception) { message = "Не удалось распознать кадр. Проверьте игру вручную."; }
                try
                {
                    if (Interlocked.CompareExchange(ref revoked, 0, 0) == 0 && IsHandleCreated && !IsDisposed)
                    {
                        BlackjackObservation result = observation; string note = message;
                        BeginInvoke((MethodInvoker)delegate { AcceptFrame(epoch, started, helper, result, note); });
                    }
                }
                catch (InvalidOperationException) { }
                finally { drained.Set(); Interlocked.Exchange(ref scanBusy, 0); }
            });
            if (!queued) { drained.Set(); Interlocked.Exchange(ref scanBusy, 0); ClearLive("Не удалось запустить просмотр."); }
        }
        private void AcceptFrame(int epoch, long started, Rectangle helperAtCapture, BlackjackObservation observation, string reason)
        {
            if (IsDisposed || !watching.Checked || !HasAccess() || epoch != Interlocked.CompareExchange(ref generation, 0, 0) ||
                started <= lastProcessedStart) return;
            lastProcessedStart = started;
            string current;
            if (MillisecondsSince(started) > MaxFrameAgeMs || Bounds != helperAtCapture ||
                !capture.Ready(Bounds, out current))
            {
                if (hadGameFocus) { hadGameFocus = false; Interlocked.Increment(ref generation); noSplit.Checked = false; }
                ClearLive("Кадр устарел или игра потеряла фокус."); return;
            }
            if (observation == null || !observation.IsPlayerTurn)
            { noSplit.Checked = false; ClearLive(observation == null ? reason : observation.Note); return; }
            lastFrameStart = started;
            if (observation.Glyphs != null)
            { trainingSnapshot = observation; trainingTime = DateTime.Now; }
            if (observation.Glyphs == null || observation.CanSplit != false)
            {
                noSplit.Checked = false;
                if (observation.CanSplit == true) observation.Note = "Возможно разделение: авто-подсказка отключена. Проверьте вручную.";
            }
            if (noSplit.Checked && !confirmation.Accept(observation))
            {
                noSplit.Checked = false;
                if (observation.ObservedSignature != null)
                    observation.Note = "Карты или кнопки изменились. Проверьте раздачу и подтвердите снова.";
            }
            status.Text = observation.Note;
            visibleCards.Text = "Дилер: " + Display(observation.Dealer) + "     Ваши карты: " +
                (observation.Player == null ? "?" : Display(observation.Player[0]) + " " + Display(observation.Player[1]));
            visibleButtons.Text = "Взять/Хватит: да; ×2: " + State(observation.CanDouble, false) + "; Сплит: " + State(observation.CanSplit, true);
            string recommendation;
            if (advisor.TryRecommend(observation, noSplit.Checked, out recommendation))
                answer.Text = "ОРИЕНТИР: " + recommendation + "\nСверьте карты, кнопки и правила!";
            else if (!observation.Recognized) answer.Text = "Не все карты распознаны — проверьте вручную.";
            else if (!observation.LibraryComplete) answer.Text = "Авто-подсказка после обучения всех номиналов.";
            else if (!observation.CanDouble.HasValue || !observation.CanSplit.HasValue) answer.Text = "Состояние кнопок неясно — проверьте вручную.";
            else if (observation.CanSplit != false) answer.Text = "Разделение: используйте ручной ввод.";
            else if (!noSplit.Checked) answer.Text = "Подтвердите, что рука не после разделения.";
            else answer.Text = "Ожидаем повторного кадра.";
        }
        private static string Display(string rank) { return String.IsNullOrEmpty(rank) ? "?" : rank; }
        private static string State(bool? value, bool split)
        { return !value.HasValue ? "?" : value.Value ? (split ? "возможно" : "да") : "нет"; }

        private void Train(object sender, EventArgs args)
        {
            if (!HasAccess()) return;
            if (trainingSnapshot == null || trainingSnapshot.Glyphs == null)
            { MessageBox.Show(this, "Сначала включите просмотр и дождитесь кадра с двумя картами игрока."); return; }
            if (!library.CanSave) { MessageBox.Show(this, library.Warning); return; }
            bool resume = watching.Checked; watching.Checked = false;
            using (BlackjackTrainingForm form = new BlackjackTrainingForm(library, trainingSnapshot.Glyphs, trainingTime, HasAccess))
                if (form.ShowDialog(this) == DialogResult.OK && HasAccess()) { library = form.TrainedLibrary; RefreshLibrary(); }
            if (resume && HasAccess()) watching.Checked = true;
        }
        private void Manual(object sender, EventArgs args)
        {
            if (!HasAccess()) return;
            bool resume = watching.Checked; watching.Checked = false;
            BlackjackObservation sample = trainingSnapshot;
            bool useSample = sample != null && sample.Recognized && sample.CanDouble == true && sample.CanSplit == false &&
                (DateTime.Now - trainingTime).TotalSeconds <= 15;
            if (useSample)
            {
                string question = "Последний кадр: " + trainingTime.ToString("HH:mm:ss") + ".\nДилер: " + sample.Dealer +
                    "; ваши карты: " + String.Join(" ", sample.Player) + ".\nУдвоение доступно; разделение недоступно.\n\n" +
                    "Вы проверили эти данные на столе и это НЕ рука после разделения?\n" +
                    "Да — перенести данные. Нет — открыть пустую форму.";
                useSample = MessageBox.Show(this, question, "Проверка кадра", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }
            using (BlackjackForm form = new BlackjackForm(HasAccess))
            {
                manualForm = form;
                form.StartPosition = FormStartPosition.Manual;
                Rectangle area = Screen.FromControl(this).WorkingArea;
                form.Location = new Point(Math.Max(area.Left, area.Right - form.Width - 12), area.Top + 8);
                if (useSample && HasAccess())
                {
                    ((ComboBox)form.Controls.Find("blackjackDealer", false)[0]).SelectedItem = sample.Dealer;
                    ((TextBox)form.Controls.Find("blackjackCards", false)[0]).Text = String.Join(" ", sample.Player);
                    ((ComboBox)form.Controls.Find("blackjackDouble", false)[0]).SelectedIndex = 1;
                    ((ComboBox)form.Controls.Find("blackjackSplit", false)[0]).SelectedIndex = 2;
                }
                if (HasAccess()) form.ShowDialog(this);
                manualForm = null;
            }
            if (resume && HasAccess()) watching.Checked = true;
        }
        private void StopLive()
        {
            if (timer != null) timer.Stop();
            Interlocked.Increment(ref generation); advisor.Reset();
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
