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

## D-5 · 事件系统 —— 主链已闭环，少数效果仍为近似

`eventList` 共 11 行：8 行 `deck`（每行 2 个选项）+ 3 行 `boss`。

**已实现**：
* 两阶段流程：第一阶段下发该行选项 + 一个尾随空选项（跳过）。语料里普通事件恒 3 项、
  事件 8 为 4 项、201 为 5 项、203 为 2 项 —— 与表里的选项数一一对应。
* `eventPick` 的五种 kind 与 id 域按语料：`SINNER` 带的是 **sinner id**（11/4/1/10…），
  `SWAP`/`PERSONALITY` 是人格 id，`EGO` 是 EGO id，`KEYWORD` 只带 `keys`；`keyword` 字段只
  出现在**招募类** PERSONALITY 挑选上。映射独立成 `Game/EventPickKinds.cs`，并由
  `TheEffectToPickKindMappingCoversTheWholeSheetVocabulary` 对整张事件表的每个 effect 钉住。
* 每种挑选都真生效：`SWAP` 换人；`PERSONALITY` 在队则 +1 sync、不在队则**招募入队**；
  `EGO` 装进该 sinner 的 EGO 槽；`KEYWORD` 给所有带该关键词的在队成员 +1 sync；
  `SINNER` 用"不同阵营"的人格替换该 sinner（并写 `result.swaps`）。
* `PackRandom` / `PackKeyword` / `PackGradeOpen` 开卡包（`EVENT→PACK`，语料 110 次转移）；
  `PackKeyword` 先选关键词再开包。
* `hardship` 按 `hardshipTable` 生成（`axis: hp|dmg` + `percent`，与语料逐字一致）。
* `blockReason` / `missingBossKeys` 按真实条件下发（见 D-19）。

**未做（记为近似）**：
* `SwapAffiliation*` 的官方阵营语义未知，我们是"挑一个不同阵营的人格替换掉"；
* `costDeltaList` 的费用漂移**在 wire 上不存在**（任何对象都没有 `cost` 字段），因此不实现 ——
  这不算缺口，是这个效果在服务端本来就不可见；
* `SwapAllRandomCostUp` 与 `SwapOnePick` 的区别未建模（都按"换人"处理）。
## D-6 · 诱惑（TEMPTATION）代价 — 已闭环

`temptationList.slotList[].costWeightList` 在线上**没有被使用**：253 次实测中
`EMPTY_SINNER/JOINED_SINNER/ANY_SINNER` 的 `rollCost` 恒为表里的基础值 **2/1/0**，
段 3/4/5/6 全部相同。所以"按段权重抽代价"是错的实现，已改为直接用 `rollCost`。

**影响**：无偏差。权重表的真实用途（可能是槽位构成的权重）仍未定，但代价本身确定。

---

## D-7 · `eventPick` 的候选池仍是本地近似

候选列表由本地生成（roster / catalog / 卡包抽取），不是官方那套筛选（等级、费用、阵营）。

**影响**：二级界面的候选**集合**与官服不同（数量对得上，具体人选不同）；但"能不能选"
这一层现在是对的：`blockReason`（`LOCKED` / `NOT_ENOUGH_REROLL`）与 `missingBossKeys`
都按真实条件下发（D-19）。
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

**阶段 3 的解锁条件已由语料定出**：阶段 2 事件（202）在线上有时是 3 个选项，被封锁时形状为
`(202, 1, LOCKED, missingBossKeys [BLACKCLOUD])` —— 即"解锁阶段 3"要求先清掉 BLACKCLOUD
（阶段 2 的最终 Boss）。我们补上了这个客户端表里没有的选项，并把 `bossStageUnlocked`
持久化到账号，所以 `LERUSE` 路线现在可达（见 D-19）。

**未复现**：`placement` 规则里 `outsideBand` / `MUST_PASS` / `NEW`（新建房间而非替换）
三种放置模式 —— 目前一律是"把该段离 REST 最近的 NORMAL 房改成事件房"，
`distance: [1,1]` 与 `types: [NORMAL]` 都满足，但跨带放置与"必经"约束没有实现；
`BossChoicePolicy: HideAfterLock` 的隐藏策略也未做（我们只在解锁后才放置房间，
玩家看不到"锁着的"事件房）。

---

## D-17 · 未使用的表项（记录，不是缺陷）

**已接入（原列在这里）**：
* `RosterCapBySegment [5,7,9,12,12]` —— 现在限制**入队**人数（替换/升级不受限）。
  之前 12 个槽能从第 1 段就填满，直接造成"前强后弱"的体验偏差。
* `PackDials` 的卡包**自有卡池**（`packDefinitionList[].personalityIds` / `egoIds`）——
  现在按包内名单抽卡；之前是"按 label 过滤全 catalog"，label 对了但内容不对。

**仍未使用**：
`LevelPer*Win` / `StartLevel`（等级只影响战斗，客户端算）、`MaxGifts` / `GiftChoices`
（`EgoGiftsEnabled=false`，礼物系统关闭）、`PackDials.ValueByGrade` /
`CostAppearanceMultiplier` / `CardSyncCurve`（`PACK_COST_WEIGHTED` 的**成本加权**没做：
包内候选按名单均匀抽，新卡 sync 固定 1）、`LimtoEventDials.BossChoicePolicy`、
`MeasureOldCostMax`。

---

---

## D-18 · 可达集合的两条规则（**已作废，见 D-34**）

> 这两条是当时从"跑不通"倒推出来的，后来被 10 172 次掷骰样本证伪：官服**允许**回到已访问的
> 房间，也**允许**从段 Boss 掷进下一段。正文保留作修订记录，现行规则见 D-34。

1. ~~**Boss 是关口**：`lastRoll.reachableRoomIds` 不能用纯 BFS —— 从一段的 REST 掷出 3 点
   原本可以**直接跳过该段 Boss** 进入下一段（回归测试里表现为"一路打到最终 Boss，
   却一次区段 Boss 奖励都没触发"）。现在未清过的 Boss 房是**不可穿越**的，
   清过之后可穿越但**不能再次进入**（语料一局约 5 次 Boss 胜利，不是 16 次）。~~
2. ~~**已访问的房间不再是目的地**（含已清 Boss）。~~

---

---

## D-19 · 事件选项的 `blockReason` / `missingBossKeys`（已按语料实现）

`state.pending.eventOptions[]` 上这两个字段真的存在（2 497 / 1 819 次），不是装饰。语料给的
条件很干净：

| 语料证据 | 我们的实现 |
|---|---|
| `(201, 3, LOCKED, missingBossKeys=[缺的 CLEANERS/RICARDO/ALLEY])` × 95 | 选项的 `requiredBossClears` 未满足 → `LOCKED` + 逐个列出缺的 key |
| `(202, 1, LOCKED, [BLACKCLOUD])` × 3 | 同上：阶段 3 解锁选项要求先清 BLACKCLOUD |
| `(8, 0, NOT_ENOUGH_REROLL)` × 7、`(8, 2, NOT_ENOUGH_REROLL)` × 18 | `RerollToGeneric` 与 `PackGradeOpen` 各花 1 点刷新机会，`rerollChance == 0` 时封锁 |
| 其余选项从不带 `blockReason` | 没有候选的挑选也按 `LOCKED` 处理（语料无反例） |

另外两件事一并记在这里：

1. **阶段 2 的 Boss 事件（202）在线上有时是 3 个选项**（19 次里 8 次）。第三个是客户端表里
   没有的"解锁阶段 3"；被封锁时的形状是 `(202, 1, LOCKED, [BLACKCLOUD])`。我们据此补上该
   选项（`BossStageUnlock` / `unlockStage 3` / `requiredBossClears [BLACKCLOUD]`）。
2. **阶段解锁要跨局持久化**：`bossStageUnlocked` 现在写进账号记录（阶段 2 由阶段 1 的解锁
   选项开，阶段 3 由清掉 BLACKCLOUD 开），否则第二次启动后再也遇不到阶段 2/3 事件房，
   `LERUSE` 这条最终 Boss 路线就等于不存在。

---

## D-20 · 「无法刷新随机编队」—— 已修（bonus 次数以前不可消耗）

**现象**：开始界面点「刷新随机编队」没有反应（按钮可点、点了不换编队）。

**根因**：随机编队有**两个**次数池，我们只认了第一个。

* 客户端 `LimtoScenarioAutoRolls.Available() = Remaining() + Bonus()`
  = `LimtoOnlineRun.AutoSelectChanceLeft + AutoSelectBonusCount` —— 两个都是服务端下发的
  静态字段，按钮的可点条件就是这个和 > 0。
* 线上语料显示它们是**两个独立计数**：`(chanceLeft, bonus)` 出现过 `(3,0) (2,1) (1,2) (0,3)`
  以及 `(0,0)`，即"当天还剩几次" + "通关奖励额外给的几次"。一次 5 连刷的会话里
  `chanceLeft` 始终是 0，而 `bonus` 从 1 → 0、下一批 2 → 1 → 0 逐次递减 —— **bonus 是可消耗的**。
* 我们当时：`RollAutoSelectAsync` 在 `autoSelectChanceLeft <= 0` 时直接返回
  `59021 no automatic rolls left`，**从不消耗 bonus**；而且 `Acquire` 把 bonus 加进了
  `chanceLeft`（`chanceLeft = 3 + bonus`，实测出现 `chanceLeft = 6`）。
  结果就是：玩家刷完 3 次后，客户端显示"还有 bonus 次、按钮可点"，点下去服务端报错，
  编队不变 —— 正是"无法刷新"。

**修复**（证据见语料，逐条可查）：

| 项目 | 现在 |
|---|---|
| 可用次数 | `autoSelectChanceLeft + autoSelectBonusCount > 0` 才允许，否则 `InvalidState` |
| 消耗顺序 | 先扣 daily，daily 为 0 再扣 bonus（与 5 连刷会话一致） |
| 每日重置 | `RolloverDay` 只把 daily 重置为 `AutoFormationRollsPerDay`（3），**不再把 bonus 加进去** |
| bonus 授予 | 领奖时 `bonus = max(现在, min(AutoFormationBonusMax, 通关 Boss 数))`，只增不减 |
| `autoSelectPreview.decks` | 跨天清空（语料里新批次又从 `deckId 1` 开始），不再无限累积 |
| `deckId` 失效 | 客户端带了个已不存在的 `deckId` 时退回**最新一队**，不再退回随机的另一队 |

**未解**：bonus 的授予曲线仍是我们从 `bestSection` 相关性命中的近似
（通关 1/2/3+ 段 → 1/2/3 次），`AutoFormationBonusByClearedSegment = [0,2,2,3,3,3]`
按 `bossWins` 索引与实测对不上（`bossWins = 1` 时语料只给 1 次，表给 2 次）。

---

## D-21 · 真机安装的静态数据布局 —— 已修（只在开发副本上图式构筑是活的）

把插件装进真正的游戏目录后，`RollLimtoChessAutoSelect` 回 `59019 no personalities in
static data` —— 也就是整模式在真实安装里**根本起不来**，而我们的所有验证（单测 + 真机
HTTP 冒烟）当时都跑在仓库自带的那份静态数据上，所以一直没暴露。

两处布局差异，都已修：

| 差异 | 开发副本（我们验证用的） | 游戏安装（`PortableLethe\static`） | 修复 |
|---|---|---|---|
| 表文件名 | `static-data\<组>\<组>.json`（按组放目录） | `static-data\schema-craft.json`、`schema-craft-catalog.json`…（**平铺的单文件**，与 2285 张表同级） | `ResolveFiles` 增加"精确文件名"这一档，顺序：分组目录 → `<table>.json` → `<table>-<key>.json` |
| 根目录 | `<checkout>\OpenLethe.Resources\StaticData`（下面直接是 `static-data`） | `<PortableLethe>\static`（下面还有一层 `StaticData\static-data`）；宿主注入的 `STATIC_DATA_DIR` 就是前者 | `FindTableRoot` 依次探测 `StaticData/static-data`、`StaticData`、`static-data`、root 本身，取第一个**真的含有 schema-craft 表**的 |

`BothStaticDataLayoutsLoad` 现在同时钉住两种布局（含宿主那种多一层 `StaticData` 的），
并且部署后在真实安装里跑完了一整局（96 个请求，五段，END_CLEAR，结算 `ITEM 20051 ×104`）。

**运维注意**：插件放在 `PortableLethe\server\<版本>\plugins\<目录>\`，而启动器
`ServerUpdateMode = on`，服务端包升级到新版本目录后插件不会自动跟过去 —— 每次服务端版本
变更都要重新把三个文件拷进 `plugins\`。宿主按**目录名**命名插件日志，本机安装里那个目录
叫 `plugin`，所以日志是 `logs\plugins\plugin.log`（不是文档里的 `limto-schemacraft.log`）。

---

## D-22 · 随机编队超过开销预算，客户端不给选

玩家的报告是"随机编队的第一个编队无法选择，疑似编队开销"。抓包坐实：

- `GetLimtoChessInfo.startPersonalitySelect` 下发 `autoMaxCount 4`、`autoBudget 10`，
  客户端用它们校验自动编队。
- 语料里 **1758/1758** 个 `RollLimtoChessAutoSelect` 编队 `sum(cost)` **恰好 10**、4 张、
  4 个不同 sinner。
- 我们原来只是"抽 4 个 cost ≤ 4 的人"，总和 1~16：**45.5% 的编队超预算**（只有 15.8% 恰好 10）。

修法：先按 `autoBudget` 枚举开销组合，再按组合逐格从对应 cost 的池里抽不同 sinner 的人。

注意 `startPersonalitySelect` 的这些数**不在 `schema-craft.json` 里**（表里只有
`autoSelectChanceId: 10023`），它们是线上常量：10/4 与手选用的 6/4/6/1。

## D-23 · 开局编队不带初始 EGO

上一版把 `egos` 当成"没有就不发"，实际语料 6108/6108 个 Start 的 sinner 对象**都带** `egos`：

- 已填槽位：恰好 1 个 base EGO，`egoId = 20000 + sinnerId*100 + 1`，`level 3`
  （91.2%；余下 8.8% 是 `level 4`，属账号进度，我们不建模）
- 空槽位：`egos: []`（键在、数组空，100%）

现在开局每个已填槽位补 base EGO，空槽发空数组。换人时也复用同一个 `BaseEgoOf`。

## D-24 · 治疗节点必须紧邻 Boss（我们原来是 0% 命中）

抓包 1515 个区段**全部**满足：

| 事实 | 语料 | 我们（修复前） |
|---|---|---|
| `distance(REST, BOSS)` | 恒为 1（1515/1515） | 2~7（均值 3.5） |
| Boss 度数 | {1: 303, 2: 1212}（末段 1，段内 2 = REST + 下一段入口） | 出现度数 3 |
| REST 度数 | {2: 954, 3: 542, 4: 19}（从不 1） | 出现度数 1 |

根因：旧代码"Boss = 最深房间，REST = 中位深度房间"，两者毫无关系。现在 **Boss = 深度最大
且 BFS 父节点在段内的房间，REST = 它的父节点**，并把 Boss 的其它段内连边剪掉（保留 REST
与跨段连边）—— 于是 REST 必然紧邻 Boss、Boss 度数恰好 2（末段 1）、REST 度数至少 2。
`IsValid` 把它当成硬不变量逐图校验，不满足就重新生成。

## D-25 · 死胡同是"残枝"，不是被剪断的弦

语料的死胡同（度 1）占比 16.2%，而且**按 concept 分布**：

| concept | LOOP | CHAIN | SNAKE | BRANCH | MAZE | 无 | TREE | STUBS |
|---|---|---|---|---|---|---|---|---|
| 度 1 占比 | 4.5% | 4.8% | 5.5% | 16.9% | 18.0% | 16.0% | 27.5% | 31.6% |
| 度 3 占比 | 23.9% | 35.0% | 0% | 11.9% | 12.8% | 17.9% | 22.9% | 26.0% |

也就是说 TREE/STUBS 的死胡同来自**残枝**（一根枝 = 一个叶子 + 锚点度数 2→3），
而 LOOP/CHAIN 的度数 3 来自**回路/捷径**、几乎没有叶子。

我们先是"汉密尔顿路径 + 加弦 + 绝不碰叶子"（度 1 只有 7%），后来改成"剪断弦制造叶子"
（每片叶子要付 2 个度 3 房间，度 3 冲到 24.7%）。现在改成**真正的残枝**：段的房间总数
不变，其中 `StubTarget(concept)` 个格子作为残枝挂到主干上（TREE/STUBS 2~3，BRANCH/MAZE
1~2，LOOP/CHAIN/SNAKE 0），主干长度 = 总数 − 残枝数，所以房间数分布不受影响。
弦（`ExtraEdges`）只剩 LOOP 1、CHAIN 1。

还有一处结构性改进：Boss **优先选"BFS 父节点正好是走线前驱"的那个房间**，这样 Boss 只靠
一条主干连边挂在 REST 上，不需要剪任何边 —— 之前剪掉 Boss 的原主干边，会把那个前驱房间
变成死胡同，于是每段凭空多 1 个叶子，LOOP/CHAIN 这类"零死胡同"概念的偏差最大。

真实安装上实测（12 张图 / 60 个区段）：

| 指标 | 语料 | 我们 |
|---|---|---|
| 度 1 / 2 / 3 / 4 | 16.2 / 65.4 / 18.1 / 0.3% | 16.6 / 64.3 / 17.8 / 1.2% |
| 死胡同总体 | 16.2% | **16.6%** |
| LOOP / CHAIN / SNAKE | 4.4 / 3.8 / 3.6% | 7.8 / 7.7 / 0.0% |
| BRANCH / MAZE | 16.6 / 17.7% | 19.8 / 17.0% |
| TREE / STUBS | 27.7 / 32.1% | 29.8 / 31.0% |
| Boss 度数 | {1:400, 2:1600} | {1:12, 2:48} |
| REST 度数 | {2:1271, 3:705, 4:24} | {2:58, 3:2} |

## D-26 · 可达集合会跨段，但只在段 Boss 上（原结论作废，见 D-34）

~~语料 ~4400 条 `lastRoll.reachableRoomIds` **没有一条**跨出当前 section（连站在已清 Boss
房、下一步就是下一段入口时也没有）。我们修过"未清 Boss 当屏障"，但仍会跨段；现在直接按
`room.section == run.section` 过滤。~~

上面这条是当时只统计了 ~4400 条子集的结论。全量 10 172 次掷骰里，**站在段 Boss 上的
1 190 次掷骰全都跨进下一段**（`reachableRoomIds` 里 3 009 个房间属于 section+1），
而其余 8 982 次一次都没跨。也就是说：不是"永不跨段"，而是"只有段 Boss 能跨，且只跨一段"。
现在的实现见 D-34。

## D-27 · 诱惑槽是两张卡；房间卡包的标签池有权重

- 诱惑：语料 804/804 个槽位**每槽 2 张卡**（`{cardType, id, sinnerId, sync}`），
  `rollCost` 2/1/0 分别对应 EMPTY_SINNER / JOINED_SINNER / ANY_SINNER。我们原来每槽 1 张、
  且写死 `pack 101`。现在按槽位语义（空位 = 尚无人格的 sinner、已入队 = 队内 sinner）抽 2 张。
- 卡包标签：语料 `roomPacks` 里 KEYWORD 71.6%、ASSOCIATION 22.3%、SINNER 6.0%，
  正好是 dial 的 `AffiliationPackChance 0.2` / `SinnerPackChance 0.05`。我们原来从"所有具备
  该等级的包"里**均匀**抽，KEYWORD 只占 16%。现在先抽标签类型再抽包。

## D-28 · 还没对齐的（按对玩家的可见度排序）

1. **死胡同比例仍有几 pp 偏差**（BRANCH 19.8 vs 16.6、LOOP 7.8 vs 4.4、CHAIN 7.7 vs 3.8，
   总体 16.6 vs 16.2 基本持平）：`AdjustDeadEnds` 的"叶子过多就接一条边"有时找不到**网格相邻**
   的空位，只能留下多余叶子。要彻底对齐得让残枝锚点选择参与布局（保证每根残枝都有可回收的
   相邻位）。
2. **REST 度数**：语料 REST 有 35% 是度 3（残枝/捷径落在它身上），我们只有 3% —— 因为残枝
   被明确禁止挂在 REST 上。
3. **跨段连边不保证网格相邻**：语料 12 746 条连边**全部**是网格相邻的（连跨段那条也是），
   我们的跨段边由"上一段 Boss → 下一段入口"生成，两段是自由摆放的，可能隔得远。要对齐需要
   让 band 摆放贴着上一段的 Boss 格子。
4. **`isOwned`**：语料里 2036 个起始人格有 282 个 `isOwned: false`（账号未持有）。我们没有
   账号维度的持有信息，恒发 `true`；只影响显示。
5. **每日骰数**取 dial 的 3，没有读 `chance` 表 10023 的 `max`（语料里两者一致）。
6. **`passExp`** 重试战斗的 ±1~3 残差、`completionSingleKeyword` 报表列、官方 eventPick
   候选过滤 —— 见 D-5、D-9、D-17，仍未做。`PACK_COST_WEIGHTED` 的开销权重见 D-29/D-33。
7. **地图几何联合分布**（concept 与房间摆放的相关性）只做到边际一致。
8. **手动编队**现在会按 6/4/6/1 校验并拒绝；客户端本来也会拦，所以只是兜底。

## D-29 · 开包概率：界面写的和实际开出的不是一回事 —— 已闭环

游戏文本把契约写死了（`TutoSchemacraft_P11_D2`：「每个卡包都会显示必定出现的阵营或关键词，
以及不同经费人格的出现概率」），数字由客户端从 `LimtoPackDials` 直接算：
`ValueByGrade[grade-1] × CostAppearanceMultiplier` 归一后就是"经费概率表"，
`tier = clamp(cost,1,6)`、tier 1 合并 COST 0~1（`LimtoPackLogic.ValueWeights`）。

我们原来 `DrawCard` 在包的 `personalityIds` 里**均匀**抽，等级权重一条都没用 —— 界面承诺
等级 1 有 70% 出 COST 0~1，实际抽出来的是池子的自然构成。现在按 tier 权重抽（同一套公式），
`tools/limto_pack_odds.py` 把契约表和语料实测一起打出来对账。

## D-30 · 必出标签只是"槽位"，不是"整包" —— 已闭环

语料 10 894 次开包：KEYWORD 包**恒定**发 `min(3, 人格槽数)` 个 `LABEL` 槽（2/3/5/7 槽都是
这个数，位置随机：`RRLLL`/`RLLLR`/`LRLRL` 各占 3~4%），其余槽 `REST`；
ASSOCIATION 是 1 个保底 + 每个自由槽约 0.3 再补成 `LABEL`
（`AffiliationSlotChanceBySegment` 的 0.3）；SINNER 包 0 个（全 `REST`，池子只有该罪人）。
LABEL 槽命中标签 98.45%（KEYWORD）/ 93.44%（ASSOCIATION，多标签字段导致）。
我们原来一个保底卡都不发、人格槽一律写 `LABEL`。现在按 `packDefinitionList[].gradeList[].
labelGuaranteeCount` 发保底，槽位如实标注。

## D-31 · 卡包等级是逐包掷的 —— 已闭环

语料 7 740 个卡包房：一房里 **3.71%** 只有 1 种等级、55.08% 有 2 种、38.68% 有 3 种。
逐包等级分布与 `GradeWeightsNormalBySegment` 吻合（s1 64.0/32.2/3.8 vs dial 67/30/3）。
我们原来 `PickPackGrade` 每房掷一次、6 个包共用同一个等级。现在逐包掷。

## D-32 · E.G.O 阶有 6 行表，dials 只带了等级 2 那行 —— 已闭环

`EgoGradeOverrideByGrade[1] = [21.5, 76.5, 2.0, 0.0]` 与语料等级 2 实测
（20.47/75.88/3.60）几乎一致 —— 说明官方按等级有一张 EGO 阶权重表，dials 里其余行是空的
（客户端就退化成 `ValueWeights` 折叠值）。语料六行：g1 63/36/1、g2 20/76/4、
g3 10/76/14、g4 0/25/75、g5 0/10/84/6、g6 0/0/56/43。我们原来在 EGO 池里均匀抽；
现在按这些权重先掷阶再挑同阶 EGO，阶不齐时用 `tierFallbackOffsets` 就近。

## D-33 · 自由槽有 30% 的标签偏好 —— 已闭环

KEYWORD 包的 `REST` 槽不是"随便一个"：命中标签 40.9~52.0%，正好是
`0.3×标签池 + 0.7×全目录`（预测 39.5~49.6%，误差 ≤3.7pp）。ASSOCIATION 包只按全目录
（实测 5.8%），因为小标签在各经费档上凑不出人（`LabelFitShare 0.45`）。
另外包内**从不出现重复人格**（10 894/10 894），对应 `PackDuplicateRetries 8`。
我们原来自由槽按全目录均匀抽、也不去重。

## D-34 · 掷骰可达集与战斗重试：两处与官服相反，已按语料修正

证据：`SeedOfMirror-server\.local\captures` 的 2 823 局（10 172 次掷骰、7 202 次
`EndLimtoChessBattle`、9 844 次移动）。D-18、D-26 的旧结论作废。

### 1. 可达集是"整段距离球"，不是"没去过的地方"

| 掷骰时的位置 | 语料 | 我们（修前） | 现在 |
|---|---|---|---|
| 普通房间 | 8 982/8 982 次 = `{d ≤ 点数}` 且**同段**；其中 6 784 次可达集里**含已访问房间** | 排除已访问房间 | 照抄语料 |
| 段 Boss 房 | 1 190/1 190 次 = **下一段**中 `d ≤ 点数`（不含本段） | 只允许本段 | 照抄语料 |

两条推论：

* **走回走过的房间是合法移动**：官服把已访问房间照常列进 `reachableRoomIds`。落到已访问
  房间时一律回 status 1 `EXPLORE`（453/453 样本，覆盖 NORMAL / ELITE / REST / EVENT /
  TEMPTATION / START）—— 不会再打一次、也不会再开一次包。
* 8 982 次里**没有一次**可达集全是已访问房间，所以"这一段实在无路可走"按卡死处理：退回
  本段**最近的未访问房间**（哪怕比点数远），否则玩家会被每段 30 次掷骰上限锁死。

### 2. 战斗失败只有两次重试

`EndLimtoChessBattle` 输掉时按客户端上报的 `retryCount` 分支：

| 请求 `retryCount` | 官服状态 | 样本 |
|---|---|---|
| 0 / 1 | 仍是 3 `IN_BATTLE`（`currentBattle.retryCount = rc + 1`） | 286 / 83 |
| 2 | 6 `END_FAIL` | 30 |

我们原来是 `min(3, map.maxRetry)`，多给了一次；那张表的 `maxRetry`（=30）是**布局**重试预算，
不是战斗重试。现在固定 `MaxBattleRetries = 2`。

### 未修（记录）

官服 `EndBattle` 带 `isGiveUp: true` 时**不结束本局**（仍是 status 3，138 次样本），由随后的
`GiveUpLimtoChess` 收尾（status 7）；我们现在直接置 7。差别只在这一个中间态。

## D-35 · 卡包剩下的残差（按可见度排序）

1. **房间内等级相关性**：语料一房里只有 3.7% 是"6 个包同等级"（55% 两种、39% 三种）；
   我们逐包独立掷，实测 5.6% / 60.8% / 29.0%。逐包边际完全对齐（s1 63.7/34.5/1.8 vs
   语料 64.0/32.2/3.8），差的只是"六个包之间有点相关"这一层。按语料测过
   "房间基准等级 + 每个包偏移"（基准 53.4% 零偏移、±1 38.2%），但该模型会把段边际抹平
   （s1 的 g3 从 3% 涨到 5.6%），比现在更差，所以取了独立掷。
2. **ASSOCIATION 的额外 `LABEL` 槽**：语料 3 人格槽的联盟包里 47.5% 是 1 个 `LABEL` 槽、
   44.6% 是 2 个、7.9% 是 3 个（`AffiliationSlotChanceBySegment` 的 0.3 每槽再补）；我们恒为
   1 个。客户端只按 dials 显示"至少 1 张"，所以只影响高亮槽位数量，不影响卡本身。
3. **自由槽的联盟标签命中**：语料 5.8%，我们 6.7%（131 次开包的样本，n=120）。
4. **EGO 阶小样本偏差**：等级 1 实测 48.9/51.1（表 63/36）、等级 6 实测 50/50（表 56/43）——
   每个等级只有 4~71 张卡，还在抽样噪声内；表本身来自 17 933 张卡。
5. **`room.packGrade`**：语料里它永远等于某个包的等级（min 52% / max 33% / 区间内 15%），
   我们取第一个包的等级；哪个包当"代表"没有更多证据。

## D-36 · 自定义人格（Lethe mod）进入图式构筑 —— 已闭环

**现象**：装了带自定义人格的 mod 后，手选/默认"直接编成"里带了自定义人格，点开始必弹
59021，进不去图式构筑（`StartLimtoChess` 的 `startPersonalityIds` 里出现 `104970` 这类
非官方 id）。

**根因**：客户端 `LimtoCatalog.BuildLive` 从 **live** 的 `StaticDataManager._personalityList.list`
建表（Lethe 把 `<mod>/custom_limbus_data/personality/*.json` 追加进静态表），
`LimtoScenarioStartScreen` 的默认直编（`BuildDirectPicks`）和手选都会带上它们；而服务端
`LimtoEngine.StartAsync` 只用 `schema-craft-catalog.json`（官方 197 行）查 id，查不到就返回
`unknown personality`。另外 `SinnerOf(id)=id/100%100` 对自定义 id 不成立（`104970→49`，
真实 `characterId=4`），只放宽校验会让它掉槽/错位。

**修法**（v0.1.1）：
- 新增 `CustomPersonalityIndex`：扫描 `<MOD_FILES_DIR>/Lethe/mods/<mod>/custom_limbus_data/personality/**/*.json`，
  跳过 `DISABLED_`/`FULLDISABLED_`/缺依赖 mod 与 `excludedFilesList`，取 `id`、`characterId`、
  `rank`、`season`、`updatedDate`、`skillKeywordList`、`associationList`；官方 id 优先，同 id 先到先得。
  根目录依次取 `LIMTO_MODS_DIR`/`LimtoModsDir` → `LocalPaths.ModFilesDir/Lethe/mods` →
  `LocalPaths.GameDir/BepInEx/plugins/Lethe/mods` → contentRoot 上两级猜测。
- 自定义人格定价按客户端 `LimtoCatalog.AssignValueTiers/TableCost` 公式复刻：dials 的
  `LimtoCatalog` 组（`SeasonStartDates` / `CostBySeasonRank3` / `CostDeltaByRank` /
  `RegularCostDelta` / `MinCost` / `MaxCost` / `LcbCost`）；与官方目录全量对账 197/197 一致。
  自定义人格缺省 `updatedDate=0` → 桶 0（base 3），缺省 `season=0` 按 regular 再 −1。
- `StartAsync` 统一解析（官方优先、自定义次之）后再做手动编队校验（4 人 / 预算 6 / topcost
  6 最多 1 / 同一罪人不得重复）；`BuildRoster` 按解析出的 `characterId` 归槽，基础 EGO 仍发
  官方 `20N01`；事件 KEYWORD 同步与 SwapAffiliation 用自定义人格的
  `skillKeywordList`/`associationList`（此前只认官方表）。
- **不做**：自动编队（`RollLimtoChessAutoSelect`）仍只从官方目录抽；卡包/精英奖励/事件招募
  池不投放自定义人格；不支持自定义 EGO。服务端进程内只加载一次 mods 目录，装/卸 mod 后需
  重启服务端；进行中的局若卸载 mod，客户端报表/单位查找会因 live 目录缺该人格而失败。
- 验证：`dotnet test` 63/63（新增 11 条：解析/跳过/成本全量对账/开局归槽/预算/同罪人/未知/整局）；
  `tools/limto_smoke.py --start-ids 10101,10201,10301,104970` 可跑手编自定义人格整局冒烟。
