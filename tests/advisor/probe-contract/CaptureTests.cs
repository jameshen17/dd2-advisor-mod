using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Principal;
using System.Security.AccessControl;
using Assets.Code.Actor;
using Assets.Code.Actor.ActorController;
using Assets.Code.Actor.Events;
using Assets.Code.Combat;
using Assets.Code.Game;
using Assets.Code.Item;
using Assets.Code.Library;
using Assets.Code.Map;
using Assets.Code.Skill;
using Assets.Code.UI.Screens;
using Assets.Code.Utils;
using DD2CombatProbe;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;

namespace DD2ProbeContract
{
    internal static class Reviewed { internal const string GameHash = "fake"; }
}
namespace DD2CombatProbe
{
    public sealed partial class Probe
    {
        // This assembly has no game or loader references. Drive the real hooks directly.
        private readonly FakeCompatibility compatibility = new FakeCompatibility();
        private sealed class FakeCompatibility
        {
            internal bool Approved = true;
            internal bool Poll() => Approved;
        }
        private void StopCompatibility() { }
        internal void RejectCompatibility() { compatibility.Approved = false; }
        internal void BeginTest(string name)
        {
            active = this;
            stream = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            fingerprint = new string('f', 64);
            pipe = new PipePublisher(name);
        }
        internal void EndTest() { OnDestroy(); }
        internal bool ActiveForTest => ReferenceEquals(active, this);
        internal string BattleId => battle;
        internal JObject Frame => currentFrame;
        internal JObject Receipt => lastAction;
        internal bool AwaitingItem => ItemResultPending;
        internal JObject Dispatch { set { DispatchSubmission = value; } }
        internal long MissingItem => LostItemTurn;
        internal BattleTurnOrder SelectedOrder => selectionOrder;
        internal void ObserveTest(BattleStateMachine source) => Observe(source, source.State);
        internal void TickTest() { UnityEngine.Time.realtimeSinceStartup += 0.5f; LateUpdate(); }
        internal void Target(BattleStateMachine source, uint target, bool user = true) =>
            BeforeTarget(source, new EventSelectActor { m_ActorGuid = target, m_IsUserInput = user });
        internal void Result(uint actor, string skill, params uint[] targets) =>
            AfterSkillResult(new SkillCalculation.SkillResult
                { m_PerformerActorGuid = actor, m_SkillId = skill, m_TargetActorGuids = targets });
        internal void Transition(BattleStateMachine source, BattleState next)
        {
            BeforeState(source, next, out var ticket);
            source.State = next;
            AfterState(source, next, ticket);
        }
    }
}
internal static class CaptureTests
{
    private sealed class World : IDisposable
    {
        internal readonly Probe Probe = new Probe();
        internal readonly BattleStateMachine Machine = new BattleStateMachine { State = BattleState.IN_TURN_SELECT };
        internal readonly ActorInstance Player = new ActorInstance { ActorGuid = 11, ActorDataId = "hero", Stress = 4 };
        internal readonly ActorInstance Other = new ActorInstance
            { ActorGuid = 12, ActorDataId = "other", CanHaveDeathsDoor = false, Rank = 1 };
        internal readonly ActorInstance Enemy = new ActorInstance
            { ActorGuid = 22, ActorDataId = "enemy", TeamIndex = 1, HpRaw = 16.5f, DisplayedHp = 47,
                Tags = new[] { "cultist", "ranged" } };
        internal readonly StackItem Item = new StackItem { Qty = 2, Definition = new ItemDefinition
            { m_id = "free_item", m_actorDataSkillId = "item_skill" } };

        internal World(bool approved = true, bool phases = false)
        {
            UnityEngine.Application.isFocused = true;
            UnityEngine.Time.timeScale = 1;
            GameModeMgr.IsLoadingGameMode = false;
            GameModeMgr.CurrentMode = GameModeType.COMBAT;
            ScreenStackBhv.Instance = new ScreenStackBhv();
            SingletonMonoBehaviour<MapMgrBhv>.Instance = new MapMgrBhv { m_map = new object() };
            Singleton<GameTypeMgr>.Instance = new GameTypeMgr
            {
                CombatScenarioData = new CombatScenarioData
                {
                    m_IsExpeditionBoss = true, m_NodeSubType = "fixture_altar", CurrentBattleConfigurationIndex = 1,
                    BattleConfigurations = new[] { Skill("wave_1"),
                        Skill("wave_2") },
                    AdditionalBattleConfiguration = Skill("reinforce")
                }
            };
            var definitions = new Library<string, ActorDataSkill>();
            foreach (var skill in new[] { Skill("pass_stress", true, true), Skill("strike"), Skill("item_skill") })
                definitions.Entries.Add(skill.m_Id, skill);
            SingletonMonoBehaviour<Library<string, ActorDataSkill>>.Instance = definitions;
            Player.Inventory.Items.Add(Item);
            Player.Controller.Skills.AddRange(new[] {
                Entry("pass_stress", false, 11), Entry("strike", true, 22), Entry("item_skill", false, 11, 12)
            });
            Machine.m_BattleTurnOrder.Current = Player;
            Machine.m_BattleTurnOrder.m_TurnOrder.Add(new BattleTurnOrderElement { m_ActorGuid = 11 });
            Machine.m_BattleTeams.Teams = new[] {
                new Team { Actors = new[] { Player, Other } }, new Team { m_TeamIndex = 1, Actors = new[] { Enemy } }
            };
            if (phases)
            {
                Enemy.ActorDataId = "boss_demo_first";
                Enemy.DeathActorDataId = "boss_demo_second";
            }
            Probe.BeginTest(@"\\.\pipe\dd2-probe-fake-" + Guid.NewGuid().ToString("N"));
            if (!approved) Probe.RejectCompatibility();
            Probe.ObserveTest(Machine);
        }

        internal void Choose(string skill, uint target)
        {
            Player.Skill = skill;
            Probe.Target(Machine, target);
        }
        public void Dispose() { Probe.EndTest(); }
    }

    private static ActorDataSkill Skill(string id, bool pass = false, bool auto = false) =>
        new ActorDataSkill { m_Id = id, IsPassSkill = pass, m_IsAutoSelectSelfTarget = auto };
    private static SkillTargetEntry Entry(string skill, bool forced, params uint[] targets) =>
        new SkillTargetEntry { m_SkillId = skill, m_IsForcedSkill = forced, m_ValidTargetActorGuids = targets };

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
    }
    private static void Compare(JToken expected, JToken actual, string path, ref int count)
    {
        if (expected is JObject o && actual is JObject other)
        {
            Check(o.Properties().Select(x => x.Name).OrderBy(x => x)
                .SequenceEqual(other.Properties().Select(x => x.Name).OrderBy(x => x)), path + " keys");
            foreach (var field in o)
                Compare(field.Value, other[field.Key], path + "." + field.Key, ref count);
        }
        else if (expected is JArray a && actual is JArray b)
        {
            Check(a.Count == b.Count, path + " length");
            for (var i = 0; i < a.Count; i++) Compare(a[i], b[i], path + "[" + i + "]", ref count);
        }
        else
        {
            Check(JToken.DeepEquals(expected, actual), path + " value");
            count++;
        }
    }

    private static void PhaseCapture()
    {
        var end = new ResourceActor { DataClassId = "boss_demo_end" };
        UnityEngine.Resources.Loaded = new[] {
            new ResourceActor { DataClassId = "boss_demo_first", m_DeathClassResource = end },
            new ResourceActor { DataClassId = "boss_demo_second", m_DeathClassResource = end },
            new ResourceActor { DataClassId = "boss_other_one", m_DeathClassResource = end }
        };
        try
        {
            using (var w = new World(phases: true))
            {
                string battle = (string)w.Probe.Frame["battle"];
                var generation = (long)w.Probe.Frame["action_generation"];
                Check(((JObject)w.Probe.Frame["death_phases"]).Count == 1, "direct observation first");
                for (int i = 0; i < 5; i++) w.Probe.TickTest();
                var edges = (JObject)w.Probe.Frame["death_phases"];
                Check((string)w.Probe.Frame["battle"] == battle && (long)w.Probe.Frame["action_generation"] == generation &&
                      (long)w.Probe.Frame["seq"] == 2, "refresh changed the action");
                Check(edges.Count == 2 && (string)edges["boss_demo_first"] == "boss_demo_second" &&
                      (string)edges["boss_demo_second"] == "boss_demo_end", "phase links");
            }
            using (var w = new World()) Check(w.Probe.Frame["death_phases"] == null, "stale phases");
        }
        finally { UnityEngine.Resources.Loaded = Array.Empty<ResourceActor>(); }
    }

    private static void SlowPhaseCapture()
    {
        var next = new ResourceActor { DataClassId = "boss_demo_end" };
        var first = new ResourceActor { DataClassId = "boss_demo_second", m_DeathClassResource = next };
        var phases = new PhaseCatalogue();
        string log;
        UnityEngine.Resources.Loaded = Enumerable.Repeat(first, 256).ToArray();
        try
        {
            Check(!phases.Tick(0, false, out log) && log == null, "menu discovery");
            Check(!phases.Tick(1, false, out log) && phases.Links.Count == 0 && log == null, "partial scan escaped");
            for (int i = 0; i < 10 && log == null; i++) phases.Tick(i + 2, false, out log);
            Check(log != null && log.Contains("转相自检") && log.Contains("幻影") && log.Contains("否认") &&
                  phases.Links.Count == 1, "main menu self-check");
            phases.Reset();
            Check(phases.Links.Count == 0, "cross-battle phase leak");
            using (var w = new World(phases: true))
            {
                w.Probe.TickTest();
                w.Probe.TickTest();
                Check((long)w.Probe.Frame["seq"] == 1, "published an incomplete scan");
                for (int i = 0; i < 15; i++) w.Probe.TickTest();
                Check((long)w.Probe.Frame["seq"] == 2, "slow scan failed or generated duplicates");
                UnityEngine.Resources.Loaded = Array.Empty<ResourceActor>();
                w.Enemy.DeathActorDataId = null;
                for (int i = 0; i < 15; i++) w.Probe.TickTest();
                Check(w.Probe.Frame["death_phases"] == null, "unloaded links persisted");
                w.Enemy.DeathActorDataId = "boss_demo_second";
                for (int i = 0; i < 15; i++) w.Probe.TickTest();
                Check(w.Probe.Frame["death_phases"] != null, "fresh actor observation ignored");
            }
        }
        finally { UnityEngine.Resources.Loaded = Array.Empty<ResourceActor>(); }
    }

    private static void RawFields()
    {
        using (var w = new World())
        {
            var data = (JObject)w.Probe.Frame.DeepClone();
            var type = typeof(Probe);
            const System.Reflection.BindingFlags local = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var size = type.GetMethod("CheckSize", local);
            var marker = type.GetField("oversizedFrame", local);
            Check(size != null && marker != null, "size feedback available");
            foreach (int extra in new[] { 0, 1, 0 })
            {
                var bytes = new byte[512 * 1024 + extra];
                Check(ReferenceEquals(size.Invoke(w.Probe, new object[] { data, bytes }), bytes), "same wire bytes");
                Check(ReferenceEquals(marker.GetValue(w.Probe), extra == 0 ? null : data), "oversize and recovery");
            }
            var expected = JObject.Parse(File.ReadAllText(fixture));
            var payload = JObject.Parse(data.ToString(Formatting.None));
            foreach (string key in new[] { "version", "plugin_version", "game_version", "assembly_sha256",
                "stream", "battle", "kind", "seq", "captured_at_ms", "selected_skill", "last_action" })
                payload.Remove(key);
            int count = 0;
            Compare(expected, payload, "capture", ref count);
            Console.WriteLine("CAPTURE_SCALARS=" + count);
            Check(Guid.TryParseExact((string)data["battle"], "N", out _) &&
                (long)data["captured_at_ms"] > 0 && (int)data["version"] == 1 && (long)data["seq"] == 1 &&
                (string)data["kind"] == "state", "frame header");
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fake-frame.json"),
                data.ToString(Formatting.None));
            Check((int)data["round"] == 2 && (int)data["turn"] == 0 && (uint)data["actor"] == 11, "selection position");
            Check((int)data["combat"]["turn_order"]["m_TotalTurns"] == 7, "total turns");
        }
    }
    private static void GenerationAndModal()
    {
        using (var w = new World())
        {
            long Seq() => (long)w.Probe.Frame["seq"];
            long Generation() => (long?)w.Probe.Frame["action_generation"] ?? -1;
            long Step() => (long?)w.Probe.Frame["action_step"] ?? -1;
            var start = Seq();
            w.Probe.ObserveTest(w.Machine);
            Check(Seq() == start, "repeated SELECT changed seq");
            Check(Generation() == 1 && Step() == 0, "first action");
            foreach (var layer in new[] { ScreenStackBhv.Layer.Modal, ScreenStackBhv.Layer.PauseModal,
                ScreenStackBhv.Layer.Loading, ScreenStackBhv.Layer.Pause })
            {
                ScreenStackBhv.Instance.CoveredLayer = layer;
                w.Probe.TickTest();
                Check((string)w.Probe.Frame["kind"] == "inactive" && w.Probe.SelectedOrder == null, "covered " + layer);
                ScreenStackBhv.Instance.CoveredLayer = null;
                w.Probe.TickTest();
                Check(Generation() == 1 && Step() == 0 && ReferenceEquals(w.Probe.SelectedOrder, w.Machine.m_BattleTurnOrder),
                    "modal created an action or failed to restore order identity");
            }
            UnityEngine.Application.isFocused = false;
            w.Probe.TickTest();
            Check((string)w.Probe.Frame["kind"] == "inactive", "unfocused state");
            UnityEngine.Application.isFocused = true;
            UnityEngine.Time.timeScale = 0;
            w.Probe.TickTest();
            Check((string)w.Probe.Frame["kind"] == "inactive", "paused state");
            UnityEngine.Time.timeScale = 1;
            GameModeMgr.IsLoadingGameMode = true;
            w.Probe.TickTest();
            Check((string)w.Probe.Frame["kind"] == "inactive", "loading state");
            GameModeMgr.IsLoadingGameMode = false;
            w.Probe.TickTest();
            w.Player.Skill = "strike";
            w.Probe.TickTest();
            Check(Generation() == 1 && Step() == 0, "manual skill changed action");
            w.Machine.m_BattleTurnOrder.m_TotalTurns++;
            w.Probe.TickTest();
            Check(Generation() == 2 && Step() == 0, "same actor extra action");
            w.Item.Qty--;
            w.Probe.TickTest();
            Check(Generation() == 2 && Step() == 1 && w.Probe.MissingItem > 0, "unattributed inventory step");
            start = Seq();
            w.Probe.ObserveTest(w.Machine);
            Check(Seq() == start && Step() == 1, "inventory step published twice");
            var battle = (string)w.Probe.Frame["battle"];
            w.Probe.Transition(w.Machine, BattleState.LOAD);
            w.Probe.Transition(w.Machine, BattleState.IN_TURN_SELECT);
            Check(Generation() == 1 && Step() == 0 && (string)w.Probe.Frame["battle"] != battle, "load reset");
        }
    }

    private static void ItemOrdering(bool inventoryFirst)
    {
        using (var w = new World())
        {
            var original = (long)w.Probe.Frame["seq"];
            w.Choose("item_skill", 12);
            if (!inventoryFirst)
            {
                w.Probe.Result(11, "item_skill", 11, 12);
                Check(w.Probe.Receipt == null, "result before consumption executed early");
            }
            w.Item.Qty--;
            w.Probe.TickTest();
            Check((long?)w.Probe.Frame["action_step"] == 1, "item did not refresh capture");
            if (inventoryFirst)
            {
                Check(w.Probe.Receipt == null, "consumption without result executed early");
                w.Probe.Result(11, "item_skill", 11);
                Check(w.Probe.Receipt == null, "wrong target matched");
                w.Probe.Result(11, "item_skill", 11, 12);
            }
            var receipt = w.Probe.Receipt;
            Check(receipt != null && (long)receipt["turn_seq"] == original && (uint)receipt["target"] == 12
                && (long)receipt["action_generation"] == 1 && (long)receipt["action_step"] == 0,
                "item receipt did not bind original turn and requested target");
            Check(JToken.DeepEquals(receipt, w.Probe.Frame["last_action"]), "late receipt absent from frame");
            w.Probe.Result(11, "item_skill", 11, 12);
            Check(ReferenceEquals(w.Probe.Receipt, receipt), "duplicate item receipt");
            w.Choose("strike", 22);
            w.Player.Target = 22;
            w.Probe.Transition(w.Machine, BattleState.IN_TURN_CALCULATE);
            Check((string)w.Probe.Receipt["skill"] == "strike", "item consumed next normal action");
        }
    }
    private static void ItemThenSkillBeforeResult()
    {
        using (var w = new World())
        {
            long first = (long)w.Probe.Frame["seq"];
            w.Choose("item_skill", 12);
            w.Item.Qty--;
            w.Probe.TickTest();
            long second = (long)w.Probe.Frame["seq"];
            w.Choose("strike", 22);
            w.Player.Target = 22;
            w.Player.Complete = true;
            w.Probe.TickTest();
            Check((string)w.Probe.Frame["kind"] == "inactive", "completed selection stayed active");
            w.Probe.Transition(w.Machine, BattleState.IN_TURN_CALCULATE);
            Check((long?)w.Probe.Receipt?["turn_seq"] == second, "normal receipt lost after input closed");
            w.Probe.Result(11, "item_skill", 11, 12);
            Check((long?)w.Probe.Receipt?["turn_seq"] == first &&
                (long?)w.Probe.Frame["last_action"]["turn_seq"] == first, "late item receipt lost after normal skill");
        }
    }

    private static void RepeatedInitialization()
    {
        foreach (var first in new[] { BattleState.START, BattleState.LOAD })
        foreach (var second in new[] { BattleState.START, BattleState.LOAD })
        using (var w = new World())
        {
            var old = w.Probe.BattleId;
            w.Probe.Transition(w.Machine, first);
            var next = w.Probe.BattleId;
            Check(next != old, "new battle did not reset");
            for (int i = 0; i < 30; ++i) w.Probe.TickTest();
            w.Probe.Transition(w.Machine, second);
            Check(w.Probe.BattleId == next, "initialization minted another identity " + first + "/" + second);
            w.Probe.Transition(w.Machine, BattleState.IN_TURN_SELECT);
            Check((string)w.Probe.Frame["battle"] == next, "first selection changed identity");
        }
    }

    private static void ItemControl(string mode)
    {
        foreach (bool auto in new[] { true, false })
        using (var w = new World())
        {
            var start = w.Probe.Frame;
            var ticket = !auto ? null : JObject.FromObject(new { battle = (string)start["battle"],
                turn_seq = (long)start["seq"], action_generation = 1, action_step = 0, actor = 11,
                skill = "item_skill", action = "item:free_item", target = 12 });
            w.Probe.Dispatch = ticket;
            w.Choose("item_skill", 12);
            w.Probe.Dispatch = null;
            bool focus = mode.StartsWith("focus");
            bool charged = mode == "after" || mode == "focus";
            if (charged) { w.Item.Qty--; w.Probe.TickTest(); }
            if (focus) UnityEngine.Application.isFocused = false;
            else if (mode != "replacement") w.Player.Controller.m_ActorControllerType = ActorControllerType.AI;
            w.Probe.TickTest();
            if (mode == "before" || mode == "replacement") w.Probe.Target(w.Machine, 12, false);
            if (!charged) { w.Item.Qty--; w.Probe.TickTest(); }
            Check(w.Probe.AwaitingItem, "lost pending charge");
            UnityEngine.Application.isFocused = true;
            if (mode != "still_ai") w.Player.Controller.m_ActorControllerType = ActorControllerType.INPUT;
            w.Probe.TickTest();
            w.Probe.Result(11, "item_skill", 12);
            Check(!w.Probe.AwaitingItem && w.Probe.Receipt != null, "missing settlement");
            var selection = new NativeObservedSelection(start) { Submission = ticket };
            Check(selection.Observe(w.Probe.Receipt, out var receipt) != null, "missing execution");
            Check(focus ? (auto ? receipt == ticket : selection.Manual) :
                receipt == null && !selection.Manual, "incorrect ownership across " + mode);
        }
    }

    private static void Ownership(string mode)
    {
        using (var w = new World())
        {
            var start = w.Probe.Frame;
            var submission = JObject.FromObject(new { battle = (string)start["battle"], turn_seq = (long)start["seq"],
                action_generation = 1, action_step = 0, actor = 11, skill = "strike", action = "strike", target = 22 });
            bool automatic = mode == "recapture" || mode == "reselect" || mode == "changed" || mode == "auto";
            bool item = mode == "late_item";
            if (mode == "normal")
            {
                w.Player.Controller.Skills[1].m_IsForcedSkill = false;
                w.Machine.m_BattleTurnOrder.m_TotalTurns++;
                w.Probe.TickTest();
                start = w.Probe.Frame;
            }
            if (automatic)
            {
                if (mode == "changed") submission["target"] = 33;
                w.Probe.Dispatch = submission;
                w.Choose("strike", 22);
                w.Probe.Dispatch = null;
            }
            if (mode == "control")
            {
                w.Player.Controller.m_ActorControllerType = ActorControllerType.AI;
                w.Probe.TickTest();
            }
            if (mode == "reselect" || mode == "changed")
            {
                w.Player.Skill = null;
                w.Probe.TickTest();
                w.Choose("strike", 22);
            }
            if (mode == "selected") w.Choose("strike", 22);
            if (item)
            {
                w.Choose("item_skill", 12);
                w.Item.Qty--;
                w.Probe.TickTest();
            }
            for (int i = 0; i < (item ? 20 : mode == "recapture" ? 1 : 0); ++i)
            {
                UnityEngine.Application.isFocused = false;
                w.Probe.TickTest();
                UnityEngine.Application.isFocused = true;
                w.Probe.TickTest();
            }
            if (item) w.Probe.Result(11, "item_skill", 12);
            else
            {
                w.Player.Skill = "strike";
                w.Player.Target = 22;
                w.Player.Complete = true;
                w.Probe.Transition(w.Machine, BattleState.IN_TURN_CALCULATE);
            }
            var receipt = w.Probe.Receipt;
            Check(receipt != null, "missing execution");
            Check(JObject.Parse(receipt.ToString()).Annotation<Tuple<JObject, JObject>>() == null &&
                receipt["submission"] == null && receipt["legal"] == null, "input proof escaped onto the wire");
            var proof = receipt.Annotation<Tuple<JObject, JObject>>();
            if (item) Check(proof != null && (long)proof.Item1["seq"] == (long)start["seq"],
                "lost original frame after 20 recaptures");
            var selection = item ? NativeObservedSelection.Restore(receipt, null) :
                new NativeObservedSelection(start) { Submission = automatic ? submission : null };
            var match = selection.Observe(receipt, out var ticket);
            string source = match == null ? "missing" : ticket != null ? "auto" :
                selection.Manual ? "manual" : "unknown";
            var expected = mode == "auto" || mode == "recapture" ? "auto" :
                mode == "control" || mode == "normal" || mode == "forced" ? "unknown" : "manual";
            Check(source == expected, "expected " + expected + " observed " + source);
        }
    }

    private static void JournalReceipt()
    {
        using (var w = new World())
        {
            UnityEngine.Application.isFocused = false;
            w.Probe.TickTest();
            UnityEngine.Application.isFocused = true;
            w.Probe.TickTest();
            Check(w.Probe.Receipt == null, "refocus created a player action");
            var selection = new NativeObservedSelection(w.Probe.Frame);
            w.Choose("strike", 22);
            w.Player.Target = 22;
            w.Player.Complete = true;
            w.Probe.Transition(w.Machine, BattleState.IN_TURN_CALCULATE);
            Check(selection.Observe(w.Probe.Receipt, out var proof) != null && proof == null,
                "completed skill on refocus was not attributed to the player");
        }
        using (var w = new World())
        {
            var capture = w.Probe.Frame;
            w.Choose("item_skill", 12);
            w.Item.Qty--;
            w.Probe.TickTest();
            Check(w.Probe.AwaitingItem, "recaptured step must wait for item result");
            w.Probe.Result(11, "item_skill", 11, 12);
            Check(!w.Probe.AwaitingItem, "completed item still blocks selection");
            var receipt = w.Probe.Receipt;
            Check(NativeObservedSelection.Match(capture, receipt, null) != null, "original frame not matched");
            Check(NativeObservedSelection.Match(w.Probe.Frame, receipt, null) == null, "new frame matched old action");
            var submitted = (JObject)receipt.DeepClone();
            submitted["action"] = "item:free_item";
            var manual = new NativeObservedSelection(capture);
            Check(manual.Observe(receipt, out var proof) != null && proof == null, "manual item");
            Check(manual.Observe(receipt, out proof) == null, "manual item counted twice");
            receipt.RemoveAnnotations<Tuple<JObject, JObject>>();
            receipt.AddAnnotation(Tuple.Create(capture, submitted));
            var automatic = new NativeObservedSelection(capture) { Submission = submitted };
            Check(automatic.Observe(receipt, out proof) != null && proof == submitted, "automatic item");
            Check(automatic.Observe(receipt, out proof) == null, "automatic item became manual on repeat");
            foreach (var key in new[] { "battle", "action_generation", "action_step", "turn_seq", "actor", "target", "skill" })
            {
                var wrong = (JObject)submitted.DeepClone();
                wrong[key] = wrong[key].Type == JTokenType.Integer ? new JValue((long)wrong[key] + 1) : new JValue("other");
                receipt.RemoveAnnotations<Tuple<JObject, JObject>>();
                receipt.AddAnnotation(Tuple.Create(capture, wrong));
                var mismatch = new NativeObservedSelection(capture) { Submission = wrong };
                Check(mismatch.Observe(receipt, out proof) != null && proof == null, "journal accepted wrong " + key);
            }
        }
    }

    private static void MissingItemResult()
    {
        using (var w = new World())
        {
            long turn = (long)w.Probe.Frame["seq"];
            w.Choose("item_skill", 12);
            w.Item.Qty--;
            for (int i = 0; i < 250; i++) w.Probe.TickTest();
            Check(w.Probe.AwaitingItem && w.Probe.Receipt == null, "missing result was accepted");
            w.Machine.m_BattleTurnOrder.m_TotalTurns++;
            w.Probe.TickTest();
            Check(!w.Probe.AwaitingItem && w.Probe.MissingItem == turn, "lost item marker did not survive next action");
        }
    }

    private static void CancelAndChangeTurn()
    {
        using (var w = new World())
        {
            w.Choose("item_skill", 12);
            w.Player.Skill = null;
            w.Probe.TickTest();
            w.Probe.Result(11, "item_skill", 11, 12);
            Check(w.Probe.Receipt == null, "cancelled item became a receipt");
            w.Choose("item_skill", 11);
            w.Machine.m_BattleTurnOrder.m_TotalTurns++;
            w.Item.Qty--;
            w.Probe.Result(11, "item_skill", 11, 12);
            Check(w.Probe.Receipt == null, "result crossed action generation");
        }
    }
    private static void CancelAndReselect()
    {
        using (var w = new World())
        {
            long turn = (long)w.Probe.Frame["seq"];
            w.Choose("item_skill", 12);
            w.Player.Skill = null;
            w.Probe.TickTest();
            w.Choose("item_skill", 11);
            w.Probe.Result(11, "item_skill", 12);
            w.Item.Qty--;
            w.Probe.TickTest();
            Check(w.Probe.Receipt == null, "cancelled target matched new consumption");
            w.Probe.Result(11, "item_skill", 11, 12);
            Check((long?)w.Probe.Receipt?["turn_seq"] == turn && (uint?)w.Probe.Receipt?["target"] == 11,
                "reselected item did not preserve its target");
        }
    }

    private static void ScenarioVariants()
    {
        foreach (var scenario in new[] { "fixture_road", "fixture_normal", "fixture_mountain", "fixture_special" })
            using (var w = new World())
            {
                var info = Singleton<GameTypeMgr>.Instance.CombatScenarioData;
                info.m_IsExpeditionBoss = scenario == "fixture_mountain";
                info.m_NodeSubType = scenario == "fixture_special" ? "fixture_altar" : null;
                info.AdditionalBattleConfiguration = null;
                info.BattleConfigurations = new[] { Skill(scenario) };
                info.CurrentBattleConfigurationIndex = 0;
                SingletonMonoBehaviour<MapMgrBhv>.Instance.m_map = null;
                w.Machine.m_BattleTurnOrder.m_TotalTurns++;
                w.Probe.TickTest();
                var frame = w.Probe.Frame;
                Check((string)frame["scenario"]["m_BattleConfigurations"][0] == scenario &&
                    (bool)frame["scenario"]["m_IsExpeditionBoss"] == info.m_IsExpeditionBoss &&
                    (string)frame["scenario"]["m_NodeSubType"] == info.m_NodeSubType &&
                    (int)frame["context"]["ctx"]["typical"] == 0, "scenario " + scenario);
            }
    }

    private static void HookFailure()
    {
        using (var w = new World())
        {
            w.Machine.ThrowOnState = true;
            w.Probe.Logger.ThrowOnWarning = true;
            w.Probe.Target(w.Machine, 11);
            Check(!w.Probe.ActiveForTest && w.Probe.Frame == null, "hook failure did not disable");
        }
    }

    private static void DisposeDeadline()
    {
        string suffix = "dd2-probe-slow-" + Guid.NewGuid().ToString("N");
        var pipe = new PipePublisher(@"\\.\pipe\" + suffix);
        using (var client = new System.IO.Pipes.NamedPipeClientStream(".", suffix, System.IO.Pipes.PipeDirection.In))
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var finished = new ManualResetEventSlim())
        {
            client.Connect(3000);
            pipe.Schedule(() => { entered.Set(); release.Wait(); return new byte[0]; }, false);
            try
            {
                Check(entered.Wait(3000), "publisher never entered blocking encoder");
                new Thread(() => { pipe.Dispose(); finished.Set(); }) { IsBackground = true }.Start();
                Check(finished.Wait(400), "Dispose waited for a blocked background encoder");
                Check((long)pipe.ReadStats()["shutdown_timeouts"] == 1, "missed timeout counter");
            }
            finally { release.Set(); finished.Wait(3000); pipe.Dispose(); }
        }
    }

    private static void PipeSecurity()
    {
        string suffix = "dd2-probe-private-" + Guid.NewGuid().ToString("N");
        using (var pipe = new PipePublisher(@"\\.\pipe\" + suffix))
        using (var client = new System.IO.Pipes.NamedPipeClientStream(".", suffix, System.IO.Pipes.PipeDirection.In))
        using (var identity = WindowsIdentity.GetCurrent())
        {
            client.Connect(3000);
            var acl = client.GetAccessControl();
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
            Check(acl.AreAccessRulesProtected && rules.Count == 1 &&
                ((AccessRule)rules[0]).AccessControlType == AccessControlType.Allow &&
                rules[0].IdentityReference.Equals(identity.User), "expected a private process-user DACL");
            using (var duplicate = new PipePublisher(@"\\.\pipe\" + suffix))
            {
                Check(SpinWait.SpinUntil(() => duplicate.Failure != null, 3000), "duplicate pipe accepted");
                Check(duplicate.Failure.Contains("CreateNamedPipe Win32Exception") &&
                    !duplicate.Failure.Contains(suffix), "pipe diagnostic did not isolate step and type");
            }
        }
    }

    private static void Diagnostics()
    {
        string suffix = "dd2-probe-measure-" + Guid.NewGuid().ToString("N");
        using (var pipe = new PipePublisher(@"\\.\pipe\" + suffix))
        {
            pipe.Schedule(() => new byte[1], false);
            pipe.Schedule(() => new byte[512 * 1024 + 1], false);
            Check((long)pipe.ReadStats()["overwritten"] == 1, "single slot overwrite was not counted");
            using (var client = new System.IO.Pipes.NamedPipeClientStream(".", suffix, System.IO.Pipes.PipeDirection.In))
            {
                client.Connect(3000);
                Check(SpinWait.SpinUntil(() => (long)pipe.ReadStats()["oversized"] == 1, 3000), "oversized frame");
                // The reader deliberately never drains the kernel buffer.
                for (int n = 0; n < 5; n++)
                {
                    pipe.Schedule(() => new byte[512 * 1024], false);
                    Thread.Sleep(35);
                }
                var watch = Stopwatch.StartNew();
                pipe.Dispose();
                Check(watch.ElapsedMilliseconds < 400, "full buffer blocked shutdown");
            }
        }
    }

    private static void CompatibilityBeforeCapture()
    {
        using (var w = new World(approved: false))
            Check(w.Probe.Frame == null, "unapproved first state was published");
    }

    private static string fixture;
    private static int Main(string[] args)
    {
        fixture = args[0];
        var cases = new Dictionary<string, Action> {
            ["slow_phase_capture"] = SlowPhaseCapture, ["phase_capture"] = PhaseCapture, ["compatibility_before_capture"] = CompatibilityBeforeCapture, ["raw_fields"] = RawFields, ["action_generation_and_modal"] = GenerationAndModal,
            ["item_result_first"] = () => ItemOrdering(false), ["item_inventory_first"] = () => ItemOrdering(true),
            ["missing_item_result"] = MissingItemResult, ["repeated_initialization"] = RepeatedInitialization,
            ["item_cancel_and_turn_change"] = CancelAndChangeTurn, ["hook_exception"] = HookFailure,
            ["item_then_skill_before_result"] = ItemThenSkillBeforeResult, ["journal_receipt"] = JournalReceipt,
            ["bounded_dispose"] = DisposeDeadline, ["pipe_counters"] = Diagnostics, ["pipe_security"] = PipeSecurity,
            ["item_cancel_and_reselect"] = CancelAndReselect, ["scenario_variants"] = ScenarioVariants
        };
        foreach (var mode in new[] { "control", "normal", "forced", "selected", "recapture",
            "reselect", "changed", "auto", "late_item" })
            cases.Add("ownership_" + mode, () => Ownership(mode));
        foreach (var mode in new[] { "before", "before_ai", "after", "still_ai", "replacement", "focus", "focus_before" })
            cases.Add("item_control_" + mode, () => ItemControl(mode));
        int failures = 0;
        foreach (var test in cases.Where(pair => args.Length == 1 || pair.Key == args[1]))
        {
            try { test.Value(); Console.WriteLine("PASS " + test.Key); }
            catch (Exception e) { failures++; Console.WriteLine("FAIL " + test.Key + ": " + e.Message); }
        }
        return failures == 0 ? 0 : 1;
    }
}
