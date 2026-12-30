using System;
using System.Collections.Generic;
using System.Globalization;

namespace DD2Advisor
{
    internal sealed class AutoBattlePanel
    {
        internal readonly bool Active, Ready, StopCard, ManualSelection;
        internal bool PlayerStopped, EveryFight, EveryFightPaused, EveryFightEnabled;
        internal bool On { get { return Active || EveryFight; } }
        internal bool Paused { get { return !Active && Reason != null && !PlayerStopped && !EveryFight; } }
        internal bool NeedsResume
        {
            get { return Paused && (Reason == UiText.Uncertain || Reason == UiText.ItemMissing || Reason == UiText.Slow || Reason == UiText.NoReceipt); }
        }
        internal float Dwell;
        internal string Outcome { get; set; }
        internal readonly int Round;
        internal readonly string Key, Reason, Hint;

        internal AutoBattlePanel(bool active, bool ready, int round, string key, string reason,
            string hint = null, bool stopCard = true, bool manualSelection = false)
        {
            Active = active; Ready = ready; Round = round; Key = Hotkeys.Display(key); Reason = reason; Hint = hint;
            StopCard = stopCard; ManualSelection = manualSelection;
        }
    }

    internal static class PanelPlan
    {
        internal const string ManualItem = UiText.ManualItem;
        internal static int Limit(Corner corner, bool detail)
        {
            if (corner == Corner.TopLeft) return detail ? 100 : 130;
            if (corner == Corner.TopRight) return detail ? 100 : 120;
            return 160;
        }

        internal static void DrawCompatibility(UiPlan p, float width, string reason, bool mod, bool textOnly,
            Decision pick, string versions)
        {
            var lines = PanelText.Compatibility(reason, mod, textOnly, pick);
            float x = UiStyle.Margin, y = UiStyle.LeftTop;
            float w = Math.Min(600, width - 2 * x);
            var tone = textOnly ? Ink.Mid : Ink.Bad;
            p.Main = B(x, y, w, 130);
            p.Frame(p.Main, tone, 1, false);
            p.Label(lines[0], B(x + 14, y + 6, w - 28, 28), 18, tone, true);
            p.Label(lines[1], B(x + 14, y + 35, w - 28, 28), 16, Ink.Cream);
            p.Label(lines[2], B(x + 14, y + 65, w - 28, 28), 16, Ink.Cream, textOnly);
            p.Label(textOnly ? versions : versions + UiText.HideNotice, B(x + 14, y + 95, w - 28, 26), 14, Ink.Cream);
        }

        internal static bool Fault(string status)
        {
            return status == "runtime_mismatch" || status == "incompatible" || status == "probe_binding" ||
                status == "screen_gate" || status == "transport_setup" || status == "auto_start_failed" ||
                status != null && status.EndsWith("_version", StringComparison.Ordinal);
        }

        internal static string MainText(string status, bool battle)
        {
            if (Fault(status) || status == "disconnected" || status == "connected" ||
                status == "connecting" || status == "auto_starting" || status == "waiting_turn" ||
                status == "waiting" || status == "initial") return PanelText.Reason(status);
            return status == "blank" ? "" : UiStyle.Missing;
        }

        internal static Ink WinInk(double win) { return win >= .6 ? Ink.Good : win >= .3 ? Ink.Mid : Ink.Bad; }
        internal static string Percent(double value) { return value < .005 ? "<1%" : value >= .995 ? ">99%" : (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%"; }
        private static Bounds2 B(float x, float y, float w, float h) { return UiPlan.B(x, y, w, h); }

        internal static string Target(Decision d)
        {
            string name = (d.TargetName ?? UiText.Target).Split('（')[0];
            switch (d.TargetKind)
            {
                case "enemy": return d.TargetRanks.Length > 0 ? d.TargetRanks[0] + UiText.RankPrefix + name : name;
                case "enemies": return String.Join("、", d.TargetRanks) + UiText.Rank;
                case "area": return d.AreaLabel ?? UiText.Area;
                case "area_allies": return UiText.Allies;
                case "self": return UiText.Self;
                case "move": return d.TargetRanks.Length == 0 ? "" : d.TargetRanks[0] + UiText.PositionSuffix;
                default: return d.Actor == d.Target ? UiText.Self : name;
            }
        }

        private static string Skill(Decision d)
        {
            if (d.TargetKind == "pass" || d.Action == "pass") return UiText.Pass;
            if (d.TargetKind == "move") return UiText.Move;
            return (d.IsItem ? UiText.Use : "") + (d.SkillName ?? (d.IsItem ? UiText.Item : UiText.Skill));
        }

        internal static string Caption(Decision d) { return JoinAction(Skill(d), Target(d)); }

        private static string JoinAction(string skill, string target)
        {
            return String.IsNullOrEmpty(target) || skill == UiText.Pass ? skill : skill + " → " + target;
        }

        private static void LineText(UiPlan p, string text, Bounds2 rect, float size, Ink ink)
        {
            if (String.IsNullOrEmpty(text)) return;
            float measured = p.Measure(text, size, false);
            p.Label(text, rect, Math.Max(Math.Min(size, 12), size * Math.Max(.85f, Math.Min(1, rect.Width / measured))), ink);
        }

        internal static void Guide(UiPlan p, SettingsState prefs, float width, float height)
        {
            if (!p.AllowGuide || prefs.GuideSeen || !prefs.Panel) return;
            bool right = p.Main.X > width / 2;
            float x = right ? width - UiStyle.Margin - 432 : UiStyle.Margin;
            float y = p.Main.Y > height / 2 ? UiStyle.LeftTop : p.Main.Y + p.Main.Height + UiStyle.Gap;
            if (y + 38 > height * .31f)
            {
                y = p.Main.Y;
                x = right ? p.Main.X - UiStyle.Gap - 432 : p.Main.X + p.Main.Width + UiStyle.Gap;
            }
            p.Frame(B(x, y, 432, 38), Ink.Gold, 1, false);
            p.Label(UiText.FirstUse + Hotkeys.Display(prefs.AutoKey) + UiText.AutoGuide, B(x + 10, y + 4, 332, 30), 14, Ink.Cream);
            p.Control(UiText.Dismiss, "guide-seen", B(x + 348, y + 5, 76, 28), Ink.Gold);
        }

        internal static void DrawHistory(UiPlan p, float width, float height, Corner corner,
            IList<AutoBattleMove> history, bool details, bool battle = true)
        {
            if (history.Count == 0 || p.Main.Width == 0) return;
            p.AllowGuide = false;
            if (!details)
            {
                if (!battle)
                {
                    float hintX = Math.Min(p.Main.X, width - UiStyle.Margin - 196);
                    float hintY = p.Main.Y + (p.Main.Y > height / 2 ? -34 : 40);
                    p.Frame(B(hintX, hintY, 196, 28), Ink.Border, 1, false);
                    p.Label(UiText.ReviewHint, B(hintX + 8, hintY, 180, 28), 14, Ink.Cream);
                }
                return;
            }
            bool right = ((int)corner & 1) != 0, bottom = ((int)corner & 2) != 0;
            const float cardWidth = 560;
            float x = !battle || bottom ? (right ? width - UiStyle.Margin - cardWidth : UiStyle.Margin)
                : right ? p.Main.X - UiStyle.Gap - cardWidth : p.Main.X + p.Main.Width + UiStyle.Gap;
            float y = !battle ? p.Main.Y + p.Main.Height + 6 : bottom ? (right ? UiStyle.RightTop : UiStyle.LeftTop) : p.Main.Y;
            if (!battle && bottom) y = p.Main.Y - 6 - (32 + 20 * Math.Min(history.Count, 6));
            int count = Math.Min(history.Count, 6);
            x = Math.Max(UiStyle.Margin, Math.Min(x, width - UiStyle.Margin - cardWidth));
            p.Frame(B(x, y, cardWidth, 32 + count * 20), Ink.Border, 1, false);
            p.Label(UiText.Recent, B(x + 12, y + 5, 408, 22), 13, Ink.Gold, true);
            for (int i = 0; i < count; i++)
            {
                var move = history[history.Count - 1 - i];
                float row = y + 27 + i * 20;
                float caption = Math.Min(286, p.Measure(move.Caption, 14, false) + 2);
                p.Label(move.Caption, B(x + 12, row, caption, 20), 14, Ink.Cream);
                string result = String.Join(" · ", Nonempty(move.Outcome, move.Reason));
                float space = cardWidth - caption - 32;
                p.Label(HistoryText(p, result, space), B(x + 20 + caption, row, space, 20), 12, Ink.Muted);
            }
        }

        internal static string HistoryText(UiPlan p, string result, float space)
        {
            string fit = p.Fit(result, space, 12, false);
            if (fit == result) return result;
            int end = fit.LastIndexOfAny(new[] { '，', '。', '；', '、', ',', '！', '？' });
            return end > 0 ? fit.Substring(0, end) : fit;
        }

        private static IEnumerable<string> Nonempty(params string[] text)
        {
            foreach (string value in text)
                if (!String.IsNullOrEmpty(value)) yield return value;
        }

        private static string Notice(AutoBattlePanel auto, Decision d, out Ink ink)
        {
            ink = Ink.Muted;
            if (auto != null)
            {
                if (auto.ManualSelection && auto.On) { ink = Ink.Mid; return UiText.AfterDuel; }
                if (auto.Hint == UiText.Settling || auto.Hint == UiText.ItemWaiting)
                    return auto.Hint.Replace("{key}", auto.Key);
                if (auto.NeedsResume)
                {
                    ink = Ink.Bad;
                    return UiText.PausedReason + auto.Reason +
                        (auto.Reason == UiText.ItemMissing ? UiText.AfterConfirmation : UiText.Press) + auto.Key + UiText.Continue;
                }
                if (auto.Paused && d != null)
                {
                    ink = Ink.Bad;
                    return UiText.PausedReason + auto.Reason + (auto.Reason == ManualItem ? "" : auto.Ready ? UiText.Press + auto.Key + UiText.Continue : UiText.Manual);
                }
                if (auto.PlayerStopped && !auto.EveryFight && auto.Reason != null) return auto.Reason.Replace("{key}", auto.Key);
                if (auto.Hint != null) return auto.Hint.Replace("{key}", auto.Key);
                if (auto.EveryFightPaused && !auto.Active) { ink = Ink.Mid; return UiText.ErrorStreak + auto.Key + UiText.RecoverThisFight; }
            }
            return null;
        }

        internal static void Draw(UiPlan p, float width, float height, Corner corner, int scale,
            bool enabled, bool hint, string hintText, string status, bool battle, Decision d,
            bool showDetails, string settingsKey, int bottomShift = 0, double blink = 1, AutoBattlePanel auto = null,
            bool trainer4K = false, bool collapse = false)
        {
            bool right = ((int)corner & 1) != 0, bottom = ((int)corner & 2) != 0;
            bool active = auto != null && auto.Active;
            if (d != null && d.Stage != "final") { d = null; status = "initial"; }
            if (auto != null && auto.ManualSelection) d = null;
            string warning = d == null ? null : PanelText.ForecastWarning(d);
            bool details = !collapse && showDetails && d != null && d.Win.HasValue;
            bool countOnly = details && PanelText.Approximate(d);
            float s = Math.Min(scale, Limit(corner, showDetails)) / 100f;
            if (bottom) s = Math.Min(s, Math.Max(.8f, height / 1080f * 1.6f));
            string outcome = auto == null ? null : auto.Outcome;
            if (!enabled || hint && !active || !battle || outcome != null)
            {
                if (enabled || hint) DrawStatus(p, width, height, right, bottom, hint, hintText,
                    status, outcome, settingsKey, blink, auto, trainer4K);
                return;
            }

            p.AllowGuide = d != null && !active && !showDetails && (auto == null ||
                !auto.ManualSelection && !auto.Paused && !auto.PlayerStopped && !auto.EveryFight);
            string main = MainText(status, true);
            string reason = PanelText.Remedy(status, Hotkeys.Display(settingsKey));
            Ink mainInk = Fault(status) || status == "disconnected" ? Ink.Bad : main == UiStyle.Missing ? Ink.Mid : Ink.Cream;
            if (main == UiStyle.Missing) reason = PanelText.Reason(status) + UiText.PlayNow;
            if (active && (status == "waiting" || status == "waiting_turn") && auto.Round > 0) reason = UiText.Ordinal + auto.Round + UiText.Round + auto.Key + UiText.TakeOver;
            if (d != null) reason = PanelText.Explanation(d);
            if (auto != null && auto.ManualSelection)
            {
                main = UiText.Duelist; mainInk = Ink.Mid;
                reason = UiText.DuelistHint;
            }
            else if (d == null && auto != null && auto.Paused && !auto.NeedsResume && auto.StopCard && mainInk != Ink.Bad)
            {
                main = UiText.Paused; mainInk = Ink.Bad;
                reason = auto.Reason == ManualItem ? auto.Reason : auto.Reason + UiText.Manual;
            }
            Ink noticeInk;
            string notice = Notice(auto, d, out noticeInk);
            if (notice == null) notice = warning;
            else if (warning != null) reason = reason + " · " + warning;
            Ink edge = active ? Ink.Good : d == null && mainInk == Ink.Bad ? Ink.Bad : Ink.Border;
            float baseHeight = notice == null ? 96 : 118;
            float detailY = notice == null ? 89 : 112;
            float detailHeight = countOnly ? 28 : details ? 8 + (d.AlternateWin.HasValue ? 20 : 0) +
                (Metrics(d).Length != 0 ? 20 : 0) + (d.Samples > 0 || d.ExplanationDetail != null ? 20 : 0) : 0;
            bool secondLine = bottom && (bottomShift != 0 || notice != null);
            // On wide screens reserve the same
            // fraction of the physical viewport above the heroes as at 16:9.
            float top = right ? UiStyle.RightTop : UiStyle.LeftTop;
            if (!bottom) s = Math.Min(s, Math.Max(.8f, (height * .31f - top) / (baseHeight + detailHeight)));
            float h = (bottom ? 36 + (details || secondLine ? 20 : 0) : baseHeight + detailHeight) * s;
            float leftEdge = bottom && !right && bottomShift != 0 ? Math.Min(620, width * .32f) : UiStyle.Margin;
            float rightEdge = width - (bottom && right && bottomShift != 0 ? Math.Min(560, width * .29f) : UiStyle.Margin);
            float w = Math.Min(rightEdge - leftEdge, bottom ? Math.Min(UiStyle.Strip, (bottomShift == 0 ? 1160 : 760) * s) : UiStyle.Card * s);
            float x = right ? rightEdge - w : leftEdge;
            float y = bottom ? height - UiStyle.Bottom - h : top;
            p.Main = B(x, y, w, h);
            p.Frame(p.Main, edge, 1, true);
            if (!bottom && details) p.Expanded = B(x, y + baseHeight * s, w, detailHeight * s);
            float left = x + 12 * s, end = x + w - 12 * s, room = end - left;
            float rowY = y + (bottom ? 8 : 10) * s;
            float controls = Header(p, end, rowY, s, showDetails, auto, d != null);
            if (!bottom)
            {
                p.Shape("box", B(left + s, rowY + 8 * s, 6 * s, 6 * s), p.Color(Ink.Gold), 45);
                p.Label(UiStyle.TitleText, B(left + 12 * s, rowY, controls - left - 18 * s, 22 * s), 13 * s, Ink.Gold, true);
                if (d != null)
                {
                    p.Shape("box", B(left - 6 * s, y + 34 * s, room + 12 * s, 28 * s), UiPlan.Alpha(p.Color(Ink.Gold), 33));
                    p.Shape("box", B(left + s, y + 45 * s, 6 * s, 6 * s), p.Color(Ink.Gold), 45);
                }
                float indent = d == null ? 0 : 12 * s;
                DrawPick(p, d, main, mainInk, left + indent, y + 34 * s, room - indent, s);
                LineText(p, reason, B(left, y + 64 * s, room, 20 * s), 15 * s, Ink.Muted);
                if (notice != null)
                {
                    if (noticeInk != Ink.Muted)
                        p.Frame(B(left - 6 * s, y + 87 * s, room + 12 * s, 20 * s), noticeInk, 1, false,
                            noticeInk == Ink.Bad ? 0xeb4d120fu : 0xe047240au);
                    LineText(p, notice, B(left, y + 87 * s, room, 20 * s), 13 * s, noticeInk);
                }
                if (details) DrawDetails(p, d, left, y + detailY * s, room, s);
            }
            else
            {
                float available = controls - left - 8 * s;
                float reasonRoom = secondLine || notice == null && String.IsNullOrEmpty(reason) ? 0 :
                    Math.Min(available * .46f, p.Measure(notice ?? reason, 14 * s, false) + 10 * s);
                float pick = Math.Min(available - reasonRoom, d == null ? p.Measure(main, 20 * s, true) + 4 * s :
                    p.Measure(Caption(d), 20 * s, true) + (PanelText.Approximate(d) ? 140 : 95) * s);
                DrawPick(p, d, main, mainInk, left, y + 4 * s, pick, s);
                if (!secondLine)
                    LineText(p, reason, B(left + pick + 8 * s, y + 4 * s, available - pick - 8 * s, 28 * s), 14 * s, Ink.Muted);
                string more = details && !countOnly ? String.Join(" · ", Nonempty(Alternate(d), Metrics(d))) : "";
                string context = notice == null ? reason : notice + " · " + reason;
                if (details)
                {
                    string count = PanelText.SampleCount(d);
                    float countWidth = p.Measure(count, 14 * s, false) + 1;
                    p.Label(count, B(end - countWidth, y + 32 * s, countWidth, 20 * s), 14 * s, Ink.Muted);
                    room -= countWidth + 8 * s;
                }
                if (secondLine || details)
                    LineText(p, String.Join(" · ", Nonempty(secondLine ? context : null, more)),
                        B(left, y + 32 * s, room, 20 * s), 14 * s, notice == null ? Ink.Cream : noticeInk);
            }
            if (active && d != null && auto.Dwell > 0)
                p.Shape("box", B(x + 1, y + h - 3 * s - 1, (w - 2) * auto.Dwell, 3 * s), p.Color(Ink.Good));
        }

        private static void DrawStatus(UiPlan p, float width, float height, bool right, bool bottom, bool hint,
            string hintText, string status, string outcome, string key, double blink, AutoBattlePanel auto, bool trainer4K)
        {
            p.AllowGuide = !hint && outcome == null && status == "connected";
            Ink ink = hint ? Ink.Gold : status == "disconnected" || Fault(status) ? Ink.Bad :
                outcome != null || status == "connected" ? Ink.Good : Ink.Mid;
            string text = hint ? hintText : outcome ?? MainText(status, false);
            string extra = "";
            if (!hint && outcome == null)
            {
                string remedy = PanelText.Remedy(status, key);
                if (status == "disconnected") text = UiText.Reconnect;
                else if (remedy.Length != 0) text += (text.EndsWith("…", StringComparison.Ordinal) ? " " : "，") + remedy;
            }
            if (!hint && ink == Ink.Good && auto != null)
            {
                if (auto.EveryFightPaused)
                {
                    ink = Ink.Mid;
                    text = (outcome == null ? "" : outcome + " · ") + UiText.ErrorStreakOutside + auto.Key + UiText.RecoverOneFight;
                }
                else if (auto.EveryFightEnabled) extra = UiText.EveryOn;
            }
            string settings = hint ? "" : Hotkeys.Display(key) + UiText.SettingsSuffix;
            float tw = p.Measure(text, 14, false), ew = extra.Length == 0 ? 0 : p.Measure(extra, 14, false) + 8;
            float kw = settings.Length == 0 ? 0 : p.Measure(settings, 14, false) + 8;
            float w = tw + ew + kw + 44;
            float x = right ? width - UiStyle.Margin - w : UiStyle.Margin;
            float y = bottom ? height - UiStyle.Bottom - 34 : right ? UiStyle.RightTop : UiStyle.LeftTop;
            if (trainer4K) y += 12;
            p.Main = B(x, y, w, 34);
            p.Frame(p.Main, ink == Ink.Bad ? Ink.Bad : Ink.Border, 1, false);
            p.Shape("box", B(x + 12, y + 13, 8, 8), UiPlan.Alpha(p.Color(ink),
                (byte)(status == "connecting" && !hint ? 255 * blink : 255)), 45);
            p.Label(text, B(x + 28, y, tw + 1, 34), 14, Ink.Cream);
            p.Label(extra, B(x + 36 + tw, y, ew, 34), 14, Ink.Good);
            p.Label(settings, B(x + 36 + tw + ew, y, kw, 34), 14, Ink.Muted);
        }

        private static float Header(UiPlan p, float right, float y, float s, bool details, AutoBattlePanel auto, bool final)
        {
            p.Control("", "open", B(right - 22 * s, y, 22 * s, 20 * s), Ink.Gold, 12 * s, icon: "gear", hitHeight: 28 * s);
            right -= 28 * s;
            float detailWidth = p.Measure(UiText.Details, 12 * s, false) + 12 * s;
            p.Control(UiText.Details, "details", B(right - detailWidth, y, detailWidth, 20 * s), Ink.Gold, 12 * s, details, hitHeight: 28 * s);
            right -= detailWidth;
            if (auto == null) return right;
            right -= 6 * s;
            string prefix = UiText.AutoPrefix + auto.Key;
            bool on = auto.On;
            bool paused = auto.Paused || auto.EveryFightPaused && !on && !auto.PlayerStopped;
            Ink ink = on ? Ink.Good : paused ? Ink.Mid : auto.Ready ? Ink.Gold : Ink.Muted;
            string state = on ? UiText.On : paused ? UiText.Pause : UiText.Off;
            string action = on ? "auto-stop" : final && auto.Ready ? "auto-start" : null;
            float size = 12 * s, prefixW = p.Measure(prefix, size, false), stateW = p.Measure(state, size, false);
            float w = prefixW + stateW + 29 * s;
            var rect = B(right - w, y, w, 20 * s);
            p.Toggle(prefix, state, action, rect, size, ink, on, paused ? (byte)36 : auto.Ready && !on ? (byte)26 : (byte?)null, 28 * s, s);
            return rect.X;
        }

        private static void DrawPick(UiPlan p, Decision d, string main, Ink ink, float x, float y, float w, float s)
        {
            float size = UiStyle.MainText * s, h = 28 * s;
            if (d == null)
            {
                p.Label(main, B(x, y, w, h), size, ink, true);
                return;
            }
            string skill = Skill(d), target = Target(d);
            if (d.TargetKind == "pass" || d.Action == "pass") target = "";
            string probability = PanelText.WinText(d);
            float numberWidth = probability.Length == 0 ? 0 : p.Measure(probability, size, true) + 1;
            float winLabelWidth = probability.Length == 0 ? 0 : p.Measure(UiStyle.Win, UiStyle.Small * s, false) + 7;
            string separator = target.Length == 0 ? "" : " → ";
            string first = skill + separator;
            float prefixWidth = p.Measure(first, size, true);
            string rank = d.TargetKind == "move" || d.TargetKind == "enemies" ? target :
                d.TargetKind == "enemy" && d.TargetRanks.Length > 0 ? d.TargetRanks[0] + UiText.Rank : "";
            float available = w - numberWidth - winLabelWidth - (probability.Length == 0 ? 0 : 8);
            float full = prefixWidth + p.Measure(target, size, true) + 2;
            if (full > available)
            {
                size *= Math.Max(.80f, available / full);
                prefixWidth = p.Measure(first, size, true);
            }
            string reserve = target.Length == 0 ? "" : rank.Length == 0 ? target.Substring(0, Math.Min(4, target.Length)) : target != rank ? rank + " …" : rank;
            if (prefixWidth + p.Measure(reserve, size, true) > available)
            {
                // Preserve the complete skill and numbered target. Reserve the forecast first,
                // then compact the action text only when the card really needs the space.
                float needed = prefixWidth + p.Measure(reserve, size, true);
                if (needed > 0) size *= Math.Min(1, available / needed);
                prefixWidth = p.Measure(first, size, true);
            }
            if (prefixWidth + p.Measure(reserve, size, true) > available)
            {
                float room = available - p.Measure(separator + reserve, size, true) - 2;
                first = p.Fit(skill, room, size, true) + separator;
                prefixWidth = p.Measure(first, size, true);
            }
            p.Label(first, B(x, y, prefixWidth + 1, h), size, Ink.Cream, true, false, false);
            float targetWidth = available - prefixWidth;
            string fitted = targetWidth > 0 ? p.Fit(target, targetWidth, size, true) : "";
            if (rank.Length > 0 && !fitted.StartsWith(rank, StringComparison.Ordinal)) fitted = p.Fit(rank, targetWidth, size, true);
            p.Label(fitted, B(x + prefixWidth, y, targetWidth, h),
                size, Ink.Cream, true, false, false);
            if (probability.Length == 0) return;
            p.Label(UiStyle.Win, B(x + w - numberWidth - winLabelWidth, y, winLabelWidth, h), UiStyle.Small * s, Ink.Muted);
            p.Label(probability, B(x + w - numberWidth, y, numberWidth + 1, h), UiStyle.MainText * s,
                WinInk(d.Win.Value), true);
        }

        private static string Alternate(Decision d)
        {
            return d.AlternateWin.HasValue ? UiText.Alternate + JoinAction(d.AlternateSkill, d.AlternateTarget) + " " + Percent(d.AlternateWin.Value) : "";
        }

        private static string AfterBattle(Decision d)
        {
            return d.Boss ? "" : String.Join(" · ", Nonempty(
                d.Hp.HasValue ? UiText.RemainingHp + Percent(d.Hp.Value) : null,
                d.Stress.HasValue ? UiText.RemainingStress + (d.Stress.Value * 10).ToString("0.0", CultureInfo.InvariantCulture) : null));
        }

        private static string Risk(Decision d)
        {
            return d.HeroRisk ?? (d.AnyDeath.HasValue ? UiText.DeathRisk + Percent(d.AnyDeath.Value) : "");
        }

        private static string Metrics(Decision d) { return String.Join(" · ", Nonempty(AfterBattle(d), Risk(d))); }

        private static void DrawDetails(UiPlan p, Decision d, float x, float y, float w, float s)
        {
            p.Shape("box", B(x, y, w, s), UiPlan.Alpha(p.Color(Ink.Gold), 89));
            y += 3 * s;
            float line = 20 * s, size = 14 * s;
            if (PanelText.Approximate(d))
            {
                p.Label(PanelText.SampleCount(d), B(x, y, w, line), size, Ink.Muted);
                return;
            }
            if (d.AlternateWin.HasValue)
            {
                string pct = Percent(d.AlternateWin.Value);
                float pw = p.Measure(pct, size, false), bar = 88 * s, bx = x + w - pw - bar - 10 * s;
                LineText(p, UiText.Alternate + JoinAction(d.AlternateSkill, d.AlternateTarget), B(x, y, bx - x - 6 * s, line), size, Ink.Blue);
                p.Shape("box", B(bx, y + 6 * s, bar, 8 * s), 0x22ffffff);
                p.Shape("box", B(bx, y + 6 * s, bar * (float)d.AlternateWin.Value, 8 * s), p.Color(Ink.Blue));
                p.Label(pct, B(x + w - pw, y, pw + 1, line), size, Ink.Blue);
                y += line;
            }
            if (Metrics(d).Length != 0)
            {
                string after = AfterBattle(d), risk = Risk(d);
                if (after.Length > 0 && risk.Length > 0) after += " · ";
                float aw = p.Measure(after, size, false);
                p.Label(after, B(x, y, aw + 1, line), size, Ink.Cream);
                LineText(p, risk, B(x + aw, y, w - aw, line), size, d.AnyDeath >= .05 ? Ink.Bad : Ink.Cream);
                y += line;
            }
            string timing = PanelText.SampleCount(d) + (d.ElapsedMs.HasValue
                ? " · " + (d.ElapsedMs.Value / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + UiText.Seconds : "");
            float timingW = p.Measure(timing, 12 * s, false);
            LineText(p, d.ExplanationDetail, B(x, y, w - timingW - 8 * s, line), 12 * s, Ink.Muted);
            p.Label(timing, B(x + w - timingW, y, timingW + 1, line), 12 * s, Ink.Muted);
        }
    }
}
