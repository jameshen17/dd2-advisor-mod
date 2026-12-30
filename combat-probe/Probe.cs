using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Code.Actor;
using Assets.Code.Actor.ActorController;
using Assets.Code.Actor.Events;
using Assets.Code.Combat;
using Assets.Code.Combat.Events;
using Assets.Code.Game;
using Assets.Code.Item;
using Assets.Code.Library;
using Assets.Code.Map;
using Assets.Code.Run;
using Assets.Code.Skill;
using Assets.Code.Skill.Events;
using Assets.Code.Source;
using Assets.Code.UI.Screens;
using UnityEngine;
using Assets.Code.Utils;
using Assets.Code.Utils.Serialization;
using BepInEx;
using DD2ProbeContract;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace DD2CombatProbe
{
    [BepInPlugin(PluginId, "DD2 Combat Probe", PluginVersion)]
    public sealed partial class Probe : BaseUnityPlugin
    {
        private const string PluginId = "dd2trainer.combatprobe";
        private const string PluginVersion = ProbeVersion.Value;
        private static Probe active;
        private Harmony harmony;
        private PipePublisher pipe;
        private string fingerprint;
        private string stream;
        private string battle;
        private BattleStateMachine machine;
        private bool selecting;
        private long sequence;
        private long selectionTurn;
        private ActorInstance selectionActor;
        private BattleTurnOrder selectionOrder;
        private string selectedSkill;
        private JObject currentFrame;
        private volatile JObject oversizedFrame;

        private byte[] CheckSize(JObject frame, byte[] bytes)
        {
            // Only the identical snapshot can block its own recommendation.
            oversizedFrame = bytes.Length > PipePublisher.MaxLine ? frame : null;
            return bytes;
        }
        private JObject lastAction, lastSelectableFrame;
        private JObject pendingPass, pendingTarget;
        // Set only during the synchronous native target/pass call. A later player
        // selection, even of the same skill and target, gets a fresh input record.
        private JObject DispatchSubmission { get; set; }
        private long LostItemTurn { get; set; }
        private ItemSelection pendingItem;
        // Do not let the advisor act on a recaptured step before the item result arrives.
        private bool ItemResultPending => pendingItem?.Consumed == true;
        private BattleTurnOrder actionOrder;
        private ActorInstance actionActor;
        private int actionRound, actionIndex, actionTotal;
        private long actionGeneration, actionStep, wireSequence, pipeDisconnects;
        private bool actionEnded;
        private JObject actionInventory;
        private const float HeartbeatInterval = 0.4f;

        private sealed class ItemSelection
        {
            internal JObject Receipt;
            internal int CountBefore, CountAfter;
            internal bool Consumed, Result;
        }
        private float nextHeartbeat;
        private readonly PhaseCatalogue phases = new PhaseCatalogue();
        private bool refreshPhases;

        private void ActivateProbe()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return;
            try
            {
                fingerprint = DD2ProbeContract.Reviewed.GameHash;

                var transition = AccessTools.DeclaredMethod(typeof(BattleStateMachine), "SetState", new[] { typeof(BattleState) });
                var pass = AccessTools.DeclaredMethod(typeof(BattleStateMachine), "HandleEventBattlePass",
                    new[] { typeof(EventBattlePass) });
                var select = AccessTools.DeclaredMethod(typeof(BattleStateMachine), "HandleEventSelectActor",
                    new[] { typeof(EventSelectActor) });
                var finalize = AccessTools.DeclaredMethod(typeof(EventSkillFinalizeResults), "Trigger",
                    new[] { typeof(SkillCalculation.SkillResult), typeof(int), typeof(BattleTurnType) });
                var result = AccessTools.DeclaredMethod(typeof(EventBattleResult), "Trigger", new[] { typeof(BattleResult) });
                var exit = AccessTools.DeclaredMethod(typeof(EventBattleExit), "Trigger", Type.EmptyTypes);
                if (new[] { transition, pass, select, finalize, result, exit }.Any(method => method == null || method.ReturnType != typeof(void))
                    || transition.IsStatic || pass.IsStatic || select.IsStatic ||
                    !finalize.IsStatic || !result.IsStatic || !exit.IsStatic)
                    throw new MissingMethodException("Combat transition/result/exit signature");
                Snapshot.CheckFields();

                stream = Guid.NewGuid().ToString("N");
                pipe = new PipePublisher();
                harmony = new Harmony(PluginId);
                harmony.Patch(pass, prefix: new HarmonyMethod(typeof(Probe), nameof(BeforePass)),
                    postfix: new HarmonyMethod(typeof(Probe), nameof(AfterPass)));
                harmony.Patch(transition, prefix: new HarmonyMethod(typeof(Probe), nameof(BeforeState)), postfix: new HarmonyMethod(typeof(Probe), nameof(AfterState)));
                harmony.Patch(select, prefix: new HarmonyMethod(typeof(Probe), nameof(BeforeTarget)));
                harmony.Patch(finalize, postfix: new HarmonyMethod(typeof(Probe), nameof(AfterSkillResult)));
                harmony.Patch(result, postfix: new HarmonyMethod(typeof(Probe), nameof(AfterBattle)));
                harmony.Patch(exit, postfix: new HarmonyMethod(typeof(Probe), nameof(AfterBattle)));
                active = this;
                Logger.LogInfo($"Combat probe active, IronCrown SHA-256 {fingerprint}");
            }
            catch (Exception error)
            {
                Disable(error);
            }
        }

        private void OnDestroy()
        {
            StopCompatibility();
            if (ReferenceEquals(active, this))
                active = null;
            ClearSelection();
            currentFrame = null;
            lastSelectableFrame = null;
            pendingItem = null;
            pendingPass = null;
            var publisher = pipe;
            pipe = null;
            if (publisher != null)
            {
                publisher.Dispose();
                Warn("Combat probe pipe counters: " + publisher.ReadStats().ToString(Newtonsoft.Json.Formatting.None));
            }
            try
            {
                harmony?.UnpatchSelf();
            }
            catch (Exception error) { Warn("Could not remove inactive probe hooks: " + error.GetType().Name); }
        }

        private void Warn(string message)
        {
            try { Logger.LogWarning(message); }
            catch (Exception) { }
        }

        private void Disable(Exception error, [CallerMemberName] string step = null)
        {
            var diagnostic = pipe?.Failure ?? (step + " " + error.GetType().Name);
            if (ReferenceEquals(active, this))
                active = null;
            try { OnDestroy(); }
            catch (Exception teardown) { Warn("Combat probe teardown failed: " + teardown.GetType().Name); }
            Warn("Combat probe disabled: " + diagnostic);
        }

        private static void BeforePass(BattleStateMachine __instance, EventBattlePass __0)
        {
            var probe = active;
            if (probe == null) return;
            try
            {
                if (__0 != null && probe.CanRecordTarget(__instance) && probe.selectionActor.ActorGuid == __0.m_ActorGuid)
                    probe.pendingPass = probe.InputAction("pass", 0);
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private static void AfterPass(BattleStateMachine __instance)
        {
            var probe = active;
            if (probe == null) return;
            try
            {
                if (probe.pendingPass != null && ReferenceEquals(probe.machine, __instance) &&
                    (probe.selectionActor == null ||
                    (!probe.selectionActor.GetIsSelectionComplete() && !PassTransition(__instance.GetNextState()))))
                    probe.pendingPass = null;
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private static bool Executing(BattleState state) =>
            state == BattleState.IN_TURN_CALCULATE || state == BattleState.IN_TURN_PERFORM;

        private static bool PassTransition(BattleState state) =>
            Executing(state) || state == BattleState.IN_TURN_APPLY || state == BattleState.IN_TURN_AFTER_APPLY ||
            state == BattleState.END_TURN || state == BattleState.SKIP_TURN;

        private bool CanRecordTarget(BattleStateMachine source)
        {
            if (!ReferenceEquals(machine, source) || source.GetState() != BattleState.IN_TURN_SELECT ||
                !BattleWindowOpen() || !compatibility.Poll())
                return false;
            var order = Snapshot.Get<BattleTurnOrder>(source, "m_BattleTurnOrder");
            var actor = order.GetCurrentActor();
            if (!selecting || !SameAction(order, actor) || Snapshot.CombatInventoryChanged(actor, actionInventory))
                Observe(source, BattleState.IN_TURN_SELECT);
            return selecting && ReferenceEquals(order, selectionOrder) && SameAction(order, actor) && CanSelect(actor);
        }

        private static void BeforeTarget(BattleStateMachine __instance, EventSelectActor __0)
        {
            var probe = active;
            if (probe == null) return;
            try
            {
                if (__0 == null || !ReferenceEquals(probe.machine, __instance)) return;
                if (!__0.m_IsUserInput)
                {
                    probe.RevokeInput();
                    return;
                }
                probe.pendingTarget = null;
                if (!probe.CanRecordTarget(__instance)) return;
                var skill = probe.selectionActor.GetSelectedSkillId();
                var row = probe.LegalTarget(skill, __0.m_ActorGuid);
                if (row == null) return;
                probe.pendingPass = null;
                var pending = probe.pendingItem;
                if (pending != null)
                {
                    probe.SampleItem(false);
                    pending = probe.pendingItem;
                    if (pending != null && !pending.Consumed)
                        probe.pendingItem = null;
                }
                if (!((string)row["action"]).StartsWith("item:", StringComparison.Ordinal))
                {
                    probe.pendingTarget = probe.InputAction(skill, __0.m_ActorGuid);
                    return;
                }
                // Two unresolved uses of the same item cannot be identified from a skill-result event.
                if (pending != null && pending.Consumed && (string)pending.Receipt["skill"] == skill)
                {
                    probe.DropItem();
                    return;
                }
                if (probe.pendingItem == null)
                    probe.pendingItem = new ItemSelection
                    {
                        Receipt = probe.InputAction(skill, __0.m_ActorGuid),
                        CountBefore = probe.selectionActor.GetItemCountFromSkillId(skill)
                    };
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private static void AfterSkillResult(SkillCalculation.SkillResult __0)
        {
            var probe = active;
            if (probe == null) return;
            try
            {
                if (__0 == null || probe.pendingItem == null || !probe.compatibility.Poll()) return;
                probe.SampleItem(false, checkSkill: false);
                var candidate = probe.pendingItem;
                if (candidate == null || !probe.compatibility.Poll()) return;
                var action = candidate.Receipt;
                if ((uint)action["actor"] != __0.m_PerformerActorGuid || (string)action["skill"] != __0.m_SkillId ||
                    __0.m_TargetActorGuids == null || !__0.m_TargetActorGuids.Contains((uint)action["target"]))
                    return;
                candidate.Result = true;
                probe.SettleItem(candidate);
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private JObject LegalTarget(string skill, uint target)
        {
            if (string.IsNullOrEmpty(skill) || !(lastSelectableFrame?["legal"] is JArray legal)) return null;
            return legal.OfType<JObject>().FirstOrDefault(row => (string)row["skill"] == skill &&
                ((JArray)row["targets"]).Any(id => (uint)id == target));
        }

        private JObject Action(string skill, uint target) =>
            ProbeFrame.Action((long)lastSelectableFrame["seq"], actionActor.ActorGuid, skill, target, battle,
                (long)lastSelectableFrame["action_generation"], (long)lastSelectableFrame["action_step"],
                actionRound, actionIndex);

        private JObject InputAction(string skill, uint target)
        {
            var action = Action(skill, target);
            // Serializer annotations stay in process. Keep only the matching fields,
            // not a chain of prior frames. The original survives any number of recaptures.
            var capture = new JObject();
            foreach (var key in new[] { "kind", "battle", "seq", "actor", "round", "action_generation", "action_step", "legal" })
                capture[key] = lastSelectableFrame[key];
            action.AddAnnotation(Tuple.Create(capture, DispatchSubmission));
            return action;
        }

        // A control handoff breaks attribution even when input returns before the
        // result. Keep the item itself until charge and result have been reconciled.
        private void RevokeInput()
        {
            pendingTarget = pendingPass = null;
            pendingItem?.Receipt.RemoveAnnotations<Tuple<JObject, JObject>>();
        }

        private void DropItem()
        {
            if (ItemResultPending) LostItemTurn = (long)pendingItem.Receipt["turn_seq"];
            pendingItem = null;
        }

        private void SampleItem(bool cancelUnconsumed, bool checkSkill = true)
        {
            var candidate = pendingItem;
            if (candidate == null) return;
            if (actionActor?.Controller?.m_ActorControllerType != ActorControllerType.INPUT) RevokeInput();
            var action = candidate.Receipt;
            var order = Snapshot.Get<BattleTurnOrder>(machine, "m_BattleTurnOrder");
            if (!SamePosition(order, order.GetCurrentActor()) || (string)action["battle"] != battle ||
                (long)action["action_generation"] != actionGeneration)
            {
                DropItem();
                return;
            }
            var skill = (string)action["skill"];
            var count = actionActor.GetItemCountFromSkillId(skill);
            if (count < candidate.CountBefore)
            {
                candidate.Consumed = true;
                candidate.CountAfter = count;
            }
            else if (!candidate.Consumed && (cancelUnconsumed ||
                (checkSkill && !candidate.Result && !actionActor.GetIsSelectionComplete() &&
                actionActor.Controller?.GetIsInputValid() == true && actionActor.GetSelectedSkillId() != skill)))
            {
                pendingItem = null;
                return;
            }
            SettleItem(candidate);
        }

        private void SettleItem(ItemSelection candidate)
        {
            if (!candidate.Consumed || !candidate.Result) return;
            pendingItem = null;
            candidate.Receipt["item_count_after"] = candidate.CountAfter;
            PublishAction(candidate.Receipt);
        }

        // The journal hooks this method so a late item receipt keeps its original turn even after recapture.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PublishAction(JObject action)
        {
            if (actionActor?.Controller?.m_ActorControllerType != ActorControllerType.INPUT)
                action.RemoveAnnotations<Tuple<JObject, JObject>>();
            lastAction = action;
            if (currentFrame == null) return;
            currentFrame = ProbeFrame.WithAction(currentFrame, action);
            if (selecting && (machine.GetState() != BattleState.IN_TURN_SELECT ||
                !BattleWindowOpen() || !CanSelect(selectionActor)))
                InvalidateSelection();
            else
                SendHeartbeat(null);
        }

        private static void BeforeState(BattleStateMachine __instance, BattleState __0, out JObject __state)
        {
            __state = null;
            var probe = active;
            if (probe == null) return;
            try
            {
                if (probe.lastSelectableFrame == null || !ReferenceEquals(probe.machine, __instance) ||
                    !probe.compatibility.Poll() || __instance.GetState() != BattleState.IN_TURN_SELECT ||
                    __0 == BattleState.IN_TURN_SELECT)
                    return;
                var order = Snapshot.Get<BattleTurnOrder>(__instance, "m_BattleTurnOrder");
                var actor = order.GetCurrentActor();
                if (!probe.SameAction(order, actor) || (!probe.selecting && !actor.GetIsSelectionComplete()))
                    return;
                if (probe.pendingPass != null && PassTransition(__0))
                {
                    __state = probe.pendingPass;
                    return;
                }
                var skill = actor.GetSelectedSkillId();
                var target = actor.GetSelectedTargetActorGuid();
                var row = Executing(__0) ? probe.LegalTarget(skill, target) : null;
                if (row != null && !((string)row["action"]).StartsWith("item:", StringComparison.Ordinal))
                {
                    var choice = probe.pendingTarget;
                    __state = choice != null && (string)choice["skill"] == skill && (uint)choice["target"] == target
                        ? choice : probe.Action(skill, target);
                }
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private static void AfterState(BattleStateMachine __instance, BattleState __0, JObject __state)
        {
            var probe = active;
            if (probe == null) return;
            try
            {
                var state = __instance.GetState();
                if (__state != null && state == __0 && probe.lastSelectableFrame != null &&
                    (string)__state["battle"] == probe.battle && (uint)__state["actor"] == probe.actionActor.ActorGuid &&
                    (long)__state["action_generation"] == probe.actionGeneration &&
                    (long)__state["action_step"] == probe.actionStep)
                {
                    probe.SampleItem(true);
                    probe.actionEnded = true;
                    probe.pendingTarget = probe.pendingPass = null;
                    probe.PublishAction(__state);
                }
                probe.Observe(__instance, state);
            }
            catch (Exception error) { probe.Disable(error); }
        }

        private bool SameAction(BattleTurnOrder order, ActorInstance actor) => !actionEnded && SamePosition(order, actor);

        private bool SamePosition(BattleTurnOrder order, ActorInstance actor) =>
            ReferenceEquals(actionOrder, order) && ReferenceEquals(actionActor, actor) &&
                actor != null && actionRound == order.GetRound() && actionIndex == order.GetTurn() &&
                actionTotal == Snapshot.Get<int>(order, "m_TotalTurns");

        private void Observe(BattleStateMachine source, BattleState state)
        {
            if (!ReferenceEquals(active, this)) return;
            try
            {
                if (compatibility.Poll()) ObserveBattle(source, state);
                else InvalidateSelection();
            }
            catch (Exception error) { Disable(error); }
        }

        private void ObserveBattle(BattleStateMachine source, BattleState state)
        {
            // START and LOAD can be repeated before the first choice. There is
            // nothing to reset until this machine has published a live turn.
            bool initializing = state == BattleState.START || state == BattleState.LOAD;
            if (!ReferenceEquals(machine, source) || initializing && (battle == null || actionGeneration > 0))
            {
                if (battle != null) EndBattle();
                phases.Reset();
                var configs = Singleton<GameTypeMgr>.Instance?.CombatScenarioData?.BattleConfigurations;
                phases.BossEncounter = configs != null && configs.Any(c =>
                    c?.m_Id?.StartsWith("mountain_boss_", StringComparison.Ordinal) == true);
                refreshPhases = false;
                machine = source;
                battle = Guid.NewGuid().ToString("N");
                lastAction = pendingTarget = null;
                LostItemTurn = 0;
                lastSelectableFrame = null;
                actionOrder = null;
                actionActor = null;
                actionInventory = null;
                actionGeneration = actionStep = 0;
                actionEnded = false;
            }
            if (battle == null) return;
            if (actionActor?.Controller?.m_ActorControllerType != ActorControllerType.INPUT) RevokeInput();
            if (state != BattleState.IN_TURN_SELECT || source.GetState() != BattleState.IN_TURN_SELECT)
            {
                if (state == BattleState.END_TURN || state == BattleState.SKIP_TURN ||
                    state == BattleState.START_TURN || state == BattleState.BEFORE_TURN)
                {
                    actionEnded = true;
                    lastSelectableFrame = null;
                    if (pendingItem?.Consumed != true) pendingItem = null;
                }
                InvalidateSelection();
                return;
            }
            var order = Snapshot.Get<BattleTurnOrder>(source, "m_BattleTurnOrder");
            var actor = order.GetCurrentActor();
            bool sameAction = SameAction(order, actor);
            if (!sameAction)
            {
                DropItem();
                pendingTarget = pendingPass = null;
                lastSelectableFrame = null;
            }

            if (sameAction && pendingTarget != null && (string)pendingTarget["skill"] != actor.GetSelectedSkillId())
                pendingTarget = null;
            bool windowOpen = BattleWindowOpen();
            // Focus changes hide the selection but do not cancel a pending target.
            if (sameAction) SampleItem(false);
            bool inventoryChanged = sameAction && Snapshot.CombatInventoryChanged(actor, actionInventory);
            if (inventoryChanged)
            {
                // A consumption can outlive a missing/cancelled target callback. Never
                // treat that substep as a fresh chance to automate without a result.
                if (!ItemResultPending && lastSelectableFrame != null &&
                    (lastAction?["item_count_after"] == null || (long?)lastAction["action_generation"] != actionGeneration ||
                        (long?)lastAction["action_step"] != actionStep))
                    LostItemTurn = (long)lastSelectableFrame["seq"];
                actionStep++;
                actionInventory = Snapshot.Inventory(actor.GetCombatSkillInventory());
                pendingTarget = pendingPass = null;
            }
            if (!compatibility.Poll() || !windowOpen || !CanSelect(actor))
            {
                InvalidateSelection();
                return;
            }
            if (selecting && sameAction && !inventoryChanged)
            {
                if (!refreshPhases) return;
                refreshPhases = false;
                if (JToken.DeepEquals(Snapshot.EncounterLinks(source, phases), currentFrame["death_phases"])) return;
            }
            var skills = actor.Controller.GetValidSkillTargetEntries();
            if (skills.Count == 0)
            {
                InvalidateSelection();
                return;
            }

            if (!compatibility.Poll()) return;
            var captured = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var data = Snapshot.Capture(source, order, actor, skills, phases);
            refreshPhases = false;
            if (!sameAction)
            {
                actionGeneration++;
                actionStep = 0;
                actionOrder = order;
                actionActor = actor;
                actionRound = order.GetRound();
                actionIndex = order.GetTurn();
                actionTotal = Snapshot.Get<int>(order, "m_TotalTurns");
                actionEnded = false;
            }

            actionInventory = (JObject)data["actors"][$"ActorGUID{actor.ActorGuid}"]["combat_inventory"];
            data["action_generation"] = actionGeneration;
            data["action_step"] = actionStep;
            data["total_turns"] = actionTotal;
            selectionActor = actor;
            selectionOrder = order;
            selectedSkill = actor.GetSelectedSkillId();
            selectionTurn = sequence + 1;
            selecting = true;
            PublishSelection(data, captured);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PublishSelection(JObject data, long captured)
        {
            // The journal captures a history only when a new state is published.
            Send("state", data, captured);
            lastSelectableFrame = currentFrame;
        }

        private static bool CanSelect(ActorInstance actor) =>
            actor != null && actor.TeamIndex == 0 && actor.IsLiving &&
            actor.Controller?.m_ActorControllerType == ActorControllerType.INPUT &&
            !actor.GetIsSelectionComplete() && actor.Controller.GetIsInputValid();

        internal static bool BattleWindowOpen()
        {
            if (!Application.isFocused || Time.timeScale <= 0f || GameModeMgr.IsLoadingGameMode ||
                GameModeMgr.CurrentMode != GameModeType.COMBAT) return false;
            var stack = ScreenStackBhv.Instance;
            if (stack == null) return false;
            var top = stack.GetTopMostScreenInstance();
            return (top == null || top.m_screenObj == null) &&
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Modal) == 0 &&
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.PauseModal) == 0 &&
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Loading) == 0 &&
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Pause) == 0;
        }

        private void LateUpdate()
        {
            if (!ReferenceEquals(active, this)) return;
            try
            {
                if (!compatibility.Poll()) { InvalidateSelection(); return; }
                if (pipe.Failure != null) throw new InvalidOperationException(pipe.Failure);
                var disconnects = pipe.Disconnects;
                if (disconnects != pipeDisconnects)
                {
                    pipeDisconnects = disconnects;
                    InvalidateSelection();
                    return;
                }
                if (!GameModeMgr.IsLoadingGameMode && (battle == null || phases.BossEncounter))
                {
                    string diagnostic;
                    if (phases.Tick(Time.realtimeSinceStartup, battle != null, out diagnostic) && selecting)
                        refreshPhases = true;
                    if (diagnostic != null) Logger.LogInfo(diagnostic);
                }
                if (battle != null)
                {
                    var state = machine.GetState();
                    // Do not create another battle ID while waiting for the first turn.
                    if (state != BattleState.START && state != BattleState.LOAD)
                        Observe(machine, state);
                }
                if (!ReferenceEquals(active, this) || currentFrame == null) return;
                var skill = selectionActor?.GetSelectedSkillId();
                if (selectedSkill != skill || Time.realtimeSinceStartup >= nextHeartbeat)
                {
                    selectedSkill = skill;
                    var risk = selecting ? Snapshot.CoachRisk(machine) : null;
                    SendHeartbeat(risk);
                }
            }
            catch (Exception error) { Disable(error); }
        }

        private void ClearSelection()
        {
            selecting = false;
            selectionActor = null;
            selectionOrder = null;
            selectionTurn = 0;
            selectedSkill = null;
        }

        private void InvalidateSelection()
        {
            if (!selecting) return;
            if (selectionActor == null || (!selectionActor.GetIsSelectionComplete() &&
                !PassTransition(machine.GetNextState())))
                pendingPass = null;
            ClearSelection();
            Send("inactive");
        }

        private void EndBattle()
        {
            ClearSelection();
            pendingPass = null;
            pendingItem = null;
            Send("battle_end");
            phases.Reset();
            refreshPhases = false;
            battle = null;
        }

        private static void AfterBattle()
        {
            var probe = active;
            if (probe == null) return;
            try { if (probe.battle != null) probe.EndBattle(); }
            catch (Exception error) { probe.Disable(error); }
        }

        private void Send(string kind, JObject data = null, long? captured = null)
        {
            var time = captured ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            currentFrame = ProbeFrame.Stamp(data, kind, Application.version, fingerprint,
                stream, battle, ++sequence, time, selectedSkill, lastAction);
            SendHeartbeat(null);
        }

        private void SendHeartbeat(JObject risk)
        {
            var frame = currentFrame;
            var selected = selectedSkill;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var wire = ++wireSequence;
            bool terminal = (string)frame["kind"] == "battle_end";
            pipe.Schedule(() => CheckSize(frame, PipePublisher.Encode(ProbeFrame.Heartbeat(frame, selected, now, risk, wire))), terminal);
            nextHeartbeat = Time.realtimeSinceStartup + HeartbeatInterval;
        }
    }

    // Unity resource access stays on the main thread, outside the selection hook.
    // Publish only complete scans. A missing link is never inferred from a name.
    internal sealed class PhaseCatalogue
    {
        internal bool BossEncounter;
        internal Dictionary<string, string> Links = new Dictionary<string, string>();
        private ResourceActor[] resources;
        private Dictionary<string, string> pending;
        private readonly HashSet<string> ambiguous = new HashSet<string>();
        private int cursor, failures;
        private float retry, started;
        private string lastLog;

        internal void Reset()
        {
            resources = null;
            pending = null;
            Links.Clear();
            BossEncounter = false;
            retry = 0;
            lastLog = null;
        }

        internal bool Tick(float now, bool combat, out string diagnostic)
        {
            diagnostic = null;
            if (now < retry) return false;
            if (resources == null)
            {
                started = now;
                cursor = failures = 0;
                pending = new Dictionary<string, string>();
                ambiguous.Clear();
                try { resources = Resources.FindObjectsOfTypeAll<ResourceActor>(); }
                catch (Exception) { failures++; }
                if (resources == null) resources = Array.Empty<ResourceActor>();
                return false;
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int count = 0; cursor < resources.Length && count < 64; count++)
            {
                var resource = resources[cursor++];
                try
                {
                    if (resource != null && resource.m_DeathClassResource != null)
                    {
                        string id = resource.DataClassId, next = resource.m_DeathClassResource.DataClassId;
                        if (!String.IsNullOrEmpty(id) && id.StartsWith("boss_", StringComparison.Ordinal) &&
                            !String.IsNullOrEmpty(next) && next != id && !ambiguous.Contains(id))
                        {
                            string previous;
                            if (pending.TryGetValue(id, out previous) && previous != next)
                            {
                                pending.Remove(id);
                                ambiguous.Add(id);
                            }
                            else pending[id] = next;
                        }
                    }
                }
                catch (Exception) { failures++; }
                if (System.Diagnostics.Stopwatch.GetTimestamp() - start >= System.Diagnostics.Stopwatch.Frequency / 1000)
                    break;
            }
            if (cursor < resources.Length) return false;
            resources = null;
            retry = now + (combat ? 3f : 20f);
            Links = pending;
            pending = null;
            // Counts are coverage goals for the reviewed build, not a successor table.
            int Count(string prefix) => Links.Keys.Count(id => id.StartsWith(prefix, StringComparison.Ordinal));
            string summary = "DD2 Advisor 转相自检（已加载资源） 否认 无需，愤恨 " + Count("boss_lungs_") +
                "/2，执迷 " + Count("boss_eyes_stalk_") + "/3，野心 " + Count("boss_arms_phase") +
                "/2，懦弱 形态 " + Count("boss_body_phase") + "/2，天使 " + Count("boss_body_cherub") +
                "/1，幻影 " + Count("boss_body_failure_") + "/11，读取异常 " + failures + "，冲突 " + ambiguous.Count;
            if (summary != lastLog)
            {
                diagnostic = summary + "，耗时 " + (int)((now - started) * 1000) + "ms";
                lastLog = summary;
            }
            return combat;
        }
    }

    internal static class Snapshot
    {
        private static readonly Dictionary<(Type, string), FieldInfo> Fields =
            new Dictionary<(Type, string), FieldInfo>();

        private static FieldInfo Field(Type owner, string name)
        {
            var key = (owner, name);
            if (!Fields.TryGetValue(key, out var field))
            {
                field = AccessTools.Field(owner, name) ?? throw new MissingFieldException(owner.FullName, name);
                Fields.Add(key, field);
            }
            return field;
        }

        internal static T Get<T>(object owner, string field) =>
            (T)Field(owner.GetType(), field).GetValue(owner);

        internal static void CheckFields()
        {
            foreach (var name in new[] { "m_BattleTurnOrder", "m_BattleTeams" })
                Field(typeof(BattleStateMachine), name);
            foreach (var name in new[] { "m_TurnOrder", "m_TotalTurns" })
                Field(typeof(BattleTurnOrder), name);
            Field(typeof(Team), "m_SummonController");
            Field(typeof(MapMgrBhv), "m_map");
        }

        internal static JObject Inventory(ItemInventory inventory) => new JObject
        {
            ["m_items"] = new JArray(inventory.GetValidItems().Select(item => new JObject
            {
                ["def"] = item.GetItemDefinition().m_id,
                ["qty"] = item.GetQty()
            }))
        };

        internal static bool CombatInventoryChanged(ActorInstance actor, JObject previous)
        {
            var rows = previous?["m_items"] as JArray;
            if (rows == null) return true;
            var index = 0;
            foreach (var item in actor.GetCombatSkillInventory().GetValidItems())
            {
                if (index == rows.Count) return true;
                var row = rows[index++];
                if ((string)row["def"] != item.GetItemDefinition().m_id || (int)row["qty"] != item.GetQty())
                    return true;
            }
            return index != rows.Count;
        }

        internal static JObject CoachRisk(BattleStateMachine machine)
        {
            var teams = Get<BattleTeams>(machine, "m_BattleTeams");
            var heroes = new JArray();
            var ids = new JArray();
            var tags = new JArray();
            for (var index = 0; index < teams.GetNumberOfTeams(); index++)
                foreach (var actor in teams.GetTeam(index).Actors)
                {
                    if (actor.TeamIndex == 0)
                        heroes.Add(new JObject
                        {
                            ["actor"] = actor.ActorGuid,
                            ["alive"] = actor.IsLiving,
                            ["hp"] = actor.DisplayedHp,
                            ["max_hp"] = actor.CurrentHpMax,
                            ["stress"] = actor.Stress,
                            ["deaths_door"] = actor.IsLiving && actor.GetCanHaveDeathsDoor() && actor.HpRaw <= 0
                        });
                    else if (actor.IsLiving)
                    {
                        ids.Add(actor.ActorDataId);
                        tags.Add(new JArray(actor.GetActiveTags()));
                    }
                }
            return new JObject { ["heroes"] = heroes, ["enemy_ids"] = ids, ["enemy_tags"] = tags };
        }

        private static JObject Actor(ActorInstance actor)
        {
            var fields = (JObject)JsonSerializationUtils.PerFieldToJson(actor);
            var output = new JObject();
            foreach (var key in new[] { "m_ActorDataIds", "m_CombatSkills",
                "m_SkillCooldowns", "m_SkillUseHistory", "m_SkillReceivedHistory", "m_IsLiving", "m_RoundCount" })
                if (fields.TryGetValue(key, out var value))
                    output[key] = value.DeepClone();
            if (output["m_ActorDataIds"] == null)
                output["m_ActorDataIds"] = new JArray(actor.ActorDataId);
            output["m_Hp"] = actor.HpRaw;
            output["m_Stress"] = actor.Stress;
            output["front_rank"] = actor.GetFrontRank();
            output["size"] = actor.Size;
            output["max_hp"] = actor.CurrentHpMax;
            // DisplayedHp includes later classes for actors with a combined health bar.
            output["current_hp"] = actor.HpRounded;
            output["displayed_hp"] = actor.DisplayedHp;
            output["TokenContainer"] = new JArray(actor.ReadOnlyTokenContainer.GetInstances().Select(x => x.ToJson()));
            output["BuffContainer"] = new JArray(actor.ReadOnlyBuffContainer.GetInstances().Select(x => x.ToJson()));
            output["DotContainer"] = new JArray(actor.ReadOnlyDotContainer.GetInstances().Select(x => x.ToJson()));
            output["QuirkContainer"] = actor.QuirkContainer == null ? new JArray()
                : new JArray(actor.QuirkContainer.GetInstances().Select(x => x.ToJson()));
            output["actor_path"] = actor.ActorDataPath?.Id;
            output["boss_modifier"] = actor.BossModifier?.m_Id;
            if (actor.TeamIndex == 0 && actor.IsLiving)
                output["stagecoach_flame_buffs"] = new JArray(actor.BuffContainer
                    .GetStageCoachBuffs(SourceType.STAGE_COACH_FLAME).Select(buff => buff.m_Id));
            output["combat_inventory"] = Inventory(actor.GetCombatSkillInventory());
            output["trinket_inventory"] = Inventory(actor.GetTrinketInventory());
            return output;
        }

        internal static JObject Capture(BattleStateMachine machine, BattleTurnOrder order, ActorInstance player,
                                        IReadOnlyList<SkillTargetEntry> skills, PhaseCatalogue phases)
        {
            var teams = Get<BattleTeams>(machine, "m_BattleTeams");
            var rows = new JArray();
            var actors = new JObject();
            for (var index = 0; index < teams.GetNumberOfTeams(); index++)
            {
                var team = teams.GetTeam(index);
                var guids = new JArray();
                foreach (var actor in team.Actors)
                {
                    guids.Add(actor.ActorGuid);
                    actors[$"ActorGUID{actor.ActorGuid}"] = Actor(actor);
                }
                rows.Add(new JObject
                {
                    ["m_TeamIndex"] = team.m_TeamIndex,
                    ["actors"] = guids,
                    ["summon_controller"] = JsonSerializationUtils.PerFieldToJson(
                        Get<Assets.Code.Combat.Summon.SummonController>(team, "m_SummonController"))
                });
            }
            var mode = Singleton<GameTypeMgr>.Instance;
            var scenario = mode.CombatScenarioData;
            var run = SingletonMonoBehaviour<RunBhv>.Instance?.RunManager;
            var boss = run?.Boss?.m_Id ?? "brain";
            var turnOrder = new JObject
            {
                ["m_Round"] = order.GetRound(),
                ["m_CurrentTurn"] = order.GetTurn(),
                ["m_TotalTurns"] = Get<int>(order, "m_TotalTurns"),
                ["m_TurnOrder"] = new JArray(Get<List<BattleTurnOrderElement>>(order, "m_TurnOrder")
                    .Select(turn => new JObject
                    {
                        ["m_ActorGuid"] = turn.m_ActorGuid,
                        ["m_TurnType"] = turn.m_TurnType.GetName()
                    }))
            };
            var frame = new JObject
            {
                ["combat_guid"] = mode.CombatManager.CombatGuid.ToString("N"),
                ["round"] = order.GetRound(),
                ["turn"] = order.GetTurn(),
                ["actor"] = player.ActorGuid,
                ["actors"] = actors,
                ["coach_risk"] = CoachRisk(machine),
                ["combat"] = new JObject
                {
                    ["teams"] = new JObject { ["teams"] = rows },
                    ["turn_order"] = turnOrder,
                    ["m_BattleModifier"] = SingletonMonoBehaviour<CombatBhv>.Instance?.CurrentBattleModifier?.m_Id
                },
                ["scenario"] = new JObject
                {
                    ["m_BattleConfigurations"] = new JArray(scenario.BattleConfigurations.Select(x => x.m_Id)),
                    ["m_CurrentBattleConfigurationIndex"] = scenario.CurrentBattleConfigurationIndex,
                    ["m_AdditionalBattleConfiguration"] = scenario.AdditionalBattleConfiguration?.m_Id,
                    ["m_IsExpeditionBoss"] = scenario.m_IsExpeditionBoss,
                    ["m_NodeSubType"] = scenario.m_NodeSubType
                },
                ["context"] = new JObject
                {
                    ["torch"] = mode.RunValues.GetValue(RunValueType.TORCH),
                    ["torch_group"] = boss,
                    ["equipped_stagecoach_items"] = StagecoachSnapshot.EquippedItems(mode.StageCoach),
                    ["items"] = new JArray(mode.PlayerInventory.GetValidItems().Select(
                        item => new JArray(item.GetItemDefinition().m_id, item.GetQty()))),
                    ["ctx"] = new JObject
                    {
                        ["biome"] = GameTypeMgr.ActiveBiome?.GetName() ?? "",
                        ["typical"] = BiomeIndex(),
                        ["boss"] = boss,
                        ["node"] = "Combat",
                        ["doom_reset_count"] = run?.DoomResetCount
                    }
                },
                ["legal"] = Legal(player, skills)
            };
            var links = EncounterLinks(machine, phases);
            if (links != null) frame["death_phases"] = links;
            return frame;
        }

        // Also include loaded successors and summons that are not yet on the board.
        // Keep only this encounter's families, and prefer the current actor's own value.
        internal static JObject EncounterLinks(BattleStateMachine machine, PhaseCatalogue phases)
        {
            var teams = Get<BattleTeams>(machine, "m_BattleTeams");
            var bosses = new List<ActorInstance>();
            for (int i = 0; i < teams.GetNumberOfTeams(); i++)
                foreach (var actor in teams.GetTeam(i).Actors)
                    if (actor.ActorDataId?.StartsWith("boss_", StringComparison.Ordinal) == true)
                        bosses.Add(actor);
            phases.BossEncounter = bosses.Count != 0;
            if (!phases.BossEncounter) return null;
            var links = new JObject();
            var families = bosses.Select(a => a.ActorDataId)
                .Select(id => { int end = id.IndexOf('_', 5); return end < 0 ? id : id.Substring(0, end + 1); })
                .Distinct().ToArray();
            foreach (var edge in phases.Links)
                if (families.Any(f => edge.Key.StartsWith(f, StringComparison.Ordinal))) links[edge.Key] = edge.Value;
            foreach (var actor in bosses)
            {
                try
                {
                    var next = actor.DeathActorDataId;
                    if (!String.IsNullOrEmpty(next) && next != actor.ActorDataId) links[actor.ActorDataId] = next;
                }
                catch (Exception) { links.Remove(actor.ActorDataId); }
            }
            return links.HasValues ? links : null;
        }

        private static int BiomeIndex()
        {
            var map = SingletonMonoBehaviour<MapMgrBhv>.Instance;
            return map != null && Get<object>(map, "m_map") != null ? map.GetCurrentBiomeIndex() : 0;
        }

        private static JArray Legal(ActorInstance player, IReadOnlyList<SkillTargetEntry> skills)
        {
            var definitions = SingletonMonoBehaviour<Library<string, ActorDataSkill>>.Instance;
            var items = player.GetCombatSkillInventory().GetValidItems().Select(x => x.GetItemDefinition()).ToArray();
            return new JArray(skills.Select(skill =>
            {
                var definition = definitions.GetLibraryElement(skill.m_SkillId);
                var item = items.FirstOrDefault(x => x.m_actorDataSkillId == skill.m_SkillId);
                var action = definition?.IsPassSkill == true ? "pass" : skill.m_SkillId;
                if (item != null)
                    action = "item:" + item.m_id;
                return new JObject
                {
                    ["skill"] = skill.m_SkillId,
                    ["action"] = action,
                    ["targets"] = new JArray(skill.m_ValidTargetActorGuids),
                    ["forced"] = skill.m_IsForcedSkill,
                    ["auto_self"] = definition?.m_IsAutoSelectSelfTarget == true
                };
            }));
        }
    }
}
