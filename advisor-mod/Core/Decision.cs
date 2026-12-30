using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class Decision
    {
        internal const int MaxBytes = 65536;
        internal readonly string Type, Session, Key, Stage, Skill, Reason, Selected, Fingerprint;
        internal readonly long Epoch, Ping, Revision, Job;
        internal readonly uint Actor, Target;
        internal readonly string Action;
        internal readonly bool IsItem, LockDecision, Boss, PartialMemory, InventoryFallback, PartialActions;
        internal readonly uint[] TargetIds;
        internal readonly int[] TargetRanks;
        internal readonly string TargetKind;
        internal string AreaLabel { get; set; }
        internal readonly long? ElapsedMs;
        internal readonly double? AlternateWin;
        internal readonly string AlternateSkill, AlternateTarget;
        internal readonly string HeroRisk;
        internal readonly long Samples;
        internal readonly double? Win, CleanWin, AnyDeath, Hp, Stress;
        internal readonly double? Rounds;
        internal readonly string ActorName, TargetName, SkillName, Explanation, ExplanationDetail;

        internal static bool KeepQueued(Decision queued, Decision row)
        {
            return queued != null && queued.Session == row.Session && queued.Key == row.Key &&
                queued.Epoch == row.Epoch && (queued.Job > row.Job || (queued.Job == row.Job &&
                (queued.Ping > row.Ping || (row.Type == "pending" && queued.Type != "pending" && row.Job != 0))));
        }

        private Decision(JObject row)
        {
            if (Number(row, "v", 1) != 1) throw new FormatException("version");
            Type = Word(row, "type", 128);
            Session = Word(row, "session", 128);
            Key = Word(row, "key", 256);
            Epoch = Number(row, "epoch");
            Ping = Number(row, "ping");
            if (row["fingerprint"] != null)
            {
                Fingerprint = Word(row, "fingerprint", 64);
                if (!System.Text.RegularExpressions.Regex.IsMatch(Fingerprint, "^[a-f0-9]{64}$"))
                    throw new FormatException("fingerprint");
            }
            if (row["job"] != null) Job = Number(row, "job");
            switch (Type)
            {
                case "context":
                    Selected = Word(row, "selected", 128, true);
                    break;
                case "advice":
                    Revision = Number(row, "rev", 2);
                    Stage = Word(row, "stage", 128);
                    if (Stage != (Revision == 1 ? "initial" : "final")) throw new FormatException("stage");
                    Actor = (uint)Number(row, "actor", uint.MaxValue);
                    Target = (uint)Number(row, "target", uint.MaxValue);
                    Skill = Word(row, "skill", 128);
                    Reason = Word(row, "reason", 128);
                    if (row["actorName"] != null) ActorName = Word(row, "actorName", 256);
                    if (row["targetName"] != null) TargetName = Word(row, "targetName", 256);
                    if (row["skillName"] != null) SkillName = Word(row, "skillName", 256);
                    if (row["explanation"] != null) Explanation = Word(row, "explanation", 256);
                    if (row["explanationDetail"] != null) ExplanationDetail = Word(row, "explanationDetail", 256);
                    if (row["action"] != null)
                    {
                        if (Revision != 2 && Reason != "policy") throw new FormatException("action");
                        Action = Word(row, "action", 128);
                    }
                    if (row["item"] != null)
                    {
                        if (Action == null || row["item"].Type != JTokenType.Boolean) throw new FormatException("item");
                        IsItem = (bool)row["item"];
                    }
                    if (row["lockDecision"] != null)
                    {
                        if (row["lockDecision"].Type != JTokenType.Boolean) throw new FormatException("lockDecision");
                        LockDecision = (bool)row["lockDecision"];
                    }
                    if (row["boss"] != null) Boss = Flag(row, "boss");
                    if (row["partialMemory"] != null) PartialMemory = Flag(row, "partialMemory");
                    if (row["inventoryFallback"] != null) InventoryFallback = Flag(row, "inventoryFallback");
                    if (row["partialActions"] != null) PartialActions = Flag(row, "partialActions");
                    if (row["elapsedMs"] != null) ElapsedMs = Number(row, "elapsedMs", 300000, 0);
                    if (row["alternate"] != null)
                    {
                        var alternate = row["alternate"] as JObject;
                        if (Revision != 2 || alternate == null) throw new FormatException("alternate");
                        AlternateSkill = Word(alternate, "skillName", 256);
                        AlternateTarget = Word(alternate, "targetName", 256, true);
                        AlternateWin = Rate(alternate["win"]);
                    }
                    if (row["targetKind"] != null) TargetKind = Word(row, "targetKind", 16);
                    TargetIds = Array.ConvertAll(Indices(row["targetIds"], 8, uint.MaxValue), n => (uint)n);
                    TargetRanks = Array.ConvertAll(Indices(row["targetRanks"], 8, 8), n => (int)n);
                    if (row["forecast"] != null)
                    {
                        var values = row["forecast"] as JObject;
                        if ((Revision != 2 && !LockDecision) || values == null) throw new FormatException("forecast");
                        Samples = Number(values, "samples", 100000);
                        Win = Rate(values["win"]);
                        if (values["clean"] != null) CleanWin = Rate(values["clean"]);
                        if (values["anyDeath"] != null) AnyDeath = Rate(values["anyDeath"]);
                        if (values["heroRisks"] != null) HeroRisk = FormatHeroRisks(values["heroRisks"]);
                        if (values["rounds"] != null) Rounds = Rate(values["rounds"], 400);
                        if (values["hp"] != null) Hp = Rate(values["hp"]);
                        if (values["stress"] != null) Stress = Rate(values["stress"]);
                        if (CleanWin > Win) throw new FormatException("clean");
                    }
                    break;
                case "blocked":
                    Reason = Word(row, "reason", 128);
                    break;
                case "pending":
                case "revoke":
                    break;
                default:
                    throw new FormatException("type");
            }
        }

        private static string FormatHeroRisks(JToken token)
        {
            var values = token as JArray;
            if (values == null || values.Count == 0 || values.Count > 8) throw new FormatException("heroRisks");
            var risks = new List<Tuple<double, string>>();
            foreach (var value in values)
            {
                var row = value as JObject;
                if (row == null) throw new FormatException("heroRisk");
                risks.Add(Tuple.Create(Rate(row["risk"]), Word(row, "name", 64)));
            }
            risks.Sort((left, right) => right.Item1.CompareTo(left.Item1));
            if (risks[0].Item1 < .01) return UiText.LowRisk;
            return  UiText.RiskPrefix + String.Join("、", risks.GetRange(0, Math.Min(2, risks.Count))
                .ConvertAll(risk => risk.Item2 + " " + PanelPlan.Percent(risk.Item1)));
        }

        private static bool Flag(JObject row, string key)
        {
            if (row[key].Type != JTokenType.Boolean) throw new FormatException(key);
            return (bool)row[key];
        }

        private static long[] Indices(JToken token, int limit, long max)
        {
            if (token == null) return new long[0];
            var array = token as JArray;
            if (array == null || array.Count > limit) throw new FormatException("indices");
            var values = new long[array.Count];
            for (int i = 0; i < values.Length; i++)
            {
                if (array[i].Type != JTokenType.Integer) throw new FormatException("index");
                values[i] = (long)array[i];
                if (values[i] <= 0 || values[i] > max) throw new FormatException("index");
            }
            return values;
        }

        private static double Rate(JToken value, double max = 1)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float))
                throw new FormatException("rate");
            double rate = (double)value;
            if (!(rate >= 0 && rate <= max)) throw new FormatException("rate");
            return rate;
        }

        internal static Decision Decode(byte[] bytes)
        {
            if (bytes.Length > MaxBytes) throw new FormatException("oversize");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            using (var parser = new JsonTextReader(new StringReader(text)))
            {
                parser.DateParseHandling = DateParseHandling.None;
                parser.MaxDepth = 32;
                var objects = new Stack<HashSet<string>>();
                while (parser.Read())
                {
                    switch (parser.TokenType)
                    {
                        case JsonToken.StartObject:
                            objects.Push(new HashSet<string>(StringComparer.Ordinal));
                            break;
                        case JsonToken.EndObject:
                            objects.Pop();
                            break;
                        case JsonToken.PropertyName:
                            if (parser.QuoteChar != '"') throw new FormatException("unquoted key");
                            if (!objects.Peek().Add((string)parser.Value)) throw new FormatException("duplicate key");
                            break;
                        case JsonToken.String:
                            if (parser.QuoteChar != '"') throw new FormatException("unquoted string");
                            break;
                        case JsonToken.Float:
                            var number = Convert.ToDouble(parser.Value);
                            if (Double.IsNaN(number) || Double.IsInfinity(number)) throw new FormatException("number");
                            break;
                        case JsonToken.Comment:
                        case JsonToken.Undefined:
                        case JsonToken.StartConstructor:
                            throw new FormatException("token");
                    }
                }
            }
            return new Decision(JObject.Parse(text));
        }

        private static long Number(JObject row, string name, long max = Int64.MaxValue, long min = 1)
        {
            var token = row[name];
            if (token == null || token.Type != JTokenType.Integer) throw new FormatException(name);
            long number = (long)token;
            if (number < min || number > max) throw new FormatException(name);
            return number;
        }

        private static string Word(JObject row, string name, int max, bool empty = false)
        {
            var token = row[name];
            if (token == null || token.Type != JTokenType.String) throw new FormatException(name);
            var value = (string)token;
            if ((!empty && value.Length == 0) || value.Length > max) throw new FormatException(name);
            return value;
        }
    }
}
