"""Build fictional outcomes for the public policy tests."""


def journal_receipts():
    turns = []
    for seq in range(21, 28):
        manual = seq == 22
        skill = "player_strike" if manual else "advisor_strike"
        receipt = dict(turn_seq=seq, actor=11, skill=skill, target=22)
        if manual:
            receipt["type"] = "observed_selection"
        else:
            receipt.update(type="action_execution", action=skill, status="executed")
        turns.append(dict(turn=seq, round=1 + (seq - 21) // 3, turn_index=(seq - 21) % 3,
                          advice={"skill": "advisor_strike"}, legacy_confirmation="unconfirmed",
                          legacy_action=None, legal=dict(action=skill, skill=skill, forced=False, targets=[22]),
                          receipt=receipt))
    return dict(turns=turns, terminal_legacy={"reason": "exit", "outcome": "unconfirmed"})


def advancing_attack():
    from sample import frame

    observed = frame()
    observed["teams"][0]["actors"][0]["rank"] = 3
    observed["teams"][1]["actors"][0]["hp"] = 7
    skill = "hwm_duelists_advance"
    observed.update(target=22, row=dict(action=skill, skill=skill, targets=[22], forced=False),
                    actor_rank_after=2, target_hp_after=[3, 4, 5, 4])
    return observed
