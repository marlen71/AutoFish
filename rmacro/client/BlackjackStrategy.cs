using System;
using System.Collections.Generic;
using System.Globalization;

namespace RMacro
{
    // Multi-deck (4–8) S17 basic strategy after the dealer has checked for
    // blackjack; no insurance or surrender. Split-ace restrictions vary.
    internal static class BlackjackStrategy
    {
        internal enum Move { Hit, Stand, Double, Split, None }
        internal sealed class Result
        {
            public int Total;
            public bool Soft, Natural, Bust;
            public Move Action;
        }

        internal static string Normalize(string rank)
        {
            string value = (rank ?? "").Trim().ToUpperInvariant();
            switch (value)
            {
                case "A": case "2": case "3": case "4": case "5": case "6": case "7":
                case "8": case "9": case "10": case "J": case "Q": case "K": return value;
                default: throw new ArgumentException("Карты: A, 2–10, J, Q или K.");
            }
        }
        private static int Value(string rank)
        {
            if (rank == "A") return 11;
            if (rank == "J" || rank == "Q" || rank == "K") return 10;
            return Int32.Parse(rank, CultureInfo.InvariantCulture);
        }
        internal static Result Recommend(IList<string> cards, string dealer, bool canDouble, bool canSplit, bool das, bool fromSplit)
        {
            if (cards == null || cards.Count < 2) throw new ArgumentException("Укажите минимум две карты игрока.");
            List<string> ranks = new List<string>(); int total = 0, aces = 0;
            foreach (string input in cards)
            {
                string rank = Normalize(input); ranks.Add(rank); total += Value(rank);
                if (rank == "A") aces++;
            }
            int up = Value(Normalize(dealer));
            while (total > 21 && aces > 0) { total -= 10; aces--; }
            Result result = new Result();
            result.Total = total; result.Soft = aces > 0; result.Bust = total > 21;
            result.Natural = ranks.Count == 2 && total == 21 && !fromSplit;
            if (result.Bust || result.Natural) { result.Action = Move.None; return result; }
            if (total == 21) { result.Action = Move.Stand; return result; }
            string pair = ranks.Count == 2 && ranks[0] == ranks[1] ? ranks[0] : "";
            bool split = false;
            if (canSplit)
            {
                if (pair == "A" || pair == "8") split = true;
                else if (pair == "2" || pair == "3") split = (das ? up >= 2 : up >= 4) && up <= 7;
                else if (pair == "4") split = das && (up == 5 || up == 6);
                else if (pair == "6") split = (das ? up >= 2 : up >= 3) && up <= 6;
                else if (pair == "7") split = up >= 2 && up <= 7;
                else if (pair == "9") split = (up >= 2 && up <= 6) || up == 8 || up == 9;
            }
            if (split) { result.Action = Move.Split; return result; }
            bool dbl = false, stand = false;
            if (result.Soft)
            {
                if (total == 13 || total == 14) dbl = up == 5 || up == 6;
                else if (total == 15 || total == 16) dbl = up >= 4 && up <= 6;
                else if (total == 17 || total == 18) dbl = up >= 3 && up <= 6;
                stand = total >= 19 || (total == 18 && (up == 2 || up == 7 || up == 8 || dbl));
            }
            else
            {
                if (total == 9) dbl = up >= 3 && up <= 6;
                else if (total == 10) dbl = up >= 2 && up <= 9;
                else if (total == 11) dbl = up >= 2 && up <= 10;
                stand = total >= 17 || (total >= 13 && total <= 16 && up >= 2 && up <= 6) || (total == 12 && up >= 4 && up <= 6);
            }
            bool doubleAllowed = canDouble && (!fromSplit || das);
            result.Action = dbl && ranks.Count == 2 && doubleAllowed ? Move.Double : stand ? Move.Stand : Move.Hit;
            return result;
        }

        // Null means unknown: do not guess when available actions change advice.
        internal static HashSet<Move> Possible(IList<string> cards, string dealer, bool? canDouble, bool? canSplit, bool? das, bool fromSplit)
        {
            HashSet<Move> moves = new HashSet<Move>();
            foreach (bool d in Choices(canDouble)) foreach (bool s in Choices(canSplit)) foreach (bool a in Choices(das))
                moves.Add(Recommend(cards, dealer, d, s, a, fromSplit).Action);
            return moves;
        }
        private static bool[] Choices(bool? value) { return value.HasValue ? new bool[] { value.Value } : new bool[] { false, true }; }
        internal static string Label(Move action)
        {
            switch (action)
            {
                case Move.Hit: return "ЕЩЁ КАРТУ";
                case Move.Stand: return "ХВАТИТ";
                case Move.Double: return "УДВОИТЬ";
                case Move.Split: return "РАЗБИТЬ ПАРУ";
                default: return "ХОД НЕВОЗМОЖЕН";
            }
        }
    }
}
