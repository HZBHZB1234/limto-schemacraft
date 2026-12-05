# 漂移与已知缺口（诚实清单）

本文件记录**我们与官方不一致**、
**我们知道但没做**、
**我们做了近似** 的每一处。规则：宁可写下来，不许静默放宽。

格式：`编号 · 现象 · 影响 · 后续`。

---

## D-1 · 掷骰分布与静态表不符（已知，未解决）

`dice.faces = [1,1,2,2,2,3,3,3]` 字面均匀索引 ⇒ P(1)=37.5% / P(2)=37.5% / P(3)=25%。
抓包 **9472** 次 `lastRoll.value` 实测：**25.22% / 37.82% / 36.96%**（95% CI ≈ ±0.9pp）。

**当前实现**：按静态表字面实现（`LimtoEngine.DrawDiceValue`）。
**影响**：玩家掷出 1 的概率比官方低约 12pp，掷出 3 高约 12pp。跑得更远一点。
**后续**：P0 分层分析（按 section / 剩余可达步数 / 是否带 `rollPenalty`）定位机制后再改；
在那之前不改，避免拿猜测覆盖官方参数。数值存于 `data/calibration.json`。

---

## D-2 · 地图几何是自洽近似，不是官方算法

官方生成器不在客户端二进制里（`LAYOUT_SECTION_BANDS` 等具名步骤在整份反编译里零引用）。
`sectionAreas` 给出的 5 个矩形 + concept 是**输出**，不是算法。

**当前实现**：按 791 张图统计出的约束生成（5 段、边相邻、`minOverlap≥2`、矩形不重叠、
画布 10–11 高、房间落点在自己矩形内、每段房间数按段分布）。
**影响**：结构不变量 100% 满足、分布经门禁校验，但具体形状/位置**不可区分而非相同**。
**后续**：`tools/limto_calibrate.py` 重跑 + `tests/CalibrationGateTests` 收紧。

---

## D-3 · 精英房不发 `ELITE_REWARD`

抓包可见 `pending.kind = ELITE_REWARD`，内容是 CHANGE/NEW_PERSONALITY + SHARD + SKIP。

**当前实现**：精英房胜利后与普通房一样只发 `PACK_OFFER`。
**影响**：少一个奖励环节；不影响可玩性与推进。
**后续**：在 `EndBattle` 里加一段 pending 链。

---

## D-4 · 区段 Boss 奖励里的「选人格/换人格」选项不落地

`CHANGE_PERSONALITY` / `NEW_PERSONALITY` 需要一次卡片选择，而
`SelectLimtoChessSectionBossReward` 只带 `optionIndex/targetSinnerIds/cardIndex`，没有
「从哪些卡里选哪张」的载荷。

**当前实现**：只应用能确定的部分（REROLL_CHANCE / SYNC_UP / MP_RECOVER / UNIVERSAL_SHARD /
FREE_ROLL / GIFT_ENHANCE / SHARD），人格类选项按已生效处理但不改 roster。
**影响**：该类选项等于"空过"。
**后续**：确认 `cardIndex` 语义后接。

---

## D-5 · 事件系统只做了最小子集

`eventList`(11) 的 `optionList[].effect` 是字符串（`SwapCostUpPick` 等），语义未逆出。

**当前实现**：下发 `hardship` 并记账（`choicePenalties` 落一条）；未知 effect 按"仅代价"处理。
**影响**：事件的正向效果不生效，只生效代价。
**后续**：逐 effect 取证（抓包里有 97 次 EVENT 选择可对账）。

---

## D-6 · 诱惑（TEMPTATION）房只做「接受/拒绝」，未实现代价权重

`temptationList.slotList[].costWeightList`（按段给 4/5/6 的 rollCost 分布）未实现，
直接取表里的基础 `rollCost`。

**影响**：诱惑的代价曲线与官方不同；不阻塞流程。
**后续**：把 `costWeightList` 接进 `BuildTemptation`。

---

## D-7 · `EVENT` 房的 `eventPick` / 选项前置条件未实现

`blockReason`、`missingBossKeys`、`eventPick`（SINNER/PERSONALITY/EGO/KEYWORD/SWAP）均未下发。

**影响**：客户端不会出现二级挑选界面，事件退化为单选代价。
**后续**：按 `LimtoChessEventPickKind` 五类逐一接。

---

## D-8 · 战力（BuildPower）与协同（SchemaCraft）没有服务端实现

反编译证实二者是**纯客户端**计算（`LimtoBuildPower` / `LimtoSynergyCatalog` 只被 UI 调用，
不进任何请求）。`schema-craft-synergy` 表已装载但未使用。

**影响**：无 —— 客户端自己算。表装载留着是为了将来做战报字段。
**后续**：不需要，除非要实现 `completionSingleKeyword`。

---

## D-9 · 战报 `completionSingleKeyword` / `completionSingleKeywordCount` 恒空

需要"牌库单一关键词"统计，依赖 D-8 的协同表。

**影响**：战报这两列为空/0，不影响领奖。
**后续**：接 `SynergyRow` 后补。

---

## D-10 · 通关奖励只来自 `sectionClearRewardList`（表里只有 section 5）

抓包显示各段通关都能拿到 `rewardList:[{type:"ITEM",id:20051,...}]` 这类结果，但静态表只有
section 5 的 `sectionClearRewardList`。

**当前实现**：只发 `sectionClearRewardList` 里 `section <= reachedSection` 的奖励。
**影响**：早期段通关没有掉落。这是**刻意**选择：不伪造游戏内 item id 比"看起来有掉落"重要。
**后续**：从抓包反推各段真实 drop 表后补。

---

## D-11 · `runningId` 恒 1，未做多局并存

官方同账号同时只允许一局，实现上由 `SecondStartIsRefusedWhileARunIsInProgress` 锁住。
**影响**：无（单人单局正是本项目目标形态）。

---

## D-12 · `passExp` 是线性近似

官方按战斗/进度计算（抓包示例：reachedSection 2 ⇒ battleExp 24 / bonusExp 10）。
**当前实现**：`battleExp = 3·normal + 5·elite + 8·boss`，`bonusExp = 5·section`，周上限 1000。
**影响**：通行证经验数值不准（本服务器不接通行证，实际无副作用）。
**后续**：需要时按抓包回归。

---

## D-13 · 构建版本绑定

反编译基线 **1.120.0**，抓包现役 **1.120.1**（语料里 330 : 86）。字段集已双向核对，
未发现差异；若游戏再更新需重跑取证（`auto_offset_pipeline` 覆盖 dump 环节）。
**后续**：更新后跑 `tools/limto_calibrate.py` 看差异。

---

## D-14 · 概念（concept）与房间数/房间类型的关系未建模

语料里 `TREE`/`CHAIN` 从不出现 7 房，说明 concept 与房间数**有相关性**；但我们只用按段边际分布
（n=791/段）生成房间数，再独立抽 concept。
第一版加了「concept 最小房间数下限」，结果与按段分布**重复计数**、把 7 房质量推到 8 房
（s2 7房 33.9%→22.2%），已在 §7.7 移除。
**影响**：concept 组合下的房间数分布与官方不同；边际分布经门禁校验一致。
**后续**：拿到 concept 条件分布（需更大样本，按 concept 分桶后 per-bucket n 仍够）再改成
concept→房间数的联合抽样。

---

## D-15 · 叶子（degree-1）比例靠"不吃叶子"规则达成

官方 16.2% 的 degree-1 来自我们不知道的结构；我们的哈密顿路径天然只给每段 2 个叶子，
一条被跨段连接吃掉。
**当前实现**：环边禁止落在任一端 degree<2 的配对，并把各 concept 环边数上调。
**影响**：分布一致，但**叶子出现的位置**与官方无关（官方可能在段中部有死胡同）。
**后续**：若实现 concept 语义（STUBS 真做死胡同），可替换该启发式。
