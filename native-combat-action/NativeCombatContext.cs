using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Assets.Code.Actor;
using Assets.Code.Combat;
using Assets.Code.Game;
using Assets.Code.Item;
using Newtonsoft.Json.Linq;

public sealed partial class NativeCombatAction
{
    private static readonly FieldInfo ActorRoundCount = typeof(ActorInstance).GetField("m_RoundCount", InstanceField);

    private static JObject Totals(ItemInventory inventory)
    {
        var totals = new JObject();
        foreach (var item in inventory.GetValidItems())
        {
            var definition = item.GetItemDefinition();
            string name = definition == null ? null : definition.m_id;
            if (!String.IsNullOrEmpty(name))
                totals[name] = ((int?)totals[name] ?? 0) + item.GetQty();
        }
        return totals;
    }

    private static JObject ReadStatus(string status)
    {
        return new JObject(new JProperty("status", status));
    }

    private void CheckAdvisorRequests()
    {
        ReadMailbox("advisor-context", ReadContextRequest);
        ReadMailbox("advisor-journal", ReadJournalRequest);
    }

    private JObject ReadContextRequest(JObject request)
    {
        return NativeRequestPolicy.CanRead("advisor-context", (string)request["operation"])
            ? ReadCombatContext(request) : ReadStatus("read_only");
    }

    private JObject ReadJournalRequest(JObject request)
    {
        return NativeRequestPolicy.CanRead("advisor-journal", (string)request["operation"])
            ? ReadBattleJournal(request) : ReadStatus("read_only");
    }

    private long nextReadWarning;
    private void ReadWarning(Exception error)
    {
        long now = DateTime.UtcNow.Ticks;
        if (now < nextReadWarning) return;
        nextReadWarning = now + TimeSpan.TicksPerMinute;
        Logger.LogWarning("Native request failed: " + error.GetType().Name);
    }

    private void ReadMailbox(string mailbox, Func<JObject, JObject> handle)
    {
        string input = Path.Combine(folder, mailbox + ".json");
        if (!File.Exists(input)) return;
        string claimed = Path.Combine(folder, mailbox + ".processing.json");
        if (File.Exists(claimed)) claimed = input + "." + Guid.NewGuid().ToString("N") + ".processing";
        bool ownsClaim = false;
        string id = null;
        JObject response = null;
        try
        {
            File.Move(input, claimed);
            ownsClaim = true;
            JObject request;
            using (var file = new FileStream(claimed, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (file.Length > 4096) throw new InvalidDataException("Request is too large");
                using (var reader = new StreamReader(file))
                    request = JObject.Parse(reader.ReadToEnd());
            }
            id = (string)request["id"];
            Guid guid;
            if (!Guid.TryParseExact(id, "N", out guid))
            {
                id = null;
                throw new InvalidDataException("Invalid request id");
            }
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
            long expires = (long?)request["expires_at_ms"] ?? 0;
            response = expires < now || expires - now > 15000
                ? ReadStatus("expired")
                : handle(request);
        }
        catch (Exception ex)
        {
            ReadWarning(ex);
            response = ReadStatus("request_error");
        }
        finally
        {
            if (ownsClaim)
            {
                try { File.Delete(claimed); }
                catch (Exception ex) { ReadWarning(ex); }
            }
        }
        if (id != null && response != null)
        {
            try
            {
                response = (JObject)response.DeepClone();
                response["advisor_request"] = id;
                PublishResult(id, response.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch (Exception error) { ReadWarning(error); }
        }
    }

    private static JArray ReadCoachItems(GameTypeMgr expedition, JObject slots = null)
    {
        var coach = new JArray();
        foreach (var slot in new[] { ItemSlotType.GENERAL, ItemSlotType.TROPHY, ItemSlotType.PET, ItemSlotType.FLAME })
        {
            var inventory = expedition.StageCoach.GetSlotInventory(slot);
            if (inventory == null) continue;
            var totals = Totals(inventory);
            if (slots != null) slots[slot.ToString()] = totals;
            foreach (var item in totals.Properties())
                for (int count = 0; count < (int)item.Value; count++)
                    coach.Add(item.Name);
        }
        return coach;
    }

    private JObject ReadCombatContext(JObject request)
    {
        if (!JournalReady || !(bool)selecting.GetValue(probe))
            return ReadStatus("no_live_turn");
        var capture = frame.GetValue(probe) as JObject;
        var currentBattle = machine.GetValue(probe) as BattleStateMachine;
        if (capture == null || currentBattle == null || (string)capture["kind"] != "state"
            || currentBattle.GetState() != BattleState.IN_TURN_SELECT)
            return ReadStatus("no_live_turn");
        foreach (var key in new[] { "stream", "battle", "seq", "actor" })
            if (request[key] == null || !JToken.DeepEquals(request[key], capture[key]))
                return ReadStatus("stale_turn");
        var expedition = GameTypeMgr.Instance;
        if (expedition == null || expedition.PlayerInventory == null || expedition.StageCoach == null)
            return ReadStatus("combat_context_unavailable");
        var ages = new JObject();
        var teams = BattleTeamsField.GetValue(currentBattle) as BattleTeams;
        if (teams != null && ActorRoundCount != null)
        {
            for (int side = 0; side < teams.GetNumberOfTeams(); side++)
            {
                var team = teams.GetTeam(side);
                if (team == null) continue;
                foreach (var unit in team.Actors)
                    if (unit != null)
                        ages["ActorGUID" + unit.ActorGuid] = Convert.ToInt32(ActorRoundCount.GetValue(unit));
            }
        }
        var items = Totals(expedition.PlayerInventory);
        var coachSlots = new JObject();
        var coach = ReadCoachItems(expedition, coachSlots);
        return new JObject {
            { "status", "ok" }, { "stream", capture["stream"] }, { "battle", capture["battle"] },
            { "seq", capture["seq"] }, { "actor", capture["actor"] },
            { "equipped_stagecoach_items", coach }, { "stagecoach_slots", coachSlots },
            { "items", new JArray(items.Properties().Select(item => new JArray(item.Name, (int)item.Value))) },
            { "currency", new JObject { { "gold", (int?)items["gold"] ?? 0 },
                { "baubles", expedition.PlayerInventory.GetItemTagQty("faction") } } },
            { "round_counts", ages }
        };
    }
}
