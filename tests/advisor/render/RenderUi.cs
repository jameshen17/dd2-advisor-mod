using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using DD2Advisor;
using Newtonsoft.Json.Linq;

internal static class RenderUi
{
    private static readonly FontFamily Family = new FontFamily("Microsoft YaHei UI");
    private static string folder;
    private static int pixels, height;
    private static float scale, viewWidth = 1920, viewHeight = 1080;

    private static void Viewport(int width)
    {
        pixels = width;
        height = width == 3440 ? 1440 : width * 9 / 16;
        scale = (float)Math.Sqrt(width / 1920f * (height / 1080f));
        viewWidth = pixels / scale;
        viewHeight = height / scale;
    }

    private static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); return 1; }
    }

    private static void Run(string[] args)
    {
        CheckAttritionWidths();
        if (args[0] == "--attrition-widths") return;
        if (args.Length > 1 && args[1] == "--autoplay")
        {
            RenderAutoPlay(args[0]);
            return;
        }
        foreach (int width in new[] { 1920, 2560, 3840, 3440 })
        {
            Viewport(width);
            folder = Path.Combine(args[0], pixels + "x" + height);
            Directory.CreateDirectory(folder);
            var states = new List<Tile>();
            var corners = new List<Tile>();
            var settings = new List<Tile>();
            string[] statuses = { "panel_closed", "loading", "service_version", "connecting", "disconnected",
                "connected", "waiting_turn", "incomplete_state", "waiting", "initial", "final" };
            for (int i = 0; i < statuses.Length; i++)
            {
                string status = statuses[i];
                bool battle = i != 3 && i != 4 && i != 5;
                states.Add(Draw(i.ToString("00") + "-" + status, false, p => {
                    if (status == "loading") return;
                    PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, i != 0, i == 0,
                        UiStyle.PanelClosed("F8"), status, battle, i >= 9 ? Sample(i == 9, false, false, false) : null,
                        i == 10, "F11", auto: new AutoBattlePanel(false, i == 10, 1, "F10", null));
                    if (i == 0 || i >= 9) Marks(p, i == 9);
                }, 14, 110, 850, 215));
            }
            states.Add(Draw("welcome", false, p => {
                PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, true, false, null, "connected", false, null, false, "F11");
                p.AllowGuide = true;
                PanelPlan.Guide(p, new SettingsState(null), viewWidth, viewHeight);
                if (!p.Nodes.Any(n => n.Text == "按 F10 开始自动出招，再按一次停止"))
                    throw new InvalidOperationException("First-use shortcut hint");
            }, 14, 110, 520, 215));
            foreach (var item in new[] {
                Tuple.Create("self-check-outside", "service_version", false),
                Tuple.Create("connecting-in-battle", "connecting", true),
                Tuple.Create("disconnected-in-battle", "disconnected", true),
                Tuple.Create("unsupported-chapter", "unsupported_chapter", true)
            })
                states.Add(Draw(item.Item1, false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                    true, false, null, item.Item2, item.Item3, null, false, "F11"), 14, 110, 850, 215));
            foreach (var status in new[] { "auto_starting", "auto_start_failed", "blank", "native_version",
                "game_version", "incompatible", "probe_binding", "screen_gate", "transport_setup", "runtime_mismatch",
                "unsupported_action", "unmapped", "no_evidenced_choice", "timeout", "worker_unavailable" })
                states.Add(Draw("state-" + status, false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                    true, false, null, status, status != "auto_start_failed", null, false, "F11"), 14, 110, 850, 215));
            var autoStates = new[] {
                Tuple.Create("active", new AutoBattlePanel(true, false, 2, "F10", null) { Dwell = .65f }),
                Tuple.Create("paused", new AutoBattlePanel(false, true, 2, "F10", "这一手没能打出去")),
                Tuple.Create("waiting-to-start", new AutoBattlePanel(false, false, 2, "F10", null) { EveryFight = true }),
                Tuple.Create("ready", new AutoBattlePanel(false, true, 2, "F10", null)),
                Tuple.Create("unavailable", new AutoBattlePanel(false, false, 2, "F10", null)),
                Tuple.Create("duelist", new AutoBattlePanel(true, false, 2, "F10", null, manualSelection: true)),
                Tuple.Create("player-stopped", new AutoBattlePanel(false, false, 2, "F10", "你已接手，自动出招已关") { PlayerStopped = true }),
                Tuple.Create("start-hint", new AutoBattlePanel(false, false, 2, "F10", null, "建议还没算完，稍后再按 {key}")),
                Tuple.Create("every-fight-paused", new AutoBattlePanel(false, false, 2, "F10", null) { EveryFightPaused = true }),
                Tuple.Create("paused-no-advice", new AutoBattlePanel(false, false, 2, "F10", "读不到战斗")),
                Tuple.Create("rearmed-after-pause", new AutoBattlePanel(false, false, 2, "F10", "读不到战斗") { EveryFight = true }),
                Tuple.Create("rearmed-after-stop", new AutoBattlePanel(false, false, 2, "F10", "自动出招已关，按 {key} 再打开")
                    { EveryFight = true, PlayerStopped = true }),
                Tuple.Create("manual-item", new AutoBattlePanel(false, false, 2, "F10", PanelPlan.ManualItem))
            };
            foreach (var item in autoStates)
                states.Add(Draw(item.Item1, false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                    true, false, null, item.Item1.StartsWith("rearmed-") ? "waiting_turn" : "waiting", true,
                    item.Item1 == "paused-no-advice" || item.Item1 == "start-hint" || item.Item1 == "waiting-to-start" || item.Item1.StartsWith("rearmed-") ? null : Sample(false, false, false, false), true, "F11", auto: item.Item2),
                    14, 110, 850, 215));
            var guards = new List<Tile>();
            string[] reasons = { "游戏程序集已更新", "规则表或 DLC 已变化", "插件混装 · 版本不一致",
                "模组「测试模组」包含战斗规则表", "无法确认当前存档的模组，仅显示文字建议",
                "模组「测试模组」的规则不明，仅显示文字建议" };
            for (int i = 0; i < reasons.Length; i++)
            {
                var pick = Sample(i == 4, false, false, false);
                guards.Add(Draw("guard-" + i, false, p => {
                    PanelPlan.DrawCompatibility(p, viewWidth, reasons[i], i == 3, i >= 4, pick, "游戏 1.0 · 顾问 " + UiStyle.Version);
                    AssertZone(p, Corner.TopLeft);
                    if (p.Main.Y < 116 * viewHeight / 1080f)
                        throw new InvalidOperationException("Compatibility notice covers combat HUD");
                    if (p.Nodes.Any(n => n.Text != null && n.Text.Contains("%")) ||
                        p.Nodes.Any(n => n.Text != null && n.Text.Contains(PanelPlan.Caption(pick))) != (i == 5))
                        throw new InvalidOperationException("Unexpected compatibility advice");
                }, 0, 102, 650, 170));
            }
            Sheet(guards, args[0], "compatibility", 650, 170);
            var forecasts = new List<Tile>();
            foreach (string notice in new[] { "partialActions", "inventoryFallback", "partialMemory", "small",
                "missing", "special", "forced", "small-compact", "small-zero", "small-full", "small-strip", "normal-strip" })
            {
                bool strip = notice.EndsWith("-strip", StringComparison.Ordinal);
                bool details = notice != "small-compact";
                var pick = Sample(false, false, false, false, notice: notice);
                forecasts.Add(Draw(notice, false, p => {
                    PanelPlan.Draw(p, viewWidth, viewHeight, strip ? Corner.BottomLeft : Corner.TopLeft, 100,
                        true, false, null, "final", true, pick, details, "F11", bottomShift: strip ? 1 : 0,
                        auto: new AutoBattlePanel(false, true, 2, "F10", null));
                    if (p.Nodes.Any(n => n.Text == UiStyle.Win) != pick.Win.HasValue ||
                        pick.Win.HasValue && (!p.Nodes.Any(n => n.Text == PanelText.WinText(pick)) ||
                            p.Nodes.Any(n => n.Text != null && n.Text.Contains(PanelText.SampleCount(pick))) != details))
                        throw new InvalidOperationException("Missing forecast or simulation count: " + notice);
                }, 14, 110, strip ? 1350 : 850, strip ? 105 : 180));
            }
            Sheet(forecasts, args[0], "forecasts", 485, 180);
            states.Add(Draw("outside-every-fight-paused", false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                true, false, null, "connected", false, null, true, "F11",
                auto: new AutoBattlePanel(false, false, 2, "F10", null) { EveryFightPaused = true }),
                14, 110, 850, 225));
            states.Add(Draw("settings-blocked", false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                true, true, UiStyle.BattleSettings, "waiting", true, null, false, "F11"), 14, 110, 850, 225));
            foreach (string outcome in new[] { "战斗胜利", "战斗失败", "已撤退", "战斗结束" })
                states.Add(Draw(outcome, false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100,
                    true, false, null, "connected", false, null, true, "F11",
                    auto: new AutoBattlePanel(false, false, 2, "F10", null) { Outcome = outcome, EveryFightEnabled = true }),
                    14, 110, 850, 215));
            foreach (Corner corner in Enum.GetValues(typeof(Corner)))
                foreach (int percent in new[] { 80, 100, 130, 160 })
                    foreach (bool expanded in new[] { false, true })
                    {
                        bool right = ((int)corner & 1) != 0, bottom = ((int)corner & 2) != 0;
                        corners.Add(Draw(corner + "-" + percent + (expanded ? "-expanded" : "-compact"), false, p => {
                            PanelPlan.Draw(p, viewWidth, viewHeight, corner, percent, true, false, null, "final", true,
                                Sample(false, false, false, true), expanded, "F11", auto: new AutoBattlePanel(false, true, 2, "F10", null));
                            AssertZone(p, corner);
                            Marks(p, false);
                        }, bottom ? right ? 554 : 16 : right ? 1126 : 16, bottom ? 974 : 110,
                            bottom ? 1350 : 785, bottom ? 105 : 225));
                    }
            foreach (var corner in new[] { Corner.BottomLeft, Corner.BottomRight })
                corners.Add(Draw("avoid-" + corner, false, p => {
                    PanelPlan.Draw(p, viewWidth, viewHeight, corner, 160, true, false, null, "final", true,
                        Sample(false, false, false, true), true, "F11", 1, auto: new AutoBattlePanel(false, true, 2, "F10", "连接断开"));
                    AssertZone(p, corner);
                }, 0, 0, 1350, 105));
            foreach (bool contrast in new[] { false, true })
                settings.Add(Draw(contrast ? "settings-contrast" : "settings-normal", contrast, p => {
                    var prefs = new SettingsState(null) { Contrast = contrast, Scale = contrast ? 160 : 80,
                        Position = contrast ? Corner.TopRight : Corner.TopLeft };
                    SettingsPlan.Draw(p, viewWidth, viewHeight, prefs, contrast ? 2 : -1, null, 0, SettingsPlan.ConnectionLabel("connected", null),
                        UiStyle.SelfCheck("connected", null), UiStyle.RecordingActive, "");
                }, 620, 285, 680, 512));
            foreach (string action in new[] { "preview", "delete", "conflict", "offline" })
                settings.Add(Draw("settings-" + action, false, p => {
                    var prefs = new SettingsState(null) { RecordingMode = "detailed" };
                    if (action != "offline")
                        prefs.Evidence.Request = request => System.Threading.Tasks.Task.FromResult(new JObject {
                            { "ok", true }, { "ticket", "fixture" }, { "number", 12 },
                            { "files", new JObject { { "battle.json", "redacted" } } } });
                    if (action != "conflict") prefs.Evidence.Command(action == "delete" ? action : "preview");
                    prefs.Tick(0);
                    SettingsPlan.Draw(p, viewWidth, viewHeight, prefs, action == "conflict" ? 1 : -1,
                        action == "conflict" ? "这是游戏按键，请换一个" : null, 0, "已连接", "正常", "正在记录", "");
                }, 620, 285, 680, 512));
            Sheet(states, args[0], "states", 405, 162);
            Sheet(corners, args[0], "corners", 510, 145);
            Sheet(settings, args[0], "settings", 615, 432);
            Console.WriteLine("{0}x{1}: {2} states; 12 forecasts; 34 layouts; 6 settings", pixels, height, states.Count);
        }
    }

    private static void RenderAutoPlay(string output)
    {
        var decision = Sample(false, false, false, false, common: true);
        var frame = new AutoBattleFrame { Battle = "render", Sequence = 1 };
        var move = new AutoBattleMove(frame, decision);
        move.Observe(new JObject { { "battle", "render" }, { "turn_seq", 1 }, { "status", "executed" },
            { "actor", 1 }, { "skill", "fixture" }, { "action", "fixture" }, { "target", 2 }, { "observed_damage", 8 } });
        var history = Enumerable.Repeat(move, 6).ToList();
        foreach (int width in new[] { 1920, 2560, 3840, 3440 })
        {
            Viewport(width);
            folder = Path.Combine(output, width.ToString());
            Directory.CreateDirectory(folder);
            var tiles = new List<Tile>();
            tiles.Add(Draw("history", false, p => {
                PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, true,
                    false, null, "final", true, decision, true, "F11",
                    auto: new AutoBattlePanel(true, false, 2, "F10", null) { EveryFight = true, Dwell = .65f });
                if (!p.Nodes.Any(n => n.Text == PanelPlan.Target(decision)) ||
                    !p.Nodes.Any(n => n.Text != null && n.Text.StartsWith("夺目表演")))
                    throw new InvalidOperationException("Main pick truncated at " + width);
                PanelPlan.DrawHistory(p, viewWidth, viewHeight, Corner.TopLeft, history, true);
                if (PanelPlan.HistoryText(p, "先稳住，等敌人行动后再补血", p.Measure("先稳住，等敌人", 12, false)) != "先稳住")
                    throw new InvalidOperationException("History punctuation");
                if (!p.Nodes.Any(n => n.Text != null && n.Text.Contains("减少本回合承伤")))
                    throw new InvalidOperationException("Lost history reason at " + width);
                if (p.Nodes.Count(n => n.Text != null && n.Text.Contains("伤害 8")) != 6 ||
                    !p.Nodes.Any(n => n.Text == "最近出招"))
                    throw new InvalidOperationException("History clipped at width " + width);
                foreach (var node in p.Nodes.Where(n => n.Text != null))
                    if (node.Rect.Y < 0 || node.Rect.Y + node.Rect.Height > viewHeight ||
                        node.Rect.X < 0 || node.Rect.X + node.Rect.Width > viewWidth)
                        throw new InvalidOperationException("History outside viewport at width " + width);
            }, 14, 110, 1070, 220));
            tiles.Add(Draw("ended-history", false, p => {
                PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, true, false, null, "connected", false,
                    null, true, "F11", auto: new AutoBattlePanel(false, false, 2, "F10", null) { Outcome = "战斗胜利" });
                PanelPlan.DrawHistory(p, viewWidth, viewHeight, Corner.TopLeft, history, true, false);
            }, 14, 110, 1070, 220));
            tiles.Add(Draw("ended-compact", false, p => {
                PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, true, false, null, "connected", false,
                    null, false, "F11", auto: new AutoBattlePanel(false, false, 2, "F10", null) { Outcome = "战斗胜利" });
                PanelPlan.DrawHistory(p, viewWidth, viewHeight, Corner.TopLeft, history, false, false);
            }, 14, 110, 475, 130));
            tiles.Add(Draw("trainer", false, p => PanelPlan.Draw(p, viewWidth, viewHeight, Corner.TopLeft, 100, true,
                false, null, "connected", false, null, false, "F11", trainer4K: width == 3840),
                14, 110, 520, 96));
            tiles.Add(Draw("preferences", false, p => {
                SettingsPlan.Draw(p, viewWidth, viewHeight, new SettingsState(null),
                -1, null, 0, "已连接", "正常", "开启", "");
                if ((p.Nodes[1].Color >> 24) != 255 || !p.Nodes.Any(n => n.Text == UiText.Bundled))
                    throw new InvalidOperationException("Settings contrast or bundled version");
            }, (int)(viewWidth / 2 - 350), (int)(viewHeight / 2 - 295), 700, 590));
            tiles.Add(Draw("gold-markers", false, p => {
                Marks(p, false);
                MarkerPlan.Draw(p, new Bounds2(1010 * pixels / 1920f, 865 * height / 1080f,
                    84 * pixels / 1920f, 84 * height / 1080f), new Bounds2[0], scale, false, true, 0, true);
            }, (int)(viewWidth * .32f), (int)(viewHeight * .245f), (int)(viewWidth * .42f), (int)(viewHeight * .68f)));
            Sheet(tiles, output, "history", 640, 470);
            Console.WriteLine("Auto-play and history rendered at {0}x{1}", width, height);
        }
    }

    private const string AttritionSummary = "整体风险更低";
    private const string AttritionDetail = "战后血量 −14.2%、压力 −0.81";

    private static void CheckAttritionWidths()
    {
        var decision = Sample(false, false, false, true, true);
        int count = 0;
        using (var image = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(image))
        foreach (float displayScale in new[] { 1f, 4f / 3 })
        foreach (Corner corner in Enum.GetValues(typeof(Corner)))
        foreach (int percent in new[] { 80, 100, 130, 160 })
        foreach (bool details in new[] { false, true })
        {
            var p = new UiPlan(false, displayScale, (text, size, bold) => Measure(g, text, size, bold));
            PanelPlan.Draw(p, viewWidth, viewHeight, corner, percent, true, false, null, "final", true, decision, details, "F11");
            AssertZone(p, corner);
            var summary = p.Nodes.SingleOrDefault(n => n.Text == AttritionSummary);
            var evidence = p.Nodes.SingleOrDefault(n => n.Text == AttritionDetail);
            if (summary == null && (int)corner < 2 || summary != null && p.Measure(summary.Text, summary.Font, false) > summary.Rect.Width ||
                (!details && evidence != null) ||
                evidence != null && p.Measure(evidence.Text, evidence.Font, false) > evidence.Rect.Width)
                throw new InvalidOperationException("Attrition reason width: " + corner + " " + percent + " " + details);
            count++;
        }
        Console.WriteLine("Attrition summary and details fit in {0} layouts using measured Windows text", count);
    }

    private static float Measure(Graphics g, string text, float size, bool bold)
    {
        using (var font = new Font(Family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            return g.MeasureString(text, font, 8192, StringFormat.GenericTypographic).Width * 1.025f;
    }

    private static Decision Sample(bool early, bool warning, bool boss, bool longNames, bool attrition = false, string notice = null, bool common = false)
    {
        var row = new JObject {
            { "v", 1 }, { "type", "advice" }, { "session", "render" }, { "key", "render" },
            { "epoch", 1 }, { "ping", 1 }, { "stage", early ? "initial" : "final" }, { "rev", early ? 1 : 2 },
            { "actor", 1 }, { "target", 2 }, { "skill", "fixture" }, { "reason", "policy" },
            { "targetKind", "enemy" }, { "targetRanks", new JArray(1) }, { "targetIds", new JArray(2) },
            { "skillName", longNames ? "确立最后一道坚韧的防线" : "致命一击" },
            { "targetName", longNames ? "身披深红披风的失落末路冒险者" : "迷途战士" },
            { "explanation", "能击倒前排敌人，减少本回合承伤" }, { "elapsedMs", 1240 },
            { "partyVerified", !warning }, { "partialMemory", warning }, { "boss", boss }
        };
        if (common)
        {
            row["skillName"] = "夺目表演";
            row["targetName"] = "失落末路冒险者";
            row["targetRanks"] = new JArray(2);
        }
        if (!early)
        {
            var stats = new JObject { { "samples", 800 }, { "win", .72 } };
            if (!boss) { stats["hp"] = .69; stats["stress"] = .34; stats["anyDeath"] = .06;
            }
            row["forecast"] = stats;
            row["alternate"] = new JObject { { "skillName", "\u6218\u5730\u533b\u7597" },
                { "targetName", "\u5f3a\u76d7" }, { "win", .64 } };
        }
        if (notice == "small") { row["forecast"]["samples"] = 16; row["forecast"]["win"] = .625; }
        else if (notice != null && notice.StartsWith("small-", StringComparison.Ordinal))
        {
            row["forecast"]["samples"] = 80;
            row["forecast"]["win"] = notice == "small-zero" ? 0 : notice == "small-full" ? 1 : .72;
        }
        else if (notice == "missing" || notice == "forced" || notice == "special")
        {
            row.Remove("forecast");
            row.Remove("alternate");
            if (notice == "forced") { row["reason"] = "forced"; row["explanation"] = "这一手只能这样出"; }
            if (notice == "special") row["lockDecision"] = true;
        }
        else if (notice != null && notice != "normal-strip") row[notice] = true;
        if (attrition)
        {
            row["explanation"] = AttritionSummary;
            row["explanationDetail"] = AttritionDetail;
        }
        return Decision.Decode(Encoding.UTF8.GetBytes(row.ToString()));
    }

    private static void AssertZone(UiPlan p, Corner corner)
    {
        bool right = ((int)corner & 1) != 0, bottom = ((int)corner & 2) != 0;
        foreach (var r in new[] { p.Main, p.Expanded })
        {
            if (r.Width == 0) continue;
            if (!r.IsVisible(viewWidth, viewHeight) || (bottom ? r.Y < viewHeight * .902f || r.Y + r.Height > viewHeight - 9.9 :
                r.Y + r.Height > Math.Min(326.1, viewHeight * .31f + .1f) || (right ? r.X < viewWidth - 768.1 : r.X + r.Width > 768.1)))
                throw new InvalidOperationException("Out of zone: " + corner + " " + r.X + " " + r.Y + " " + r.Width + " " + r.Height);
        }
    }

    private static void Marks(UiPlan p, bool initial, bool contrast = false)
    {
        MarkerPlan.Draw(p, UiPlan.B(710 * pixels / 1920f, 865 * height / 1080f, 84 * pixels / 1920f, 84 * height / 1080f),
            new[] { UiPlan.B(1317 * pixels / 1920f, 294 * height / 1080f, 44 * pixels / 1920f, 34 * height / 1080f) },
            scale, initial, contrast, 0, false);
    }

    private static Tile Draw(string name, bool contrast, Action<UiPlan> action, int x, int y, int w, int h)
    {
        using (var image = new Bitmap(pixels, height))
        using (var g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(scale, scale);
            g.Clear(Color.FromArgb(25, 23, 29));
            using (var pen = new Pen(Color.FromArgb(67, 62, 70), 2))
            {
                var background = g.Save();
                g.ScaleTransform(viewWidth / 1920f, viewHeight / 1080f);
                foreach (var r in new[] { new Rectangle(14, 8, 360, 108), new Rectangle(1370, 8, 540, 124),
                    new Rectangle(180, 690, 1600, 86), new Rectangle(8, 790, 580, 182),
                    new Rectangle(1390, 790, 520, 280) }) g.DrawRectangle(pen, r);
                for (int i = 0; i < 7; ++i) g.DrawRectangle(pen, 610 + 100 * i, 865, 84, 84);
                for (int i = 0; i < 8; ++i) g.DrawEllipse(pen, 188 + i * 216, 340, 142, 317);
                g.Restore(background);
            }
            var p = new UiPlan(contrast, scale, (text, size, bold) => Measure(g, text, size, bold));
            action(p);
            Validate(p, name);
            if (p.Nodes.Any(n => n.Shape == "modal"))
            {
                x = (int)p.Main.X - 10; y = (int)p.Main.Y - 10;
                w = (int)p.Main.Width + 20; h = (int)p.Main.Height + 20;
            }
            else if (w == 1350)
            {
                x = Math.Max(0, (int)p.Main.X - 6);
                y = (int)viewHeight - 106;
                w = (int)p.Main.Width + 12;
            }
            else if (w == 785) { x = (int)p.Main.X - 14; w = 540; }
            else if (w == 850) w = Math.Max(475, (int)p.Main.Width + 35);
            x = Math.Min(x, (int)viewWidth - w);
            foreach (var n in p.Nodes) Paint(g, n);
            image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            return new Tile { Name = name, Image = image.Clone(new Rectangle((int)(x * scale), (int)(y * scale),
                (int)(w * scale), (int)(h * scale)), PixelFormat.Format32bppArgb) };
        }
    }

    private static void Validate(UiPlan p, string name)
    {
        var labels = new List<Bounds2>();
        foreach (var node in p.Nodes.Where(n => n.Text != null || n.Action != null))
        {
            var r = node.Rect;
            if (r.X < 0 || r.Y < 0 || r.X + r.Width > viewWidth + .1 || r.Y + r.Height > viewHeight + .1)
                throw new InvalidOperationException(name + " outside viewport: " + (node.Text ?? node.Action));
            if (node.Text == null) continue;
            float width = p.Measure(node.Text, node.Font, node.Bold);
            if (width > r.Width + .5f)
                throw new InvalidOperationException(name + " clipped: " + node.Text);
            var ink = UiPlan.B(node.Center ? r.X + (r.Width - width) / 2 : r.X, r.Y + (r.Height - node.Font) / 2,
                width - .5f, node.Font);
            if (labels.Exists(other => Layout.Overlaps(other, ink)))
                throw new InvalidOperationException(name + " overlap: " + node.Text);
            labels.Add(ink);
        }
    }

    private static void Paint(Graphics g, UiNode n)
    {
        if (n.Action != null) return;
        var r = new RectangleF(n.Rect.X, n.Rect.Y, n.Rect.Width, n.Rect.Height);
        var color = Color.FromArgb(unchecked((int)n.Color));
        using (var brush = new SolidBrush(color))
        {
            if (n.Text != null)
            {
                using (var path = new GraphicsPath())
                using (var pen = new Pen(Color.Black, 1.5f))
                using (var fmt = new StringFormat(StringFormat.GenericTypographic) {
                    Alignment = n.Center ? StringAlignment.Center : StringAlignment.Near,
                    LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    path.AddString(n.Text, Family, n.Bold ? (int)FontStyle.Bold : (int)FontStyle.Regular, n.Font, r, fmt);
                    g.DrawPath(pen, path);
                    g.FillPath(brush, path);
                }
                return;
            }
            GraphicsState state = g.Save();
            g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
            g.RotateTransform(n.Angle);
            r = new RectangleF(-r.Width / 2, -r.Height / 2, r.Width, r.Height);
            if (n.Shape == "ring") { using (var pen = new Pen(color, 1.3f)) g.DrawEllipse(pen, r); }
            else g.FillRectangle(brush, r);
            g.Restore(state);
        }
    }

    private sealed class Tile { internal string Name; internal Bitmap Image; }

    private static void Sheet(List<Tile> tiles, string root, string name, int width, int height)
    {
        if (tiles.Count > 12)
        {
            for (int offset = 0; offset < tiles.Count; offset += 12)
                Sheet(tiles.GetRange(offset, Math.Min(12, tiles.Count - offset)), root, name + "-" + offset, width, height);
            return;
        }
        const int gap = 12, label = 23;
        using (var sheet = new Bitmap(2 * (width + gap) + gap, (tiles.Count + 1) / 2 * (height + label + gap) + gap))
        using (var g = Graphics.FromImage(sheet))
        using (var font = new Font(Family, 13))
        {
            g.Clear(Color.FromArgb(17, 16, 20));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            for (int i = 0; i < tiles.Count; ++i)
            {
                int x = gap + i % 2 * (width + gap), y = gap + i / 2 * (height + label + gap);
                var tile = tiles[i];
                g.DrawString(tile.Name, font, Brushes.White, x, y);
                float ratio = Math.Min(width / (float)tile.Image.Width, height / (float)tile.Image.Height);
                g.DrawImage(tile.Image, x, y + label, (int)(tile.Image.Width * ratio), (int)(tile.Image.Height * ratio));
                tile.Image.Dispose();
            }
            sheet.Save(Path.Combine(root, pixels + "-" + name + ".png"), ImageFormat.Png);
        }
    }
}
