using System;

namespace DD2Advisor
{
    internal static class SettingsPlan
    {
        private static Bounds2 B(float x, float y, float w, float h) { return UiPlan.B(x, y, w, h); }

        internal static Bounds2 Slider(float width, float height)
        {
            return B((width - UiStyle.SettingsWidth) / 2 + 218, (height - UiStyle.SettingsHeight) / 2 + 145, 247, 30);
        }

        internal static void Draw(UiPlan p, float width, float height, SettingsState prefs, int binding,
            string bindingError, long now, string connection, string selfCheck,
            string recording, string note)
        {
            float x = (width - UiStyle.SettingsWidth) / 2, y = (height - UiStyle.SettingsHeight) / 2;
            p.Shape("modal", B(0, 0, width, height), 0x59000000);
            p.Main = B(x, y, UiStyle.SettingsWidth, UiStyle.SettingsHeight);
            uint backdrop = p.Color(Ink.Background);
            p.Frame(p.Main, Ink.Border, 2, true, UiPlan.Alpha(backdrop, 255));
            p.Shape("box", B(x + 18, y + 23, 7, 7), p.Color(Ink.Gold), 45);
            p.Label(UiStyle.SettingsText, B(x + 32, y + 10, 350, 34), 18, Ink.Gold, true);
            p.Label(Hotkeys.Display(prefs.Keys[3]) + UiText.CloseSuffix, B(x + 519, y + 11, 82, 32), UiStyle.Body, Ink.Muted, false, true);
            p.Control("", "close", B(x + 613, y + 12, 31, 28), Ink.Gold, icon: "close");
            Heading(p, x, y + 47, UiText.Display);
            Toggle(p, x + 16, y + 69, UiText.PanelPrefix + Hotkeys.Display(prefs.Keys[2]), "panel", prefs.Panel);
            Toggle(p, x + 175, y + 69, UiText.MarkPrefix + Hotkeys.Display(prefs.Keys[0]), "marks", prefs.Marks);
            Toggle(p, x + 334, y + 69, UiText.DetailsPrefix + Hotkeys.Display(prefs.Keys[1]), "details", prefs.Details);
            Toggle(p, x + 493, y + 69, UiText.Contrast, "contrast", prefs.Contrast);
            p.Label(UiText.Position, B(x + 16, y + 107, 68, 30), UiStyle.Body, Ink.Muted);
            for (int i = 0; i < 4; i++)
            {
                bool selected = i == (int)prefs.Position;
                p.Control(UiStyle.Corners[i], "corner" + i, B(x + 86 + 141.5f * i, y + 107, 133.5f, 30),
                    selected ? Ink.Gold : Ink.Muted, selected: selected);
            }
            p.Label(UiText.Size, B(x + 16, y + 145, 68, 30), UiStyle.Body, Ink.Muted);
            p.Control("−", "smaller", B(x + 86, y + 145, 35, 30), Ink.Gold);
            p.Control("+", "larger", B(x + 128, y + 145, 35, 30), Ink.Gold);
            p.Label(prefs.Scale + "%", B(x + 171, y + 145, 47, 30), UiStyle.Body, Ink.Cream);
            Bounds2 track = Slider(width, height);
            p.Shape("box", B(track.X, track.Y + 13, track.Width, 4), p.Color(Ink.Border));
            p.Shape("box", B(track.X, track.Y + 13, track.Width * (prefs.Scale - 80) / 80f, 4), p.Color(Ink.Gold));
            p.Shape("box", B(track.X + track.Width * (prefs.Scale - 80) / 80f - 4, track.Y + 10, 9, 9), p.Color(Ink.Gold), 45);
            p.Nodes.Add(new UiNode { Rect = track, Action = "slider" });
            int limit = PanelPlan.Limit(prefs.Position, prefs.Details);
            if (prefs.Scale > limit) p.Label(UiText.Limit + limit + "%", B(x + 480, y + 145, 155, 30), UiStyle.Body, Ink.Mid);

            Heading(p, x, y + 186, UiText.Auto);
            Toggle(p, x + 16, y + 208, UiText.EveryFight, "auto-every-fight", prefs.AutoEveryFight, 140);
            Toggle(p, x + 164, y + 208, UiText.Items, "auto-items", prefs.AutoItems, 112);
            p.Label(UiText.Dwell, B(x + 292, y + 208, 64, 30), 14, Ink.Muted);
            var dwell = new[] { UiText.NoDelay, UiText.ShortDelay, UiText.LongDelay };
            for (int i = 0; i < dwell.Length; i++)
                p.Control(dwell[i], "dwell" + 2 * i, B(x + 364 + 96 * i, y + 208, 88, 30),
                    prefs.AutoDwell == 2 * i ? Ink.Gold : Ink.Cream, selected: prefs.AutoDwell == 2 * i);
            Heading(p, x, y + 249, UiText.Shortcuts);
            var order = new[] { 0, 1, 2, 4, 3 };
            for (int i = 0; i < order.Length; i++)
            {
                int key = order[i];
                float keyX = x + 16 + i * 127;
                var rect = B(keyX, y + 271, 119, 30);
                Ink edge = binding == key ? Ink.Gold : Ink.Border;
                p.Frame(rect, edge, 1, false, UiPlan.Alpha(p.Color(edge), 30));
                if (binding == key)
                    p.Label(UiText.NewKey, rect, 14, Ink.Gold, false, true);
                else
                {
                    p.Label(UiStyle.KeyNames[key], B(keyX + 8, rect.Y, 63, rect.Height), 14, Ink.Muted);
                    p.Label(Hotkeys.Display(key == 4 ? prefs.AutoKey : prefs.Keys[key]), B(keyX + 75, rect.Y, 36, rect.Height), 14, Ink.Cream, false, true);
                }
                p.Nodes.Add(new UiNode { Rect = rect, Action = "key" + key });
            }
            bool reserved = Array.Exists(prefs.Keys, Hotkeys.GameReserved) || Hotkeys.GameReserved(prefs.AutoKey);
            string hint = bindingError ?? (binding >= 0 ? UiText.CancelKey : reserved
                ? UiText.ReservedKey : UiText.ChooseKey);
            p.Label(hint, B(x + 16, y + 304, 628, 22), 14, bindingError != null || reserved && binding < 0 ? Ink.Bad : Ink.Muted);

            Heading(p, x, y + 332, UiText.ConnectionHeading);
            Toggle(p, x + 16, y + 354, UiText.Launch, "start-with-game", prefs.StartWithGame, 170);
            p.Label(note, B(x + 202, y + 354, 442, 30), 14, Ink.Mid);
            Info(p, x + 16, y + 389, UiText.Connection, connection);
            Info(p, x + 337, y + 389, UiText.AdvisorVersion, UiStyle.Version);
            Info(p, x + 16, y + 411, UiText.Check, selfCheck);
            Info(p, x + 337, y + 411, UiText.PolicyVersion, PolicyVersion);
            Info(p, x + 16, y + 433, UiText.RecordingState, recording);
            p.Label(UiText.ModeHelp, B(x + 337, y + 433, 307, 21), 13, Ink.Muted);
            var evidence = prefs.Evidence;
            if (evidence.Confirming)
            {
                p.Control(UiText.Confirm, "evidence-confirm", B(x + 16, y + 459, 95, 28), Ink.Gold);
                p.Control(UiText.Cancel, "evidence-cancel", B(x + 119, y + 459, 95, 28), Ink.Cream);
            }
            else
            {
                p.Label(UiText.Recording, B(x + 16, y + 459, 82, 28), 14, Ink.Muted);
                string[] modes = { "off", "summary", "detailed" };
                for (int i = 0; i < modes.Length; i++)
                {
                    bool chosen = prefs.RecordingMode == modes[i];
                    p.Control(UiStyle.ModeLabels[i], "record-" + modes[i], B(x + 104 + 77 * i, y + 459, 69, 28),
                        chosen ? Ink.Gold : Ink.Cream, selected: chosen);
                }
                if (!evidence.Busy)
                {
                    p.Control(UiText.Export, "evidence-preview", B(x + 349, y + 459, 154, 28), Ink.Gold);
                    p.Control(UiText.Delete, "evidence-delete", B(x + 511, y + 459, 133, 28), Ink.Bad);
                }
            }
            p.Label(evidence.Message ?? (prefs.RecordingMode == "detailed" ? UiText.DetailedHelp :
                UiText.ExportHelp), B(x + 16, y + 490, 628, 28), 13, Ink.Cream);
            p.Shape("box", B(x + 16, y + 525, 628, 1), p.Color(Ink.Border));
            bool saved = prefs.Warning == null && now < prefs.SavedUntil;
            string message = prefs.Warning ?? (saved ? UiStyle.Saved : UiStyle.SettingsHelp);
            if (saved) p.Icon("check", B(x + 15, y + 531, 18, 26), p.Color(Ink.Good));
            p.Label(message, B(x + (saved ? 38 : 16), y + 530, 410, 28), UiStyle.Body,
                prefs.SaveFailed ? Ink.Bad : saved ? Ink.Good : Ink.Muted);
            var reset = B(x + 465, y + 530, 96, 28);
            p.Frame(reset, Ink.Bad, 1, false, UiPlan.Alpha(p.Color(Ink.Bad), 36));
            p.Label(UiText.Reset, reset, 14, Ink.Cream, false, true);
            p.Nodes.Add(new UiNode { Rect = reset, Action = "reset" });
            p.Control(UiText.Close, "close", B(x + 569, y + 530, 74, 28), Ink.Gold);
        }

        private static void Heading(UiPlan p, float x, float y, string label)
        {
            p.Label(label, B(x + 16, y, 82, 20), UiStyle.Body, Ink.Gold, true);
            p.Shape("box", B(x + 16 + p.Measure(label, UiStyle.Body, true) + 10, y + 10,
                615 - p.Measure(label, UiStyle.Body, true), 1), p.Color(Ink.Border));
        }

        private static void Toggle(UiPlan p, float x, float y, string label, string action, bool on, float width = 151)
        {
            p.Toggle(label, on ? UiText.On : UiText.Off, action, B(x, y, width, 30), 14, on ? Ink.Good : Ink.Muted, on);
        }

        private static readonly string PolicyVersion = FindPolicyVersion();

        private static string FindPolicyVersion()
        {
            var attributes = typeof(SettingsPlan).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyDescriptionAttribute), false);
            string tag = attributes.Length == 0 ? null : ((System.Reflection.AssemblyDescriptionAttribute)attributes[0]).Description;
            return String.IsNullOrWhiteSpace(tag) || tag == "—" ? UiText.Bundled : tag;
        }

        internal static string ConnectionLabel(string status, string launcher)
        {
            if (launcher == "auto_starting") return UiText.Starting;
            if (launcher == "auto_start_failed") return UiText.LaunchError;
            switch (status)
            {
                case "connected": return UiText.Connected;
                case "connecting": return UiText.Connecting;
                case "disconnected": return UiText.Disconnected;
                default: return UiText.Fault;
            }
        }

        private static void Info(UiPlan p, float x, float y, string label, string value)
        {
            p.Label(label, B(x, y, 85, 21), UiStyle.Body, Ink.Muted);
            p.Label(value, B(x + 88, y, 215, 21), UiStyle.Body, Ink.Cream);
        }
    }
}
