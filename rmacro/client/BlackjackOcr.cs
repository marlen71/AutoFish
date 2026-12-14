using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RMacro
{
    // Coordinates from the user's 1920 x 1080 PowerShell prototype. These are
    // relative to the visible GTA5 client area, not absolute desktop pixels.
    internal static class BlackjackOcrLayout
    {
        internal const int Width = 1920, Height = 1080;
        internal static readonly Rectangle DealerText = new Rectangle(700, 20, 540, 155);
        internal static readonly Rectangle DealerCard = new Rectangle(898, 50, 124, 132);
        // The original script requested 330 pixels from y=760; clamp it to 1080.
        internal static readonly Rectangle HandText = new Rectangle(520, 760, 900, 320);
        internal static readonly Rectangle Hit = new Rectangle(853, 952, 140, 40);
        internal static readonly Rectangle Stand = new Rectangle(1033, 952, 130, 40);
        internal static readonly Rectangle Double = new Rectangle(853, 1000, 140, 40);
        internal static readonly Rectangle Split = new Rectangle(1033, 1000, 130, 40);

        internal static Rectangle OnScreen(Rectangle game, Rectangle part)
        {
            int left = game.Left + (int)Math.Floor(part.Left * game.Width / (double)Width);
            int top = game.Top + (int)Math.Floor(part.Top * game.Height / (double)Height);
            int right = game.Left + (int)Math.Ceiling(part.Right * game.Width / (double)Width);
            int bottom = game.Top + (int)Math.Ceiling(part.Bottom * game.Height / (double)Height);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }
        internal static Rectangle ForMove(BlackjackStrategy.Move move)
        {
            switch (move)
            {
                case BlackjackStrategy.Move.Hit: return Hit;
                case BlackjackStrategy.Move.Stand: return Stand;
                case BlackjackStrategy.Move.Double: return Double;
                default: return Rectangle.Empty;
            }
        }
        internal static Bitmap Normalize(Bitmap frame)
        {
            if (frame == null || frame.Width < 1280 || frame.Height < 720 ||
                Math.Abs(frame.Width / (double)frame.Height - 16.0 / 9.0) > 0.02)
                throw new ArgumentException("Нужно видимое окно GTA5 16:9 не меньше 1280×720.");
            Bitmap result = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(frame, new Rectangle(0, 0, Width, Height));
            }
            return result;
        }
    }

    internal sealed class BlackjackOcrWord
    {
        internal string Text;
        // All word coordinates are in the normalized 1920 x 1080 frame.
        internal Rectangle Bounds;
    }
    internal sealed class BlackjackOcrDocument
    {
        internal string Text = "";
        internal readonly List<BlackjackOcrWord> Words = new List<BlackjackOcrWord>();
    }
    internal interface IBlackjackOcrTextReader
    {
        BlackjackOcrDocument Recognize(Bitmap normalized, Rectangle area, int scale, bool enhance);
    }

    internal sealed class BlackjackOcrHand
    {
        internal int Total;
        // null means the table did not establish hard versus soft.
        internal bool? Soft;
    }
    internal sealed class BlackjackOcrObservation
    {
        internal string Dealer, Note;
        internal BlackjackOcrHand Hand;
        internal bool MultipleHands;
        internal bool? Hit, Stand, Double, Split;
        internal bool IsPlayerTurn { get { return Hit == true && Stand == true; } }
        internal string Signature
        {
            get
            {
                if (!IsPlayerTurn || MultipleHands || Hand == null || String.IsNullOrEmpty(Dealer) ||
                    !Double.HasValue || !Split.HasValue) return null;
                return Dealer + "|" + Hand.Total.ToString(CultureInfo.InvariantCulture) + "|" +
                    (Hand.Soft.HasValue ? (Hand.Soft.Value ? "soft" : "hard") : "unknown") + "|" +
                    Double.Value + "|" + Split.Value;
            }
        }
    }

    internal static class BlackjackOcrParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private const string DealerLabel = @"(?<![\p{L}\p{N}])(?:рук(?:а|и)?\s+дилера|дилер(?:а)?(?:\s+рук(?:а|и)?)?)(?![\p{L}\p{N}])";
        private static readonly Regex DealerLabelPattern = new Regex(DealerLabel, Options);
        private static readonly Regex DealerPattern = new Regex(
            DealerLabel + @"\s*[:=\-]?\s*(?<rank>10|11|[2-9AАKКQДJВ])(?=$|[^\p{L}\p{N}/|])", Options);
        private static readonly Regex HandPattern = new Regex(
            @"(?<![\p{L}\p{N}])(?:(?<who>ваша|левая|правая)\s+)?рук(?:а|и)?\s*[:=\-]?\s*(?<low>[0-9]{1,2})(?:\s*[/|]\s*(?<high>[0-9]{1,2}))?(?![0-9])", Options);
        private static readonly Regex SplitPattern = new Regex(@"(?<!\p{L})(?:левая|правая)\s+рук", Options);
        private static readonly Regex ResultPattern = new Regex(@"выигр|проигр|ничь|подсч[её]т|\bpush\b", Options);

        internal enum ParseState { Missing, Found, Ambiguous }
        internal static string Rank(string text, bool dealerTotal)
        {
            string v = (text ?? "").Trim().ToUpperInvariant();
            if (v == "A" || v == "А" || (dealerTotal && v == "11")) return "A";
            if (v == "10" || v == "K" || v == "К" || v == "Q" || v == "Д" || v == "J" || v == "В") return "10";
            if (v.Length == 1 && v[0] >= '2' && v[0] <= '9') return v;
            return null;
        }
        internal static ParseState Dealer(string text, out string value)
        {
            value = null; bool seen = false;
            foreach (Match match in DealerPattern.Matches(text ?? ""))
            {
                string rank = Rank(match.Groups["rank"].Value, true);
                if (rank == null) continue;
                // Do not accept an unfinished or multi-valued dealer total.
                string tail = (text ?? "").Substring(match.Index + match.Length);
                if (Regex.IsMatch(tail, @"^\s*[/|]")) { value = null; return ParseState.Ambiguous; }
                if (seen && value != rank) { value = null; return ParseState.Ambiguous; }
                value = rank; seen = true;
            }
            // An unreadable or out-of-range labelled value must not fall back
            // to a different card while the table is in a conflicting state.
            if (DealerLabelPattern.Matches(text ?? "").Count != DealerPattern.Matches(text ?? "").Count)
            { value = null; return ParseState.Ambiguous; }
            return seen ? ParseState.Found : ParseState.Missing;
        }
        internal static string DealerCard(BlackjackOcrDocument doc)
        {
            if (doc == null) return null;
            string result = null; int count = 0;
            foreach (BlackjackOcrWord word in doc.Words)
            {
                if (word == null || word.Bounds.Height < 16 || !BlackjackOcrLayout.DealerCard.Contains(word.Bounds)) continue;
                string rank = Rank(word.Text, false);
                if (rank == null) continue;
                result = rank; count++;
            }
            // A single unambiguous rank only; never select the largest text from
            // conflicting cards as the original heuristic did.
            return count == 1 ? result : null;
        }
        internal static BlackjackOcrHand Hand(string text, out bool multiple)
        {
            string input = text ?? "";
            multiple = SplitPattern.IsMatch(input);
            MatchCollection matches = HandPattern.Matches(input);
            if (matches.Count != 1) { if (matches.Count > 1) multiple = true; return null; }
            Match match = matches[0];
            if (match.Groups["who"].Success && !String.Equals(match.Groups["who"].Value, "ваша", StringComparison.OrdinalIgnoreCase))
                multiple = true;
            if (multiple) return null;
            int low;
            if (!Int32.TryParse(match.Groups["low"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out low)) return null;
            string rest = input.Substring(match.Index + match.Length);
            if (Regex.IsMatch(rest, @"^\s*[/|]")) return null; // incomplete soft total
            int lineEnd = rest.IndexOfAny(new char[] { '\r', '\n' });
            string lineTail = lineEnd < 0 ? rest : rest.Substring(0, lineEnd);
            Match stake = Regex.Match(lineTail, @"ставк", Options);
            if (stake.Success) lineTail = lineTail.Substring(0, stake.Index);
            if (Regex.IsMatch(lineTail, @"(?<!\d)\d+(?!\d)")) return null;
            bool saysSoft = Regex.IsMatch(lineTail, @"мягк|\bsoft\b", Options);
            bool saysHard = Regex.IsMatch(lineTail, @"ж[её]стк|тв[её]рд|\bhard\b", Options);
            if (saysSoft && saysHard) return null;
            if (match.Groups["high"].Success)
            {
                int high;
                if (!Int32.TryParse(match.Groups["high"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out high) ||
                    low < 2 || high < 12 || high > 21 || high - low != 10 || saysHard) return null;
                return new BlackjackOcrHand { Total = high, Soft = true };
            }
            if (low < 4 || low > 21 || (saysSoft && low < 12)) return null;
            return new BlackjackOcrHand { Total = low, Soft = saysSoft ? (bool?)true : saysHard || low < 12 ? (bool?)false : null };
        }
        internal static bool HasResult(string text) { return ResultPattern.IsMatch(text ?? ""); }
    }

    internal static class BlackjackOcrButtons
    {
        private static bool IsLabel(string action, string text)
        {
            string value = (text ?? "").Trim().ToLowerInvariant().Replace('ё', 'е');
            if (action == "hit") return value == "еще" || value == "еше" || value == "ещ";
            if (action == "stand") return value.StartsWith("хват", StringComparison.Ordinal) || value == "хатит";
            if (action == "double") return value.StartsWith("удв", StringComparison.Ordinal) || value.StartsWith("дво", StringComparison.Ordinal);
            if (action == "split") return value.StartsWith("разб", StringComparison.Ordinal);
            return false;
        }
        internal static BlackjackOcrWord Find(BlackjackOcrDocument doc, string action, Rectangle area)
        {
            if (doc == null) return null;
            BlackjackOcrWord found = null;
            foreach (BlackjackOcrWord word in doc.Words)
            {
                if (word == null || !area.Contains(word.Bounds) || !IsLabel(action, word.Text)) continue;
                if (found != null) return null;
                found = word;
            }
            return found;
        }
        internal static bool? Brightness(Bitmap frame, BlackjackOcrWord word, Rectangle button)
        {
            if (frame == null || word == null || !button.Contains(word.Bounds) || word.Bounds.Width < 6 || word.Bounds.Height < 5 ||
                !new Rectangle(0, 0, frame.Width, frame.Height).Contains(word.Bounds)) return null;
            int[] histogram = new int[256]; int count = 0;
            for (int y = word.Bounds.Top; y < word.Bounds.Bottom; y++)
                for (int x = word.Bounds.Left; x < word.Bounds.Right; x++)
                {
                    Color p = frame.GetPixel(x, y);
                    histogram[(299 * p.R + 587 * p.G + 114 * p.B) / 1000]++; count++;
                }
            int median = Percentile(histogram, count, 50), high = Percentile(histogram, count, 95);
            // A word must have real contrast; a white overlay or a blank region
            // cannot turn a button on or off. In-between values are unknown.
            if (high >= 205 && high - median >= 35) return true;
            if (high >= 75 && high <= 165 && high - median >= 20) return false;
            return null;
        }
        private static int Percentile(int[] histogram, int count, int percentage)
        {
            int threshold = (count * percentage + 99) / 100, sum = 0;
            for (int i = 0; i < histogram.Length; i++) { sum += histogram[i]; if (sum >= threshold) return i; }
            return 255;
        }
    }

    internal sealed class BlackjackOcrTableReader
    {
        private readonly IBlackjackOcrTextReader reader;
        internal BlackjackOcrTableReader(IBlackjackOcrTextReader reader)
        { if (reader == null) throw new ArgumentNullException("reader"); this.reader = reader; }
        private bool? Button(Bitmap frame, BlackjackOcrDocument bottom, string name, Rectangle area)
        {
            BlackjackOcrWord word = BlackjackOcrButtons.Find(bottom, name, area);
            if (word == null)
            {
                // A dim disabled label may be absent in the ordinary scan.
                // Contrast enhancement only helps OCR locate it; its brightness
                // is always measured in the unmodified frame.
                BlackjackOcrDocument enhanced = reader.Recognize(frame, area, 4, true);
                word = BlackjackOcrButtons.Find(enhanced, name, area);
            }
            return BlackjackOcrButtons.Brightness(frame, word, area);
        }
        internal BlackjackOcrObservation Read(Bitmap captured)
        {
            using (Bitmap frame = BlackjackOcrLayout.Normalize(captured))
            {
                BlackjackOcrDocument top = reader.Recognize(frame, BlackjackOcrLayout.DealerText, 3, false);
                BlackjackOcrDocument bottom = reader.Recognize(frame, BlackjackOcrLayout.HandText, 2, false);
                BlackjackOcrObservation result = new BlackjackOcrObservation();
                string dealer; BlackjackOcrParser.ParseState state = BlackjackOcrParser.Dealer(top == null ? null : top.Text, out dealer);
                if (state == BlackjackOcrParser.ParseState.Missing)
                    dealer = BlackjackOcrParser.DealerCard(reader.Recognize(frame, BlackjackOcrLayout.DealerCard, 4, false));
                result.Dealer = dealer;
                bool multiple;
                result.Hand = BlackjackOcrParser.Hand(bottom == null ? null : bottom.Text, out multiple);
                result.MultipleHands = multiple;
                if (BlackjackOcrParser.HasResult((top == null ? "" : top.Text) + " " + (bottom == null ? "" : bottom.Text)))
                { result.Note = "Раздача завершена или результат неясен."; return result; }
                result.Hit = Button(frame, bottom, "hit", BlackjackOcrLayout.Hit);
                result.Stand = Button(frame, bottom, "stand", BlackjackOcrLayout.Stand);
                result.Double = Button(frame, bottom, "double", BlackjackOcrLayout.Double);
                result.Split = Button(frame, bottom, "split", BlackjackOcrLayout.Split);
                result.Note = multiple ? "Возможен Split: используйте ручной ввод." :
                    result.Dealer == null || result.Hand == null ? "Не удалось однозначно прочитать дилера или сумму руки." :
                    !result.IsPlayerTurn ? "Кнопки хода не подтверждены." :
                    !result.Double.HasValue || !result.Split.HasValue ? "Состояние кнопок неясно — проверьте вручную." :
                    result.Split.Value ? "Возможно разделение: используйте ручной ввод." :
                    "Данные OCR предварительные; сверяйте их со столом.";
                return result;
            }
        }
    }

    // Confirmation is tied to the OCR-observed total, dealer and buttons. The
    // screenshot does not prove the actual cards or rule out all split layouts.
    internal sealed class BlackjackOcrConfirmation
    {
        private string confirmed;
        internal void Reset() { confirmed = null; }
        internal bool Accept(BlackjackOcrObservation observation)
        {
            string signature = observation == null || observation.Split != false ? null : observation.Signature;
            if (signature == null) { confirmed = null; return false; }
            if (confirmed == null) { confirmed = signature; return true; }
            return confirmed == signature;
        }
    }
    internal sealed class BlackjackOcrAdvisor
    {
        private string previous;
        internal bool AmbiguousSoft { get; private set; }
        internal void Reset() { previous = null; AmbiguousSoft = false; }
        private static BlackjackStrategy.Move ForTotal(int total, bool soft, string dealer, bool canDouble)
        {
            string[] cards;
            if (soft)
                cards = new string[] { "A", total == 12 ? "A" : (total - 11).ToString(CultureInfo.InvariantCulture) };
            else if (total < 12)
                cards = new string[] { "2", (total - 2).ToString(CultureInfo.InvariantCulture) };
            else
                cards = new string[] { "10", (total - 10).ToString(CultureInfo.InvariantCulture) };
            return BlackjackStrategy.Recommend(cards, dealer, canDouble, false, false, false).Action;
        }
        internal bool TryRecommend(BlackjackOcrObservation observation, bool confirmedNoSplit, out BlackjackStrategy.Move move)
        {
            move = BlackjackStrategy.Move.None; AmbiguousSoft = false;
            string signature = observation == null ? null : observation.Signature;
            if (!confirmedNoSplit || signature == null || observation.Split != false)
            { Reset(); return false; }
            bool stable = previous == signature; previous = signature;
            if (!stable) return false;
            BlackjackOcrHand hand = observation.Hand;
            // 21 may be a natural or a multi-card 21: do not prompt an action.
            if (hand.Total < 4 || hand.Total >= 21) return false;
            try
            {
                if (hand.Soft.HasValue) move = ForTotal(hand.Total, hand.Soft.Value, observation.Dealer, observation.Double.Value);
                else
                {
                    BlackjackStrategy.Move hard = ForTotal(hand.Total, false, observation.Dealer, observation.Double.Value);
                    BlackjackStrategy.Move soft = ForTotal(hand.Total, true, observation.Dealer, observation.Double.Value);
                    if (hard != soft) { AmbiguousSoft = true; return false; }
                    move = hard;
                }
                return move == BlackjackStrategy.Move.Hit || move == BlackjackStrategy.Move.Stand || move == BlackjackStrategy.Move.Double;
            }
            catch (ArgumentException) { Reset(); return false; }
        }
    }
}
