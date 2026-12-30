# 战斗模拟器接口

[English](simulator-interface.en.md)

公开仓库提供选招、策略评分、搜索、解释、通信和打包代码。模拟器负责解释本机战斗资料和推演状态变化。不公开源码的部分是战斗模拟器，以及它里面推演用的快速续招、部分评分和默认权重，只随安装包提供编译好的文件。模拟器重写了游戏的战斗规则，实现时参考了游戏代码。其余部分按 MIT 许可开源。第三方许可随包保留。以下是接入自有实现时的输入输出约定。

## 构建与验证

- 在公开仓库的干净检出中，用 Python 3.11 或更新版本运行 `python -B tools/public/check_public.py HEAD --tests`。无需游戏、原生扩展或额外的 Python 包。
- 公开测试通过 `tests/advisor/fake_simulator.py` 提供两种虚构动作和可控结果。它验证候选映射、比较和拒绝条件，也单独测试首领选招和治疗道具的使用时机。这个替身不会进入安装包。生产环境缺少扩展或规则不全时不能给建议。
- 公开 CI 不构建模拟器。公开测试不覆盖原生单元测试、真实规则加载、完整战斗推演和录制帧回归。
- Windows x64 构建运行时需要可信来源的扩展和独立核对的 SHA-256。用 `python packaging/runtime/build.py --simulator PATH --simulator-sha256 HASH --strategy-version X.Y.Z --output NEW_DIRECTORY` 组装。可用 `--python-zip PATH` 指定与 `packaging/runtime/inputs.json` 相符的嵌入版解释器。运行时目录是打包输入，完整插件另由 `advisor-mod/package.ps1` 组装。
- 自有实现须按新构建生成清单和校验值。现有发行包会核验扩展路径、摘要和版本。不要在已验证目录中替换文件。

## 扩展与数据

导入名为 `dd2trainer._sim`。当前包的平台和接口版本由 `packaging/runtime/strategy_contract.py` 定义，扩展公开 `PLAYER_BUILD`、`COMBAT_RULES_REVISION`、`ORDERED_ROLLOUT_ABI` 和 `NUM_FEATURES`。权重是按约定次序排列的有限浮点数，长度等于 `NUM_FEATURES`。

| 调用 | 输入和返回 |
| --- | --- |
| `GameDb(directory)` | 读取玩家提供的本机规则目录。`validate_combat_rules()` 成功时返回空值，数据不完整时抛出 ValueError。 |
| `actor_info(id)`、`skill_info(id)`、`skill_profile(id)`、`token_info(id)` | 接受字符串编号，返回 JSON 对象字符串。不存在的编号返回空值。策略分别读取角色属性与技能、目标与范围、效果与条件、状态属性。 |
| `GameDb.dot_profile(id)` | 返回每次伤害和持续回合数组成的二元组。缺少引用的效果时拒绝估计。 |
| `Battle.from_snapshot(db, snapshot_json, seed, start_turn, randomize_remaining_order)` | 接收数据库、战斗快照 JSON、推演种子和两个布尔开关，返回战斗实例和警告列表。非空警告阻止建议。快照由 `native-combat-action/simulator_policy.py` 的 `prepare` 生成，含双方角色、行动顺序、当前角色、战斗配置与道具。 |
| `state_json()` | 返回 JSON 字符串。根对象包含 round、current、queue、actors。角色含 index、id、team、rank、hp、max_hp、stress、alive、corpse、tokens、skills。角色索引指向 actors，显示站位和外部实例编号另行映射。 |
| `legal_actions()`、`action_labels()` | 按同一顺序返回动作二元组列表和文本标签。每个动作为技能槽和目标索引。道具槽从 128 开始，255 表示跳过。不可执行的动作不参与排序。 |
| `copy()`、`reseed(seed)`、`step(slot, target)` | 创建独立副本、设置推演种子、在副本上执行动作。探测不会修改原始战斗或游戏。 |
| `probe_states(slot, target, n, seed)` | 返回 n 个动作后状态的 JSON 字符串。`probe_eyes` 返回按角色顺序排列的精简结果，每项为编号、生命、压力、站位、持续伤害和状态对列表。 |
| `heuristic_scores(weights, samples, seed)` | 返回动作与分数的二元组列表。 |
| `rollouts(actions, weights, n, seed, key, threads, ordered)` | 每个动作对应一行，顺序与输入一致。key 是重点敌人的索引，可为空。每行包含 requested、n、invalid、timeouts、win、clean、deaths 等。完成、无效与超时三项之和必须等于请求数。 |
| `rollout_block`、`rollout_prefixes` | 分别接受分批动作和按样本分组的动作前缀，返回汇总与逐样本结果。调用方按相同种子和样本位置比较候选。 |
| `damage_to_break`、`hit_risk`、`lethal_sequence` | 分别将生命与观察线、攻击范围与防护参数、有序伤害估计转换为所需伤害、风险概率和能否结束战斗的布尔值。阶段与防护参数由 `GameDb.lung_risk_inputs()` 提供。 |

策略入口 `python/dd2trainer/combat_policy.py` 的 `choose_prepared` 返回选中动作、该动作的样本统计和选择理由。服务把目标索引转换为观察帧中的实例编号。公开替身只实现所测路径需要的接口，完整接入还须按调用方实现装备、技能历史、阶段战术和诊断方法。
