"""Classify abilities by their usable targets."""
import json


def skill_role_tags(know, skill, card):
    tags = set(card.tags)
    # A conditional heal can carry a healing tag without a direct healing effect.
    game_tags = (json.loads(know.db.skill_info(skill) or "null") or {}).get("tags") or []
    if card.friendly and card.target and "heal" in game_tags:
        tags.add("heal")
    if not card.target:
        for tag, own in (("heal", "self_heal"), ("stress_heal", "self_stress")):
            if tag in tags:
                tags.remove(tag)
                tags.add(own)
    return tags
