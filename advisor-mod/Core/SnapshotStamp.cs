using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static class SnapshotStamp
    {
        internal static bool HasCurrentHp(JObject frame)
        {
            var actors = frame["actors"] as JObject;
            return actors != null && actors.HasValues && actors.Properties().All(entry =>
            {
                var actor = entry.Value as JObject;
                var hp = actor == null ? null : actor["current_hp"];
                return hp != null && (hp.Type == JTokenType.Integer || hp.Type == JTokenType.Float);
            });
        }

        internal static string Compute(JObject frame)
        {
            var actors = frame["actors"] as JObject;
            if (actors == null) return null;
            var stable = new JArray();
            foreach (var entry in actors.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var actor = entry.Value;
                stable.Add(new JArray(entry.Name, (bool?)actor["m_IsLiving"] == true ? 1 : 0,
                    (int?)actor["front_rank"] ?? -1, Quantize(actor["displayed_hp"] ?? actor["m_Hp"]), Quantize(actor["m_Stress"]),
                    Parts(actor["TokenContainer"], "m_Definition", "m_DurationAmountRemaining"),
                    Parts(actor["DotContainer"], "m_Definition", "m_DurationAmountRemaining")));
            }
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    stable.ToString(Formatting.None)))).Replace("-", "").ToLowerInvariant();
        }

        private static long Quantize(JToken token)
        {
            return token == null || token.Type == JTokenType.Null ? -1 : (long)Math.Round((double)token * 1000);
        }

        private static JArray Parts(JToken token, string id, string value)
        {
            var rows = new JArray();
            if (token is JArray)
                foreach (var item in token)
                    rows.Add(new JArray((string)item[id] ?? "", Quantize(item[value])));
            return rows;
        }
    }
}
