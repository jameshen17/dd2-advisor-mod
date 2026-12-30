using System;
using System.Collections.Generic;

namespace DD2Advisor
{
    internal static class Hotkeys
    {
        internal static string Display(string key)
        {
            return key.StartsWith("Alpha", StringComparison.Ordinal) ? key.Substring(5) : key;
        }

        internal static bool Bindable(string key)
        {
            if (String.IsNullOrEmpty(key)) return false;
            if (key.Length == 1 && key[0] >= 'A' && key[0] <= 'Z') return true;
            if (key.Length == 6 && key.StartsWith("Alpha", StringComparison.Ordinal) &&
                key[5] >= '0' && key[5] <= '9') return true;
            int number;
            return key[0] == 'F' && Int32.TryParse(key.Substring(1), out number) &&
                key == "F" + number && number >= 1 && number <= 12 && number != 9 && number != 10 && number != 12;
        }

        internal static bool GameReserved(string key) { return key == "F5" || key == "F6"; }

        internal static string RebindError(string key, IEnumerable<string> occupied,
                                           string[] configured, int slot, bool gameUses)
        {
            if (gameUses || GameReserved(key)) return "game_key";
            if (!Bindable(key) && !(slot == 4 && key == "F10")) return "unsupported_key";
            foreach (var existing in occupied)
                if (String.Equals(existing.Trim(), key, StringComparison.OrdinalIgnoreCase)) return "game_key";
            for (int i = 0; i < configured.Length; i++)
                if (i != slot && configured[i] == key) return "advisor_key";
            return null;
        }

        internal static bool Allowed(string key, IEnumerable<string> occupied, string[] configured)
        {
            if (!Bindable(key)) return false;
            foreach (var existing in occupied)
                if (String.Equals(existing.Trim(), key, StringComparison.OrdinalIgnoreCase)) return false;
            int count = 0;
            foreach (var existing in configured)
                if (existing == key) count++;
            return count == 1;
        }
    }
}
