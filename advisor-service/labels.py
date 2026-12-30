"""Read Chinese labels from the local game's Poedit catalogue."""
from pathlib import Path
import re


class Copy:
    """Player-facing fallback names and reason templates for the Chinese catalogue."""
    enemy = "敌人"
    front_hero = "前排英雄"
    hero = "英雄"
    rank = "（{0}号位）"
    skip = "跳过"
    move = "换位"
    item = "道具"
    skill = "技能"
    hp = "血量"
    stress = "压力"
    safer = "整体风险更低"
    better_after = "战后血量或压力更好"
    after = "战后"
    compare_risk = "综合比较了低血、高压和崩溃"
    duel_reward = "用决斗奖励技重创首领"
    hunger = "饿了，这回合必须进食"
    forced = "这一手只能这样出"
    prepare_heal = "先给自己回血，准备下一轮"
    pass_turn = "跳过这一手"
    reposition = "调整站位，方便后面出招"
    bandage = "给队友用绷带止血"
    free_item = "用道具，不占出招机会"
    enemy_support = "对这名敌人用辅助技能"
    phantom = "打决斗幻影"
    angel = "先打天使，争取开启决斗"
    focus_boss = "集中打首领"
    attack = "打这名敌人"
    self_target = "自己"
    ally = "队友"
    heal_first = "先给{0}回血"
    support = "给己方用辅助技能"
    fallback = "按当前局面选出"
    breath = "先解除充气，防止吐息"
    core = "集中打核心，留意站位和救人"
    target = "目标"
    deaths_door = "在死亡之门"
    low_hp = "血量偏低"
    dot = "有持续伤害"
    heal_now = "，先治疗"
    cleanse_dot = "有持续伤害，先解除"
    protect_now = "，先保护"
    fewer_deaths = '用道具，平均少阵亡 {0:.2f} 人'
    finish = "{0}% 几率击杀"
    relief = "压力 {0:g}→{1:g}"
    group_relief = "，多人减压"
    named_relief = "{0}压力 {1:g}→{2:g}"
    guard = "守护"
    block = "格挡"
    block_plus = "强化格挡"
    interrupt = "尝试打断首领蓄力"
    build_damage = "攒伤害，打断首领蓄力"
    roots = "打根部，减轻队友的缠绕"
    escape = "{0}退到 {1} 号位，躲开活吞"
    remove = "移除{0}"
    equipped_skill = "已装备技能"
    enable_skill = "{0}移到 {1} 号位，就能用{2}"
    change_rank = "从 {0} 号位移到 {1} 号位"
    stun = "眩晕"
    blind = "致盲"
    daze = "恍惚"
    immobilize = "定身"
    combo = "连击标记"
    chance = "{0}% 几率"
    recipient = "给{0}"
    apply = "施加{0}"
    splash_dot = "波及{0}并附带持续伤害"
    add_dot = "附带持续伤害"
    damage = "平均打掉 {0:.1f} 血"
    crit = "暴击"
    dodge = "闪避"
    dodge_plus = "强化闪避"
    strength = "力量"
    speed = "速度"
    gain = "获得{0}"
    clean_gain = '用道具，无阵亡胜率 +{0:.1f}%'
    torch_gain = '火光偏低，先加 {0:g} 火光'
    lash_gift = "自己回血，目标得力量和格挡，但会涨压力"
    revelry = "条件够时回血减压，但会风疲"
    endure = "自己扛压力，给队友减压"
    endure_self = "给自己减压，也会涨一些压力"
    reclaim = "掉自己的血，让目标持续回血"
    pass_heal = "跳过这一手，回血但会涨压力"
    powders = "提高腐蚀抗性，抵抗腐蚀时减压"
    medicine = "用药解除流血、腐蚀或燃烧"
    redeem = "掉自己的血，给{0}回血"
    first_aid = "给{0}回血，争取清掉持续伤害"
    heal = "给{0}回血"
    burn = "清掉尸体，争取让敌人燃烧"
    clear_and_relieve = "争取清掉尸体，命中还能减压"
    steal = "争取抢走正面令牌，压低敌人暴击"
    remove_buff = "争取清掉正面令牌，压低敌人暴击"
    punish = "掉自己的血，争取叠上腐蚀"
    blight = "争取让敌人腐蚀"
    corpse = "争取清掉尸体，打乱敌人站位"
    combo_damage = "敌人有连击标记，伤害更高"
    direct_damage = "直接打伤害"


class Labels:
    def __init__(self, folder):
        from dd2trainer.catalogue import load_localization
        self.entries = load_localization(root=str(Path(folder))).entries

    def text(self, *keys):
        for key in keys:
            value = self.entries.get(key, ("", ""))[1]
            if value:
                label = re.sub(r"<[^>]+>|\{[^}]+\}", "", value).strip()
                if label and re.search(r"[\u3400-\u9fff]", label):
                    return label
        return None

    def actor(self, unit, enemy=False):
        ids = unit.get("type_ids") or []
        name = self.text(*(key for aid in reversed(ids) for key in (aid, f"actor_name_{aid}")))
        rank = unit.get("rank")
        return (name or (Copy.enemy if enemy else Copy.front_hero if rank == 1 else Copy.hero)) + (Copy.rank.format(rank) if rank else "")

    def enemy(self, unit):
        return self.actor(unit, enemy=True)

    def skill(self, skill, item=False):
        if skill == "pass":
            return self.text("skill_name_pass") or Copy.skip
        if skill.endswith("_move"):
            return self.text(f"skill_name_{skill}") or Copy.move
        base = re.sub(r"(?:_p\d+)?(?:_u)?$", "", skill)
        prefix = "item_name_" if item else "skill_name_"
        return self.text(prefix + skill, prefix + base, "skill_name_" + skill) or (Copy.item if item else Copy.skill)
