namespace DD2Advisor
{
    internal static partial class Tests
    {
        static partial void LaterTests(string fixtures)
        {
            Check(PanelText.Reason("frame_oversize") == "战斗资料过大", "frame size warning");
            const string prefix = "{\"v\":1,\"type\":\"advice\",\"session\":\"test\",\"epoch\":1,\"key\":\"test\",\"ping\":1," +
                "\"rev\":2,\"stage\":\"final\",\"actor\":1,\"target\":2,\"skill\":\"test\",\"reason\":\"rescue\"," +
                "\"actorName\":\"瘟疫医生\",\"targetName\":\"老兵\",\"skillName\":\"战地医疗\"," +
                "\"explanation\":\"老兵在死亡之门，先治疗\"";
            var row = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(
                prefix.Replace("\"rev\":2,\"stage\":\"final\"", "\"rev\":1,\"stage\":\"initial\"") + "}"));
            Check(PanelText.Format(row, null) == "计算中…", "compact initial");
            var final = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix + "}"));
            Check(PanelText.Format(final, null) == "战地医疗 → 老兵 · 暂无胜率估算 · 老兵在死亡之门，先治疗",
                "no unreliable probability");
            var early = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(
                prefix.Replace("\"rev\":2,\"stage\":\"final\"", "\"rev\":1,\"stage\":\"initial\"")
                    .Replace("\"reason\":\"rescue\"", "\"reason\":\"policy\"") +
                    ",\"action\":\"item:test\",\"item\":true}"));
            Check(PanelText.Format(early, null) == UiStyle.Computing, "no early policy pick");
            var lockFinal = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix + ",\"lockDecision\":true}"));
            Check(PanelText.Format(lockFinal, null).Contains("专用打法未估胜率") &&
                !PanelText.Format(lockFinal, null).Contains("%"), "special tactics without forecasts");
            var forced = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix.Replace("rescue", "forced") + "}"));
            Check(PanelText.Format(forced, null).Contains("固定招式，不估胜率"), "forced action without forecast");
            var lockInitial = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(
                prefix.Replace("\"rev\":2,\"stage\":\"final\"", "\"rev\":1,\"stage\":\"initial\"") +
                ",\"lockDecision\":true}"));
            Check(!PanelText.ShowRecommendationMarks(lockInitial, true), "lock preview marks with panel");
            Check(!PanelText.ShowRecommendationMarks(lockInitial, false), "no lock preview marks with panel off");
            Check(PanelText.ShowRecommendationMarks(lockFinal, false), "final marks independent of panel");
            var blockedPanel = new UiPlan(false, 1, (text, size, bold) => text.Length * size * .85f);
            PanelPlan.Draw(blockedPanel, 1920, 1080, Corner.TopLeft, 100, true, false, null,
                "incomplete_state", true, null, false, "F11");
            Check(blockedPanel.Nodes.Exists(n => n.Text == "状态资料不完整，请自行出招"),
                "incomplete state and next action");
            const string stats = ",\"forecast\":{\"samples\":100,\"win\":0.72,\"clean\":0.61,\"anyDeath\":0.25}}";
            final = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix + stats));
            Check(PanelText.Format(final, null) == "战地医疗 → 老兵 · 胜率 72% · 老兵在死亡之门，先治疗",
                "one-line final estimate");
            Check(PanelText.Format(final, null, true).Contains("阵亡风险 25% · 100 次"), "details only");
            final = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix +
                ",\"action\":\"item:test\",\"item\":true,\"forecast\":{\"samples\":16,\"win\":0,\"rounds\":2.6}}"));
            Check(PanelText.Format(final, null, true).Contains("模拟 16 次"), "F7 shows number of simulations");
            Check(PanelText.Format(final, null).Contains("胜率 约 0%") && !PanelText.Format(final, null).Contains("16 次"), "small forecast stays visible");
            final = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix +
                ",\"forecast\":{\"samples\":80,\"win\":1,\"clean\":0.96}}"));
            Check(PanelText.WinText(final) == "约 100%" && !PanelText.Format(final, null, true).Contains("96%"), "small secondary rates hidden");
            foreach (var fixture in new[] { new { N = 16, Win = "0.625", Expected = "约 65%" },
                new { N = 80, Win = "0.72", Expected = "约 70%" }, new { N = 81, Win = "0.72", Expected = "72%" } })
            {
                var pick = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix +
                    ",\"forecast\":{\"samples\":" + fixture.N + ",\"win\":" + fixture.Win + "}}"));
                foreach (Corner corner in System.Enum.GetValues(typeof(Corner)))
                foreach (bool details in new[] { false, true })
                {
                    var panel = new UiPlan(false, 1, (text, size, bold) => text.Length * size * .85f);
                    PanelPlan.Draw(panel, 1920, 1080, corner, 100, true, false, null, "final", true, pick, details, "F11");
                    Check(panel.Nodes.Exists(n => n.Text == fixture.Expected) &&
                        panel.Nodes.Exists(n => n.Text == pick.Explanation) &&
                        panel.Nodes.Exists(n => n.Text != null && n.Text.Contains("模拟 " + fixture.N + " 次")) == details,
                        "compact forecast, reason and F7 count at " + corner);
                }
            }
            Check(PanelText.Format(null, null).Length == 0, "empty HUD");
            const string bossShape = ",\"boss\":true,\"partyVerified\":\"legacy metadata ignored\",\"partialMemory\":true";
            var boss = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix + bossShape +
                ",\"forecast\":{\"samples\":100,\"win\":0.7,\"hp\":0.6,\"stress\":0.3}}"));
            var plan = new UiPlan(false, 1f, (s, scale, bold) => s.Length * scale * .78f);
            PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 160, true, false, "", "final", true, boss, true, "F11");
            Check(!plan.Nodes.Exists(node => node.Text != null && node.Text.Contains("阵容")) &&
                  plan.Nodes.Exists(node => node.Text == UiStyle.PartialMemory), "party verification stays off the panel");
            Check(!plan.Nodes.Exists(node => node.Text != null && node.Text.StartsWith("\u6253\u5b8c\u9884\u8ba1")), "boss spoiler metrics absent");
            var fresh = new Reducer("test");
            string firstStamp = new string('a', 64), secondStamp = new string('b', 64);
            fresh.Context("test", "", false, firstStamp);
            fresh.Sent(0);
            var stamped = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(prefix + ",\"fingerprint\":\"" + firstStamp + "\"}"));
            fresh.Receive(stamped, 5);
            Check(fresh.Visible(5) == stamped, "confirmed state fingerprint");
            fresh.Context("test", "unrelated_skill", false, firstStamp);
            Check(fresh.Visible(6) == stamped, "manual skill selection preserves advice");
            fresh.Context("test", "unrelated_skill", false, secondStamp);
            Check(fresh.Visible(7) == null, "same-turn state change clears advice immediately");
            fresh.Receive(stamped, 8);
            Check(fresh.Visible(8) == null, "old fingerprint is rejected");
            var initialMarks = new UiPlan(false, 1, (label, font, bold) => 0);
            var finalMarks = new UiPlan(true, 1, (label, font, bold) => 0);
            MarkerPlan.Draw(initialMarks, new Bounds2(100, 100, 84, 84),
                new[] { new Bounds2(110, 220, 44, 34) }, 1, true, false, 0, false);
            MarkerPlan.Draw(finalMarks, new Bounds2(200, 100, 84, 84),
                new[] { new Bounds2(220, 220, 44, 34) }, 1, false, true, 0, false);
            Check(initialMarks.Nodes.Count == 0, "no early frame or arrow");
            Check(finalMarks.Nodes.TrueForAll(node => node.Color >> 24 == 255 && node.Rect.X >= 190),
                "final frame and arrow are replaced together at the new target");
            var reducer = new Reducer("test");
            reducer.Context("test", "");
            long ping = reducer.Sent(0);
            reducer.Receive(Message(reducer, ping, 2, job: 10), 1);
            reducer.Receive(Message(reducer, ping, 1, reason: "policy", job: 11), 2);
            Check(reducer.Visible(2) == null && reducer.Status == "waiting", "preview retires stale final");
            foreach (Corner corner in System.Enum.GetValues(typeof(Corner)))
            {
                var preview = new UiPlan(false, 1, (label, font, bold) => label.Length * font);
                PanelPlan.Draw(preview, 1920, 1080, corner, 100, true, false, "", null, true, early,
                    true, "F11", auto: new AutoBattlePanel(false, true, 2, "F10", null));
                Check(preview.Nodes.Exists(n => n.Text == UiStyle.Computing) &&
                    !preview.Nodes.Exists(n => n.Action == "auto-start" || n.Text != null && n.Text.Contains("医疗")),
                    "preview cannot be used as a recommendation");
            }
            Check(plan.Nodes.Exists(n => n.Text == "约 70%") && plan.Nodes.Exists(n => n.Text == "模拟 100 次"),
                "incomplete context retains qualified estimate and count");
            HudLaterTests(fixtures);
        }

        static partial void HudLaterTests(string fixtures);
    }
}
