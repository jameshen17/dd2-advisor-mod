using System;
using System.IO;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private sealed class View
        {
            internal uint Actor;
            internal string Skill;
        }

        static partial void HudLaterTests(string fixtures)
        {
            var first = new View { Actor = 11, Skill = "variant_a" };
            var second = new View { Actor = 11, Skill = "variant_b" };
            Func<View, bool> match = v => v.Actor == 11 && v.Skill == "variant_a";
            Check(Anchor.Unique(new[] { first, second }, match) == first, "variant identity");
            second.Skill = first.Skill;
            Check(Anchor.Unique(new[] { first, second }, match) == null, "ambiguous");
            first.Actor = 12;
            Check(Anchor.Unique(new[] { first, second }, match) == second, "reused control");
            var point = Anchor.Aim(new Bounds2(300, 100, 66, 45));
            Check(point.IsVisible(1280, 720) && point.X == 313 && point.Y == 72, "target projection");
            Check(!Anchor.Aim(new Bounds2(40, 26, 30, 40)).IsVisible(1280, 720), "offscreen");
            var replay = Environment.GetEnvironmentVariable("DD2_ADVISOR_TEST_REPLAY");
            if (!String.IsNullOrEmpty(replay)) PlayRecorded(replay);
            SettingsTests(fixtures);
        }

        private static void PlayRecorded(string path)
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            int displayed = 0;
            foreach (var line in File.ReadLines(path))
            {
                var row = Decision.Decode(System.Text.Encoding.UTF8.GetBytes(line));
                var r = new Reducer("replay");
                for (long epoch = 1; epoch <= row.Epoch; epoch++) r.Context(row.Key, "", true);
                for (long ping = 1; ping <= row.Ping; ping++) r.Sent(0);
                r.Receive(row, displayed + 1);
                var visible = r.Visible(displayed + 1);
                if (row.Type == "blocked")
                {
                    Check(visible == null, "blocked replay does not highlight");
                    Console.WriteLine("{0}: {1}", row.Epoch - 1, PanelText.Format(null, r.Status));
                    displayed++;
                    continue;
                }
                if (visible == null) continue;
                var panel = PanelText.Format(visible, r.Status);
                Check(panel.Contains(visible.SkillName) &&
                    !panel.Contains("样本）"), "recorded panel");
                if (visible.Action == null)
                {
                    var skill = new Bounds2(172, 616, 78, 56);
                    var aim = Anchor.Aim(new Bounds2(720, 294, 95, 126));
                    Check(skill.IsVisible(1280, 720) && aim.IsVisible(1280, 720), "recorded marks");
                }
                Console.WriteLine("{0}: {1}", row.Epoch - 1, panel);
                displayed++;
                Check(r.Visible(1000) == null, "recorded result expires");
            }
            Check(displayed > 0, "recorded result displays");
        }

        static partial void SettingsTests(string fixtures);
    }
}
