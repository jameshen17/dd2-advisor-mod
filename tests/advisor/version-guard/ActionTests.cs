using System;
using System.IO;
using System.Reflection;
using Assets.Code.Actor;
using Assets.Code.Actor.Events;
using Assets.Code.Combat;
using Assets.Code.Combat.Events;
using Assets.Code.Game;
using Assets.Code.Mod;
using DD2CombatProbe;
using Assets.Code.UI.Screens;
using BepInEx;
using DD2ProbeContract;
using DD2Advisor;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed partial class NativeCombatAction
{
    private class Probe : BaseUnityPlugin
    {
        private static Probe active;
        private string stream = "s", battle = "b";
        private bool selecting = true;
        internal bool ItemResultPending { get; set; }
        internal JObject DispatchSubmission { get; set; }
        internal long LostItemTurn { get; set; }
        private long selectionTurn = 1, actionGeneration, actionStep;
        private bool actionEnded;
        internal void EndTurn() { actionEnded = true; }
        private BattleTurnOrder selectionOrder;
        private BattleStateMachine machine = new BattleStateMachine();
        private ActorInstance selectionActor;
        private JObject currentFrame;
        internal BattleStateMachine Machine => machine;
        internal JObject Row => currentFrame;
        internal ActorInstance Hero => selectionActor;
        internal void Deactivate() { active = null; }

        internal Probe()
        {
            active = this;
            selectionOrder = machine.Order;
            selectionActor = selectionOrder.Hero;
            Capture(1, 1, 0);
        }

        internal void Capture(long seq, int generation, int step, string skill = "hit", uint target = 8)
        {
            selectionTurn = seq;
            actionGeneration = generation;
            actionStep = step;
            selectionActor.Selected = null;
            selectionActor.m_SkillId = skill;
            selectionActor.m_ValidTargetActorGuids = new[] { target };
            currentFrame = JObject.FromObject(new {
                kind = "state", stream, battle, version = 1, plugin_version = "1", assembly_sha256 = "test",
                seq, actor = 7, action_generation = generation, action_step = step,
                round = selectionOrder.Round, turn = selectionOrder.Turn, total_turns = 4,
                actors = new { ActorGUID7 = new { combat_inventory = new { m_items = new[] {
                    new { def = "potion", qty = selectionActor.Items }
                } } } },
                legal = new[] { new { action = skill, skill, targets = new[] { target }, forced = false } }
            });
        }
    }

    private Probe fixture;
    private Guid lease;
    private JObject request;
    private static int checks;
    private static int Writes => EventSelectActor.Writes + EventBattlePass.Writes;

    private static void Require(bool ok, string message)
    {
        ++checks;
        if (!ok) throw new Exception(message);
    }

    private static NativeCombatAction Setup()
    {
        Application.isFocused = true;
        Time.timeScale = 1;
        GameModeMgr.CurrentMode = GameModeType.COMBAT;
        GameModeMgr.IsLoadingGameMode = false;
        ScreenStackBhv.Instance = new ScreenStackBhv();
        EventSelectActor.Writes = EventBattlePass.Writes = 0;
        var a = new NativeCombatAction();
        a.Awake();
        Directory.CreateDirectory(a.folder);
        a.probe = a.fixture = new Probe();
        a.live = new TurnGuard(a.fixture);
        a.pinnedProbe = a.initialized = true;
        a.journalOwner = a;
        a.activeProbe = typeof(Probe).GetField("active", BindingFlags.Static | BindingFlags.NonPublic);
        a.frame = typeof(Probe).GetField("currentFrame", InstanceField);
        a.selecting = typeof(Probe).GetField("selecting", InstanceField);
        a.actor = typeof(Probe).GetField("selectionActor", InstanceField);
        a.machine = typeof(Probe).GetField("machine", InstanceField);
        a.probeDispatch = typeof(Probe).GetProperty("DispatchSubmission", InstanceField);
        a.probeLostItem = typeof(Probe).GetProperty("LostItemTurn", InstanceField);
        a.probeItemPending = typeof(Probe).GetProperty("ItemResultPending", InstanceField);
        a.probeBattle = typeof(Probe).GetField("battle", InstanceField);
        a.BattleOrderField = typeof(BattleStateMachine).GetField("m_BattleTurnOrder", InstanceField);
        a.lease = Guid.NewGuid();
        Require(a.BeginAdvisorBattle(a.lease, "b", "s"), "begin");
        a.Request(1);
        return a;
    }

    private void Request(long seq, string skill = "hit", uint target = 8)
    {
        request = JObject.FromObject(new { stream = "s", battle = "b", seq, actor = 7, skill, target,
            displayed_skill = skill, expires_at_ms = NowMs() + 1000 });
    }

    private string Submit() => SubmitAdvisorAction(lease, request);

    private static void Reject(string name, Action<NativeCombatAction> mutate)
    {
        var a = Setup();
        mutate(a);
        var result = a.Submit();
        Require(result != "submitted" && Writes == 0 && a.fixture.Hero.Setters == 0, name + ": " + result);
    }

    private static void CheckMods()
    {
        var manager = new ModMgr();
        var guard = new ModGuard();
        Require(guard.Current() == null, "no mods");
        string folder = Directory.CreateDirectory(Path.Combine(Paths.BepInExRootPath, "mod")).FullName;
        var mod = new ModInfo { path = folder, modName = "fixture", type = 2 };
        File.WriteAllText(Path.Combine(folder, "fixture.csv"), "fixture");
        manager.Add(mod);
        Require(guard.Current() == null, "disabled mod");
        mod.on = true;
        Require(guard.Current() == "pending", "no dispatch during scan");
        Require(System.Threading.SpinWait.SpinUntil(() => guard.Current() != "pending", 3000), "mod scan timeout");
        string uncertain = guard.Current();
        Require(!String.IsNullOrEmpty(uncertain) && !uncertain.StartsWith("!"), "unverified tables permit text only");
        ModGuard.VerifiedTables = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "fixture.csv" };
        guard = new ModGuard();
        Require(System.Threading.SpinWait.SpinUntil(() => guard.Current() != "pending", 3000), "verified mod scan timeout");
        Require(guard.Current().StartsWith("!"), "enabled override");
        mod.on = false;
        mod.isLoaded = true;
        Require(System.Threading.SpinWait.SpinUntil(() => guard.Current() != "pending", 3000), "loaded mod timeout");
        Require(guard.Current().StartsWith("!"), "loaded override even when toggled off");
        mod.isLoaded = false;
        Require(guard.Current() == null, "mod removed");
    }

    private sealed class BattlePort : IAutoBattleActions
    {
        internal NativeCombatAction Native = Setup();
        internal int Calls, Confirmations;
        internal bool CheckReceipt;
        public bool Begin(string battle, string stream)
        {
            return Native.advisorLease == Guid.Empty ? Native.BeginAdvisorBattle(Native.lease, battle, stream) :
                Native.advisorLease == Native.lease && battle == Native.advisorBattle && stream == Native.advisorStream;
        }
        public void End() { Native.EndAdvisorBattle(Native.lease); }
        public bool Confirmed(AutoBattleFrame frame, Decision pick)
        {
            if (!CheckReceipt) return Writes == 1;
            if (!AutoBattle.ReceiptMatches(frame, pick, Native.ReadAdvisorReceipt(frame.Battle))) return false;
            Confirmations++;
            return true;
        }
        public string Submit(AutoBattleFrame frame, Decision pick)
        {
            Calls++;
            Native.Request(frame.Sequence, pick.Skill, pick.Target);
            Native.request["battle"] = frame.Battle;
            return Native.Submit();
        }
        internal AutoBattleFrame Read(bool boundary = false)
        {
            var state = Native.ReadAdvisorBattle();
            var frame = AutoBattleFrame.Read(state);
            if (!boundary) Require(frame != null && frame.Battle == "b" && frame.Stream == "s", "lost live battle");
            if (frame == null || frame.Terminal != null) return frame;
            if (Native.live.Current(Native.fixture.Machine, Native.fixture.Hero, Native.fixture.Row))
            {
                frame.Actor = 7;
                frame.Sequence = (long)Native.fixture.Row["seq"];
                frame.Key = frame.Stream + ":" + frame.Battle + ":" + frame.Sequence;
                frame.Fingerprint = new string('a', 64);
                frame.Ready = (bool)state["player"];
            }
            return frame;
        }
    }

    private static Decision Advice(AutoBattleFrame frame)
    {
        var row = JObject.FromObject(new {
            v = 1, type = "advice", session = "session", key = frame.Key, fingerprint = frame.Fingerprint,
            epoch = 1, ping = 1, rev = 2, stage = "final", actor = 7, target = 8,
            skill = "hit", skillName = "测试", targetName = "目标", reason = "policy"
        });
        return Decision.Decode(System.Text.Encoding.UTF8.GetBytes(row.ToString()));
    }

    private sealed class BattleSequence
    {
        internal readonly BattlePort Port = new BattlePort();
        internal readonly AutoBattle Engine;
        internal NativeCombatAction Native => Port.Native;

        internal BattleSequence()
        {
            Engine = new AutoBattle(Port, _ => {}, true) { DwellMs = 2000 };
            Sample(0);
        }

        internal void Sample(int time, bool stop = false, bool click = false)
        {
            var frame = Port.Read(boundary: true);
            var pick = frame == null || frame.Terminal != null || !frame.Ready ? null : Advice(frame);
            bool key = stop && !click;
            var controls = new AutoBattleControls { Focused = true, CanAdvance = true, PanelEnabled = true,
                AutoEveryFight = true, TriggerPressed = key, TriggerHeld = key, StartKey = key && !Engine.Active,
                StopClick = stop && click };
            Engine.Update(frame, pick, controls, null, GameModeMgr.CurrentMode == GameModeType.COMBAT, time, time);
            if (pick != null) Engine.Presented(pick, time);
        }

        internal void Terminal() => Native.journals["b"].Terminal = new JObject { { "fight_complete", true } };

        internal void Next()
        {
            Native.probeBattle.SetValue(Native.fixture, "c");
            Native.fixture.Capture(2, 2, 0);
        }
    }

    private static void CheckBattleIdentity()
    {
        var random = new Random(9538818);
        int misses = 0, firstWithTerminal = 0;
        for (int i = 0; i < 512; i++)
        {
            bool terminal = random.Next(2) == 0, click = random.Next(2) == 0, first = random.Next(2) == 0;
            var fight = new BattleSequence();
            int tick = random.Next(1, 1900);
            if (terminal) fight.Terminal();
            fight.Next();
            fight.Sample(tick, first, click);
            tick += random.Next(1, 62);
            fight.Sample(tick, !first, click);
            fight.Sample(tick + random.Next(2010, 4500));
            if (first && terminal) firstWithTerminal++;
            if (Writes != 0 || fight.Port.Calls != 0 || !fight.Engine.PlayerStopped ||
                fight.Native.advisorLease != Guid.Empty) misses++;
        }
        Console.WriteLine("Battle changes: 512, first with terminal: " + firstWithTerminal + ", missed stops: " + misses);
        Require(misses == 0, "missed stop on live battle");

        foreach (bool click in new[] { true, false })
        {
            var original = new BattleSequence();
            original.Terminal();
            original.Sample(1, true, click);
            original.Next();
            original.Sample(2);
            original.Sample(2002);
            Require(Writes == 1, "terminal stop leaked to next battle");
        }
    }

    private static void CheckStopDuringLookup()
    {
        int missed = 0;
        foreach (bool click in new[] { false, true })
        foreach (int offset in new[] { -1, 0, 1 })
        foreach (bool blankFirst in new[] { false, true })
        {
            var fight = new BattleSequence();
            GameModeMgr.CurrentMode = GameModeType.OTHER;
            fight.Sample(100);
            GameModeMgr.CurrentMode = GameModeType.COMBAT;
            fight.Native.probeBattle.SetValue(fight.Native.fixture, null);
            if (blankFirst) fight.Sample(110);
            for (int i = -1; i <= 1; ++i)
            {
                if (i == offset) fight.Terminal();
                if (i >= 0 || offset < 0) fight.Sample(200 + i, i == 0, click);
            }
            fight.Next();
            fight.Sample(300);
            fight.Sample(2350);
            if (Writes != 0 || fight.Port.Calls != 0 || !fight.Engine.PlayerStopped) missed++;
        }
        Console.WriteLine("Terminal lookup stops: 12, missed: " + missed);
        Require(missed == 0, "old terminal swallowed stop");

        foreach (bool click in new[] { false, true })
        {
            // Even a nonempty probe ID may still belong to the old mode. A
            // terminal alone cannot re-confirm that battle after the gap.
            var fight = new BattleSequence();
            GameModeMgr.CurrentMode = GameModeType.OTHER;
            fight.Sample(100);
            GameModeMgr.CurrentMode = GameModeType.COMBAT;
            fight.Terminal();
            fight.Sample(200, true, click);
            fight.Next();
            fight.Sample(300);
            fight.Sample(2350);
            Require(Writes == 0 && fight.Engine.PlayerStopped, "terminal re-confirmed an interrupted battle");
        }
    }

    private static void CheckExitEvidence()
    {
        int failures = 0;
        foreach (string path in new[] { "current", "lookup", "attached", "provisional" })
        foreach (string result in new[] { "exit", "incomplete", "won", "lost", "retreated" })
        {
            var fight = new BattleSequence();
            fight.Sample(1, true);
            var terminal = new JObject { { "reason", result == "exit" ? "exit" : "result" },
                { "outcome", result == "exit" || result == "incomplete" ? "unconfirmed" : result } };
            if (result != "exit") terminal["fight_complete"] = result == "won";
            if (result == "retreated") terminal["retreated"] = true;
            fight.Native.journals["b"].Terminal = terminal;
            if (path == "lookup") fight.Native.probeBattle.SetValue(fight.Native.fixture, null);
            if (path == "provisional") fight.Native.probeBattle.SetValue(fight.Native.fixture, "c");
            if (path != "attached") fight.Sample(10);
            fight.Next();
            fight.Sample(20);
            fight.Sample(2020);
            bool hold = result == "exit" || result == "incomplete";
            if (Writes != (hold ? 0 : 1) || fight.Engine.PlayerStopped != hold ||
                hold && fight.Native.advisorLease != Guid.Empty) failures++;
            if (!hold) continue;
            fight.Native.journals["c"].Terminal = new JObject { { "fight_complete", true } };
            fight.Native.probeBattle.SetValue(fight.Native.fixture, "d");
            fight.Native.fixture.Capture(3, 3, 0);
            fight.Sample(2100);
            fight.Sample(4100);
            Require(Writes == 1 && fight.Engine.Active, "carried stop outlived confirmed completion");
        }
        Console.WriteLine("Exit evidence: 20, failures: " + failures);
        Require(failures == 0, "unconfirmed exit unlocked or confirmed result kept a stop");
    }

    private static void CheckFinalReceipt()
    {
        foreach (string path in new[] { "current", "lookup", "attached", "provisional" })
        foreach (bool match in new[] { true, false })
        {
            var fight = new BattleSequence();
            fight.Port.CheckReceipt = true;
            fight.Sample(2000);
            Require(Writes == 1 && fight.Engine.Settling, "expected one pending action");
            var record = fight.Native.journals["b"];
            record.LastAction = (JObject)fight.Native.pendingCombatAction.DeepClone();
            record.LastAction["status"] = "executed";
            if (!match) record.LastAction["turn_seq"] = 999;
            fight.Terminal();
            if (path == "attached") fight.Next();
            if (path == "lookup") fight.Native.probeBattle.SetValue(fight.Native.fixture, null);
            if (path == "provisional") fight.Native.probeBattle.SetValue(fight.Native.fixture, "c");
            fight.Sample(2100);
            fight.Sample(2110);
            Require(fight.Port.Confirmations == (match ? 1 : 0) && Writes == 1 &&
                fight.Engine.History.Count == (match && path != "attached" ? 1 : 0),
                "final receipt mismatch or duplicate: " + path);
        }
        Console.WriteLine("Final receipt paths: 8");
    }

    private static void CheckProvisionalBattle()
    {
        foreach (int stopAt in new[] { -1, 0, 1, 2 })
        foreach (bool click in new[] { false, true })
        {
            var fight = new BattleSequence();
            var native = fight.Native;
            fight.Terminal();
            for (int i = 0; i < 3; ++i)
            {
                // A new ID and an old frame must never authorize either battle.
                native.probeBattle.SetValue(native.fixture, "starting-" + i);
                fight.Sample(100 + i, stopAt == i, click);
                Require(native.advisorLease == Guid.Empty && Writes == 0 &&
                    fight.Engine.State == (stopAt >= 0 && stopAt <= i ? AutoBattleState.Stopped : AutoBattleState.Waiting),
                    "provisional battle must wait without pausing or losing a stop");
            }
            fight.Next();
            fight.Sample(300);
            fight.Sample(2300);
            Require(Writes == (stopAt < 0 ? 1 : 0), "unexpected write count after initialization");
        }
    }

    private static void CheckSameBattleReturn()
    {
        var fight = new BattleSequence();
        var native = fight.Native;
        GameModeMgr.CurrentMode = GameModeType.OTHER;
        fight.Sample(1);
        Require(native.advisorLease == Guid.Empty, "mode gap retained lease");
        GameModeMgr.CurrentMode = GameModeType.COMBAT;
        fight.Sample(2);
        fight.Sample(100003);
        Require(Writes == 1 && fight.Engine.Active, "live battle did not resume after a mode gap");
        fight.Sample(100004, true);
        fight.Sample(100005);
        Require(fight.Engine.PlayerStopped && native.advisorLease == Guid.Empty, "stop after return");
        fight.Sample(100514, true);
        Require(fight.Engine.State == AutoBattleState.Waiting && Writes == 1, "reopen must not replay consumed action");
        native.fixture.Machine.Order.Turn++;
        native.fixture.Capture(2, 2, 0);
        native.journals["b"].LastAction = (JObject)native.pendingCombatAction.DeepClone();
        fight.Sample(100515);
        Require(fight.Engine.Active && native.advisorLease != Guid.Empty, "same battle could not be restarted");
    }

    private static void CheckSuspension(bool manual)
    {
        var port = new BattlePort();
        var engine = new AutoBattle(port, _ => {}, true) { DwellMs = 2000 };
        var clock = new AutoBattleClock();
        var frame = port.Read();
        var pick = Advice(frame);
        Require(engine.Start(frame, pick, 0), "start battle");
        engine.Presented(pick, 0);
        Action<long> update = wall => {
            bool advance = Application.isFocused && Time.timeScale > 0f;
            clock.Observe(wall, advance);
            var current = port.Read();
            var controls = new AutoBattleControls {
                CanAdvance = advance, Focused = Application.isFocused, PanelEnabled = true
            };
            engine.Update(current, current.Ready ? pick : null, controls, null, true, clock.Now, wall);
            engine.Presented(pick, clock.Now);
        };
        update(0);
        update(1999);
        Application.isFocused = false;
        update(2000);
        update(32000);
        Require(engine.Active && port.Native.advisorLease == port.Native.lease && port.Calls == 0, "focus lease");
        Time.timeScale = 0;
        Application.isFocused = true;
        update(32010);
        update(65000);
        Require(engine.Active && !port.Native.CanWrite(true) && port.Calls == 0 && clock.Now == 1999, "pause lease");
        Time.timeScale = 1;
        update(65001);
        update(67000);
        Require(port.Calls == 0 && Writes == 0, "restored preview");
        if (manual) port.Native.fixture.Hero.Selected = "manual";
        update(67001);
        update(67002);
        Require(port.Calls == 1, "exactly one submit attempt");
        if (!manual)
            Require(engine.Active && Writes == 1 && engine.History.Count == 1, "continued same battle");
        else
        {
            Require(!engine.Active && !engine.Settling && Writes == 0 && port.Native.advisorLease == Guid.Empty &&
                engine.PlayerStopped && engine.StopReason == UiText.PlayerStopped &&
                !(bool)typeof(AutoBattle).GetField("fightHadError", InstanceField).GetValue(engine), "manual takeover");
            update(70001);
            Require(engine.StopReason == null, "takeover timeout");
        }
    }

    private static void Run()
    {
        CheckBattleIdentity();
        CheckSameBattleReturn();
        CheckStopDuringLookup();
        CheckExitEvidence();
        CheckFinalReceipt();
        CheckProvisionalBattle();
        CheckSuspension(false);
        CheckSuspension(true);
        CheckMods();
        Reject("item awaiting result", a => a.fixture.ItemResultPending = true);
        Reject("timeout", a => a.request["expires_at_ms"] = NowMs() - 1);
        Reject("deadline too far", a => a.request["expires_at_ms"] = NowMs() + 100000);
        Require(!SubmissionFence.Fresh(100, 100, true), "equal deadline");
        Reject("stale frame", a => a.request["seq"] = 2);
        Reject("stale stream", a => a.request["stream"] = "old");
        Reject("stale battle", a => a.request["battle"] = "old");
        Reject("stale order", a => a.fixture.Machine.Order = new BattleTurnOrder { Hero = a.fixture.Hero });
        Reject("stale round", a => ++a.fixture.Machine.Order.Round);
        Reject("same actor next turn", a => ++a.fixture.Machine.Order.Turn);
        Reject("total turns", a => a.fixture.Machine.Order.Advance());
        Reject("inventory changed", a => --a.fixture.Hero.Items);
        Reject("missing generation", a => a.fixture.Row.Remove("action_generation"));
        Reject("missing step", a => a.fixture.Row.Remove("action_step"));
        Reject("generation changed", a => a.fixture.Row["action_generation"] = 2);
        Reject("step changed", a => a.fixture.Row["action_step"] = 1);
        Reject("ended action", a => a.fixture.EndTurn());
        Reject("manual skill", a => a.fixture.Hero.Selected = "manual");
        Reject("live targets", a => a.fixture.Hero.m_ValidTargetActorGuids = new uint[] { 9 });
        Reject("lost focus", a => Application.isFocused = false);
        Reject("pause", a => Time.timeScale = 0);
        Reject("loading", a => GameModeMgr.IsLoadingGameMode = true);
        Reject("covered", a => ScreenStackBhv.Instance.m_screenObj = new object());
        foreach (ScreenStackBhv.Layer layer in Enum.GetValues(typeof(ScreenStackBhv.Layer)))
            Reject(layer.ToString(), a => ScreenStackBhv.Instance.Covered = layer);
        Reject("scene", a => SceneManager.Current.handle++);
        Reject("inactive", a => a.fixture.Deactivate());
        Reject("non-battle request", a => a.request["expected_state"] = "unexpected");
        Reject("no displayed skill", a => a.request.Remove("displayed_skill"));
        Reject("unknown mod", a => a.compatibility.TextOnly = "mod");
        Reject("action only", a => a.compatibility.ActionFailure = "method");
        Reject("invalidated files", a => a.compatibility.Stop("rules"));

        var test = Setup();
        var mailbox = Path.Combine(test.folder, "request.json");
        File.WriteAllText(mailbox, "{}");
        Require(test.Submit() == "revoked" && Writes == 0, "simultaneous external writer");
        File.Delete(mailbox);
        Require(!test.BeginAdvisorBattle(Guid.NewGuid(), "b", "s"), "writer latch");
        test = Setup();
        test.fixture.Hero.OnSet = () => ScreenStackBhv.Instance.Covered = ScreenStackBhv.Layer.Modal;
        Require(test.Submit() == "revoked" && Writes == 0, "modal during setter");
        test = Setup();
        var current = test;
        EventSelectActor.CheckInput = () => Require(current.pendingCombatAction != null &&
            ReferenceEquals(current.fixture.DispatchSubmission, current.pendingCombatAction), "submission scoped to target");
        test.fixture.Hero.OnSet = () => {
            current.fixture.Hero.Selected = null;
            Require(current.Submit() == "already_submitted", "reentrancy");
            current.fixture.Hero.Selected = "hit";
        };
        Require(test.Submit() == "submitted" && Writes == 1 && test.fixture.Hero.Setters == 1, "single action");
        Require(test.fixture.DispatchSubmission == null, "submission cannot claim later player input");
        try { test.DispatchInput(() => { throw new InvalidOperationException("synthetic"); }); }
        catch (InvalidOperationException) {}
        Require(test.fixture.DispatchSubmission == null, "dispatch exception left a stale token");
        EventSelectActor.CheckInput = null;
        test.fixture.Hero.OnSet = null;
        test.fixture.Hero.Selected = null;
        test.journals["b"] = new BattleJournal { LastAction = (JObject)test.pendingCombatAction.DeepClone() };
        test.journals["b"].LastAction["status"] = "executed";
        Require(JToken.DeepEquals(test.ReadAdvisorReceipt("b"), test.ReadAdvisorReceipt("b")), "repeated receipt");
        Require(test.Submit() == "already_submitted" && Writes == 1, "same frame after receipt");
        test.fixture.Capture(2, 1, 0);
        test.Request(2);
        Require(test.Submit() == "already_submitted" && Writes == 1, "re-observed same action");
        test.fixture.Machine.Order.Turn++;
        test.fixture.Capture(3, 2, 0, "potion");
        test.Request(3, "potion");
        Require(test.Submit() == "submitted" && Writes == 2, "same actor next generation");
        test.fixture.Hero.Items--;
        test.fixture.Capture(4, 2, 1, "pass", 7);
        test.Request(4, "pass", 7);
        Require(test.Submit() == "submitted" && Writes == 3 && EventBattlePass.Writes == 1, "post-item pass");
        test.fixture.Capture(5, 2, 0);
        test.Request(5);
        Require(test.Submit() == "already_submitted" && Writes == 3, "replayed substep");
        Console.WriteLine("Native action checks passed: " + checks);
    }

    public static int Main(string[] args)
    {
        Paths.BepInExRootPath = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
            Assembly.LoadFrom(Path.Combine(args[1], new AssemblyName(request.Name).Name + ".dll"));
        try { Run(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
