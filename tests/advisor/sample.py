from observation import ACTOR_LISTS


def frame():
    def actor(uid, rank):
        return dict(id=uid, rank=rank, hp=12, max_hp=15, stress=0, size=1,
                    alive=True, path=None, deaths_door=False, type_ids=["synthetic"],
                    simulation={**{k: [] for k in ACTOR_LISTS}, "boss_modifier": None,
                                "trinket_inventory": [], "combat_inventory": []})
    return dict(status="in_combat", turn_key="test:battle:1", active_actor=11, round=1, turn_index=0,
                turn_order=[dict(m_ActorGuid=11, m_TurnType="roll")],
                teams=[dict(team=0, actors=[actor(11, 1)]), dict(team=1, actors=[actor(22, 1)])],
                legal_actions=[dict(action="strike", skill="strike", forced=False, targets=[22])],
                simulation=dict(context=dict(ctx={"boss": "brain"}, torch=80, items=[], torch_group="synthetic"),
                                modifier=None, scenario=dict(m_BattleConfigurations=["synthetic"],
                                m_CurrentBattleConfigurationIndex=0, m_AdditionalBattleConfiguration=None)))


def probe_record(frame):
    stream, battle, seq = frame["turn_key"].split(":")
    actors, risk, teams = {}, [], []
    for side in frame["teams"]:
        teams.append(dict(m_TeamIndex=side["team"], actors=[a["id"] for a in side["actors"]]))
        for a in side["actors"]:
            actors[f'ActorGUID{a["id"]}'] = dict(
                a["simulation"], front_rank=a["rank"] - 1 if a["rank"] else -1,
                m_ActorDataIds=a["type_ids"], actor_path=a["path"], size=a["size"],
                m_Hp=a["hp"], max_hp=a["max_hp"], m_Stress=a["stress"], m_IsLiving=a["alive"])
            risk.append(dict(actor=a["id"], deaths_door=a["deaths_door"]))
    return dict(kind="state", stream=stream, battle=battle, seq=int(seq), actor=frame["active_actor"],
                round=frame["round"], turn=frame["turn_index"], legal=frame["legal_actions"],
                actors=actors, coach_risk=dict(heroes=risk), context=frame["simulation"]["context"],
                scenario=frame["simulation"]["scenario"], combat=dict(teams={"teams": teams},
                turn_order={"m_TurnOrder": frame["turn_order"]}, m_BattleModifier=frame["simulation"]["modifier"]))
