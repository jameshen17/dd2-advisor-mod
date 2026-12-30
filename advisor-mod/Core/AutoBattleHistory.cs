using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class AutoBattleMove
    {
        private readonly AutoBattleFrame frame;
        private readonly Decision decision;
        internal string Caption { get; private set; }
        internal string Reason { get; private set; }
        internal string Outcome { get; private set; }

        internal AutoBattleMove(AutoBattleFrame frame, Decision decision)
        {
            this.frame = frame;
            this.decision = decision;
            string actor = (decision.ActorName ?? UiText.Hero).Split('（')[0];
            Caption = actor + " · " + PanelPlan.Caption(decision);
            Reason = PanelText.Explanation(decision);
        }

        internal bool Observe(JObject receipt)
        {
            if (!AutoBattle.ReceiptMatches(frame, decision, receipt)) return false;
            var parts = new List<string>();
            Add(parts, receipt["observed_damage"], UiText.Damage);
            Add(parts, receipt["observed_healing"], UiText.Healing);
            if (receipt["item_count_after"] != null) parts.Add(UiText.Used);
            if (parts.Count > 0) Outcome = String.Join("、", parts);
            return true;
        }

        private static void Add(List<string> parts, JToken token, string label)
        {
            if (token == null || token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return;
            double value = (double)token;
            if (value > 0 && !Double.IsInfinity(value))
                parts.Add(label + value.ToString("0.##", CultureInfo.InvariantCulture));
        }
    }
}
