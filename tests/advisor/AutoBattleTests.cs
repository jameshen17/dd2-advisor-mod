using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private sealed class FakeBattleActions : IAutoBattleActions
        {
            internal int Starts, Ends, Writes;
            internal bool Armed;
            internal bool ThrowBegin;
            internal string Result = "submitted";
            internal JObject Receipt;
            internal Decision LastDecision;
            internal readonly List<string> Log = new List<string>();

            internal AutoBattle Create() { return new AutoBattle(this, Log.Add); }
            public bool Begin(string battle, string stream)
            {
                Starts++;
                if (ThrowBegin) throw new InvalidOperationException("fixture");
                return Armed = true;
            }
            public void End() { Ends++; Armed = false; }
            public string Submit(AutoBattleFrame frame, Decision decision)
            {
                CheckAuto(Armed && frame.Key == decision.Key && frame.Fingerprint == decision.Fingerprint &&
                    frame.Actor == decision.Actor && frame.Ready, "out of scope or wrong command");
                LastDecision = decision;
                Writes++;
                return Result;
            }

            public bool Confirmed(AutoBattleFrame frame, Decision decision)
            {
                return AutoBattle.ReceiptMatches(frame, decision, Receipt);
            }
        }

        private static void CheckAuto(bool condition, string scenario)
        {
            if (!condition) throw new Exception("Auto battle: " + scenario);
        }

        private static AutoBattleFrame AutoFrame(long seq = 1, string battle = "battle", bool legal = true)
        {
            return new AutoBattleFrame {
                Battle = battle, Stream = "stream", Key = "stream:" + battle + ":" + seq,
                Sequence = seq, Progress = 0, Actor = 41, Ready = legal
            }.Stamp('a');
        }

        private static Decision AutoDecision(AutoBattleFrame frame, bool final = true, uint target = 42)
        {
            var row = new JObject { { "v", 1 }, { "type", "advice" }, { "session", "session" },
                { "key", frame.Key }, { "fingerprint", frame.Fingerprint }, { "epoch", 1 }, { "ping", 1 },
                { "rev", final ? 2 : 1 }, { "stage", final ? "final" : "initial" },
                { "actor", frame.Actor }, { "target", target }, { "skill", "test_skill" },
                { "skillName", "测试技能" }, { "targetName", "测试目标" }, { "reason", "policy" } };
            return Decision.Decode(Encoding.UTF8.GetBytes(row.ToString()));
        }

        private static JObject AutoReceipt(AutoBattleFrame frame)
        {
            return new JObject { { "status", "executed" }, { "battle", frame.Battle }, { "turn_seq", frame.Sequence },
                { "actor", frame.Actor }, { "target", 42 }, { "action", "test_skill" }, { "skill", "test_skill" } };
        }

        private static void TestAutoBattlePanel()
        {
            var final = AutoDecision(AutoFrame());
            foreach (Corner corner in Enum.GetValues(typeof(Corner)))
            {
                foreach (var model in new[] {
                    new AutoBattlePanel(false, true, 3, "F10", null),
                    new AutoBattlePanel(true, false, 3, "F10", null),
                    new AutoBattlePanel(false, true, 3, "F10", "已断线")
                })
                {
                    Func<UiPlan> planFactory = () => new UiPlan(false, 1f, (label, size, bold) => label.Length * size);
                    var plan = planFactory();
                    PanelPlan.Draw(plan, 1920, 1080, corner, 160, true, false, "", "waiting", true,
                        final, false, "F11", auto: model);
                    var button = plan.Nodes.Find(node => node.Action == (model.Active ? "auto-stop" : "auto-start"));
                    CheckAuto(button != null && button.Rect.Y >= plan.Main.Y &&
                        button.Rect.Y + button.Rect.Height <= plan.Main.Y + plan.Main.Height, "button inside card at " + corner);
                    CheckAuto(plan.Nodes.Exists(node => node.Text != null && node.Text.Contains("测试技能")) &&
                        plan.Nodes.Exists(node => node.Text != null && node.Text.Contains("测试目标")), "notice preserves advice");
                    if (corner == Corner.BottomLeft || corner == Corner.BottomRight)
                        CheckAuto(plan.Main.Y >= 976, "autoplay strip stays below the skill area");

                    var hidden = planFactory();
                    PanelPlan.Draw(hidden, 1920, 1080, corner, 160, false, false, "", "waiting", true,
                        final, false, "F11", auto: model);
                    CheckAuto(hidden.Nodes.Count == 0, "F8 can hide active and stopped panels");
                }
            }
        }

        private static void TestRearmedPanel()
        {
            foreach (bool playerStopped in new[] { false, true })
            {
                var frame = AutoFrame();
                var auto = new FakeBattleActions().Create();
                var controls = FocusedControls();
                controls.AutoEveryFight = true;
                auto.Update(frame, AutoDecision(frame), controls, null, true, 0, 0);
                CheckAuto(auto.Active, "automatic start before testing panel state");
                controls.TriggerPressed = playerStopped;
                auto.Update(frame, null, controls, playerStopped ? null : "打开了菜单", true, 1, 1);
                var waiting = AutoFrame(legal: false);
                Func<UiPlan> draw = () => {
                    var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                    PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 100, true, false, null, "waiting_turn", true,
                        null, false, "F11", auto: new AutoBattlePanel(auto.Active, auto.Ready, 2, "F10", auto.StopReason,
                            stopCard: auto.ShowStopCard) { EveryFight = auto.EveryFight(true), PlayerStopped = auto.PlayerStopped });
                    return plan;
                };
                var stopped = draw();
                CheckAuto(stopped.Nodes.Exists(n => n.Text == (playerStopped ? "关" : "暂停")) &&
                    stopped.Nodes.Exists(n => n.Text == (playerStopped ? "自动出招已关，按 F10 再打开" : "自动出招已暂停")),
                    "stop remains visible before F10");
                controls.TriggerPressed = false;
                auto.Update(waiting, null, controls, null, true, 2, 2);
                controls.StartKey = true;
                auto.Update(waiting, null, controls, null, true, 3, 3);
                var rearmed = draw();
                CheckAuto(rearmed.Nodes.Exists(n => n.Text == "开") && rearmed.Nodes.Exists(n => n.Text == "等待我方回合") &&
                    !rearmed.Nodes.Exists(n => n.Text != null && (n.Text.Contains("已暂停") || n.Text.Contains("已关"))),
                    "F10 clears stale stop display before another recommendation");
            }
            var item = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
            PanelPlan.Draw(item, 1920, 1080, Corner.TopLeft, 100, true, false, null, "waiting", true,
                AutoDecision(AutoFrame()), false, "F11", auto: new AutoBattlePanel(false, false, 2, "F10", PanelPlan.ManualItem));
            CheckAuto(item.Nodes.Exists(n => n.Text != null && n.Text.Contains("请先手动出招") && !n.Text.Contains("F10")),
                "disabled items prompt a manual move");
        }

        private static AutoBattleControls FocusedControls()
        {
            return new AutoBattleControls { Focused = true, CanAdvance = true, PanelEnabled = true };
        }

        private static void TestAutoBattleWiring()
        {
            var port = new FakeBattleActions();
            var auto = port.Create();
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            var controls = FocusedControls();
            auto.Update(frame, advice, controls, null, true, 0, 0);
            CheckAuto(port.Writes == 0 && port.Starts == 0, "without explicit start there are no writes");

            controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = true;
            auto.Update(frame, advice, controls, null, true, 1, 1);
            controls.TriggerPressed = controls.StartKey = false;
            for (long time = 100; time <= 500; time += 100)
                auto.Update(frame, advice, controls, null, true, time, time);
            CheckAuto(auto.Active && port.Writes == 0, "start key held five frames and preview delay");
            auto.Update(frame, advice, controls, null, true, 601, 601);
            CheckAuto(auto.Active && port.Writes == 1 && Object.ReferenceEquals(port.LastDecision, advice),
                "hold-to-start path uses the exact displayed final advice");
            controls.GameInput = true;
            auto.Update(frame, advice, controls, null, true, 602, 602);
            CheckAuto(!port.Armed && port.Writes == 1 && auto.PlayerStopped && auto.StopReason == "你已接手，自动出招已关",
                "mouse click still takes over while the start key is held");
            controls = FocusedControls();
            auto.Update(frame, advice, controls, null, true, 3602, 3602);
            CheckAuto(auto.StopReason == null, "manual notice clears after three seconds");

            port = new FakeBattleActions();
            auto = port.Create();
            controls.StartClick = true;
            auto.Update(frame, advice, controls, null, true, 0, 0);
            controls.StartClick = false;
            controls.StopClick = true;
            auto.FocusChanged();
            auto.Update(frame, advice, controls, null, true, 50, 50);
            CheckAuto(port.Writes == 0 && port.Ends == 1, "explicit stop click works in focus suppression");

            port = new FakeBattleActions();
            auto = port.Create();
            controls = FocusedControls();
            controls.StartKey = controls.TriggerPressed = true;
            auto.Update(frame, AutoDecision(frame, false), controls, null, true, 0, 0);
            CheckAuto(port.Starts == 0 && auto.StartHint != null, "early F10 gives feedback");
        }

        private static void TestAutoBattleFocus()
        {
            var input = new AutoBattleInput();
            CheckAuto(input.AllowInput(true, false, false, 0), "focused game accepts input");
            CheckAuto(!input.AllowInput(true, true, true, 1), "Alt+Tab is not player takeover");
            input.FocusChanged();
            CheckAuto(!input.AllowInput(false, false, true, 100), "unfocused input stays outside the fight");
            input.FocusChanged();
            CheckAuto(!input.AllowInput(true, false, false, 101), "focus event can precede the click");
            CheckAuto(!input.AllowInput(true, false, true, 110), "late focus-return click is ignored");
            CheckAuto(!input.AllowInput(true, false, false, 120), "wait for stable neutral input");
            CheckAuto(!input.AllowInput(true, false, false, 269), "149 ms neutral is insufficient");
            CheckAuto(input.AllowInput(true, false, false, 270), "150 ms neutral enables manual takeover");

            var port = new FakeBattleActions();
            var auto = port.Create();
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            var clock = new AutoBattleClock();
            clock.Observe(1, true);
            auto.Start(frame, advice, clock.Now);
            auto.FocusChanged();
            var background = new AutoBattleControls { CanAdvance = true, GameInput = true };
            clock.Observe(601, true);
            auto.Update(frame, advice, background, null, true, clock.Now, 601);
            CheckAuto(port.Writes == 0 && auto.Active, "background never submits even with a running clock");
            background.Focused = true;
            background.GameInput = false;
            auto.Update(frame, advice, background, null, true, clock.Now, 602);
            CheckAuto(port.Writes == 0, "focus-return click cannot submit");
            auto.Update(frame, advice, background, null, true, clock.Now, 900);
            CheckAuto(port.Writes == 1 && auto.Active, "neutral foreground can resume");

            clock.Observe(2001, false);
            clock.Observe(32001, false);
            clock.Observe(33001, true);
            auto.Update(frame, advice, background, null, true, clock.Now, 33001);
            CheckAuto(clock.Now == 600 && auto.Active && port.Writes == 1,
                "automatic suspension never counts toward receipt timeout");
            clock.Observe(47999, true);
            auto.Update(frame, advice, background, null, true, clock.Now, 47999);
            CheckAuto(auto.Active, "playing time below fifteen seconds");

            var controls = FocusedControls();
            auto.FocusChanged();
            controls.TriggerPressed = controls.NeutralControls = true;
            auto.Update(frame, advice, controls, null, true, clock.Now, 47999);
            CheckAuto(!auto.Active && port.Writes == 1, "explicit hotkey stops even if switching guard remains set");
        }

        private static void TestHeartbeatGapWhileUnfocused()
        {
            var pulse = new ServiceHeartbeat();
            var port = new FakeBattleActions();
            var auto = port.Create();
            var first = AutoFrame(22);
            var advice = AutoDecision(first);
            auto.Start(first, advice, 10000);
            var controls = new AutoBattleControls { Focused = false, CanAdvance = true };
            Action<long, long, string> update = (now, stamp, status) => {
                if (stamp >= 0)
                    pulse.Observe(new JObject { { "version", UiStyle.Version }, { "status", status },
                        { "pulse_ms", stamp } }, 0, now);
                else if (stamp == -1)
                    pulse.Observe(null, 0, now);
                else if (stamp == -2)
                    pulse.Observe(new JObject { { "version", UiStyle.Version } }, 0, now);
                bool restarting;
                var link = pulse.Connection(now, out restarting, out controls.HeartbeatWaiting);
                auto.Update(first, advice, controls, link == "disconnected" ? "disconnected" : null, true, now, now);
            };

            update(10000, 10000, "connected");
            update(10400, 10000, "connected");
            update(10462, -1, null);
            update(10650, 10000, "connected");
            update(10670, -2, null);
            CheckAuto(auto.Active && port.Writes == 0 && controls.HeartbeatWaiting, "a blank or invalid pulse suspends dispatch");
            update(10679, 10449, "connected");
            controls.Focused = true;
            update(10900, 10449, "connected");
            update(11278, 11250, "connected");
            CheckAuto(auto.Active && port.Writes == 0 && port.Starts == 1, "background recovery restarts preview on the same lease");
            update(11279, 11250, "connected");
            CheckAuto(auto.Active && port.Writes == 1 && port.Starts == 1, "background recovery submits only after a fresh preview");
            port.Receipt = AutoReceipt(first);
            for (long now = 11680; now < 40000; now += 400)
            {
                first.Progress++;
                update(now, now, "connected");
            }
            // No fresh link is available. Repeated 'connecting' packets do not extend the deadline.
            long lastGood = 39680;
            update(lastGood + 200, lastGood + 200, "connecting");
            update(lastGood + 2999, lastGood + 2999, "connecting");
            CheckAuto(auto.Active && controls.HeartbeatWaiting && port.Writes == 1, "heartbeat grace lasts for three seconds");
            update(lastGood + 3000, lastGood + 2999, "connecting");
            CheckAuto(!auto.Active && port.Writes == 1, "persistent link loss revokes the lease");
        }

        private static void TestAutoBattleWaiting()
        {
            var port = new FakeBattleActions();
            var auto = port.Create();
            var first = AutoFrame();
            auto.Start(first, AutoDecision(first), 0);
            var waiting = AutoFrame(2, legal: false);
            waiting.Waiting = true;
            auto.Tick(waiting, null, null, 500);
            auto.Tick(waiting, null, null, 40000);
            CheckAuto(auto.Active && port.Writes == 0, "40 seconds of advice computation can finish");
            var ready = AutoFrame(2);
            var next = AutoDecision(ready);
            auto.Tick(ready, next, null, 40001);
            auto.Tick(ready, next, null, 40600);
            CheckAuto(port.Writes == 0, "display the final recommendation for 600 ms before dispatch");
            auto.Tick(ready, next, null, 40601);
            CheckAuto(port.Writes == 1, "send final recommendation after long computation");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, AutoDecision(first), 0);
            auto.Tick(waiting, null, null, 1);
            auto.Tick(waiting, null, null, 90001);
            CheckAuto(!auto.Active && port.Writes == 0 && auto.StopReason == "这一手算得太久", "90-second calculation limit");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, AutoDecision(first), 0);
            var prompt = AutoFrame(2, legal: false);
            prompt.Blocked = "状态异常";
            prompt.BlockGraceMs = 300;
            auto.Tick(prompt, null, null, 1);
            auto.Tick(AutoFrame(2, legal: false), null, null, 2);
            auto.Tick(prompt, null, null, 300);
            CheckAuto(auto.Active && port.Writes == 0, "one frame of abnormal selection does not stop");
            auto.Tick(prompt, null, null, 600);
            CheckAuto(!auto.Active && port.Writes == 0, "persistent abnormal selection stops");
        }

        private static void TestAutoBattleReleasePolish()
        {
            var port = new FakeBattleActions();
            var auto = port.Create();
            var first = AutoFrame();
            var advice = AutoDecision(first);
            var controls = FocusedControls();
            controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = controls.TriggerChord = true;
            controls.Switching = true;
            controls.PanelEnabled = false;
            auto.Update(first, advice, controls, null, true, 0, 0);
            CheckAuto(!auto.Active && port.Starts == 0 && auto.StartHint == null, "modified F10 does not start");

            controls = FocusedControls();
            controls.PanelEnabled = false;
            // A neutral focus interval is required before a new start.
            auto.Update(first, advice, controls, null, true, 1, 1);
            auto.Update(first, advice, controls, null, true, 151, 151);
            controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = true;
            auto.Update(first, advice, controls, null, true, 152, 152);
            CheckAuto(auto.Active && auto.RevealPanel, "keyboard start reopens the panel");
            controls.TriggerChord = true;
            controls.StartKey = false;
            auto.Update(first, advice, controls, null, true, 153, 153);
            controls.TriggerPressed = controls.TriggerChord = false;
            auto.Update(first, advice, controls, null, true, 154, 154);
            CheckAuto(auto.PlayerStopped && port.Writes == 0 && port.Ends == 1, "modified F10 stops even before modifier release");
            auto.Start(first, advice, 154);

            controls = FocusedControls();
            auto.Update(first, null, controls, "计算中断", true, 155, 155);
            CheckAuto(auto.ShowStopCard && auto.StopReason != null, "stop card appears on the interrupted turn");
            var next = AutoFrame(2);
            auto.Update(next, null, controls, null, true, 156, 156);
            CheckAuto(!auto.ShowStopCard && auto.StopReason != null, "next player turn preserves only the stop note");
            foreach (var corner in new[] { Corner.TopLeft, Corner.BottomLeft })
            {
                var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                var notice = new AutoBattlePanel(false, false, 1, "F10", auto.StopReason, stopCard: auto.ShowStopCard);
                PanelPlan.Draw(plan, 1920, 1080, corner, 100, true, false, "", "waiting", true,
                    null, false, "F11", auto: notice);
                CheckAuto(plan.Nodes.Exists(node => node.Text == UiStyle.Computing) &&
                    !plan.Nodes.Exists(node => node.Text != null && node.Text.Contains("计算中断")),
                    "normal waiting status resumes after the stop card expires");
            }
            next.Terminal = new JObject { { "outcome", "lost" } };
            auto.Update(next, null, controls, null, false, 200, 200);
            CheckAuto(!auto.Active && auto.Outcome == "战斗失败", "stopped automation still displays the battle result");
            var ended = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
            PanelPlan.Draw(ended, 1920, 1080, Corner.TopLeft, 100, true, false, "", "connected", false,
                null, false, "F11", auto: new AutoBattlePanel(false, false, 1, "F10", null) { Outcome = auto.Outcome });
            CheckAuto(ended.Nodes.Exists(node => node.Text == "战斗失败"), "terminal result in the out-of-combat panel");

            bool restarting;
            CheckAuto(PanelText.ServiceConnection(UiStyle.Version, "worker_restarting", 0.1, out restarting) == "connecting" &&
                restarting, "live worker restart is distinct from probe loss");
            CheckAuto(PanelText.ServiceConnection(UiStyle.Version, "worker_restarting", 2, out restarting) == "disconnected" &&
                !restarting, "stale broker heartbeat is not restart grace");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, advice, 0);
            controls.WorkerRestarting = true;
            auto.Update(first, advice, controls, null, true, 600, 600);
            auto.Update(first, advice, controls, null, true, 5599, 5599);
            CheckAuto(auto.Active && port.Writes == 0, "live worker restart waits without dispatching");
            controls.WorkerRestarting = false;
            auto.Update(first, advice, controls, null, true, 5600, 5600);
            auto.Update(first, advice, controls, null, true, 6200, 6200);
            CheckAuto(auto.Active && port.Writes == 1, "worker recovery requires a fresh preview before dispatch");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, advice, 0);
            controls.WorkerRestarting = true;
            auto.Update(first, advice, controls, null, true, 600, 600);
            auto.Update(first, advice, controls, null, true, 5600, 5600);
            CheckAuto(!auto.Active && auto.StopReason == "连接断开" && port.Writes == 0,
                "worker restart expires after five seconds");
        }

        private static void TestAutomaticFightStarts()
        {
            var port = new FakeBattleActions();
            var auto = port.Create();
            var controls = FocusedControls();
            var first = AutoFrame();
            auto.Update(first, AutoDecision(first), controls, null, true, 0, 0);
            CheckAuto(!auto.Active, "persistent automation is off by default");
            controls.AutoEveryFight = true;
            auto.Update(first, AutoDecision(first, final: false), controls, null, true, 10, 10);
            CheckAuto(!auto.Active, "preview alone does not begin a fight");
            auto.Update(first, AutoDecision(first), controls, null, true, 20, 20);
            CheckAuto(auto.Active, "first final begins the fight");
            controls.GameInput = true;
            auto.Update(first, AutoDecision(first), controls, null, true, 30, 30);
            controls.GameInput = false;
            auto.Update(first, AutoDecision(first), controls, null, true, 40, 40);
            CheckAuto(!auto.Active && port.Ends == 1 && !auto.EveryFight(true), "manual stop is battle scoped");
            var second = AutoFrame(1, "second");
            auto.Update(second, AutoDecision(second), controls, null, true, 50, 50);
            CheckAuto(auto.Active, "manual stop clears in the next battle");
            auto.Update(second, AutoDecision(second), controls, "顾问断开", true, 60, 60, connectionStop: true);
            auto.Update(second, AutoDecision(second), controls, null, true, 70, 70);
            CheckAuto(!auto.Active, "reconnect cannot resume the same battle");
            var third = AutoFrame(1, "third");
            auto.Update(third, AutoDecision(third), controls, null, true, 80, 80);
            CheckAuto(auto.Active, "a single failed fight allows the next");
            auto.Update(third, AutoDecision(third), controls, "顾问断开", true, 90, 90, connectionStop: true);
            var fourth = AutoFrame(1, "fourth");
            auto.Update(fourth, AutoDecision(fourth), controls, null, true, 100, 100);
            CheckAuto(!auto.Active && auto.EveryFightPaused(true), "two consecutive failures pause auto-start");
            controls.StartKey = true;
            auto.Update(fourth, AutoDecision(fourth), controls, null, true, 110, 110);
            controls.StartKey = false;
            CheckAuto(auto.Active, "manual restart remains available");
            fourth.Terminal = new JObject { { "fight_complete", true }, { "sequence_complete", false } };
            auto.Update(fourth, AutoDecision(fourth), controls, null, true, 120, 120);
            auto.Update(fourth, AutoDecision(fourth), controls, null, false, 130, 130);
            CheckAuto(!auto.Active && !port.Armed && port.Writes == 0, "terminal and wave prompts release the lease");
            var fifth = AutoFrame(1, "fifth");
            auto.Update(fifth, AutoDecision(fifth), controls, null, true, 140, 140);
            CheckAuto(auto.Active, "a manually completed fight restores automatic starts");
        }

        private static void TestHistoricalSettlement()
        {
            foreach (bool recovery in new[] { false, true })
            foreach (bool history in new[] { true, false })
            foreach (string outcome in new[] { "won", "lost", "retreated" })
            {
                var port = new FakeBattleActions();
                var engine = port.Create();
                var controls = FocusedControls();
                controls.AutoEveryFight = true;
                Action<string, int> error = (id, time) => {
                    var bad = AutoFrame(1, id);
                    engine.Update(bad, AutoDecision(bad), controls, null, true, time, time);
                    engine.Update(bad, null, controls, UiText.ConnectionLost, true, time + 1, time + 1, true);
                };
                error("first", 0);
                if (recovery) error("second", 10);
                var good = AutoFrame(1, "good");
                engine.Update(good, AutoDecision(good), controls, null, true, 20, 20);
                CheckAuto(engine.Active != recovery, "only consecutive failures pause");
                controls.StartKey = recovery;
                engine.Update(good, AutoDecision(good), controls, null, true, 21, 21);
                controls.StartKey = false;
                engine.Update(good, AutoDecision(good), controls, null, true, 621, 621);
                CheckAuto(port.Writes == 1 && engine.Settling, "final command pending");
                port.Receipt = AutoReceipt(good);
                var end = AutoFrame(1, "good", false);
                end.Identity = history ? BattleIdentity.Historical : BattleIdentity.Unknown;
                end.Terminal = new JObject { { "outcome", outcome }, { "fight_complete", outcome == "won" },
                    { "retreated", outcome == "retreated" } };
                engine.Update(end, null, controls, null, true, 630, 630);
                engine.Update(end, null, controls, null, false, 640, 640);
                CheckAuto(!engine.Settling && port.Writes == 1 && engine.History.Count == 1,
                    "last receipt settled once, history=" + history);
                if (history) CheckAuto(engine.Outcome == null, "lookup never supplies the current result card");
                if (!recovery) error("third", 650);
                bool paused = outcome == "retreated";
                CheckAuto(engine.EveryFightPaused(true) == paused, "failure streak " + outcome + " recovery=" + recovery);
                var next = AutoFrame(1, "next");
                engine.Update(next, AutoDecision(next), controls, null, true, 700, 700);
                CheckAuto(engine.Active != paused, "next automatic start after " + outcome);
                if (paused || recovery) continue;
                engine.Update(end, null, controls, null, true, 710, 710);
                engine.Update(next, null, controls, UiText.ConnectionLost, true, 720, 720, true);
                CheckAuto(engine.EveryFightPaused(true), "late duplicate cannot erase newer failures");
            }
            // An unplayed completion cannot repair two failed automated fights.
            var idle = new FakeBattleActions().Create();
            var c = FocusedControls();
            c.AutoEveryFight = true;
            for (int i = 0; i < 2; ++i)
            {
                var bad = AutoFrame(1, "bad" + i);
                idle.Update(bad, AutoDecision(bad), c, null, true, i * 2, i * 2);
                idle.Update(bad, null, c, UiText.ConnectionLost, true, i * 2 + 1, i * 2 + 1, true);
            }
            var manual = AutoFrame(1, "manual");
            idle.Update(manual, AutoDecision(manual), c, null, true, 10, 10);
            manual.Identity = BattleIdentity.Historical;
            manual.Terminal = new JObject { { "fight_complete", true } };
            idle.Update(manual, null, c, null, false, 20, 20);
            CheckAuto(idle.EveryFightPaused(true), "unplayed recovery reset failure streak");
            Console.WriteLine("Terminal settlement: 12 combinations plus inactive control");
        }

        private static void TestStopConfirmationHint()
        {
            var thread = System.Threading.Thread.CurrentThread;
            var saved = thread.CurrentUICulture;
            try
            {
                foreach (string language in new[] { "zh-CN", "en-US" })
                {
                    thread.CurrentUICulture = new System.Globalization.CultureInfo(language);
                    var engine = new FakeBattleActions().Create();
                    var c = FocusedControls();
                    c.AutoEveryFight = true;
                    var a = AutoFrame(1, "A");
                    engine.Update(a, AutoDecision(a), c, null, true, 0, 0);
                    var b = AutoFrame(1, "B", false);
                    b.Identity = BattleIdentity.Provisional;
                    c.TriggerPressed = true;
                    engine.Update(b, null, c, null, true, 1, 1);
                    c.TriggerPressed = false;
                    engine.Update(b, null, c, null, true, 2, 2);
                    c.StartKey = true;
                    engine.Update(b, null, c, null, true, 4000, 4000);
                    var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                    var panel = new AutoBattlePanel(engine.Active, engine.Ready, 2, "F10", engine.StopReason,
                        stopCard: engine.ShowStopCard) { PlayerStopped = engine.PlayerStopped };
                    PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 100, true, false, null, "waiting_turn",
                        true, null, false, "F11", auto: panel);
                    string expected = language == "en-US" ? "Auto off. Confirming battle" :
                        "自动出招保持关闭，等待确认战斗";
                    CheckAuto(engine.PlayerStopped && !engine.Ready && plan.Nodes.Exists(n => n.Text == expected) &&
                        !plan.Nodes.Exists(n => n.Text != null && (n.Text.Contains("按 F10") || n.Text.Contains("Press F10"))),
                        "provisional battle cannot advertise resume in " + language);
                    c.StartKey = false;
                    b = AutoFrame(1, "B");
                    engine.Update(b, AutoDecision(b), c, null, true, 4100, 4100);
                    CheckAuto(engine.Ready && engine.StopReason == UiText.StopHeld, "restore resume hint when confirmed");
                    plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                    panel = new AutoBattlePanel(engine.Active, engine.Ready, 2, "F10", engine.StopReason,
                        stopCard: engine.ShowStopCard) { PlayerStopped = engine.PlayerStopped };
                    PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 100, true, false, null, "waiting_turn",
                        true, AutoDecision(b), false, "F11", auto: panel);
                    CheckAuto(plan.Nodes.Exists(n => n.Text == UiText.StopHeld.Replace("{key}", "F10")),
                        "full resume hint after confirmation in " + language);
                    c.StartKey = true;
                    engine.Update(b, AutoDecision(b), c, null, true, 4200, 4200);
                    CheckAuto(engine.Active, "resume once confirmed");
                }
            }
            finally { thread.CurrentUICulture = saved; }
        }

        private static void TestPresentedDwellAndHistory()
        {
            var port = new FakeBattleActions();
            var auto = new AutoBattle(port, port.Log.Add, requirePresentation: true) { DwellMs = 2000 };
            var controls = FocusedControls();
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            CheckAuto(auto.Start(frame, advice, 0), "presentation fixture starts");
            auto.Tick(frame, advice, null, 18000);
            CheckAuto(auto.Active && port.Writes == 0, "computation or hidden display does not count");
            auto.Presented(advice, 18000);
            auto.Tick(frame, advice, null, 19999);
            CheckAuto(port.Writes == 0, "standard starts on the painted frame");
            var changed = AutoFrame(2).Stamp('b');
            var newAdvice = AutoDecision(changed);
            auto.Tick(changed, newAdvice, null, 20000);
            auto.Presented(newAdvice, 20000);
            auto.DwellMs = 4000;
            auto.Tick(changed, newAdvice, null, 23999);
            CheckAuto(port.Writes == 0, "new turn starts a fresh dwell and slow applies immediately");
            auto.DwellMs = 0;
            auto.Tick(changed, newAdvice, null, 24000);
            CheckAuto(port.Writes == 1, "fast has no extra dwell");
            port.Receipt = AutoReceipt(changed);
            auto.Tick(changed, newAdvice, null, 24001);
            port.Receipt["observed_damage"] = 8;
            auto.ObserveHistory(port.Receipt);
            CheckAuto(auto.History.Count == 1 && auto.History[0].Outcome == "伤害 8", "confirmed action and actual result");
            for (int seq = 3; seq <= 9; seq++)
            {
                var next = AutoFrame(seq);
                var pick = AutoDecision(next);
                long now = 24000 + seq * 100;
                auto.Tick(next, pick, null, now);
                auto.Presented(pick, now);
                auto.Tick(next, pick, null, now + 1);
                port.Receipt = AutoReceipt(next);
                auto.Tick(next, pick, null, now + 2);
            }
            CheckAuto(auto.History.Count == 6 && auto.History[5].Outcome == null, "six entries and no unobserved result");
            var cancelFrame = AutoFrame(10);
            var cancel = AutoDecision(cancelFrame);
            auto.DwellMs = 2000;
            auto.Tick(cancelFrame, cancel, null, 25000);
            auto.Presented(cancel, 25000);
            controls.TriggerPressed = true;
            auto.Update(cancelFrame, cancel, controls, null, true, 25001, 25001);
            auto.Tick(cancelFrame, cancel, null, 29000);
            CheckAuto(!auto.Active && port.Writes == 8 && auto.History.Count == 6, "F10 cancels the displayed action and keeps history");
            foreach (float scale in new[] { 1f, 2f })
            {
                var plan = new UiPlan(false, scale, (s, n, b) => s.Length * n);
                PanelPlan.Draw(plan, 1920, 1080, Corner.BottomRight, 100, true, false, "",
                    "connected", true, cancel, true, "F11");
                PanelPlan.DrawHistory(plan, 1920, 1080, Corner.BottomRight, auto.History, true);
                CheckAuto(!plan.Nodes.Exists(n => n.Text != null && n.Text.StartsWith("上一手")) &&
                    plan.Nodes.Exists(n => n.Text == "最近出招") && plan.Main.Y >= 976 &&
                    plan.Nodes.TrueForAll(n => n.Rect.Y >= 0 && n.Rect.Y + n.Rect.Height <= 1080),
                    "history stays in bounds at 1080p and 4K");
            }
            var nextFight = AutoFrame(1, "next");
            auto.Update(nextFight, null, FocusedControls(), null, true, 30000, 30000);
            CheckAuto(auto.History.Count == 0, "the next battle replaces history");
        }

        private static void TestReviewAutomationEdges()
        {
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            var port = new FakeBattleActions();
            var auto = new AutoBattle(port, port.Log.Add, requirePresentation: true) { DwellMs = 2000 };
            var controls = FocusedControls();
            controls.AutoEveryFight = controls.StartKey = true;
            auto.Update(frame, null, controls, null, true, 0, 0);
            controls.StartKey = false;
            auto.Update(frame, advice, controls, null, true, 1, 1);
            CheckAuto(!auto.Active && !auto.EveryFight(true), "F10 before advice skips this battle");
            controls.StartKey = true;
            auto.Update(frame, null, controls, null, true, 2, 2);
            controls.StartKey = false;
            auto.Update(frame, advice, controls, null, true, 3, 3);
            CheckAuto(auto.Active, "second F10 before advice restores automatic start");

            controls.Focused = false;
            auto.FocusChanged();
            auto.Update(frame, advice, controls, null, true, 4, 4);
            auto.Update(frame, advice, controls, null, true, 2003, 2003);
            CheckAuto(port.Writes == 0, "background dwell still applies");
            auto.Update(frame, advice, controls, null, true, 2004, 2004);
            CheckAuto(port.Writes == 0, "background cannot dispatch after dwell");
            controls.Focused = true;
            auto.Update(frame, advice, controls, null, true, 2004, 2005);
            auto.Presented(advice, 2004);
            auto.Update(frame, advice, controls, null, true, 4004, 4005);
            CheckAuto(port.Writes == 1, "foreground dispatches after presentation");
            port.Receipt = AutoReceipt(frame);
            auto.Update(frame, advice, controls, null, true, 4005, 4005);
            var next = AutoFrame(2);
            controls = FocusedControls();
            controls.AutoEveryFight = true;
            controls.PanelEnabled = false;
            auto.Update(next, AutoDecision(next), controls, null, true, 4010, 4010);
            auto.Update(next, AutoDecision(next), controls, null, true, 4200, 4200);
            auto.Update(next, AutoDecision(next), controls, null, true, 6300, 6300);
            CheckAuto(port.Writes == 2 && auto.Active, "F8-hidden panel can dispatch");

            var errorPort = new FakeBattleActions { ThrowBegin = true };
            var broken = errorPort.Create();
            controls.PanelEnabled = true;
            broken.Update(frame, advice, controls, null, true, 0, 0);
            broken.Update(frame, advice, controls, null, true, 1, 1);
            CheckAuto(errorPort.Starts == 1 && !broken.Active && broken.StopReason == "出招时出错",
                "begin exception is reported once per automatic battle");
        }

        private static void TestManualDuelSelection()
        {
            foreach (bool stopped in new[] { false, true })
            {
                var port = new FakeBattleActions();
                var auto = port.Create();
                var first = AutoFrame();
                var advice = AutoDecision(first);
                CheckAuto(auto.Start(first, advice, 0), "duel fixture starts");
                var choice = AutoFrame(2, legal: false);
                choice.ManualSelection = true;
                var controls = new AutoBattleControls {
                    Focused = true, CanAdvance = true, PanelEnabled = true, AutoEveryFight = true,
                    GameInput = true, NeutralControls = true
                };
                auto.Update(choice, advice, controls, null, true, 30000, 30000);
                CheckAuto(auto.Active && port.Writes == 0, "duel selection keeps lease without writing");
                controls.TriggerPressed = stopped;
                auto.Update(choice, advice, controls, null, true, 30001, 30001);
                controls.TriggerPressed = false;
                var next = AutoFrame(3);
                var nextAdvice = AutoDecision(next);
                auto.Update(next, nextAdvice, controls, null, true, 30002, 30002);
                CheckAuto(port.Writes == 0, "selection click cannot submit a combat action");
                controls.GameInput = controls.NeutralControls = false;
                auto.Update(next, nextAdvice, controls, null, true, 30003, 30003);
                auto.Update(next, nextAdvice, controls, null, true, 30200, 30200);
                auto.Update(next, nextAdvice, controls, null, true, 30801, 30801);
                CheckAuto(port.Writes == (stopped ? 0 : 1) && port.Starts == 1,
                    "resume the original lease unless F10 stopped it");
            }
        }

        private static int StopAtFirstAdvice(int arrival, bool click = false)
        {
            var port = new FakeBattleActions();
            var auto = new AutoBattle(port, port.Log.Add, true) { DwellMs = 2000 };
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            var controls = FocusedControls();
            controls.AutoEveryFight = true;
            foreach (int time in new[] { 0, 9, 10, 11, 2011 })
            {
                controls.TriggerPressed = controls.TriggerHeld = !click && time == 10;
                controls.StartKey = controls.TriggerPressed && !auto.Active;
                controls.StopClick = click && time == 10;
                auto.Update(frame, time >= arrival ? advice : null, controls, null, true, time, time);
                if (time >= arrival) auto.Presented(advice, time);
            }
            return port.Writes;
        }

        private static int ManualBeforeNextAdvice(bool started, bool focusChange)
        {
            var port = new FakeBattleActions();
            var auto = new AutoBattle(port, port.Log.Add, true) { DwellMs = 2000 };
            var controls = FocusedControls();
            controls.AutoEveryFight = true;
            var first = AutoFrame();
            auto.Update(first, started ? AutoDecision(first) : null, controls, null, true, 0, 0);
            if (focusChange) auto.FocusChanged();
            controls.GameInput = controls.NeutralControls = true;
            auto.Update(first, null, controls, null, true, 60, 60);
            controls.GameInput = controls.NeutralControls = false;
            // Execution is visible after release, even when the old selection is gone.
            var executed = AutoBattleFrame.Read(new JObject {
                { "battle", first.Battle }, { "stream", first.Stream }, { "manual_execution", 1 }
            });
            auto.Update(executed, null, controls, null, true, 100, 100);
            var next = AutoFrame(2);
            var advice = AutoDecision(next);
            auto.Update(next, advice, controls, null, true, 500, 500);
            auto.Presented(advice, 500);
            auto.Update(next, advice, controls, null, true, 2500, 2500);
            return port.Writes;
        }

        private static void TestStopAndTakeover()
        {
            var counts = String.Join("/", new[] { StopAtFirstAdvice(11), StopAtFirstAdvice(10),
                ManualBeforeNextAdvice(false, false), ManualBeforeNextAdvice(true, true),
                ManualBeforeNextAdvice(true, false) });
            Console.WriteLine("Stop and takeover submissions: " + counts);
            CheckAuto(counts == "0/0/0/0/0", "stop and takeover regression");
            foreach (int arrival in new[] { 9, 10, 11 })
                CheckAuto(StopAtFirstAdvice(arrival) == 0 && StopAtFirstAdvice(arrival, true) == 0,
                    "F10 and click beat advice at " + arrival);

            var port = new FakeBattleActions();
            var auto = port.Create();
            var controls = FocusedControls();
            controls.AutoEveryFight = true;
            var frame = AutoFrame();
            var advice = AutoDecision(frame);
            var item = AutoFrame();
            item.Blocked = UiText.ManualItem;
            var itemAuto = port.Create();
            itemAuto.Update(item, advice, controls, null, true, 0, 0);
            CheckAuto(!itemAuto.EveryFight(true) && itemAuto.StopReason == UiText.ManualItem,
                "disabled item at first advice pauses just like an active lease");
            item.ManualExecution = 1;
            itemAuto.Update(item, null, controls, null, true, 1, 1);
            CheckAuto(itemAuto.PlayerStopped && itemAuto.StopReason == UiText.PlayerStopped, "manual item replaces prompt");
            Func<Decision, UiPlan> draw = pick => {
                var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 100, true, false, "", "waiting", true,
                    pick, false, "F11", auto: new AutoBattlePanel(auto.Active, auto.Ready, 1, "F10", auto.StopReason)
                    { EveryFight = auto.EveryFight(true), PlayerStopped = auto.PlayerStopped });
                return plan;
            };
            auto.Update(null, null, controls, null, true, 0, 0);
            var waiting = draw(null);
            CheckAuto(waiting.Nodes.Exists(n => n.Text == "开") && waiting.Nodes.Exists(n => n.Action == "auto-stop"),
                "lit switch stops before a battle id or first final exists");
            controls.StopClick = true;
            auto.Update(null, null, controls, null, true, 1, 1);
            controls.StopClick = false;
            controls.StartClick = true;
            auto.Update(frame, advice, controls, null, true, 150, 150);
            var stopped = draw(advice);
            CheckAuto(stopped.Nodes.Exists(n => n.Text == "关") && !stopped.Nodes.Exists(n => n.Action == "auto-start") &&
                !auto.Active && port.Starts == 0 && port.Ends == 0, "second click cannot undo stop or end a missing lease");
            controls.StartClick = false;
            auto.Update(frame, advice, controls, null, true, 501, 501);
            CheckAuto(draw(advice).Nodes.Exists(n => n.Action == "auto-start"), "ready switch allows explicit restart");
            controls.StartClick = true;
            auto.Update(frame, advice, controls, null, true, 510, 510);
            controls.StartClick = false;
            auto.Update(frame, advice, controls, null, true, 1110, 1110);
            port.Receipt = AutoReceipt(frame);
            auto.Update(frame, advice, controls, null, true, 1111, 1111);
            auto.Update(frame, advice, controls, null, true, 2000, 2000);
            CheckAuto(port.Writes == 1 && auto.History.Count == 1 && auto.Active, "explicit restart submits exactly once");

            // Same actor, new substep. A completed item can be visible without any input sample.
            var next = AutoFrame(2);
            next.ManualExecution = 9;
            var pick2 = AutoDecision(next);
            auto.Update(next, pick2, controls, null, true, 2010, 2010);
            auto.Update(next, pick2, controls, null, true, 6000, 6000);
            var taken = draw(pick2);
            CheckAuto(!auto.Active && !auto.EveryFight(true) && auto.PlayerStopped && port.Writes == 1 &&
                taken.Nodes.Exists(n => n.Text == UiText.PlayerStopped) && taken.Nodes.Exists(n => n.Text == "关"),
                "execution alone stops the same actor and shows takeover");
            controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = true;
            auto.Update(next, pick2, controls, null, true, 6010, 6010);
            controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = false;
            auto.Update(next, pick2, controls, null, true, 6011, 6011);
            CheckAuto(auto.Active && !auto.PlayerStopped && auto.StopReason == null, "old manual receipt cannot cancel F10");
            next.ManualExecution++;
            auto.Update(next, pick2, controls, null, true, 6610, 6610);
            CheckAuto(!auto.Active && port.Writes == 1, "new execution beats dispatch at the dwell deadline");
            var other = AutoFrame(1, "other");
            auto.Update(other, AutoDecision(other), controls, null, true, 6620, 6620);
            CheckAuto(auto.Active && !auto.PlayerStopped && auto.History.Count == 0, "next fight resets takeover");

            controls.Switching = controls.GameInput = true;
            auto.Update(other, null, controls, null, true, 6630, 6630);
            controls.Switching = false;
            controls.NeutralControls = true;
            auto.Update(other, null, controls, null, true, 6640, 6640);
            controls.NeutralControls = controls.GameInput = false;
            auto.Update(other, AutoDecision(other), controls, null, true, 6650, 6650);
            auto.Update(other, AutoDecision(other), controls, null, true, 7250, 7250);
            CheckAuto(auto.Active && port.Writes == 2, "Alt+Tab and refocus click without execution resume normally");
        }

        private static void TestReviewBoundaries()
        {
            var errors = new List<string>();
            foreach (bool click in new[] { false, true })
            foreach (bool late in new[] { false, true })
            foreach (bool exitSeen in new[] { false, true })
            {
                var port = new FakeBattleActions();
                var auto = new AutoBattle(port, port.Log.Add, true) { DwellMs = 2000 };
                var controls = FocusedControls();
                controls.AutoEveryFight = true;
                var a = AutoFrame(1, "A");
                auto.Update(a, null, controls, null, true, 0, 0);
                if (exitSeen) auto.Update(null, null, controls, null, false, 2, 2);
                auto.Update(null, null, controls, null, true, 3, 3);
                controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = !click;
                controls.StopClick = click;
                auto.Update(null, null, controls, null, true, 4, 4);
                controls = FocusedControls();
                controls.AutoEveryFight = true;
                if (late)
                {
                    a.Terminal = new JObject { { "fight_complete", true } };
                    auto.Update(a, null, controls, null, true, 5, 5);
                }
                var b = AutoFrame(1, "B");
                var pick = AutoDecision(b);
                auto.Update(b, pick, controls, null, true, 20, 20);
                auto.Presented(pick, 20);
                auto.Update(b, pick, controls, null, true, 2020, 2020);
                if (port.Writes != 0 || auto.Active || auto.EveryFight(true))
                    errors.Add("unbound stop click=" + click + " late=" + late + " exit=" + exitSeen);
                var c = AutoFrame(1, "C");
                c.EndedBattle = b.Battle;
                auto.Update(c, AutoDecision(c), controls, null, true, 2030, 2030);
                if (!auto.Active) errors.Add("stop leaked to C");
            }
            foreach (string marker in new[] { "item_pending", "unknown_execution", "missing_marker" })
            {
                var port = new FakeBattleActions();
                var auto = port.Create();
                var controls = FocusedControls();
                controls.AutoEveryFight = true;
                var frame = AutoBattleFrame.Read(new JObject { { "battle", "battle" }, { "stream", "stream" },
                    { "identity", "confirmed" },
                    { marker, marker == "item_pending" ? new JValue(true) : new JValue(1) } });
                auto.Update(frame, null, controls, null, true, 0, 0);
                auto.Update(frame, null, controls, null, true, 90000, 90000);
                if (auto.EveryFight(true) || auto.PlayerStopped || auto.StopReason == null)
                    errors.Add(marker + " silent wait");
                var next = AutoFrame(2);
                auto.Update(next, AutoDecision(next), controls, null, true, 91000, 91000);
                auto.Update(next, AutoDecision(next), controls, null, true, 92000, 92000);
                if (port.Writes != 0) errors.Add(marker + " released without player");
            }
            CheckAuto(errors.Count == 0, String.Join(", ", errors));
        }

        private static void TestEvidenceGaps()
        {
            foreach (string kind in new[] { "unknown", "missing", "item", "item_gap", "manual", "other_fight" })
            {
                var port = new FakeBattleActions();
                var engine = port.Create();
                var controls = FocusedControls();
                controls.AutoEveryFight = true;
                var first = AutoFrame();
                first.Generation = 1;
                bool item = kind.StartsWith("item");
                first.ItemPending = item;
                engine.Update(first, item ? null : AutoDecision(first), controls, null, true, 0, 0);
                if (item)
                {
                    CheckAuto(engine.StartHint == UiText.ItemWaiting && !engine.Active, "visible wait before lease");
                    engine.Update(first, null, controls, null, true, 14999, 14999);
                    if (kind == "item") engine.Update(first, null, controls, null, true, 15000, 15000);
                }
                else
                {
                    engine.Update(first, AutoDecision(first), controls, null, true, 600, 600);
                    CheckAuto(engine.Settling && port.Writes == 1 && engine.StartHint == UiText.WaitingReceipt,
                        "pending command has a visible reason");
                }
                var next = AutoFrame(2, kind == "other_fight" ? "B" : "battle");
                next.Generation = 2;
                if (kind == "manual") next.ManualExecution = 1;
                if (kind == "unknown") next.UnknownExecution = 1;
                var pick = AutoDecision(next);
                engine.Update(next, pick, controls, null, true, 15100, 15100);
                CheckAuto(!engine.Settling, "superseded command blocks restart " + kind);
                if (kind == "other_fight")
                {
                    CheckAuto(engine.Active && engine.History.Count == 0, "missing receipt crossed fights");
                    continue;
                }
                if (kind == "manual")
                    CheckAuto(engine.State == AutoBattleState.TakenOver, "different player action supersedes pending");
                else
                {
                    CheckAuto(engine.State == AutoBattleState.Paused && !engine.EveryFight(true), "unsafe advance " + kind);
                    foreach (var decision in new[] { null, pick })
                    {
                        var p = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                        PanelPlan.Draw(p, 1920, 1080, Corner.TopLeft, 100, true, false, "", "waiting", true,
                            decision, false, "F11", auto: new AutoBattlePanel(false, false, 1, "F10", engine.StopReason));
                        CheckAuto(p.Nodes.Exists(n => n.Text != null && n.Text.Contains("已暂停") && n.Text.Contains("F10") &&
                            n.Text.Contains("继续")), "missing recovery prompt " + kind);
                    }
                }
                controls.StartKey = controls.TriggerPressed = true;
                engine.Update(next, pick, controls, null, true, 15110, 15110);
                CheckAuto(engine.Active && engine.StopReason == null, "explicit restart " + kind);
            }
        }

        // Columns are the six starting states in enum order.
        private static void TestTransitionTable()
        {
            var rows = new Dictionary<string, string> {
                { "wait", "OWRPST" }, { "final", "ORRPST" }, { "key", "OSSWWW" },
                { "key_final", "RSSRRR" }, { "button", "RSSRRR" }, { "manual", "OTTTST" },
                { "unknown", "OPPPST" }, { "lost_item", "OPPPST" }, { "disabled_item", "OPPPST" },
                { "menu", "OWPPST" }, { "leave", "OWWPST" }, { "return_final", "ORRPST" },
                { "initializing", "OWWPST" }, { "lookup", "OWRPST" },
                { "stale", "OWRPST" }, { "stale_timeout", "OPPPST" }, { "change_stop", "OSSSSS" }, { "terminal", "OOOOOO" },
                { "next", "OWWWWW" }, { "next_final", "ORRRRR" }, { "renumber_final", "ORRRSR" }, { "enable", "WWRPST" },
                { "disable", "OORPST" }, { "focus", "OWRPST" }, { "duel", "OWRPST" }
            };
            const string modes = "OWRPST";
            foreach (var row in rows)
            for (int column = 0; column < modes.Length; column++)
            {
                var port = new FakeBattleActions();
                var auto = new AutoBattle(port, port.Log.Add, true);
                var controls = FocusedControls();
                controls.AutoEveryFight = column != 0;
                var f = AutoFrame();
                if (column == 3) f.UnknownExecution = 1;
                if (column == 5) f.ManualExecution = 1;
                controls.TriggerPressed = column == 4;
                auto.Update(f, column == 2 ? AutoDecision(f) : null, controls, null, true, 0, 0);
                CheckAuto((int)auto.State == column, "matrix setup " + column);
                bool on = column == 1 || column == 2;
                string e = row.Key;
                controls.TriggerPressed = controls.TriggerHeld = e.StartsWith("key");
                controls.StartKey = !on && controls.TriggerPressed;
                controls.StopClick = e == "button" && on;
                controls.StartClick = e == "button" && !on;
                if (e == "manual") f.ManualExecution++;
                if (e == "unknown") f.UnknownExecution++;
                if (e == "lost_item") f.LostItem = 1;
                if (e == "disabled_item") f.Blocked = UiText.ManualItem;
                if (e == "terminal" || e == "lookup") f.Terminal = new JObject { { "fight_complete", true } };
                if (e == "lookup") f.Identity = BattleIdentity.Historical;
                if (e == "initializing")
                {
                    f = AutoFrame(1, "provisional", false);
                    f.Identity = BattleIdentity.Provisional;
                }
                if (e.StartsWith("next"))
                {
                    var previous = f.Battle;
                    f = AutoFrame(1, "other");
                    f.EndedBattle = previous;
                }
                if (e == "renumber_final") f = AutoFrame(1, "other");
                if (e == "return_final") auto.Update(null, null, controls, null, false, 500, 500);
                if (e.StartsWith("stale"))
                {
                    f = AutoFrame(1, "old");
                    f.Terminal = new JObject { { "fight_complete", true } };
                }
                if (e == "change_stop")
                {
                    f = AutoFrame(1, "other");
                    controls.TriggerPressed = controls.TriggerHeld = true;
                }
                if (e == "enable" || e == "disable") controls.AutoEveryFight = e == "enable";
                if (e == "focus") { auto.FocusChanged(); controls.GameInput = controls.NeutralControls = true; }
                if (e == "duel") { f.ManualSelection = true; controls.GameInput = true; }
                bool final = e.EndsWith("final") || e == "button";
                auto.Update(f, final ? AutoDecision(f) : null, controls, e == "menu" ? "菜单" : null,
                    e != "leave", 1000, 1000);
                if (e == "stale_timeout") auto.Update(f, null, controls, null, true, 91000, 91000);
                if (e == "lookup") CheckAuto(auto.Outcome == null, "history claimed current outcome");
                CheckAuto(modes[(int)auto.State] == row.Value[column] && port.Armed == auto.Active && port.Writes == 0,
                    "matrix " + modes[column] + " + " + e + " -> " + auto.State);
            }
            Console.WriteLine("Transition table cells: " + rows.Count * modes.Length);
        }

        private static void TestStopAcrossInitialization()
        {
            foreach (bool click in new[] { false, true })
            foreach (bool ready in new[] { false, true })
            {
                var port = new FakeBattleActions();
                var engine = new AutoBattle(port, port.Log.Add, true) { DwellMs = 2000 };
                var c = FocusedControls();
                c.AutoEveryFight = true;
                var first = AutoFrame(1, "first", ready);
                engine.Update(first, null, c, null, true, 0, 0);
                c.StopClick = click;
                c.TriggerPressed = !click;
                engine.Update(first, null, c, null, true, 25, 25);
                c.StopClick = c.TriggerPressed = false;
                var next = AutoFrame(1, "second", false);
                engine.Update(next, null, c, null, true, 50, 50);
                next.Ready = true;
                var pick = AutoDecision(next);
                engine.Update(next, pick, c, null, true, 200, 200);
                engine.Presented(pick, 200);
                engine.Update(next, pick, c, null, true, 2200, 2200);
                CheckAuto(port.Writes == 0 && !engine.Active && engine.PlayerStopped,
                    "changed id without an end released stop");
            }
        }

        private static void TestStopInterleavings()
        {
            // Each input independently arrives one frame early, together with
            // stop, one frame late, or not at all. A lookup replaces the live
            // sample, whereas a previous end can accompany a new live sample.
            const int combinations = 4 * 4 * 4 * 4 * 4 * 4 * 4;
            int checks = 0;
            var last = AutoFrame(1, "stable");
            var pick = AutoDecision(last);
            var result = new JObject { { "fight_complete", true } };
            foreach (bool click in new[] { false, true })
            for (int code = 0; code < combinations; ++code)
            {
                int v = code;
                int terminal = v % 4; v /= 4;
                int lookup = v % 4; v /= 4;
                int blank = v % 4; v /= 4;
                int change = v % 4; v /= 4;
                int init = v % 4; v /= 4;
                int reconnect = v % 4; v /= 4;
                int control = v % 4;

                var port = new FakeBattleActions();
                var engine = new AutoBattle(port, port.Log.Add, true) { DwellMs = 2000 };
                var c = FocusedControls();
                c.AutoEveryFight = true;
                engine.Update(AutoFrame(1, "old"), null, c, null, true, 0, 0);
                engine.Update(AutoFrame(1, "live"), null, c, null, true, 1, 1);
                for (int t = 0; t < 3; ++t)
                {
                    var f = AutoFrame(1, change <= t ? "changed" : "live");
                    if (init == t)
                    {
                        f = AutoFrame(1, "initializing", false);
                        f.Identity = BattleIdentity.Provisional;
                    }
                    if (blank == t) f = null;
                    if (lookup == t)
                    {
                        f = AutoFrame(1, "old", false);
                        f.Terminal = result;
                        f.Identity = BattleIdentity.Historical;
                    }
                    if (terminal == t)
                    {
                        if (f == null) { f = AutoFrame(1, "old", false); f.Terminal = result; }
                        f.EndedBattle = "old";
                    }
                    c.WorkerRestarting = reconnect == t;
                    c.GameInput = control == t;
                    if (control == t && t >= 1 && f != null) f.UnknownExecution = 1;
                    c.StopClick = t == 1 && click;
                    c.TriggerPressed = c.TriggerHeld = c.StartKey = t == 1 && !click;
                    engine.Update(f, null, c, null, true, 10 + t, 10 + t);
                    if (t >= 1) CheckAuto(engine.PlayerStopped && !port.Armed && port.Writes == 0,
                        "stop interleaving " + code + "/" + t);
                }
                c = FocusedControls();
                c.AutoEveryFight = true;
                engine.Update(last, pick, c, null, true, 100, 100);
                engine.Presented(pick, 100);
                engine.Update(last, pick, c, null, true, 2100, 2100);
                CheckAuto(engine.PlayerStopped && !port.Armed && port.Writes == 0, "protected write " + code);
                c.StartKey = c.TriggerPressed = true;
                engine.Update(last, pick, c, null, true, 2200, 2200);
                CheckAuto(engine.Active && port.Starts == 1, "explicit reopen " + code);
                ++checks;
            }
            Console.WriteLine("Stop interleavings: " + checks + ", protected writes: 0");
        }

        private static void TestStopReleaseEvidence()
        {
            foreach (bool history in new[] { true, false })
            foreach (bool simultaneous in new[] { true, false })
            {
                var port = new FakeBattleActions();
                var engine = new AutoBattle(port, port.Log.Add, true);
                var c = FocusedControls();
                c.AutoEveryFight = true;
                var a = AutoFrame(1, "A");
                engine.Update(a, AutoDecision(a), c, null, true, 0, 0);
                c.TriggerPressed = true;
                if (!simultaneous) engine.Update(a, null, c, null, true, 1, 1);
                c.TriggerPressed = simultaneous;
                var end = AutoFrame(1, "A");
                end.Terminal = new JObject { { "fight_complete", true } };
                end.Identity = history ? BattleIdentity.Historical : BattleIdentity.Unknown;
                engine.Update(end, null, c, null, true, 2, 2);
                c.TriggerPressed = false;
                engine.Update(end, null, c, null, true, 3, 3);
                engine.Update(null, null, c, null, true, 4, 4);
                engine.Update(AutoFrame(1, "temp", false), null, c, null, true, 5, 5);
                CheckAuto(port.Writes == 0 && !engine.Active, "provisional identity unlocked stop");
                var b = AutoFrame(1, "B");
                engine.Update(b, AutoDecision(b), c, null, true, 6, 6);
                bool held = simultaneous && history;
                CheckAuto(engine.Active != held && engine.PlayerStopped == held, "incorrect stop scope after terminal");
                if (held)
                {
                    CheckAuto(engine.StopReason == UiText.StopHeld, "missing held stop hint");
                    end.Battle = "B";
                    end.Identity = BattleIdentity.Unknown;
                    engine.Update(end, null, c, null, true, 7, 7);
                    var next = AutoFrame(1, "C");
                    engine.Update(next, AutoDecision(next), c, null, true, 8, 8);
                    CheckAuto(engine.Active, "stop outlived confirmed B");
                }
            }
        }

        private static void TestModeGaps()
        {
            foreach (bool stop in new[] { true, false })
            {
                var port = new FakeBattleActions();
                var engine = new AutoBattle(port, port.Log.Add, true);
                var c = FocusedControls();
                c.AutoEveryFight = true;
                var frame = AutoFrame();
                engine.Update(frame, AutoDecision(frame), c, null, true, 0, 0);
                c.TriggerPressed = stop;
                if (!stop) frame.ManualExecution++;
                engine.Update(frame, null, c, null, true, 1, 1);
                c.TriggerPressed = false;
                engine.Update(null, null, c, null, false, 2, 2);
                engine.Update(frame, AutoDecision(frame), c, null, true, 3, 3);
                CheckAuto(engine.PlayerStopped && !engine.Active, "mode gap released a protected battle");
                c.StartKey = c.TriggerPressed = true;
                engine.Update(frame, AutoDecision(frame), c, null, true, 4, 4);
                CheckAuto(engine.Active && port.Writes == 0, "same live identity cannot be resumed");
            }
            foreach (bool terminal in new[] { false, true })
            {
                var port = new FakeBattleActions();
                var engine = new AutoBattle(port, port.Log.Add, true);
                var c = FocusedControls();
                c.AutoEveryFight = true;
                var old = AutoFrame(1, "old");
                var live = AutoFrame(1, "live");
                engine.Update(old, null, c, null, true, 0, 0);
                engine.Update(live, null, c, null, true, 1, 1);
                if (terminal) old.Terminal = new JObject { { "fight_complete", true } };
                engine.Update(old, AutoDecision(old), c, null, true, 90002, 90002);
                CheckAuto(engine.State == AutoBattleState.Paused && engine.StopReason != null, "silent stale wait");
                c.StartKey = c.TriggerPressed = true;
                engine.Update(old, AutoDecision(old), c, null, true, 90003, 90003);
                CheckAuto(engine.State == AutoBattleState.Paused, "stale frame accepted restart");
                engine.Update(live, AutoDecision(live), c, null, true, 90004, 90004);
                CheckAuto(engine.Active && port.Writes == 0, "live frame cannot restart");
            }
        }

        private static void TestRandomStops()
        {
            const int trials = 1000, steps = 100;
            var random = new Random(610440);
            int protectedFrames = 0, writes = 0;
            for (int trial = 0; trial < trials; trial++)
            {
                var port = new FakeBattleActions();
                var auto = new AutoBattle(port, port.Log.Add, true);
                var f = AutoFrame(1, "0");
                AutoBattleFrame old = null;
                var pick = AutoDecision(f);
                int id = 0;
                bool bound = false, locked = false;
                long now = 0;
                for (int n = 0; n < steps; n++)
                {
                    var controls = FocusedControls();
                    controls.AutoEveryFight = true;
                    int e = random.Next(16);
                    if (e == 0 && bound)
                    {
                        old = f;
                        f = AutoFrame(1, (++id).ToString());
                        pick = AutoDecision(f);
                        bound = locked = false;
                    }
                    var sample = e == 1 ? old : e == 2 ? null : f;
                    if (sample == f) bound = true;
                    if (e == 3) { controls.StopClick = true; locked = true; }
                    if (e == 4 && !locked && (auto.Active || auto.EveryFight(true)))
                    {
                        controls.TriggerPressed = controls.TriggerHeld = true;
                        locked = true;
                    }
                    if (e == 5 || e == 6)
                    {
                        if (e == 5) f.ManualExecution = n + 1;
                        else f.UnknownExecution = n + 1;
                        locked = true;
                    }
                    if (e == 7 && locked)
                    {
                        controls.TriggerPressed = controls.TriggerHeld = controls.StartKey = true;
                        locked = false;
                    }
                    if (e == 8) { auto.FocusChanged(); controls.NeutralControls = controls.GameInput = true; }
                    if (e == 9 && old != null)
                    {
                        old.Terminal = new JObject { { "fight_complete", true } };
                        sample = old;
                    }
                    if (e == 10) { f = AutoFrame(f.Sequence + 1, f.Battle); pick = AutoDecision(f); sample = f; }
                    if (e == 11) port.Receipt = AutoReceipt(f);
                    now += random.Next(1, 2500);
                    int before = port.Writes;
                    auto.Update(sample, e == 12 ? null : pick, controls, null, true, now, now);
                    auto.Presented(pick, now);
                    if (locked)
                    {
                        protectedFrames++;
                        CheckAuto(port.Writes == before && !auto.Active, "random stop " + trial + "/" + n + " event " + e);
                    }
                }
                writes += port.Writes;
            }
            CheckAuto(writes > 0 && protectedFrames > 10000, "random run must exercise both dispatch and inhibition");
            Console.WriteLine("Random traces: " + trials + " x " + steps + ", protected frames: " +
                protectedFrames + ", allowed writes: " + writes);
        }

        private static void TestWaitAndStopEdges()
        {
            var errors = new System.Collections.Generic.List<string>();
            var controls = FocusedControls();
            controls.AutoEveryFight = true;
            var port = new FakeBattleActions();
            var auto = port.Create();
            auto.Update(null, null, controls, null, true, 0, 0);
            auto.Update(null, null, controls, null, false, 500, 500);
            var f = AutoFrame();
            auto.Update(f, AutoDecision(f), controls, null, true, 95000, 95000);
            if (!auto.Active) errors.Add("first advice timeout crossed mode exit");
            controls.TriggerPressed = controls.TriggerChord = true;
            auto.Update(f, AutoDecision(f), controls, null, true, 95001, 95001);
            if (!auto.PlayerStopped || port.Writes != 0) errors.Add("modified stop lost");
            foreach (bool chord in new[] { false, true })
            {
                port = new FakeBattleActions();
                auto = port.Create();
                controls.TriggerPressed = true;
                controls.TriggerChord = chord;
                auto.Update(null, null, controls, null, false, 0, 0);
                if (!auto.PlayerStopped || auto.StopReason == null) errors.Add("missing next fight notice");
                controls.TriggerPressed = controls.TriggerChord = false;
                auto.Update(null, null, controls, null, false, 4000, 4000);
                auto.Update(f, AutoDecision(f), controls, null, true, 8000, 8000);
                if (!auto.PlayerStopped || port.Starts != 0) errors.Add("unbound stop did not lock next fight");
                if (!auto.ShowNextStop(8000) || auto.ShowNextStop(10500)) errors.Add("notice starts on visible frame");
                controls.StartKey = controls.TriggerPressed = true;
                auto.Update(f, AutoDecision(f), controls, null, true, 8100, 8100);
                if (!auto.Active) errors.Add("plain key did not resume");
                controls.StartKey = controls.TriggerPressed = false;
            }
            CheckAuto(errors.Count == 0, String.Join(", ", errors));
        }

        private static void TestAutoBattle()
        {
            TestWaitAndStopEdges();
            TestEvidenceGaps();
            TestStopAcrossInitialization();
            TestStopInterleavings();
            TestStopReleaseEvidence();
            TestModeGaps();
            TestTransitionTable();
            TestRandomStops();
            TestReviewBoundaries();
            TestStopAndTakeover();
            TestManualDuelSelection();
            TestHeartbeatClock();
            TestRestartTimeoutAcrossPulseGap();
            TestConnectionStopDiagnostic();
            TestAutoBattlePanel();
            TestRearmedPanel();
            TestAutoBattleWiring();
            TestAutoBattleFocus();
            TestAutoBattleWaiting();
            TestHeartbeatGapWhileUnfocused();
            TestAutoBattleReleasePolish();
            TestHistoricalSettlement();
            TestStopConfirmationHint();
            TestAutomaticFightStarts();
            TestPresentedDwellAndHistory();
            TestReviewAutomationEdges();

            var first = AutoFrame();
            var advice = AutoDecision(first);
            var next = AutoFrame(2);

            foreach (string reason in new[] { "打开了游戏菜单", "顾问程序已断开" })
            {
                var stoppedPort = new FakeBattleActions();
                var stopped = stoppedPort.Create();
                stopped.Start(first, advice, 0);
                stopped.Tick(first, advice, reason, 600);
                stopped.Tick(next, AutoDecision(next), null, 1200);
                CheckAuto(stoppedPort.Writes == 0 && stoppedPort.Ends == 1 && stopped.StopReason == reason, reason);
            }

            var port = new FakeBattleActions();
            var auto = port.Create();
            auto.Start(first, advice, 0);
            auto.Tick(next, advice, null, 600);
            var invalid = AutoFrame(2, legal: false);
            auto.Tick(invalid, AutoDecision(invalid), null, 700);
            var changed = AutoFrame(2).Stamp('b');
            auto.Tick(changed, AutoDecision(next), null, 800);
            var wrongActor = AutoFrame(2);
            wrongActor.Actor = 18;
            auto.Tick(wrongActor, AutoDecision(next), null, 900);
            CheckAuto(port.Writes == 0 && auto.Active, "stale turn, fingerprint, actor or invalid target");
            auto.Tick(next, AutoDecision(next), null, 1000);
            auto.Tick(next, AutoDecision(next), null, 1600);
            CheckAuto(port.Writes == 1, "fresh advice is sent");
            var third = AutoFrame(3);
            auto.Tick(third, AutoDecision(third), null, 1700);
            CheckAuto(port.Writes == 1, "missing receipt prevents sending even on the next turn");
            port.Receipt = AutoReceipt(next);
            port.Receipt["target"] = 99;
            auto.Tick(third, AutoDecision(third), null, 1800);
            CheckAuto(port.Writes == 1 && auto.Settling, "wrong receipt target");
            port.Receipt = AutoReceipt(next);
            auto.Tick(third, AutoDecision(third), null, 1900);
            auto.Tick(third, AutoDecision(third), null, 2500);
            auto.Tick(third, AutoDecision(third), null, 3100);
            CheckAuto(port.Writes == 2 && auto.Settling, "duplicate receipt cannot settle the next turn");
            auto.Tick(third, AutoDecision(third), null, 17500);
            CheckAuto(port.Writes == 2 && !port.Armed && auto.StopReason == "15 秒没看到结果", "lost receipt timeout");

            port = new FakeBattleActions { Result = "illegal_action" };
            auto = port.Create();
            auto.Start(first, advice, 0);
            auto.Tick(first, advice, null, 600);
            auto.Tick(first, advice, null, 1099);
            CheckAuto(port.Writes == 1 && auto.Active, "first pre-write refusal waits 500 ms");
            auto.Tick(first, advice, null, 1100);
            CheckAuto(port.Writes == 2 && !port.Armed, "retry once after definitive pre-write refusal");

            var victory = JObject.Parse("{'fight_complete':true,'retreated':false,'actors':[{'team':0,'dead':false}]}");
            var defeat = JObject.Parse("{'fight_complete':false,'retreated':false,'actors':[{'team':0,'dead':true}]}");
            var retreat = JObject.Parse("{'fight_complete':false,'retreated':true,'actors':[{'team':0,'dead':false}]}");
            var terminal = new[] { victory, defeat, retreat };
            var outcome = new[] { "战斗胜利", "战斗失败", "已撤退" };
            for (int i = 0; i < terminal.Length; i++)
            {
                port = new FakeBattleActions();
                auto = port.Create();
                auto.Start(first, advice, 0);
                var end = AutoFrame();
                end.Terminal = terminal[i];
                auto.Tick(end, advice, "结果画面已出现", 600);
                var newBattle = AutoFrame(1, "new battle");
                auto.Tick(newBattle, AutoDecision(newBattle), null, 1200);
                CheckAuto(port.Writes == 0 && port.Ends == 1 && auto.StopReason == null &&
                    port.Log.Exists(row => row.EndsWith(outcome[i])), outcome[i]);
            }
            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, advice, 0);
            var changedBattle = AutoFrame(1, "new battle");
            auto.Tick(changedBattle, AutoDecision(changedBattle), null, 600);
            CheckAuto(port.Writes == 0 && port.Ends == 1, "changed battle does not inherit opt-in");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, advice, 0);
            var prompt = AutoFrame(2, legal: false);
            prompt.Blocked = "需要你手动选人";
            auto.Tick(prompt, null, null, 1);
            CheckAuto(port.Writes == 0 && auto.StopReason == prompt.Blocked && !port.Armed, "no advice in special prompt");

            port = new FakeBattleActions();
            auto = port.Create();
            auto.Start(first, advice, 0);
            var enemy = AutoFrame(2, legal: false);
            enemy.Progress = 1;
            auto.Tick(enemy, null, null, 14000);
            auto.Tick(enemy, null, null, 15000);
            CheckAuto(auto.Active && port.Writes == 0, "enemy action resets progress but never permits writes");
            auto.Tick(enemy, null, null, 29000);
            CheckAuto(!auto.Active && port.Writes == 0, "no progress returns control");
        }

        private static AutoBattleFrame Stamp(this AutoBattleFrame frame, char value)
        {
            frame.Fingerprint = new string(value, 64);
            return frame;
        }
    }
}
