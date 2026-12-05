# 漂移与已知缺口（诚实清单）

本文件记录**我们与官方不一致**、
**我们知道但没做**、
**我们做了近似** 的每一处。规则：宁可写下来，不许静默放宽。

格式：`编号 · 现象 · 影响 · 后续`。状态：**已闭环** / **近似** / **未做**。

---

## D-1 · 掷骰分布 —— 已闭环，且从来不是缺陷

静态表 `dice.faces = [1,1,2,2,2,3,3,3]` 是 **两个 1、三个 2、三个 3**，即
**25 / 37.5 / 37.5 %**。抓包 **9472** 次实测 **25.22 / 37.82 / 37.97 %**，
χ² = **1.12**（2 自由度，p≈0.57）——表与线上**完全一致**。

早先的条目声称"字面 37.5/37.5/25 与实测 25.2/37.9/37.0 矛盾"，那是把数组
数成三个 1 造成的**误记**。既然不存在的偏差，就不该用"镜像权重"去修正它——
那反而会引入 P(1)=37.5% 的真偏差。

**当前实现**：`Gen/DiceLaw.cs` 按表字面做均匀索引；`CalibrationGateTests.DiceDistributionMatchesTheCorpus`
以 1.5pp 门禁钉死（语料 n=9472 的抽样噪声约 0.45pp）。
**独立性**：相邻二/三元组符合边际乘积，且边际在 section / 已访房间数 / 掷骰序号 /
额外投掷 / 刷新次数 / 困境 / 封包顺序上全部平坦 —— 是 IID，无隐藏状态。

---

## D-2 · 地图几何是自洽近似，不是官方算法（近似）

官方生成器不在客户端二进制里（`LAYOUT_SECTION_BANDS` 等具名步骤在整份反编译里零引用），
但**参数**全在 `schema-craft-dials.json` 的 `LimtoMapDials` 里，见 D-16。

`sectionAreas` 给出的 5 个矩形 + concept 是**输出**，不是算法。**当前实现**：
按 791 张图统计出的约束生成（5 段、边相邻、`minOverlap≥2`、矩形不重叠、
画布 10–11 高、房间落点在自己矩形内、每段房间数按段分布）。
**影响**：结构不变量 100% 满足、四项分布门禁全过，但具体形状/位置**不可区分而非相同**。

---

## D-3 · 精英奖励链 —— 已闭环

抓包 **1029** 条 `ELITE_REWARD` 证明顺序是
`精英战斗 → PACK_OFFER → PACK → ELITE_REWARD → EXPLORE`（1028 次转移可对账），
奖励选项恒为 `CHANGE_PERSONALITY(3 张候选) / NEW_PERSONALITY(1 张) / SHARD(3) / SKIP`，
与 `eliteRewardOptionList` + `LimtoRewardDials.EliteSwapChoices=3` / `EliteFragmentAmount=3` 一致。

**当前实现**：`LimtoEngine.AcceptPack` 在精英房选完卡包后开 `ELITE_REWARD`；
候选卡随选项下发，`cardIndex` 即可定选。

---

## D-4 · 区段 Boss 奖励里的「选人格/换人格」—— 已闭环

`sectionBossRewardList` 的选项里 `GIFT_ENHANCE` 与无 `pack` 的项**不下发**：
线上每个段 Boss 奖励恒为 **2 个选项，且都带 `pack`**（2232 个选项对象 / 1116 个状态）。
选完之后下一次 pending **必为 PACK**（1116/1116），选完卡包才回到 EXPLORE。

**当前实现**：过滤到带 `pack` 的选项；选后按 `minGrade..maxGrade` 抽一个卡包并开 PACK。
人格卡的具体归属由卡包的 `cards` 决定，`packSinnerId` 目前只记录不使用（见 D-7）。

---

## D-5 · 事件系统 —— 部分实现

`eventList`(11) 的 `optionList[].effect` 语义**未完全逆出**。

**已做**：两阶段流程。第一阶段下发该行选项 + 一个尾随空选项（跳过）；
选项的 `hardshipTier` 按 `hardshipTable` 转成 `{axis, percent}` 落进 `hardships`；
需要目标的 effect（`*Pick` / `*Keyword`）会开第二阶段 `eventPick`，
五类 `SINNER / SWAP / KEYWORD / EGO / PERSONALITY` 与抓包分布对应。
跳过选项按 `skipPenaltyList` 加权抽一条（理智/泛用残片生效；体力·攻击等级·拼点威力
是战斗侧属性，本服务端不追踪）。
**已做（后续补齐）**：`PackRandom / PackKeyword / PackGradeOpen` 会在**事件房本身**开出卡包
（线上 `EVENT→PACK` 110 次转移），由 `APackEventOptionOpensAPackOnTheEventRoom` 钉住。
**未做**：`SwapAffiliation*` 的阵营语义、`costDeltaList` 的费用漂移、`EgoKeywordPick` /
`RecruitPick` 的二级候选池筛选（见 D-7）、`RerollToGeneric` 的残片兑换语义。
`LimtoChoicePenaltyDials.PenaltyEnabled = false`，所以完全不写 choicePenalties（与线上一致）。

---

## D-6 · 诱惑（TEMPTATION）代价 — 已闭环

`temptationList.slotList[].costWeightList` 在线上**没有被使用**：253 次实测中
`EMPTY_SINNER/JOINED_SINNER/ANY_SINNER` 的 `rollCost` 恒为表里的基础值 **2/1/0**，
段 3/4/5/6 全部相同。所以"按段权重抽代价"是错的实现，已改为直接用 `rollCost`。

**影响**：无偏差。权重表的真实用途（可能是槽位构成的权重）仍未定，但代价本身确定。

---

## D-7 · `EVENT` 的 `eventPick` 目标筛选与 `blockReason` —— 部分实现

`eventPick` 的候选列表目前是**本地生成**（从 roster / catalog 抽），不是官方那套
筛选（等级、费用、阵营、`missingBossKeys`、`blockReason`）。

**影响**：客户端会出现二级挑选界面，但候选池与官方不同；`blockReason` 恒不下发，
所以不会被判为不可选。属可见但不阻塞的近似。

---

## D-8 · 战力（BuildPower）与协同（SchemaCraft）没有服务端实现（不需要）

反编译证实二者是**纯客户端**计算（`LimtoBuildPower` / `LimtoSynergyCatalog` 只被 UI 调用，
不进任何请求）。`schema-craft-synergy` 表已装载但未使用。

**影响**：无 —— 客户端自己算。

---

## D-9 · 战报 `completionSingleKeyword` / `completionSingleKeywordCount` 恒空

需要"牌库单一关键词"统计（`LimtoRewardDials.SingleKeywordRecordCount=6` 与
`KeywordPoolTieOrder` 已读取）。依赖 D-8 的协同表。

**影响**：战报这两列为空/0，不影响领奖。

---

## D-10 · 通关奖励 —— 已闭环

479 次 `AcquireLimtoChessReward` 显示：`rewardList` 是**单条 `ITEM 20051`**，
其 `num` **等于 `passExp.acquiredExp`**（跨段逐一核对），为 0 时整个条目省略。
`sectionClearRewardList`（`USERBANNER_RECORD` id 15，只在 section 5）在语料里从未出现，
但表里明确存在；本项目**只在最终通关**时附加它（首次通关语义），并在 D-12 记录该判断。

**当前实现**：`RewardsFor` 按上述规则生成；不再伪造任何 item id。

---

## D-11 · `runningId` 恒 1，未做多局并存

官方同账号同时只允许一局，实现上由 `SecondStartIsRefusedWhileARunIsInProgress` 锁住。
**影响**：无（单人单局正是本项目目标形态）。

---

## D-12 · `passExp` 已解出，少量残差未建模（近似）

从 470 次领奖回归出：
`battleExp = 2·normal + 5·elite + 10·boss`，`bonusExp = ceil(battleExp·2/5)`，
`acquiredExp = battle + bonus`（周上限 1000）。各段的主流 (battle, bonus) 对**逐一精确命中**。
约 8% 样本的 battle 比公式高 1–3（例：`2/1/1` 时公式 19、线上 20），推测与
**重试过的战斗也计入**有关，未逆出；另有 78 条样本 `acquired ≠ battle+bonus`（通行证周限/锁定），
本服务端不接通行证，按公式满额计。

---

## D-13 · 构建版本绑定

反编译基线 **1.120.0**，抓包现役 **1.120.1**（语料里 330 : 86）。字段集已双向核对，
未发现差异；若游戏再更新需重跑取证（`auto_offset_pipeline` 覆盖 dump 环节）。
**后续**：更新后跑 `tools/limto_calibrate.py` + `tools/limto_wireschema.py` 看差异。

---

## D-14 · 概念（concept）与房间数的相关性问题不再用启发式（近似）

`SectionRules` 里 `ROOM_COUNT_MIN` 已经给出概念/规则与房间数的**条件关系**（例如
"第二个精英仅当房间数 ≥7"），所以第一版那个"concept 最小房间数下限"的重复计数已彻底移除；
房间数仍按段边际分布抽样，concept 独立抽。

**影响**：concept 组合下的房间数联合分布与官方不同；边际分布经门禁一致。

---

## D-15 · 叶子（degree-1）比例靠"不吃叶子"规则达成（近似）

官方 16.2% 的 degree-1 来自我们不知道的结构；我们的哈密顿路径天然只给每段 2 个叶子，
一条被跨段连接吃掉。**当前实现**：环边禁止落在任一端 degree<2 的配对，并把各 concept
环边数上调。**影响**：分布一致（6pp 门禁通过），但叶子出现的位置与官方无关。

---

## D-16 · 区段 Boss 事件 / 多阶段 Boss —— 已接入（阶段 2/3 的部分规则未复现）

官方进度线：先清掉 `JUN`，之后第 3 段出现一个**阶段 1 Boss 事件房**，其选项可以
**选择最终 Boss**（`CLEANERS / RICARDO / ALLEY`）、或解锁阶段 2（要求三者都清过）、
或拒绝；阶段 2/3 在 `SectionRules` 里是 `when: UNLOCK`，因此是**局内动态放置**。

**已实现**：账号级 `RunRecord.bossClearList`（`{bossKey, state: CLEAR|ENCOUNTER, count}`，
`GetLimtoChessInfo.bossClearList` 下发，`state.bossClearsAtStart` 随开局镜像、
领奖时回写）；生成器按 `BOSS_EVENT` 阶段 1 的 `conditions`（`BOSS_CLEARED ["JUN"]`）
把第 3 段离 REST 最近的 NORMAL 房改成事件房；`FinalBoss` / `BossStageUnlock` /
`BossDecline` 三个 effect 分别设置 `finalBossKey` + `bossChoice` + 最终 Boss 房敌人集、
`bossStageUnlocked`（并动态放置该阶段事件房）、`bossDeclined`；
`segmentBossKey/segmentBossSegment` 落成 `sectionBossOverrides` 并替换该段 Boss 敌人集。

**未复现**：`placement` 规则里 `outsideBand` / `MUST_PASS` / `NEW`（新建房间而非替换）
三种放置模式；`BossChoicePolicy: HideAfterLock` 的隐藏策略；阶段 3 的解锁条件
（表里 203 只有 `requiresUnlockedStage: 3`，没写谁解锁它，暂按"阶段 2 解锁后即可"处理）。

---

## D-18 · 可达集合的两条规则（已按语料校正）

1. **Boss 是关口**：`lastRoll.reachableRoomIds` 不能用纯 BFS —— 从一段的 REST 掷出 3 点
   原本可以**直接跳过该段 Boss** 进入下一段（回归测试里表现为"一路打到最终 Boss，
   却一次区段 Boss 奖励都没触发"）。现在未清过的 Boss 房是**不可穿越**的，
   清过之后可穿越但**不能再次进入**（语料一局约 5 次 Boss 胜利，不是 16 次）。
2. **已访问的房间不再是目的地**（含已清 Boss）。

---

## D-17 · 未使用的表项（记录，不是缺陷）

以下 dial 值已装载但逻辑未用到，列出以免"看起来实现了"：
`RosterCapBySegment`、`LevelPer*Win` / `StartLevel`（等级只影响战斗，客户端算）、
`MaxGifts` / `GiftChoices`（`EgoGiftsEnabled=false`，礼物系统关闭）、
`PackDials.ValueByGrade` / `CostAppearanceMultiplier` / `CardSyncCurve`（`PACK_COST_WEIGHTED`
的权重细节：卡包**内**每张卡的抽取分布仍按 catalog 均匀抽）、
`LimtoEventDials.BossChoicePolicy` / `HardshipModel`（后者已按 TwoAxis 实现）。
