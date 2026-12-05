# 漂移与已知缺口（诚实清单）

本文件记录**我们与官方不一致**、
**我们知道但没做**、
**我们做了近似** 的每一处。规则：宁可写下来，不许静默放宽。

格式：`编号 · 现象 · 影响 · 后续`。

---

## D-1 · 掷骰分布与静态表不符（已知，未解决）

`dice.faces = [1,1,2,2,2,3,3,3]` 字面均匀索引 ⇒ P(1)=37.5% / P(2)=37.5% / P(3)=25%。
抓包 9350 次 `lastRoll.value` 实测：**25.2% / 37.9% / 36.9%**（95% CI ≈ ±0.9pp）。

**当前实现**：按静态表字面实现（`LimtoEngine.DrawDiceValue`）。
**影响**：玩家掷出 1 的概率比官方低约 12pp，掷出 3 高约 12pp。跑得更远一点。
**后续**：P0 分层分析（按 section / 剩余可达步数 / 是否带 `rollPenalty`）定位机制后再改；
在那之前不改，避免拿猜测覆盖官方参数。

---

## D-2 · 地图几何是自洽近似，不是官方算法

官方生成器不在客户端二进制里（`LAYOUT_SECTION_BANDS` 等具名步骤在整份反编译里零引用）。
`sectionAreas` 给出的 5 个矩形 + concept 是**输出**，不是算法。

**当前实现**：按 785 张图统计出的约束生成（5 段、边相邻、`minOverlap≥2`、
矩形不重叠、画布 10–11 高、房间落点在自己矩形内、每段 7–10 房）。
**影响**：结构不变量 100% 满足，但具体形状/位置分布与官方**不可区分但不相同**。
**后续**：`tools/limto_calibrate.py` + 分布门禁收紧。

---

## D-3 · 精英房不发 `ELITE_REWARD`

抓包可见 `pending.kind = ELITE_REWARD`（59 次），内容是 CHANGE/NEW_PERSONALITY + SHARD + SKIP。

**当前实现**：精英房胜利后与普通房一样只发 `PACK_OFFER`。
**影响**：少一个奖励环节；不影响可玩性与推进。
**后续**：在 `EndBattle` 里给精英房加一段 pending 链。

---

## D-4 · 区段 Boss 奖励里的「选人格/换人格」选项不落地

`sectionBossRewardList.optionList` 里有 `CHANGE_PERSONALITY` / `NEW_PERSONALITY`，
它们需要一次卡片选择（客户端本来会再挑），但 `SelectLimtoChessSectionBossReward` 只带
`optionIndex/targetSinnerIds/cardIndex`，没有「从哪些卡里选哪张」的载荷。

**当前实现**：只应用能确定的部分（REROLL_CHANCE / SYNC_UP / MP_RECOVER / UNIVERSAL_SHARD /
FREE_ROLL / GIFT_ENHANCE / SHARD），人格类选项当作已生效但不改 roster。
**影响**：该类选项等于"空过"。
**后续**：按抓包确认 `cardIndex` 的语义后再接。

---

## D-5 · 事件系统只做了最小子集

`eventList`(11) 的 `optionList[].effect` 是字符串（`SwapCostUpPick` 等 11 种），语义未逆出。

**当前实现**：按下发给客户端的 `hardship`（来自 `hardshipTable`）记账，
`choicePenalties` 落一条；未知 effect 一律按"仅代价"处理。
**影响**：事件的正向效果（换人/抽卡/费用变化）不生效，只生效代价。
**后续**：逐 effect 取证（抓包里有 97 次 EVENT 选择可对账）。

---

## D-6 · 诱惑（TEMPTATION）房只做「接受/拒绝」

`temptationList` 的 `costWeightList` 权重（按段给 4/5/6 的 rollCost 分布）未实现：
`slotList[].rollCost` 直接取表里的基础值。

**当前实现**：接受时给一张人格卡（`DrawCard`），`mpChange` 若表里有则应用；拒绝无副作用。
**影响**：诱惑的代价曲线与官方不同；不阻塞流程。
**后续**：把 `costWeightList` 接进 `BuildTemptation`。

---

## D-7 · `EVENT` 房的 `eventPick` / `EVENT` 选项前置条件未实现

`LimtoChessEventOptionView.blockReason`、`missingBossKeys`、`eventPick`
（SINNER/PERSONALITY/EGO/KEYWORD/SWAP 五类挑选）全部为 null / 未下发。

**影响**：客户端不会出现「先选一个人格/关键词」的二级界面，事件退化为单选代价。
**后续**：按 `LimtoChessEventPickKind` 五类逐一接。

---

## D-8 · 战力（BuildPower）与协同（SchemaCraft）没有服务端实现

二者在官方是**纯客户端**计算（反编译证实：`LimtoBuildPower` / `LimtoSynergyCatalog`
只被 UI 调用，不进任何请求）。`schema-craft-synergy` 表已装载但未使用。

**影响**：无 —— 客户端自己算。表装载留着是为了将来做奖励/记录时用。
**后续**：不需要，除非要实现 `completionSingleKeyword` 这类战报字段。

---

## D-9 · 战报里的 `completionSingleKeyword` / `completionSingleKeywordCount` 恒空

需要"牌库单一关键词"统计，依赖 D-8 的协同表。

**影响**：战报这两列为空/0，不影响领奖。
**后续**：接 `SynergyRow` 后补。

---

## D-10 · 通关奖励来自 `sectionClearRewardList`（只有 1 行，section 5）

抓包显示各段通关都能拿到 `rewardList:[{type:"ITEM",id:20051,num:34}]` 这类结果，
但静态表只有 section 5 的 `sectionClearRewardList`。

**当前实现**：只发 `sectionClearRewardList` 里 `section <= reachedSection` 的奖励。
**影响**：早期段通关没有掉落（无凭空编造的 item id）。这是**刻意**选择：
不伪造游戏内 id 比"看起来有掉落"重要。
**后续**：从抓包反推各段真实 drop 表后补。

---

## D-11 · `runningId` 恒 1，没做多局并存

违反不了的约束：官方同账号同时只允许一局。实现上 `SecondStartIsRefusedWhileARunIsInProgress`
把它锁住了。
**影响**：无（单人单局正是本项目的目标形态）。

---

## D-12 · `passExp` 是线性近似

官方按战斗/进度计算（抓包示例：reachedSection 2 ⇒ battleExp 24 / bonusExp 10）。
**当前实现**：`battleExp = 3·normal + 5·elite + 8·boss`，`bonusExp = 5·section`，周上限 1000。
**影响**：战斗通行证经验数值不准（本服务器不接通行证，实际无副作用）。
**后续**：需要时按抓包回归。

---

## D-13 · 构建版本绑定

反编译基线是 **1.120.0**，抓包现役是 **1.120.1**。字段集已双向核对，未发现差异；
但若游戏再更新，需要重跑取证（`auto_offset_pipeline` 已覆盖 dump 环节）。
**影响**：客户端大版本更新后可能新增字段 → 缺失字段通常被容忍，但不保证。
**后续**：更新后跑 `tools/limto_calibrate.py` 看差异。
