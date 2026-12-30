using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Code.Actor;
using Assets.Code.Actor.Events;
using Assets.Code.Combat;
using Assets.Code.Combat.Events;
using Assets.Code.Game;
using Assets.Code.Skill;
using Assets.Code.Skill.Events;
using Assets.Code.Stress.Events;
using Assets.Code.Token;
using Assets.Code.Token.Events;
using HarmonyLib;
using Newtonsoft.Json.Linq;

public sealed partial class NativeCombatAction
{
    private const string JournalHooks = "local.dd2.nativecombat.journal";
    private const int JournalLimit = 4096;
    private static NativeCombatAction journalOwner;
    private Harmony journalHarmony;
    private PropertyInfo probeItemPending, probeDispatch, probeLostItem;
    private FieldInfo probeBattle, probeLastAction, probeSelectionTurn;
    private MethodInfo probeObserve, probeActorSnapshot;
    private static readonly FieldInfo BattleTeamsField = typeof(BattleStateMachine).GetField("m_BattleTeams", InstanceField);
    private static readonly FieldInfo BattleOrderField = typeof(BattleStateMachine).GetField("m_BattleTurnOrder", InstanceField);
    private static readonly FieldInfo CurrentTurnField = typeof(BattleTurnOrder).GetField("m_CurrentTurn", InstanceField);
    private static readonly FieldInfo CurrentRoundField = typeof(BattleTurnOrder).GetField("m_Round", InstanceField);
    private static readonly FieldInfo TurnOrderField = typeof(BattleTurnOrder).GetField("m_TurnOrder", InstanceField);
    private sealed class BattleJournal
    {
        internal readonly Queue<JObject> Events = new Queue<JObject>();
        internal readonly Dictionary<uint, ActorInstance> Actors = new Dictionary<uint, ActorInstance>();
        internal readonly HashSet<uint> Dead = new HashSet<uint>();
        internal readonly HashSet<uint> Heroes = new HashSet<uint>();
        internal long Sequence, ManualExecution, UnknownExecution;
        internal JObject LastRead;
        internal JObject Terminal;
        internal JObject Opening;
        internal JArray LastOrder;
        internal long OrderSequence;
        internal JObject LastAction;
        internal readonly Queue<long> PlayerTurns = new Queue<long>();
        internal readonly Dictionary<long, NativeObservedSelection> PlayerFrames =
            new Dictionary<long, NativeObservedSelection>();
    }
    private readonly Dictionary<string, BattleJournal> journals = new Dictionary<string, BattleJournal>();
    private readonly Queue<string> journalOrder = new Queue<string>();
    private string activeBattleId;
    private JObject pendingCombatAction;
    private ActorInstance itemUser;
    private int itemCountBefore;
    private string itemId;
    private string itemBattleId;
    private long itemTurnSequence;

    private void StartJournal(Type probeType)
    {
        probeBattle = probeType.GetField("battle", InstanceField);
        probeItemPending = probeType.GetProperty("ItemResultPending", InstanceField);
        probeDispatch = probeType.GetProperty("DispatchSubmission", InstanceField);
        probeLostItem = probeType.GetProperty("LostItemTurn", InstanceField);
        probeLastAction = probeType.GetField("lastAction", InstanceField);
        probeSelectionTurn = probeType.GetField("selectionTurn", InstanceField);
        probeObserve = probeType.GetMethod("Observe", InstanceField);
        var publishSelection = probeType.GetMethod("PublishSelection", InstanceField);
        var publishAction = probeType.GetMethod("PublishAction", InstanceField);
        var snapshot = probeType.Assembly.GetType("DD2CombatProbe.Snapshot");
        probeActorSnapshot = snapshot == null ? null : snapshot.GetMethod("Actor", BindingFlags.Static | BindingFlags.NonPublic);
        if (probeBattle == null || probeItemPending == null || probeDispatch == null || probeLostItem == null ||
            probeLastAction == null || probeObserve == null || probeActorSnapshot == null
            || publishSelection == null || publishAction == null || BattleTeamsField == null || BattleOrderField == null)
            throw new MissingMemberException("Unsupported battle probe layout");
        journalHarmony = new Harmony(JournalHooks);
        journalHarmony.Patch(publishSelection,
            postfix: new HarmonyMethod(typeof(NativeCombatAction), "ObserveProbeSelection"));
        journalHarmony.Patch(publishAction,
            postfix: new HarmonyMethod(typeof(NativeCombatAction), "ObserveProbeAction"));
        PatchJournal(typeof(BattleStateMachine), "SetState", "ObserveBattleState", false);
        // Keep the last observation until we have an authoritative result.
        PatchJournal(typeof(Battle), "Destroy", "FinishBattle", true);
        PatchJournal(typeof(EventBattleExit), "Trigger", "ExitBattle", true);
        AttachAdditionalObservers();
        PatchJournal(typeof(EventActorHealthDamage), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventActorHealthHeal), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventActorDeath), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventSkillFinalizeResults), "Trigger", "ObserveSkillResult", true);
        PatchJournal(typeof(EventStressHeal), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventStressTriggerApplied), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventTokenAdded), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventTokenRemoved), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventTokenConsumed), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventTokenNegated), "Trigger", "ObserveBattleEvent", true);
        PatchJournal(typeof(EventTokenReplaced), "Trigger", "ObserveBattleEvent", true);
        journalHarmony.Patch(AccessTools.DeclaredMethod(typeof(ActorInstance), "ApplyStressDamage"),
            prefix: new HarmonyMethod(typeof(NativeCombatAction), "CaptureStress"),
            postfix: new HarmonyMethod(typeof(NativeCombatAction), "ObserveStressDamage"));
        journalOwner = this;
    }

    partial void AttachAdditionalObservers();

    private void PatchJournal(Type type, string method, string hook, bool prefix)
    {
        var original = AccessTools.DeclaredMethod(type, method);
        if (original == null) throw new MissingMethodException(type.FullName, method);
        var patch = new HarmonyMethod(typeof(NativeCombatAction), hook);
        patch.priority = Priority.Last;
        journalHarmony.Patch(original, prefix: prefix ? patch : null, postfix: prefix ? null : patch);
    }

    private void OnDestroy()
    {
        if (journalOwner == this) journalOwner = null;
        if (journalHarmony != null) journalHarmony.UnpatchSelf();
    }

    private BattleJournal CurrentJournal()
    {
        string id = probeBattle == null ? null : probeBattle.GetValue(probe) as string;
        if (string.IsNullOrEmpty(id)) return null;
        BattleJournal journal;
        if (!journals.TryGetValue(id, out journal))
        {
            if (journalOrder.Count == 8) journals.Remove(journalOrder.Dequeue());
            journal = new BattleJournal();
            journals.Add(id, journal);
            journalOrder.Enqueue(id);
        }
        activeBattleId = id;
        return journal;
    }

    private static void SafelyObserve(Action<NativeCombatAction, BattleJournal> observe)
    {
        var owner = journalOwner;
        if (ReferenceEquals(owner, null)) return;
        NativeObservation.Guard(() => {
            var journal = owner.CurrentJournal();
            if (journal != null && journal.Terminal == null) observe(owner, journal);
        }, null, error => owner.Logger.LogWarning("Battle journal: " + error.Message));
    }

    private void Append(BattleJournal journal, JObject entry)
    {
        entry["battle"] = activeBattleId;
        entry["event_sequence"] = ++journal.Sequence;
        journal.Events.Enqueue(entry);
        if (journal.Events.Count > JournalLimit) journal.Events.Dequeue();
    }

    private static void ObserveBattleEvent(MethodBase __originalMethod, object[] __args)
    {
        SafelyObserve((owner, journal) => {
            var entry = new JObject { { "type", __originalMethod.DeclaringType.Name } };
            var parameters = __originalMethod.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                object value = __args[i];
                var actor = value as ActorInstance;
                var token = value as TokenDefinition;
                var strings = value as IReadOnlyList<string>;
                var actors = value as IReadOnlyList<uint>;
                if (actor != null) entry[parameters[i].Name] = actor.ActorGuid;
                else if (token != null) entry[parameters[i].Name] = token.Id;
                else if (strings != null) entry[parameters[i].Name] = new JArray(strings);
                else if (actors != null) entry[parameters[i].Name] = new JArray(actors);
                else if (value is string || value is uint || value is int || value is float || value is bool)
                    entry[parameters[i].Name] = JToken.FromObject(value);
                else if (value != null && (parameters[i].Name.EndsWith("Type", StringComparison.Ordinal)
                    || parameters[i].Name == "source"))
                    entry[parameters[i].Name] = value.ToString();
            }
            if (__originalMethod.DeclaringType == typeof(EventActorDeath))
            {
                journal.Dead.Add((uint)__args[1]);
                owner.TrackActors(journal, owner.machine.GetValue(owner.probe) as BattleStateMachine);
            }
            owner.ObserveAdvisorOutcome(journal, entry);
            owner.Append(journal, entry);
        });
    }

    private void ObserveAdvisorOutcome(BattleJournal journal, JObject entry)
    {
        if (advisorLease == Guid.Empty || activeBattleId != advisorBattle || journal.Terminal != null ||
            (string)entry["sourceType"] != "skill" || probeSelectionTurn == null) return;
        var action = pendingCombatAction ?? journal.LastAction;
        if (action == null || (string)action["battle"] != advisorBattle ||
            (uint?)entry["actorGuid"] != (uint?)action["target"] ||
            (long?)action["turn_seq"] != (long)probeSelectionTurn.GetValue(probe)) return;
        var order = advisorMachine == null ? null : BattleOrderField.GetValue(advisorMachine) as BattleTurnOrder;
        var current = order == null ? null : order.GetCurrentActor();
        if (current == null || current.ActorGuid != (uint?)action["actor"]) return;

        string key;
        float? amount;
        switch ((string)entry["type"])
        {
            case "EventActorHealthDamage":
                var sources = entry["sourceIds"] as JArray;
                if ((bool?)entry["isRiposte"] == true || sources == null ||
                    !sources.Any(source => (string)source == (string)action["skill"])) return;
                key = "observed_damage";
                amount = (float?)entry["healthDamage"];
                break;
            case "EventActorHealthHeal":
                key = "observed_healing";
                amount = (float?)entry["healthChange"];
                break;
            default:
                return;
        }
        if (amount.HasValue && amount.Value > 0 && !float.IsInfinity(amount.Value))
            action[key] = ((float?)action[key] ?? 0) + amount.Value;
    }

    private static void CaptureStress(ActorInstance __instance, out float __state)
    {
        var owner = journalOwner;
        __state = ReferenceEquals(owner, null) ? float.NaN : NativeObservation.Stress(
            () => __instance.GetStress(), error => owner.Logger.LogWarning("Stress read: " + error.Message));
    }

    private static void ObserveStressDamage(ActorInstance __instance, float __state, object[] __args)
    {
        if (float.IsNaN(__state)) return;
        SafelyObserve((owner, journal) => {
            owner.Append(journal, new JObject {
                { "type", "stress_damage" }, { "actor", __instance.ActorGuid },
                { "requested", (float)__args[0] }, { "delta", __instance.GetStress() - __state },
                { "source_type", __args[2].ToString() }, { "source_id", (string)__args[3] },
                { "source_actor", (uint)__args[4] }
            });
        });
    }

    private void TrackActors(BattleJournal journal, BattleStateMachine battle)
    {
        var teams = battle == null ? null : BattleTeamsField.GetValue(battle) as BattleTeams;
        if (teams == null) return;
        for (int side = 0; side < teams.GetNumberOfTeams(); side++)
        {
            var team = teams.GetTeam(side);
            if (team == null) continue;
            foreach (var member in team.Actors)
                if (member != null)
                {
                    journal.Actors[member.ActorGuid] = member;
                    if (side == 0 && member.IsLiving) journal.Heroes.Add(member.ActorGuid);
                }
        }
    }

    private static void ObserveBattleState(BattleStateMachine __instance, BattleState __0)
    {
        SafelyObserve((owner, journal) => {
            owner.TrackActors(journal, __instance);
            if (journal.Opening == null && journal.Heroes.Count > 0)
                owner.CaptureOpening(journal, __0);
            owner.ReadExecution(journal);
        });
    }

    private void CaptureOpening(BattleJournal journal, BattleState observedState)
    {
        var game = GameTypeMgr.Instance;
        var coachSlots = new JObject();
        var coach = game == null || game.StageCoach == null ? null : ReadCoachItems(game, coachSlots);
        journal.Opening = new JObject {
            { "observed_state", observedState.ToString() },
            { "heroes", new JArray(journal.Heroes.OrderBy(id => id).Select(id => {
                var actor = journal.Actors[id];
                return new JObject { { "actor", id }, { "class_id", actor.ActorDataId },
                    { "trinkets", Totals(actor.GetTrinketInventory()) },
                    { "combat_items", Totals(actor.GetCombatSkillInventory()) } };
            })) },
            { "stagecoach_items", coach }, { "stagecoach_slots", coach == null ? null : coachSlots },
            { "inventory", game == null || game.PlayerInventory == null ? null : Totals(game.PlayerInventory) }
        };
    }

    private static void ObserveSkillResult(SkillCalculation.SkillResult __0, int __1, BattleTurnType __2)
    {
        if (__0 == null) return;
        SafelyObserve((owner, journal) => {
            var machine = owner.machine.GetValue(owner.probe) as BattleStateMachine;
            var order = machine == null ? null : BattleOrderField.GetValue(machine) as BattleTurnOrder;
            var slots = order == null || TurnOrderField == null ? null :
                TurnOrderField.GetValue(order) as IEnumerable<BattleTurnOrderElement>;
            if (slots != null)
            {
                var orderRows = new JArray(slots.Select(slot => new JArray(slot.m_ActorGuid, slot.m_TurnType.ToString())));
                if (!JToken.DeepEquals(journal.LastOrder, orderRows))
                {
                    journal.LastOrder = orderRows;
                    journal.OrderSequence = journal.Sequence + 1;
                    owner.Append(journal, new JObject { { "type", "turn_order" }, { "slots", orderRows } });
                }
            }
            owner.Append(journal, new JObject {
                { "type", "skill_result" }, { "actor", __0.m_PerformerActorGuid }, { "team", __1 },
                { "skill", __0.m_SkillId }, { "turn_type", __2 == null ? null : __2.ToString() },
                { "turn_index", order != null && CurrentTurnField != null
                    ? (int?)CurrentTurnField.GetValue(order) : null },
                { "round", order != null && CurrentRoundField != null
                    ? (int?)CurrentRoundField.GetValue(order) : null },
                { "order_sequence", journal.OrderSequence == 0 ? (long?)null : journal.OrderSequence },
                { "targets", new JArray(__0.m_TargetActorGuids) },
                { "results", new JArray(__0.ActorResults.Select(result => new JObject {
                    { "actor", result.m_PerformerActorGuid }, { "target", result.m_TargetActorGuid },
                    { "guard", result.m_GuardingActorGuid }, { "skill", result.m_SkillId },
                    { "hit", result.IsHit }, { "miss", result.IsMiss }, { "dodge", result.IsDodge },
                    { "crit", result.IsCrit }, { "riposte", result.IsRiposte }, { "kill", result.IsKill },
                    { "damage", result.HealthDamage }, { "heal", result.HealthHeal },
                    { "stress_damage", result.StressDamage }, { "stress_heal", result.StressHeal }
                })) }
            });
        });
    }

    private static void ObserveProbeSelection()
    {
        SafelyObserve((owner, journal) => {
            var current = owner.frame.GetValue(owner.probe) as JObject;
            if (current == null || (string)current["kind"] != "state" ||
                (string)current["battle"] != owner.activeBattleId) return;
            var turn = (long)current["seq"];
            if (journal.PlayerFrames.ContainsKey(turn)) return;
            if (journal.PlayerTurns.Count == 16)
                journal.PlayerFrames.Remove(journal.PlayerTurns.Dequeue());
            journal.PlayerTurns.Enqueue(turn);
            journal.PlayerFrames.Add(turn, new NativeObservedSelection(current));
        });
    }

    private static void ObserveProbeAction()
    {
        SafelyObserve((owner, journal) => owner.ReadExecution(journal));
    }

    private void TrackJournalSubmission(JObject submission)
    {
        pendingCombatAction = submission;
        var journal = CurrentJournal();
        var turn = (long)submission["turn_seq"];
        if (journal == null || (string)submission["battle"] != activeBattleId) return;
        if (!journal.PlayerFrames.ContainsKey(turn)) ObserveProbeSelection();
        NativeObservedSelection selection;
        if (journal.PlayerFrames.TryGetValue(turn, out selection)) selection.Submission = submission;
    }

    private void ReadExecution(BattleJournal journal)
    {
        var applied = probeLastAction.GetValue(probe) as JObject;
        if (applied == null || ReferenceEquals(applied, journal.LastRead) ||
            (string)applied["battle"] != activeBattleId) return;
        journal.LastRead = applied;
        var turn = (long)applied["turn_seq"];
        NativeObservedSelection selection;
        if (!journal.PlayerFrames.TryGetValue(turn, out selection))
        {
            // An unresolved item may outlive the rolling frame history.
            selection = NativeObservedSelection.Restore(applied, pendingCombatAction);
        }
        if (selection.Observed) return;
        JObject submitted;
        var observed = selection.Observe(applied, out submitted);
        if (observed != null) Append(journal, observed);
        if (submitted == null)
        {
            // A state transition alone is not evidence that a player chose the action.
            if (selection.Manual) journal.ManualExecution++;
            else journal.UnknownExecution++;
            if (pendingCombatAction != null && (string)pendingCombatAction["battle"] == activeBattleId &&
                (long)pendingCombatAction["action_generation"] == (long)applied["action_generation"] &&
                (long)pendingCombatAction["action_step"] == (long)applied["action_step"])
                pendingCombatAction = null;
            return;
        }
        var receipt = (JObject)submitted.DeepClone();
        receipt["status"] = "executed";
        receipt["probe_receipt"] = applied.DeepClone();
        if ((string)applied["skill"] == "pass" && (string)submitted["action"] == "pass")
            receipt["probe_receipt"]["skill"] = submitted["skill"].DeepClone();
        if (applied["item_count_after"] != null)
            receipt["item_count_after"] = applied["item_count_after"].DeepClone();
        if (journal.LastAction == null || (long)journal.LastAction["turn_seq"] < turn)
            journal.LastAction = receipt;
        Append(journal, (JObject)receipt.DeepClone());
        if (ReferenceEquals(pendingCombatAction, submitted)) pendingCombatAction = null;
    }

    private static void FinishBattle(BattleResult __0)
    {
        if (__0 != null) SafelyObserve((owner, journal) => owner.CaptureTerminal(journal, __0, "result"));
    }

    private static void ExitBattle()
    {
        SafelyObserve((owner, journal) => owner.CaptureTerminal(journal, null, "exit"));
    }

    private void CaptureTerminal(BattleJournal journal, BattleResult result, string reason)
    {
        if (result == null && journal.Terminal != null) return;
        TrackActors(journal, machine.GetValue(probe) as BattleStateMachine);
        ReadExecution(journal);
        var actors = new JArray();
        foreach (var member in journal.Actors.Values.OrderBy(value => value.ActorGuid))
        {
            JObject snapshot;
            try { snapshot = (JObject)probeActorSnapshot.Invoke(null, new object[] { member }); }
            catch (TargetInvocationException) { snapshot = new JObject { { "snapshot_unavailable", true } }; }
            snapshot["actor"] = member.ActorGuid;
            snapshot["class_id"] = member.ActorDataId;
            snapshot["team"] = member.TeamIndex;
            snapshot["hp"] = member.DisplayedHp;
            snapshot["max_hp"] = member.DisplayedHpMax;
            snapshot["stress"] = member.GetStress();
            snapshot["dead"] = !member.IsLiving || journal.Dead.Contains(member.ActorGuid);
            actors.Add(snapshot);
        }
        journal.Terminal = new JObject {
            { "reason", reason }, { "actors", actors }, { "hero_ids", new JArray(journal.Heroes.OrderBy(id => id)) },
            { "last_action", journal.LastAction == null ? null : journal.LastAction.DeepClone() }
        };
        if (result != null)
        {
            journal.Terminal["fight_complete"] = result.IsFightComplete;
            journal.Terminal["sequence_complete"] = result.IsBattleSequenceComplete;
            journal.Terminal["configuration_index"] = result.m_CurrentBattleConfigurationIndex;
            journal.Terminal["next_configuration_index"] = result.m_NextBattleConfigurationIndex;
            journal.Terminal["configuration"] = result.CurrentBattleConfiguration == null
                ? null : result.CurrentBattleConfiguration.m_Id;
            journal.Terminal["configurations"] = new JArray(result.m_BattleConfigurations.Select(config => config.m_Id));
            journal.Terminal["retreated"] = result.m_IsRetreat;
            journal.Terminal["expedition_boss"] = result.m_IsExpeditionBossBattle;
        }
        journal.Terminal["outcome"] = (bool?)journal.Terminal["retreated"] == true ? "retreated" :
            journal.Heroes.Count > 0 && journal.Heroes.All(id => journal.Dead.Contains(id) ||
                (journal.Actors.ContainsKey(id) && !journal.Actors[id].IsLiving)) ? "lost" :
            (bool?)journal.Terminal["fight_complete"] == true ? "won" : "unconfirmed";
    }

    private JObject ReadBattleJournal(JObject request)
    {
        string battle = (string)request["battle"] ?? activeBattleId;
        long after = (long?)request["after"] ?? 0;
        if (after < 0) return ReadStatus("invalid_cursor");
        BattleJournal journal;
        if (battle == null || !journals.TryGetValue(battle, out journal)) return ReadStatus("battle_unavailable");
        var events = journal.Events.Where(entry => (long)entry["event_sequence"] > after).Take(100).ToArray();
        long first = journal.Events.Count == 0 ? 1 : (long)journal.Events.Peek()["event_sequence"];
        return new JObject {
            { "status", "ok" }, { "battle", battle }, { "first_event", first },
            { "versions", new JObject {
                { "native_action", Info.Metadata.Version.ToString() },
                { "probe", probe.Info.Metadata.Version.ToString() }
            } },
            { "last_event", journal.Sequence }, { "gap", after < first - 1 },
            { "next_cursor", events.Length == 0 ? after : (long)events.Last()["event_sequence"] },
            { "events", new JArray(events) }, { "last_action", journal.LastAction },
            { "opening", after == 0 || (bool?)request["include_opening"] == true ? journal.Opening : null },
            { "terminal", journal.Terminal }
        };
    }

    private void RefreshAfterItem()
    {
        if (itemUser == null) return;
        var battle = machine.GetValue(probe) as BattleStateMachine;
        if (battle == null || (string)probeBattle.GetValue(probe) != itemBattleId)
        {
            itemUser = null;
            return;
        }
        if (itemUser.GetItemCountFromSkillId(itemId) >= itemCountBefore) return;
        var order = BattleOrderField.GetValue(battle) as BattleTurnOrder;
        if (battle.GetState() != BattleState.IN_TURN_SELECT || order == null) return;
        var user = itemUser;
        itemUser = null;
        if (order.GetCurrentActor() != user || user.GetIsSelectionComplete() || !user.Controller.GetIsInputValid()) return;
        var live = frame.GetValue(probe) as JObject;
        if (live != null && (string)live["battle"] == itemBattleId && (string)live["kind"] == "state"
            && (long)live["seq"] > itemTurnSequence) return;
        probeObserve.Invoke(probe, new object[] { battle, BattleState.IN_TURN_SELECT });
    }
}
