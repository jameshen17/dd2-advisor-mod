"""Preserve supplies across lair waves."""

def restrict(state, labels, region):
    """Keep offensive charges for wave three. Emergency treatment stays legal."""
    from .lair_policy import BOSSES
    # Reserved for the mountain even if they were accidentally equipped in a lair.
    labels = {a: s for a, s in labels.items() if not s.startswith(("item:smoke_bomb ", "item:stimulants "))} or labels
    if any(u["id"] in BOSSES and u["alive"] and not u["corpse"] for u in state["actors"]):
        return labels
    kept = {a: s for a, s in labels.items()
            if not s.startswith(("item:fire_bomb ", "item:spiked_ball ", "item:crows_feet "))}
    return kept or labels


def adjustment(state, label, act, region, boss):
    skill, _, target = label.partition(" -> ")
    actors = state["actors"]
    victim = actors[act[1]] if act[1] < len(actors) else None
    if act[0] == 255 or victim is None:
        return 0
    if skill.startswith(("item:healing_consumable", "item:bandages", "item:spring_water")):
        if victim["hp"] == 0 or victim["hp"] <= victim["max_hp"]*.30:
            return 18
        return -4
    if not boss:
        if skill.startswith(("pd_battlefield_medicine", "flg_deathless", "flg_redeem")):
            return 4 if victim["hp"] == 0 else 1 if victim["hp"] <= victim["max_hp"]*.35 else 0
        if victim["team"] == "enemies" and not victim["corpse"]:
            if skill.startswith(("pd_plague_grenade", "flg_rain_of_sorrows", "jes_harvest",
                                 "hwm_grapeshot_blast")):
                return .65
            if victim["hp"] <= 6 and not victim["dots"]:
                return .5
        return 0
    if region == "city":
        if skill.startswith(("pd_plague_grenade", "flg_rain_of_sorrows")) and any(
                u["id"] == boss and (u["rank"] or 0) >= 3 for u in actors):
            return 4
        if target == boss and skill.startswith(("hel_iron_swan", "hwm_pistol_shot")):
            return 3
        if skill.startswith("pd_magnesium_rain"):
            return -3
    if region == "coast":
        if target.endswith("_hand") and any(
                u["team"] == "heroes" and not u["alive"] and not u["corpse"] and u["hp"] > 0
                for u in actors):
            return 4 if not skill.startswith("item:") else 13
        if target == boss and skill.startswith(("hel_bleed_out", "hwm_open_vein", "pd_noxious_blast")):
            return 2
    if region == "farm" and target == boss and skill.startswith("hel_bleed_out"):
        return 4
    return 0
