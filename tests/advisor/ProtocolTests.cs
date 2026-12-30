using System;
using System.IO;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        internal static void Protocol(string fixture)
        {
            var rows = File.ReadAllLines(fixture);
            var utf8 = System.Text.Encoding.UTF8;
            Check(Decision.Decode(utf8.GetBytes(rows[0])).Skill == "test_skill", "accepted vector");
            for (int i = 1; i < rows.Length; i++)
            {
                bool invalid = false;
                try { Decision.Decode(utf8.GetBytes(rows[i])); }
                catch (FormatException) { invalid = true; }
                Check(invalid, "rejected vector " + i);
            }
            bool oversized = false;
            try { Decision.Decode(new byte[Decision.MaxBytes + 1]); }
            catch (FormatException) { oversized = true; }
            Check(oversized, "oversized");

            var frame = Newtonsoft.Json.Linq.JObject.Parse(
                "{\"actors\":{\"ActorGUID11\":{\"current_hp\":15,\"displayed_hp\":45},"
                + "\"ActorGUID22\":{\"current_hp\":2.5}}}");
            Check(SnapshotStamp.HasCurrentHp(frame), "current HP on all actors");
            ((Newtonsoft.Json.Linq.JObject)frame["actors"]["ActorGUID11"]).Remove("current_hp");
            Check(!SnapshotStamp.HasCurrentHp(frame), "displayed HP cannot satisfy current HP contract");
            const string repair = "文件版本不一致，请重新解压完整安装包并重启游戏";
            Check(Array.IndexOf(PanelText.Compatibility(repair, false, false, null), repair) >= 0,
                "compatibility panel shows the package repair message");
        }
    }
}
