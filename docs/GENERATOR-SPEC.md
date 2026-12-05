# 生成器规范：地图 / 掷骰 / 卡包 / 奖励

**性质声明**：官方生成器**不在客户端二进制里**。证据：`LAYOUT_SECTION_BANDS`、`ROOM_CONTENTS`、
`PACK_COST_WEIGHTED`、`UNIFORM_FACES` 这些具名算法 id 在 564 个 `Limtochess/*.cs` 与整份
`Assembly-CSharp` 里**零引用**，只出现在静态表 `schema-craft.json` 中；客户端的
`LimtoRunFactory.CreateNew(formation, seed, encounter)` 只按**单个 encounter** 造 dev 局。

所以本插件是：**参数按静态表 + 几何/分布按 785 张真机图统计校准**。
目标是"分布不可区分（fail to reject）"，不是逐位复刻。

## 1. 参数来源（`schema-craft.json`，id=1）

```jsonc
map: {
  maxRetry: 30,
  steps: ["LAYOUT_SECTION_BANDS", "ROOM_CONTENTS"],
  sectionBands: {
    shapes: [[5,5],[6,4],[4,6],[6,5],[5,6],[7,4],[4,7],[8,3],[3,8],[7,3],[3,7],[6,6],[5,4],[4,5]],
    minOverlap: 2, maxMapWidth: 20, maxMapHeight: 11,
    nextSectionTries: 8, mapAttempts: 12, maxFailures: 60,
    concepts: [{LOOP,10},{BRANCH,10},{STUBS,4},{SNAKE,1},{MAZE,10},
               {TREE,10,minRooms:7},{CHAIN,5,minRooms:7}],
    elite: { preferredMinDepth: 2 },
    fallbackRoomTypes: ["NORMAL","ELITE","NORMAL","TEMPTATION","NO..." ]
  }
},
dice: { type: "UNIFORM_FACES", faces: [1,1,2,2,2,3,3,3], rollCountInSectionMax: 30 },
pack: { generatorType: "PACK_COST_WEIGHTED", maxGrade: 6,
        tierFallbackOffsets: [0,-1,1,-2,2,-3,3,-4,4,-5,5] },
start: { minPersonalityCount: 1, sync: 1 },
universalShard: { gainPerShard: 1 }, replaceShardRefund: { rate: 0.6, whenSyncKept: true },
hardshipTable: { hpPct: [5,7.5,10,12.5,15], dmgPct: [10,15,20,25,30] }
```

内容池（`schema-craft-catalog.json`）：`personalityList`(197，带 `cost`/`keywords`/`associations`)、
`packDefinitionList`(50，`labelKind` ∈ KEYWORD/ASSOCIATION/SINNER + `gradeList`)、
`enemySetList`(15，按 `roomType` + `sections` 分组给 `enemySetIds`)、`egoIds`(117)。

内容池（`schema-craft.json`）：`sectionBossRewardList`(4)、`sectionClearRewardList`(1)、
`restOptionList`(3)、`eliteRewardOptionList`(4)、`temptationList`(1)、`eventList`(11)、
`finalBossList`(6)、`eliteEffectList`(13)、`rollPenaltyList`(5)、`skipPenaltyList`(10)、
`identityDefenseConditions`(92)。

## 2. LAYOUT_SECTION_BANDS：由 `sectionAreas` 反推

真机 `map.sectionAreas` 把每段给成一个**矩形 + 概念**：

```json
{"x":5,"y":0,"width":4,"height":5,"concept":"LOOP"}
```

785 张图（3925 个段）统计：

| 事实 | 数值 | 对实现的约束 |
|---|---|---|
| 段数 | 5（1 例 6） | 固定 5 段 |
| `(width,height)` 取值 | 14 种形状**全部出现**，且每段分布相近 | 每段独立从 `shapes[14]` 抽 |
| 段间相邻 | 3142/3143 边相邻（共享边） | 新段必须与上一段共边；`minOverlap=2` ⇒ 共享边长 ≥ 2 |
| 画布尺寸 | bbox w∈[14,19]、h∈[10,11] | 受 `maxMapWidth=20` / `maxMapHeight=11` 约束 |
| 矩形并集面积 | **≠** bbox 面积（0% 恰好铺满） | **不是** treemap 平铺，是"在画布内摆放 5 个矩形" |
| 段内房间落点 | 99.0% 落在自己段的 rect 内 | rect 是房间坐标的容器 |

概念（`concept`）分布（479 张带 concept 的图）：

```
BRANCH 20.4%  MAZE 17.3%  LOOP 16.5%  TREE 8.6%  STUBS 6.8%  CHAIN 3.2%  SNAKE 1.9%
```

与表里的权重（LOOP10/BRANCH10/MAZE10/TREE10/STUBS4/CHAIN5/SNAKE1）**不匹配**（实测更平），
故权重需校准，或规则是按段过滤（`TREE`/`CHAIN` 有 `minRooms:7`）。

**注意**：39%（306/785）的图**完全不发 `concept`**（整张图一致），是实现可选字段。

## 3. ROOM_CONTENTS：段内房间数与房型

| 度量 | 实测（785 图 / 3925 段） |
|---|---|
| 段内房间数 | 7: 24.1% / 8: 33.8% / 9: 33.4% / 10: 8.8%（与矩形面积**无关**：area 20 与 area 36 分布相同） |
| 每段必有 | 恰 1 个 `REST`、恰 1 个 `SECTION_BOSS`（第 5 段换成 `FINAL_BOSS`） |
| `START` | 只在第 1 段，恰 1 个 |
| 房型配比 | 见下表（`NORMAL` 主导，`ELITE` ≈15%，`EVENT` 随段上移，`TEMPTATION` 仅第 3 段起） |
| 连接度 | 1:15.9% / 2:65.9% / 3:17.9% / 4:0.3%（度 ≤ 4） |

房型配比（每段，占总房间数比例）：

| 段 | NORMAL | ELITE | REST | BOSS | EVENT | TEMPTATION |
|---|---|---|---|---|---|---|
| 1 | 61.2% | — | 11.1% | 11.1% | 5.4% | — |
| 2 | 51.6% | 15.3% | 12.6% | 12.6% | 8.0% | — |
| 3 | 40.1% | 14.3% | 12.2% | 12.2% | 15.2% | 6.0% |
| 4 | 43.5% | 15.6% | 12.5% | 12.5% | 9.7% | 6.2% |
| 5 | 43.2% | 15.7% | 12.5% | 12.5%(FINAL) | 10.2% | 6.0% |

`enemySetId`：从 `catalog.enemySetList` 里 `(roomType, sections)` 命中的池**均匀抽**——
s1 `NORMAL` 恰好 6 个 id、计数 281/262/258/253（近似均匀）。
第 5 段终局 Boss 走 `finalBossList.isDefault`（`F1B02` 占 273/281）。

`packGrade`：随段单调上移（s1 `g1` 主导 → s5 `g3/g4` 主导），与 `tierFallbackOffsets` 相关，需校准。

`eliteEffects`：从 `eliteEffectList` 按 `minSegment/maxSegment` 过滤后抽，实测频率
`tough` 211 / `firststrike` 162 / `boss` 154 / `struggle` 137 / `brawl` 132 / `footwork` 122 /
`weapon` 114 / `interest` 89 / `loyalty` 88 / `brawler` 62 / `companion` 43 / `intimidate` 32 / `backer` 27。

## 4. 掷骰：**参数表不足以复现，必须校准**

`faces = [1,1,2,2,2,3,3,3]` 若按面均匀索引，应得 `P(1)=37.5% / 37.5% / 25%`。
实测 9350 次 `lastRoll.value`：**25.2% / 37.9% / 36.9%**（95% CI ≈ ±0.9pp）。

1 少了约 12pp、3 多了约 12pp —— 与字面模型**显著不符**。可能机制（待分层裁决）：
存在抬升/封顶环节、按剩余可达步数夹取、或受 `rollPenaltyList` 影响。

**P0 待办**：按 `section` / 剩余可达步数 / 是否带 `rollPenalty` 分层重算，再定机制。
在定论前实现为"表驱动 + 可替换抽样策略"，并由门禁锁定分布。

## 5. 卡包与奖励（形状已锁定）

- `PACK_OFFER`：`roomPacks` 6 个、`offerIndexes`/`shownIndexes` **恒 3 个**、`selectCount=1`。
- `PACK`：`selectCount ∈ {2,3}`（含 EGO），`egoSelectCount` 单独给；`cardSlots` 按
  LABEL/EGO 标出槽类型；`cardSlotRerollCost` 给单卡重抽价。
- `REST`：`restOptionList`(3) 全给（REROLL_CHANCE / SYNC_UP / FREE_ROLL）。
- `EVENT`：`eventList`(11) 按 `minSection/maxSection` 过滤；`eventOptions` 给 hardship 或空。
- `SECTION_BOSS_REWARD`：`sectionBossRewardList`(4) 按 section 取 `optionList` → `rewardOptions`。
- `ELITE_REWARD`：`eliteRewardOptionList`(4) → CHANGE_PERSONALITY/NEW_PERSONALITY/SHARD/SKIP。

## 6. 校准门禁

`data/calibration.json` 存语料聚合基线（数据，不是代码常量）；`tests/` 里用
`LimtoVerify` 生成 N 次后与基线比对并断言阈值：

| 度量 | 阈值 |
|---|---|
| 段间相邻 | 100% |
| 段内房间数落在观测支撑集 | 100% |
| 每段必有的房型（REST/BOSS/START） | 100% |
| 段内房间数分布 | 各类 ±2σ |
| 房型配比 | 每类 ±3pp |
| `enemySetId` 均匀性 | χ² p > 0.01 |
| 连接度分布 | 各类 ±3pp |
| 掷骰分布 | 与基线 ±1.5pp（或分层后定） |

达不成的项记入 `docs/DRIFT.md` 并注明原因，不许静默放宽阈值。

---

## 7. 校准结果（791 图 / 9472 次掷骰，`tools/limto_calibrate.py`）

> §2–§5 的早期数字来自 281 图的子集；以下是**全量**语料（416 run、791 地图、
> builds 1.120.0 ×330 + 1.120.1 ×86）的权威值，已写入 `data/calibration.json`
> 并由 `tests/CalibrationGateTests.cs` 门禁。

### 7.1 每段房间数（分section，与矩形面积无关）

| 段 | 7 | 8 | 9 | 10 |
|---|---|---|---|---|
| 1 | — | 35.1% | 30.6% | 34.3% |
| 2 | 33.9% | 28.8% | 37.3% | — |
| 3 | 22.0% | 36.5% | 32.4% | 9.1% |
| 4 | 30.0% | 33.1% | 36.7% | 0.3% |
| 5 | 34.9% | 35.3% | 29.6% | 0.3% |

### 7.2 房型（占该段总房间数；固定房型之外的抽样比）

| 段 | 固定 | 抽样比（NORMAL : ELITE : EVENT : TEMPTATION） |
|---|---|---|
| 1 | START/REST/BOSS 各 11.1% | 92.1 : — : 7.9 : — |
| 2 | REST/BOSS 各 12.4% | 69.3 : 20.4 : 10.3 : — |
| 3 | REST/BOSS 各 12.1% | 52.8 : 19.0 : 20.6 : 7.5 |
| 4 | REST/BOSS 各 12.4% | 58.2 : 20.6 : 13.5 : 7.7 |
| 5 | REST 12.6% / FINAL 12.5% | 57.0 : 21.0 : 13.8 : 8.2 |

### 7.3 连接度

`1: 16.2% / 2: 65.5% / 3: 17.9% / 4: 0.4%`（度 ≥5 从未出现）。

### 7.4 packGrade（分段）

| 段 | g1 | g2 | g3 | g4 | g5 | g6 |
|---|---|---|---|---|---|---|
| 1 | 66.1% | 30.5% | 3.3% | — | — | — |
| 2 | 46.0% | 38.9% | 14.2% | 0.8% | — | — |
| 3 | 15.4% | 48.7% | 33.9% | 1.4% | 1.5% | — |
| 4 | — | 46.1% | 49.7% | 2.9% | 0.9% | 0.4% |
| 5 | — | — | 84.0% | 13.3% | 1.6% | 1.1% |

### 7.5 画布

`15x11` 最常见（9.5%），其后 `14x11`、`17x10`、`17x11`、`16x11`；宽度 12–19、高度 9–11。

### 7.6 门禁阈值（当前）

| 度量 | 阈值 | 实测偏差 |
|---|---|---|
| 每段房间数分布 | 每类 ±5pp | ≤2pp |
| 房型抽样比 | 每类 ±6pp | ≤3pp |
| 连接度分布 | 每类 ±6pp | ≤2pp |
| 结构不变量（5 段/相邻/房型唯一/度≤4/Boss 最深/同 seed 可重放） | 100% | 0 例外 |

### 7.7 校准过程中发现并修掉的两处缺陷

1. **房间数偏高 1 间**（s2/s4/s5）：曾在「按段分布」之上再叠加「concept 最小房间数」下限，
   相当于把 concept 条件重复计算一次，把 7 房的质量推到 8 房。改为只用按段边际分布。
2. **叶子节点过少**（degree-1 只有 6.7%，应为 16.2%）：`AddExtraEdges` 把环边加到路径端点上，
   吃掉了每段仅有的两个叶子。改为**环边永不吃叶子**（`degree < 2` 的两端跳过），
   并把各 concept 的环边数上调（LOOP 2 / MAZE 3 / BRANCH 2 / TREE 2 / STUBS 1）。

---

## 8. 调参表（`schema-craft-dials.json`）—— 本文件最重要的补充

`schema-craft-dials.json` 是游戏**自己的调参表**，`LimtoMapDials` / `LimtoScenarioDials` /
`LimtoRewardDials` / `LimtoPackDials` / `LimtoMapLogic` / `LimtoEventDials` 各组里就是
那四个具名步骤**会用到但没写进二进制**的每一个数字。接入它之后，以下几项从"校准猜测"
变成"读表"：

| 逻辑 | 表里的字段 | 校验 |
|---|---|---|
| 每段房间规则 | `SectionRules`（ROOMS/ELITE/ELITE2/TEMPTATION/EVENT/BOSS_EVENT） | 类型分布门禁通过（含 s3 用"全 Boss 已清"的图对账） |
| 卡包配方 | `LimtoPackDials.MixNormal/MixElite` + `MixWeights*BySegment` | `selectCount` 落在 `{2,3}`，80.6/19.4% 与语料一致 |
| 卡包等级 | `LimtoMapDials.GradeWeights*BySegment`（6 档权重） | 等级分布门禁通过 |
| 掷骰经济 | `LimtoMapLogic.FreeRollsPerSegment = 5` | 每一次图式歪曲追加都是"该段第 6 次及以上投掷" |
| 奖励数值 | `EliteSwapChoices=3`、`EliteFragmentAmount=3`、`BossRerollAmount=3`、`RestRerollBonus=2`、`RestFreeRolls=1` | 与线上 `amount` 逐字段一致 |
| 卡包选择 | `PackKeepNormal=2` / `PackKeepElite=3`、`PackChoiceCount=3`、`RoomPackListSize=6` | `PACK.selectCount ∈ {2,3}`、`offerIndexes` 长度 3、`roomPacks` 恒 6 |
| 上限 | `MaxSync=4`、`FragmentCostBySync=[2,3,3]`、`SegmentCount=5` | 同 `UnownedSyncCap`/通行证路径 |
| Boss 进度 | `BOSS_EVENT` + `conditions` + `when: UNLOCK` | 清 JUN 后第 3 段出现阶段 1 事件房（真机 HTTP 验证过） |

### 8.1 两处"表说不通"的地方（已记录在 DRIFT）

1. **事件房数量**：`event12` 的 `chance 0.3/0.4` 预测第 1 段 0.30 个事件，289 张真机地图实测
   **0.49**。所以事件数量改用实测分布（`Calibration.EventCountBySection`），
   ELITE/TEMPTATION/BOSS_EVENT 仍然是规则驱动。
2. **诱惑代价权重**：`temptationList.slotList[].costWeightList` 在 253 次实测里**没有被使用**
   （`EMPTY_SINNER/JOINED_SINNER/ANY_SINNER` 恒为表里的基础 `rollCost` 2/1/0）。

### 8.2 掷骰：一个曾经被误判的"缺陷"

`faces = [1,1,2,2,2,3,3,3]` 是**两个 1、三个 2、三个 3** ⇒ 25/37.5/37.5%，
与语料 9472 次的 25.22/37.82/36.97% 一致（χ²=1.12，p≈0.57）。
早先的"37.5/37.5/25 与实测矛盾"是把数组数错的结论，**没有**任何偏差需要修正；
`Gen/DiceLaw.cs` 现在按表字面实现，并由 1.5pp 门禁钉死。
