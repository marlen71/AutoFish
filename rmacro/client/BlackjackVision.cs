using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;

namespace RMacro
{
    // A rank sample is only the 26x21 glyph area, never a full screenshot.
    // The three built-in samples come from the supplied, redacted test frame.
    internal sealed class BlackjackRankLibrary
    {
        internal const int Width = 26, Height = 21, SampleSize = Width * Height;
        internal static readonly string[] Ranks = { "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" };
        private const int MaxSamplesPerRank = 8, MaxFileBytes = 100000;
        private readonly Dictionary<string, List<byte[]>> samples = new Dictionary<string, List<byte[]>>(StringComparer.Ordinal);
        private readonly string filePath;
        internal string Warning;
        internal bool CanSave = true;

        internal BlackjackRankLibrary(string settingsRoot)
        {
            if (String.IsNullOrEmpty(settingsRoot)) throw new ArgumentException("Недоступна папка настроек.");
            filePath = Path.Combine(settingsRoot, "BlackjackHelper", "vision-ranks-v1.txt");
            foreach (string rank in Ranks) samples.Add(rank, new List<byte[]>());
            AddBuiltin("8"); AddBuiltin("10"); AddBuiltin("Q");
            try { LoadCustom(); }
            catch (Exception ex)
            {
                // Do not overwrite a damaged or unreadable user file silently.
                CanSave = false;
                Warning = "Не удалось прочитать обученные образцы: " + ex.Message;
            }
        }

        private BlackjackRankLibrary(BlackjackRankLibrary other)
        {
            filePath = other.filePath; Warning = other.Warning; CanSave = other.CanSave;
            foreach (string rank in Ranks)
            {
                List<byte[]> values = new List<byte[]>();
                foreach (byte[] sample in other.samples[rank]) values.Add((byte[])sample.Clone());
                samples.Add(rank, values);
            }
        }
        internal BlackjackRankLibrary Clone() { return new BlackjackRankLibrary(this); }

        private void AddBuiltin(string rank)
        {
            string name = "BlackjackVision.rank_" + rank + ".png";
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidDataException("Отсутствует встроенный образец " + rank + ".");
                using (Bitmap bitmap = new Bitmap(stream))
                {
                    if (bitmap.Width != Width || bitmap.Height != Height) throw new InvalidDataException("Неверный встроенный образец " + rank + ".");
                    samples[rank].Add(BlackjackVision.Gray(bitmap, new Rectangle(0, 0, Width, Height)));
                }
            }
        }
        private void LoadCustom()
        {
            if (!File.Exists(filePath)) return;
            FileInfo info = new FileInfo(filePath);
            if (info.Length > MaxFileBytes) throw new InvalidDataException("Файл образцов слишком велик.");
            string[] lines = File.ReadAllLines(filePath, Encoding.ASCII);
            if (lines.Length == 0 || lines[0] != "BLACKJACK-VISION-1" || lines.Length > 1 + Ranks.Length * MaxSamplesPerRank)
                throw new InvalidDataException("Неизвестный формат образцов.");
            // Validate the whole file before adding any of its samples.
            List<KeyValuePair<string, byte[]>> parsed = new List<KeyValuePair<string, byte[]>>();
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                int separator = lines[i].IndexOf('|');
                if (separator <= 0) throw new InvalidDataException("Повреждена запись образца.");
                string rank = lines[i].Substring(0, separator);
                byte[] bytes;
                try { bytes = Convert.FromBase64String(lines[i].Substring(separator + 1)); }
                catch (FormatException) { throw new InvalidDataException("Повреждён образец карты."); }
                if (!samples.ContainsKey(rank) || !ValidSample(bytes)) throw new InvalidDataException("Некорректный образец карты.");
                int count; counts.TryGetValue(rank, out count); counts[rank] = ++count;
                if (count > MaxSamplesPerRank) throw new InvalidDataException("Слишком много образцов одного номинала.");
                parsed.Add(new KeyValuePair<string, byte[]>(rank, bytes));
            }
            foreach (KeyValuePair<string, byte[]> item in parsed) AddUnchecked(item.Key, item.Value);
        }

        private static bool ValidSample(byte[] value)
        {
            if (value == null || value.Length != SampleSize) return false;
            int minimum = 255, maximum = 0;
            foreach (byte b in value) { minimum = Math.Min(minimum, b); maximum = Math.Max(maximum, b); }
            return maximum - minimum >= 30;
        }
        private void AddUnchecked(string rank, byte[] value)
        {
            List<byte[]> group = samples[rank];
            foreach (byte[] existing in group) if (BlackjackVision.Similarity(existing, value) > 0.9995) return;
            if (group.Count >= MaxSamplesPerRank) group.RemoveAt(0);
            group.Add((byte[])value.Clone());
        }
        internal void Add(string rank, byte[] value)
        {
            if (!samples.ContainsKey(rank ?? "") || !ValidSample(value)) throw new ArgumentException("Проверьте номинал и изображение карты.");
            foreach (string other in Ranks)
                if (other != rank)
                    foreach (byte[] existing in samples[other])
                        if (BlackjackVision.Similarity(existing, value) > 0.995)
                            throw new ArgumentException("Образец слишком похож на уже сохранённый номинал " + other + ". Проверьте карты.");
            AddUnchecked(rank, value);
        }
        internal int KnownCount
        {
            get { int count = 0; foreach (string rank in Ranks) if (samples[rank].Count > 0) count++; return count; }
        }
        internal bool IsComplete { get { return CanSave && KnownCount == Ranks.Length; } }
        internal string Missing()
        {
            List<string> missing = new List<string>();
            foreach (string rank in Ranks) if (samples[rank].Count == 0) missing.Add(rank);
            return String.Join(", ", missing.ToArray());
        }
        internal string Match(byte[] candidate)
        {
            if (!ValidSample(candidate)) return null;
            string bestRank = null; double best = -2.0, second = -2.0;
            foreach (string rank in Ranks)
            {
                double current = -2.0;
                foreach (byte[] sample in samples[rank]) current = Math.Max(current, BlackjackVision.Similarity(candidate, sample));
                if (current > best) { second = best; best = current; bestRank = rank; }
                else if (current > second) second = current;
            }
            // Unmatched/ambiguous shapes must not become a guessed card.
            return best >= 0.95 && best - second >= 0.08 ? bestRank : null;
        }
        internal void Save()
        {
            if (!CanSave) throw new InvalidOperationException("Файл образцов недоступен; сначала устраните ошибку чтения.");
            string directory = Path.GetDirectoryName(filePath);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, ".vision-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new StreamWriter(stream, Encoding.ASCII))
                {
                    writer.WriteLine("BLACKJACK-VISION-1");
                    foreach (string rank in Ranks)
                        foreach (byte[] sample in samples[rank]) writer.WriteLine(rank + "|" + Convert.ToBase64String(sample));
                }
                if (File.Exists(filePath)) File.Replace(temporary, filePath, null);
                else File.Move(temporary, filePath);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class BlackjackObservation
    {
        internal bool IsPlayerTurn, Recognized, LibraryComplete;
        internal string Dealer, Note;
        internal string[] Player;
        internal bool? CanDouble, CanSplit;
        // Dealer first, then player cards in display order. No full frame kept.
        internal byte[][] Glyphs;
        internal string ObservedSignature
        {
            get
            {
                if (!IsPlayerTurn || !Recognized || String.IsNullOrEmpty(Dealer) || Player == null || Player.Length != 2 ||
                    String.IsNullOrEmpty(Player[0]) || String.IsNullOrEmpty(Player[1]) ||
                    !CanDouble.HasValue || !CanSplit.HasValue) return null;
                return Dealer + "|" + String.Join(",", Player) + "|" + CanDouble + "|" + CanSplit;
            }
        }
        internal string Signature { get { return LibraryComplete ? ObservedSignature : null; } }
    }

    // Requires two identical observations. A missing/invalid frame always
    // invalidates the previous hand immediately instead of reusing stale advice.
    internal sealed class BlackjackVisionStability
    {
        private string last;
        internal bool Accept(BlackjackObservation observation)
        {
            string current = observation == null ? null : observation.Signature;
            if (current == null) { last = null; return false; }
            bool stable = current == last; last = current; return stable;
        }
    }

    // A user's no-split confirmation applies only to the observed hand and
    // button states. A changed or uncertain observation requires re-confirming.
    internal sealed class BlackjackVisionConfirmation
    {
        private string confirmed;
        internal void Reset() { confirmed = null; }
        internal bool Accept(BlackjackObservation observation)
        {
            string current = observation == null || observation.CanSplit != false ? null : observation.ObservedSignature;
            if (current == null) { confirmed = null; return false; }
            if (confirmed == null) { confirmed = current; return true; }
            return current == confirmed;
        }
    }

    // Live advice is deliberately more restrictive than manual strategy:
    // every rank must be trained, both action states must be known, split must
    // not be available, the user must attest this is not a split hand, and two
    // consecutive frames must agree. Unverified inputs never reach strategy.
    internal sealed class BlackjackLiveAdvisor
    {
        private readonly BlackjackVisionStability stability = new BlackjackVisionStability();
        internal void Reset() { stability.Accept(null); }
        internal bool TryRecommend(BlackjackObservation observation, bool confirmedNoSplit, out string advice)
        {
            advice = null;
            if (!confirmedNoSplit || observation == null || observation.CanSplit != false)
            { Reset(); return false; }
            if (!stability.Accept(observation)) return false;
            try
            {
                BlackjackStrategy.Result hand = BlackjackStrategy.Recommend(observation.Player, observation.Dealer, false, false, false, false);
                if (hand.Bust) { advice = "ПЕРЕБОР"; return true; }
                if (hand.Natural) { advice = "BLACKJACK · ПРОВЕРЬТЕ РЕЗУЛЬТАТ"; return true; }
                HashSet<BlackjackStrategy.Move> moves = BlackjackStrategy.Possible(observation.Player, observation.Dealer,
                    observation.CanDouble, observation.CanSplit, null, false);
                if (moves.Count != 1) return false;
                foreach (BlackjackStrategy.Move move in moves) { advice = BlackjackStrategy.Label(move); return true; }
                return false;
            }
            catch (ArgumentException) { Reset(); return false; }
        }
    }

    internal static class BlackjackVision
    {
        private const int ReferenceWidth = 1568, ReferenceHeight = 882;
        private static readonly Rectangle DealerArea = new Rectangle(700, 125, 170, 75);
        private static readonly Rectangle PlayerArea = new Rectangle(630, 690, 310, 70);
        private static readonly Dictionary<string, byte[]> buttonTemplates = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        internal static byte[] Gray(Bitmap image, Rectangle region)
        {
            byte[] data = new byte[region.Width * region.Height]; int index = 0;
            for (int y = region.Top; y < region.Bottom; y++)
                for (int x = region.Left; x < region.Right; x++)
                {
                    Color c = image.GetPixel(x, y);
                    data[index++] = (byte)((77 * c.R + 150 * c.G + 29 * c.B) >> 8);
                }
            return data;
        }
        internal static double Similarity(byte[] first, byte[] second)
        {
            if (first == null || second == null || first.Length != second.Length || first.Length == 0) return -2;
            double sumA = 0, sumB = 0;
            for (int i = 0; i < first.Length; i++) { sumA += first[i]; sumB += second[i]; }
            double meanA = sumA / first.Length, meanB = sumB / first.Length, numerator = 0, normA = 0, normB = 0;
            for (int i = 0; i < first.Length; i++)
            {
                double a = first[i] - meanA, b = second[i] - meanB;
                numerator += a * b; normA += a * a; normB += b * b;
            }
            return normA < 1 || normB < 1 ? -2 : numerator / Math.Sqrt(normA * normB);
        }
        private static byte[] ButtonTemplate(string name)
        {
            lock (buttonTemplates)
            {
                byte[] found;
                if (buttonTemplates.TryGetValue(name, out found)) return found;
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BlackjackVision.button_" + name + ".png"))
                {
                    if (stream == null) throw new InvalidDataException("Отсутствует образец кнопки " + name + ".");
                    using (Bitmap image = new Bitmap(stream))
                    {
                        if (image.Width != 140 || image.Height != 31) throw new InvalidDataException("Неверный образец кнопки " + name + ".");
                        found = Gray(image, new Rectangle(0, 0, image.Width, image.Height));
                        buttonTemplates.Add(name, found); return found;
                    }
                }
            }
        }
        private static Bitmap Normalize(Bitmap image)
        {
            if (image == null || image.Width < 1280 || image.Height < 720 ||
                Math.Abs(image.Width / (double)image.Height - 16.0 / 9.0) > 0.02)
                throw new ArgumentException("Нужно видимое окно игры 16:9 не меньше 1280×720.");
            if (image.Width == ReferenceWidth && image.Height == ReferenceHeight) return new Bitmap(image);
            Bitmap result = new Bitmap(ReferenceWidth, ReferenceHeight, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(result))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(image, new Rectangle(0, 0, ReferenceWidth, ReferenceHeight),
                    0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }
            return result;
        }
        private static bool FindTurnButton(Bitmap image, out int dx, out int dy)
        {
            byte[] template = ButtonTemplate("hit"); double best = -2; dx = dy = 0;
            for (int y = -3; y <= 3; y++)
                for (int x = -4; x <= 4; x++)
                {
                    byte[] candidate = Gray(image, new Rectangle(640 + x, 776 + y, 140, 31));
                    double score = Similarity(candidate, template);
                    if (score > best) { best = score; dx = x; dy = y; }
                }
            return best >= 0.90;
        }
        private static double ButtonRedFraction(Bitmap image, int x, int y)
        {
            int red = 0, total = 0;
            // Away from the text and rounded corners. Red alone never proves
            // that a disabled button is present or identifies its label.
            for (int yy = y + 3; yy < y + 12; yy++)
                for (int xx = x + 5; xx < x + 135; xx++)
                {
                    Color c = image.GetPixel(xx, yy); total++;
                    if (c.R >= 145 && c.R - c.G >= 65 && c.R - c.B >= 45) red++;
                }
            return red / (double)total;
        }
        private static bool ButtonMatches(Bitmap image, string name, int x, int y, double threshold)
        {
            return Similarity(Gray(image, new Rectangle(x, y, 140, 31)), ButtonTemplate(name)) >= threshold;
        }
        private static bool? DoubleState(Bitmap image, int x, int y)
        {
            // The only provided double example is enabled. A missing, hidden,
            // covered, different-language or disabled control is UNKNOWN.
            if (ButtonRedFraction(image, x, y) >= 0.90 && ButtonMatches(image, "double", x, y, 0.90)) return true;
            return null;
        }
        private static bool? SplitState(Bitmap image, int x, int y)
        {
            double red = ButtonRedFraction(image, x, y);
            // Treat even an unverified red region as a possible split: it can
            // only disable live advice. Do not mistake occlusion for 'no'.
            if (red >= 0.90) return true;
            if (red <= 0.03 && ButtonMatches(image, "split_disabled", x, y, 0.90)) return false;
            return null;
        }
        private static bool White(Color c) { return c.R >= 205 && c.G >= 205 && c.B >= 205; }
        private static List<Rectangle> FindCards(Bitmap image, Rectangle area)
        {
            int width = area.Width, height = area.Height, length = width * height;
            bool[] mask = new bool[length], visited = new bool[length];
            int[] queue = new int[length];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                mask[y * width + x] = White(image.GetPixel(area.X + x, area.Y + y));
            List<Rectangle> result = new List<Rectangle>();
            for (int i = 0; i < length; i++)
            {
                if (!mask[i] || visited[i]) continue;
                int head = 0, tail = 0, minX = width, minY = height, maxX = 0, maxY = 0;
                queue[tail++] = i; visited[i] = true;
                while (head < tail)
                {
                    int current = queue[head++], x = current % width, y = current / width;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    if (x > 0) AddNeighbour(current - 1, mask, visited, queue, ref tail);
                    if (x + 1 < width) AddNeighbour(current + 1, mask, visited, queue, ref tail);
                    if (y > 0) AddNeighbour(current - width, mask, visited, queue, ref tail);
                    if (y + 1 < height) AddNeighbour(current + width, mask, visited, queue, ref tail);
                }
                int w = maxX - minX + 1, h = maxY - minY + 1;
                if (w >= 29 && w <= 36 && h >= 48 && h <= 56 && tail >= 250)
                    result.Add(new Rectangle(area.X + minX, area.Y + minY, w, h));
            }
            result.Sort(delegate(Rectangle a, Rectangle b) { return a.X.CompareTo(b.X); });
            return result;
        }
        private static void AddNeighbour(int value, bool[] mask, bool[] visited, int[] queue, ref int tail)
        { if (mask[value] && !visited[value]) { visited[value] = true; queue[tail++] = value; } }
        private static bool Aligned(List<Rectangle> cards)
        {
            if (cards.Count != 2 || Math.Abs(cards[0].Y - cards[1].Y) > 4) return false;
            int gap = cards[1].Left - cards[0].Right;
            return gap >= 1 && gap <= 18;
        }
        private static bool LooksLikeBack(Bitmap image, Rectangle card)
        {
            int red = 0, white = 0, total = 0;
            for (int y = card.Top + 3; y < card.Bottom - 3; y++)
                for (int x = card.Left + 3; x < card.Right - 3; x++)
                {
                    Color c = image.GetPixel(x, y); total++;
                    if (c.R > 125 && c.R - c.G > 50 && c.R - c.B > 35) red++;
                    if (White(c)) white++;
                }
            return total > 0 && red / (double)total >= 0.25 && white / (double)total >= 0.03;
        }
        private static byte[] Glyph(Bitmap image, Rectangle card)
        {
            using (Bitmap scaled = new Bitmap(32, 52, PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(scaled))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(image, new Rectangle(0, 0, 32, 52), card, GraphicsUnit.Pixel);
                return Gray(scaled, new Rectangle(3, 4, BlackjackRankLibrary.Width, BlackjackRankLibrary.Height));
            }
        }
        internal static BlackjackObservation Read(Bitmap source, BlackjackRankLibrary library)
        {
            if (library == null) throw new ArgumentNullException("library");
            BlackjackObservation result = new BlackjackObservation { Note = "Ход не виден. Ожидаем игру." };
            using (Bitmap image = Normalize(source))
            {
                int dx, dy;
                if (!FindTurnButton(image, out dx, out dy) ||
                    ButtonRedFraction(image, 789 + dx, 776 + dy) < 0.90 ||
                    !ButtonMatches(image, "stand", 789 + dx, 776 + dy, 0.90)) return result;
                result.IsPlayerTurn = true;
                List<Rectangle> player = FindCards(image, PlayerArea), dealer = FindCards(image, DealerArea);
                if (!Aligned(player) || !Aligned(dealer) || !LooksLikeBack(image, dealer[1]))
                {
                    result.Note = "Неизвестная раскладка: нужны две карты игрока и одна открытая карта дилера. Проверьте вручную.";
                    return result;
                }
                result.Glyphs = new byte[][] { Glyph(image, dealer[0]), Glyph(image, player[0]), Glyph(image, player[1]) };
                result.Dealer = library.Match(result.Glyphs[0]);
                result.Player = new string[] { library.Match(result.Glyphs[1]), library.Match(result.Glyphs[2]) };
                result.Recognized = result.Dealer != null && result.Player[0] != null && result.Player[1] != null;
                result.LibraryComplete = library.IsComplete;
                result.CanDouble = DoubleState(image, 640 + dx, 816 + dy);
                result.CanSplit = SplitState(image, 789 + dx, 816 + dy);
                if (!String.IsNullOrEmpty(library.Warning)) result.Note = library.Warning;
                else if (!result.Recognized) result.Note = "Не все карты распознаны. Нужна проверка и обучение.";
                else if (!library.IsComplete) result.Note = "Распознавание предварительное: не обучены " + library.Missing() + ".";
                else result.Note = "Карты распознаны. Проверьте их и правила стола.";
                return result;
            }
        }
    }
}
