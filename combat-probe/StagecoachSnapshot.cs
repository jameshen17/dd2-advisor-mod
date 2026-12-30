using Assets.Code.Game.StageCoach;
using Assets.Code.Item;
using Newtonsoft.Json.Linq;

namespace DD2CombatProbe
{
    internal static class StagecoachSnapshot
    {
        internal static JArray EquippedItems(StageCoach coach)
        {
            if (coach == null)
                return null;

            var items = new JArray();
            // Count equipped items only, once per slot.
            foreach (var type in new[] { ItemSlotType.GENERAL, ItemSlotType.TROPHY,
                                         ItemSlotType.PET, ItemSlotType.FLAME })
            {
                var slots = coach.GetSlotInventory(type);
                if (slots == null)
                    return null;
                foreach (var item in slots.GetValidItems())
                {
                    var id = item.GetItemDefinition().m_id;
                    for (int count = 0; count < item.GetQty(); count++)
                        items.Add(id);
                }
            }
            return items;
        }
    }
}
