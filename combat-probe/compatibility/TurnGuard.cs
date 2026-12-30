// Shared by the two consumers. A transport sequence is not an action identity.
namespace DD2ProbeContract
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using Assets.Code.Actor;
    using Assets.Code.Actor.ActorController;
    using Assets.Code.Combat;
    using Assets.Code.Game;
    using Assets.Code.UI.Screens;
    using Newtonsoft.Json.Linq;
    using UnityEngine;

    internal sealed class SubmissionFence
    {
        private long lastSequence, generation, step;
        private string stream, battle;

        internal static bool Fresh(long expires, long now, bool advisor)
        {
            return expires > now && expires <= now + (advisor ? 1000 : 15000);
        }

        internal static bool Conflict(string folder)
        {
            foreach (var file in new[] { "request.json", "processing.json", "drive.json", "drive.processing.json",
                "settlement.json", "settlement.processing.json", "world.json", "world.processing.json" })
                if (File.Exists(Path.Combine(folder, file))) return true;
            return false;
        }

        internal static bool Identity(JObject state, JObject request)
        {
            if (state == null || request == null || (string)state["kind"] != "state" ||
                String.IsNullOrEmpty((string)state["stream"]) || String.IsNullOrEmpty((string)state["battle"]) ||
                !((long?)state["seq"] > 0) || !((long?)state["action_generation"] > 0) ||
                !((long?)state["action_step"] >= 0)) return false;
            foreach (var key in new[] { "stream", "battle", "seq", "actor" })
                if (request[key] == null || !JToken.DeepEquals(state[key], request[key])) return false;
            return true;
        }

        // Main thread only. Never undo a reservation after entering a game setter,
        // even if a synchronous event re-enters, throws, or supplies no receipt.
        internal bool Reserve(JObject state)
        {
            long next = (long)state["seq"], action = (long)state["action_generation"], sub = (long)state["action_step"];
            if (next <= lastSequence || action <= 0 || sub < 0) return false;
            if (stream != null && stream != (string)state["stream"]) return false;
            if (battle == (string)state["battle"] && (action < generation || action == generation && sub <= step)) return false;
            stream = (string)state["stream"];
            battle = (string)state["battle"];
            lastSequence = next;
            generation = action;
            step = sub;
            return true;
        }
    }

    internal sealed class TurnGuard
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly object probe;
        private readonly FieldInfo generation, step, ended;
        private readonly FieldInfo order, total, captured, active, battle, stream, selection;

        internal TurnGuard(object instance)
        {
            probe = instance;
            var type = instance.GetType();
            order = typeof(BattleStateMachine).GetField("m_BattleTurnOrder", Private);
            total = typeof(BattleTurnOrder).GetField("m_TotalTurns", Private);
            captured = type.GetField("selectionOrder", Private);
            active = type.GetField("active", BindingFlags.NonPublic | BindingFlags.Static);
            battle = type.GetField("battle", Private);
            stream = type.GetField("stream", Private);
            selection = type.GetField("selectionTurn", Private);
            generation = type.GetField("actionGeneration", Private);
            step = type.GetField("actionStep", Private);
            ended = type.GetField("actionEnded", Private);
            if (order == null || total == null || captured == null || captured.FieldType != typeof(BattleTurnOrder) ||
                active == null || battle == null || stream == null || selection == null ||
                generation == null || step == null || ended == null)
                throw new MissingFieldException("selectionOrder");
        }

        internal static bool Screen()
        {
            return Application.isFocused && Time.timeScale > 0f && ReadableScreen();
        }

        // Losing focus or pausing suspends input, not the identity of this fight.
        internal static bool ReadableScreen()
        {
            var stack = ScreenStackBhv.Instance;
            if (stack == null) return false;
            var top = stack.GetTopMostScreenInstance();
            return GameModeMgr.CurrentMode == GameModeType.COMBAT &&
                !GameModeMgr.IsLoadingGameMode && !(top != null && top.m_screenObj != null ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Modal) != 0 ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.PauseModal) != 0 ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Loading) != 0 ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Pause) != 0);
        }

        internal static bool Coordinates(JObject row, bool sameOrder, int round, int turn, int totalTurns, uint actor)
        {
            return sameOrder && (int?)row["round"] == round && (int?)row["turn"] == turn &&
                (int?)row["total_turns"] == totalTurns && (uint?)row["actor"] == actor &&
                (long?)row["action_generation"] > 0 && (long?)row["action_step"] >= 0;
        }

        internal bool Current(BattleStateMachine machine, ActorInstance actor, JObject row)
        {
            if (!ReferenceEquals(active.GetValue(null), probe) || !Screen() || machine == null || actor == null ||
                machine.GetState() != BattleState.IN_TURN_SELECT || actor.TeamIndex != 0 || !actor.IsLiving ||
                actor.GetIsSelectionComplete() || actor.Controller == null ||
                actor.Controller.m_ActorControllerType != ActorControllerType.INPUT || !actor.Controller.GetIsInputValid() ||
                row == null || (string)row["kind"] != "state" || (int?)row["version"] != 1 ||
                (string)row["plugin_version"] != Reviewed.Probe || (string)row["assembly_sha256"] != Reviewed.GameHash ||
                (string)row["battle"] != (string)battle.GetValue(probe) || (string)row["stream"] != (string)stream.GetValue(probe) ||
                (long?)row["seq"] != (long)selection.GetValue(probe) || (bool)ended.GetValue(probe) ||
                (long?)row["action_generation"] != (long)generation.GetValue(probe) ||
                (long?)row["action_step"] != (long)step.GetValue(probe)) return false;
            var live = order.GetValue(machine) as BattleTurnOrder;
            if (live == null || !ReferenceEquals(actor, live.GetCurrentActor()) ||
                !Coordinates(row, ReferenceEquals(live, captured.GetValue(probe)), live.GetRound(), live.GetTurn(),
                    (int)total.GetValue(live), actor.ActorGuid)) return false;
            var actors = row["actors"] as JObject;
            var unit = actors == null ? null : actors["ActorGUID" + actor.ActorGuid.ToString(CultureInfo.InvariantCulture)];
            var inventory = unit == null ? null : unit["combat_inventory"];
            var items = inventory == null ? null : inventory["m_items"] as JArray;
            if (items == null) return false;
            int i = 0;
            foreach (var item in actor.GetCombatSkillInventory().GetValidItems())
            {
                if (i >= items.Count || (string)items[i]["def"] != item.GetItemDefinition().m_id ||
                    (int?)items[i]["qty"] != item.GetQty()) return false;
                i++;
            }
            return i == items.Count;
        }
    }
}
