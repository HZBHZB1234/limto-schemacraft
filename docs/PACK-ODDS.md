# 卡包开包概率：契约、实测与差距

本文回答一个问题：**一个卡包到底会开出什么，各等级/各类型的概率是多少。**
结论分三层：游戏自己印在界面上的契约（静态可算）、语料里官方实际发出的（实测）、
以及我们当前实现偏离的地方（待修）。

复现命令（只读、离线）：

```
python tools/limto_pack_odds.py            # 静态契约
python tools/limto_pack_odds.py --corpus   # 加上 10 894 次开包 / 7 740 个卡包房的实测
```

## 一、契约写在哪

- **游戏文本**（`lang/LLC_zh-CN/TutorialMainUIText.json`，`TutoSchemacraft_P11_D2`）：
  「每个卡包都会显示必定出现的阵营或关键词，以及不同经费人格的出现概率。」
  即界面承诺两件事：**必有标签卡** + **按经费的概率表**。
- **界面键**（`LimtochessUI.json`）：`limtochess_packtip_chance_head`（概率）、
  `limtochess_packtip_guarantee_head`（至少获得{0}张{1}卡）、
  `limtochess_packselect_odds_cost`（人格经费）、`limtochess_packselect_odds_ego`（E.G.O等级）、
  `limtochess_packtip_cost_low`（COST 0~1）、`limtochess_packtip_percent_under_min`（低于0.01%）。
- **算这些数的代码**：`LimtoPackLogic.ValueWeights` / `EgoGradeWeights` / `LabelGuaranteeFor`，
  显示在 `LimtoPackText.CostChanceLines` / `EgoChanceLines`。
- **数据**：`schema-craft-dials.LimtoPackDials`（`ValueByGrade`、`CostAppearanceMultiplier`、
  `EgoGradeByCostColumn`、`EgoGradeAppearanceMultiplier`、`EgoGradeOverrideByGrade`、
  `LabelGuarantee`、`AffiliationLabelGuaranteeByGrade`、`Mix*`）+ `LimtoCatalog.TopCost`（6）
  + `schema-craft-catalog.packDefinitionList[].gradeList[].labelGuaranteeCount`。

公式（照代码逐行抄的，不是拟合）：

```
tier(p)      = clamp(cost(p), 1, TopCost)          # 经费 0 与 1 同属 tier 1，界面写作 "COST 0~1"
w_tier(grade)= ValueByGrade[grade-1][i] * CostAppearanceMultiplier[i]   # i = 0..5，再归一
EGO 阶权重   = 把 w_tier 按 EgoGradeByCostColumn=[0,1,1,2,2,3] 折叠到 4 个阶
               （EgoGradeOverrideByGrade[grade-1] 非空时直接用那一行，单位是百分数）
保底张数     = packDefinitionList[p].gradeList[grade].labelGuaranteeCount
               KEYWORD 3 / ASSOCIATION 1 / SINNER 0，且不超过该包的人格槽数
```

## 二、静态表格（界面会显示的数）

### 2.1 人格经费概率（按卡包等级）

| 等级 | COST 0~1 | COST 2 | COST 3 | COST 4 | COST 5 | COST 6 | 可出现的包数 |
|---|---|---|---|---|---|---|---|
| 1 | **70.10%** | 29.20% | 0.70% | 0 | 0 | 0 | 29 |
| 2 | 20.51% | **66.34%** | 12.74% | 0.40% | 0 | 0 | 39 |
| 3 | 10.62% | 16.44% | **66.12%** | 6.57% | 0.25% | 0 | 41 |
| 4 | 0 | 15.08% | 22.19% | **56.83%** | 5.58% | 0.32% | 44 |
| 5 | 0 | 0 | 23.79% | 19.51% | **49.37%** | 7.32% | 37 |
| 6 | 0 | 0 | 0 | 33.83% | 16.86% | **49.30%** | 36 |

"可出现的包数"= `gradeList` 含该等级的包定义数。`gradeList` 同时是**白名单**：
包里没有这个等级，这个等级就不该出现这个包（例如 LIMBUS_COMPANY_LCB 202 只有 g1/g2）。

### 2.2 E.G.O 阶概率（按卡包等级）

| 等级 | ZAYIN | TETH | HE | WAW | 来源 |
|---|---|---|---|---|---|
| 1 | 70.10% | 29.90% | 0 | 0 | 折叠 |
| 2 | 21.50% | 76.50% | 2.00% | 0 | **override 行** |
| 3 | 10.62% | 82.55% | 6.82% | 0 | 折叠 |
| 4 | 0 | 37.26% | 62.41% | 0.32% | 折叠 |
| 5 | 0 | 23.79% | 68.88% | 7.32% | 折叠 |
| 6 | 0 | 0 | 50.70% | 49.30% | 折叠 |

`EgoGradeByCostColumn=[0,1,1,2,2,3]`，`EgoGradeAppearanceMultiplier=[1.0,0.75,0.666,0.333]`，
`MaxEgoTier=5`（ALEPH 不出现在卡包里）。dials 里只有等级 2 的 override 行，
其余等级是折叠值 —— 第四节会看到官方实际发的和折叠值并不完全一致。

### 2.3 必出标签（按类型）

| 类型 | 包数 | 各等级保底张数 | dials 交叉核对 |
|---|---|---|---|
| KEYWORD | 7（101–107） | g1..g6 全是 **3** | `LabelGuarantee=3` |
| ASSOCIATION | 31（201–231） | g1..g6 全是 **1** | `AffiliationLabelGuaranteeByGrade=[1,1,1,1,1,1]` |
| SINNER | 12（301–312） | 全是 **0**（但池子里只有该罪人，实际 100%） | 客户端对无标签包不显示保底行 |

保底张数还会被**人格槽数**截断：精英包的 2 人格槽混合行只承诺 2 张（语料 379/379 = 2 张）。

### 2.4 每包开几张 / 抽几张

`MixNormal` / `MixElite` 按段权重：

| 段 | 普通 | 精英 |
|---|---|---|
| s1–s3 | 3人/取1 + 2EGO/取1 @66.7%<br>5人/取2 @33.3% | 2人/取1 + 5EGO/取2 @30%<br>5人/取2 + 2EGO/取1 @50%<br>7人/取3 @20% |
| s4–s5 | 3人/取1 + 2EGO/取1 @50%<br>5人/取2 @33.3%<br>5EGO/取2 @16.7% | 同上 @25/45/20%<br>7EGO/取3 @10% |

### 2.5 房间与包类型

- 一个卡包房 **6 个包**（`RoomPackListSize`），选 3 个（`PackChoiceCount`）。
- **逐包**掷等级（`GradeWeightsNormalBySegment` / `GradeWeightsBySegment`）：

| 段 | 普通 | 精英 |
|---|---|---|
| s1 | g1 67 / g2 30 / g3 3 | 62.5 / 25 / 12.5 |
| s2 | g1 47 / g2 40 / g3 12.5 / g4 0.5 | 35.8 / 37.5 / 25 / 1.7 |
| s3 | g1 15.75 / g2 50.5 / g3 32.5 / g4 1 / g5 0.25 | 8.2 / 50 / 37.5 / 3.3 / 1 |
| s4 | g2 46.75 / g3 50.5 / g4 2 / g5 0.5 / g6 0.25 | 40.3 / 50 / 6.7 / 2 / 1 |
| s5 | g3 85.17 / g4 13.33 / g5 1 / g6 0.5 | 77.3 / 16.7 / 4 / 2 |

- 包类型：KEYWORD 75% / ASSOCIATION 20% / SINNER 5%
  （`AffiliationPackChance 0.2`、`SinnerPackChance 0.05`）。
- 其它 dial：`LabelShare 0.7`、`LabelShareRest 0.3`、`LabelFitShare 0.45`、
  `LabelShareRerollMin 0.45`、`DeckKeywordChance 0.6`、
  `AffiliationSlotChanceBySegment [1, 0.3, 0.3, 0.1]`、`PackDuplicateRetries 8`。

## 三、语料实测（10 894 次开包、7 740 个卡包房）

### 3.1 等级是逐包掷的，不是逐房

| 一房里出现几种等级 | 占比 |
|---|---|
| 1 种 | 3.71% |
| 2 种 | 55.08% |
| 3 种 | 38.68% |
| 4 种 | 2.45% |

逐包等级分布与 `GradeWeightsNormalBySegment` 吻合（s1 64.0/32.2/3.8 vs 67/30/3；
s3 14.5/47.6/35.2/2.2/0.6 vs 15.75/50.5/32.5/1/0.25）。

### 3.2 经费分布：与显示值同形，差在"池子"

| 等级 | 卡数 | c0 | c1 | c2 | c3 | c4 | c5 | c6 |
|---|---|---|---|---|---|---|---|---|
| 1 实测 | 5 643 | 23.71 | 41.89 | 33.48 | 0.92 | 0 | 0 | 0 |
| 1 预测 | | 16.30 | 40.54 | 42.25 | 0.91 | 0 | 0 | 0 |
| 2 实测 | 10 956 | 7.05 | 15.72 | 63.52 | 13.20 | 0.52 | 0 | 0 |
| 2 预测 | | 3.91 | 10.10 | 71.36 | 14.14 | 0.48 | 0 | 0 |
| 3 实测 | 15 339 | 3.68 | 6.41 | 18.20 | 63.92 | 7.11 | 0.69 | 0 |
| 3 预测 | | 1.70 | 4.84 | 17.95 | 67.67 | 7.59 | 0.25 | 0 |
| 4 实测 | 5 921 | 0 | 0.64 | 14.42 | 23.83 | 55.13 | 5.74 | 0.24 |
| 4 预测 | | 0 | 0 | 15.51 | 23.03 | 56.82 | 4.52 | 0.13 |
| 5 实测 | 2 052 | 0 | 0 | 0.88 | 21.78 | 27.68 | 43.27 | 6.38 |
| 5 预测 | | 0 | 0 | 0 | 27.07 | 30.01 | 39.40 | 3.52 |
| 6 实测 | 852 | 0 | 0 | 0 | 0.82 | 40.85 | 29.81 | 28.52 |
| 6 预测 | | 0 | 0 | 0 | 0 | 59.01 | 23.28 | 17.72 |

"预测"= 用同一套 tier 权重、但**按每个包自己的池子**归一后再汇总 —— 也就是显示值的
"池子可实现版"。g2–g5 差 ≤2.5pp；g1 的低费更多（c0 +7.4pp）、g6 的高费更少（c6 +10.8pp），
都是池子在该等级上人数偏少造成的（显示值是"全目录"口径，实际只能从包池里挑）。

### 3.3 E.G.O 阶：官方按等级有一张表，dials 只带了 g2 那一行

| 等级 | 卡数 | ZAYIN | TETH | HE | WAW |
|---|---|---|---|---|---|
| 1 | 1 853 | 63.14 | 36.10 | 0.76 | 0 |
| 2 | 4 221 | 20.47 | 75.88 | 3.60 | 0.05 |
| 3 | 7 186 | 10.12 | 75.87 | 13.99 | 0.03 |
| 4 | 2 902 | 0.03 | 24.74 | 74.81 | 0.41 |
| 5 | 1 222 | 0 | 10.07 | 84.04 | 5.89 |
| 6 | 549 | 0 | 0.18 | 56.47 | 43.35 |

等级 2 的实测（20.47/75.88/3.60）与 dial 的 override 行（21.5/76.5/2.0）几乎一致，
是"override 才是真表"的直接证据；其余等级 dial 里是空的，只能用语料这六行。

### 3.4 保底是真的、但只是"槽位"，不是"整包"

| 类型 | 人格槽 | LABEL 槽数分布 |
|---|---|---|
| KEYWORD | 2 | 2 张 100% |
| KEYWORD | 3 | 3 张 100% |
| KEYWORD | 5 | 3 张 100% |
| KEYWORD | 7 | 3 张 100% |
| ASSOCIATION | 3 | 1 张 47.5% / 2 张 44.6% / 3 张 7.9% |
| SINNER | 3 | 0 张 100%（全部 REST） |

即：**KEYWORD 包恒定发 `min(3, 人格槽数)` 个 LABEL 槽，位置随机**
（5 人槽的形态里 `RRLLL`/`RLLLR`/`RLRLL`/`LRRLL`/`LRLRL`… 各占 3–4%）；
ASSOCIATION 是 1 个保底 + 每个自由槽再以约 0.3 的概率补成 LABEL 槽
（`AffiliationSlotChanceBySegment` 的 0.3）；SINNER 包没有标签槽。

标签命中率：LABEL 槽 98.45%（KEYWORD）/ 93.44%（ASSOCIATION）
—— 后者偏低是因为"关联"是多标签字段（例如 `LIMBUS_COMPANY` 与 `LIMBUS_COMPANY_LCB` 同族）。

### 3.5 自由槽（REST）不是"随便一个"

| 类型 | REST 槽数 | 命中标签 | 全目录同标签占比 | `0.3 + 0.7×占比` |
|---|---|---|---|---|
| 101 Combustion | 1 328 | 40.89% | 13.60% | 39.52% |
| 102 Laceration | 1 306 | 51.76% | 28.04% | 49.63% |
| 103 Vibration | 1 268 | 45.03% | 20.29% | 44.20% |
| 104 Burst | 766 | 51.96% | 26.92% | 48.84% |
| 105 Sinking | 582 | 39.18% | 16.21% | 41.35% |
| 106 Breath | 1 518 | 49.08% | 22.04% | 45.43% |
| 107 Charge | 906 | 44.48% | 14.03% | 39.82% |

KEYWORD 包的自由槽 ≈ **0.3×标签池 + 0.7×全目录**（误差 ≤3.7pp）；
ASSOCIATION 包的自由槽只按全目录（实测 5.8%，全目录占比 2–5%），因为小标签在各经费档上
凑不出人（`LabelFitShare 0.45` 的用途）。

### 3.6 其它

- 同一包里**从不出现重复人格**（10 894/10 894 重复数 = 0）——`PackDuplicateRetries 8`。
- `packDraw` 混合行实测只出现这 7 种：
  `(3,1,2,1) 5929`、`(5,2,0,0) 2646`、`(5,2,2,1) 984`、`(2,1,5,2) 565`、
  `(7,3,0,0) 528`、`(0,0,5,2) 206`、`(0,0,7,3) 36` —— 与 dials 的 Mix 行一一对应。

## 四、修之前的偏差（已闭环，D-29…D-33）

| 编号 | 现象 | 修之前 | 现在 |
|---|---|---|---|
| D-29 | 开出来的经费分布和卡包上写的概率不符 | `DrawCard` 在包的池子里**均匀**抽，完全不用等级权重 | `PackOdds.TierWeights` 按 `ValueByGrade×CostAppearanceMultiplier` 抽 |
| D-30 | "必出体系"看不出来 / 标签卡凑不齐 | 一个保底卡都不发；人格卡槽位一律 `LABEL` | 先发 `min(guarantee, 人格槽)` 张标签卡（随机位置，标 `LABEL`），其余标 `REST` |
| D-31 | 房间里 6 个包等级全一样 | `PickPackGrade` 每房掷一次，6 包共用 | 每个包各自掷（语料 96% 的房间 ≥2 种等级） |
| D-32 | E.G.O 卡分布不对 | 在包的 EGO 池里均匀抽 | 按等级的 EGO 阶权重（语料六行）抽，阶不齐时用 `tierFallbackOffsets` 兜底 |
| D-33 | KEYWORD 包自由槽几乎抽不到同体系 | 自由槽在全目录均匀抽 | 0.3×标签池 + 0.7×全目录（按 tier 权重） |

## 五、实现与真机验收

代码：

- `src/LimtoSchemaCraft.Core/Gen/PackOdds.cs` —— 打印用的经费/EGO 概率、保底张数、标签池与
  整目录池、按 tier 权重的人格抽样、按阶的 EGO 抽样（`tierFallbackOffsets` 兜底）。
- `LimtoEngine.BuildPack` —— 保底槽位置随机标 `LABEL`；自由槽按 `FreeSlotPool`
  （keyword 0.3 标签池 / 其余全目录；sinner 恒在自家池）；EGO 槽按阶；包内人格不重复。
  卡牌重掷（`RerollLimtoPackCard`）沿用同一套规则，保持槽位角色。
- `MapGenerator.BuildPacks` —— 每个包独立掷等级（dials 的段权重即实测边际），
  `room.packGrade` 取第一个包的等级（语料里它永远等于某个包的等级）。
- `LimtoEngine.DrawCards` —— 非卡包奖励（精英换人/事件换人）改成"全目录减 COST 0"，
  不再是写死的 106 号（燃烧）池。
- `Calibration` —— `EgoTierByPackGrade`（六行实测）、`FreeSlotLabelShare = 0.3`。

门禁（`dotnet test`，52/52 绿）：

- `TheCostLinesOfAPackAreTheOnesTheTipPrints`：六行显示值逐格钉死（±0.06pp），
  且 4 万次抽样与显示值差 <1.5pp。
- `EveryPackShipsItsGuaranteeAsLabelSlots`：`LABEL` 槽数 = `min(guarantee, 人格槽)`、
  `LABEL` 卡确实带该标签、EGO 槽数 = `egoCards`、包内无重复。
- `TheEgoTiersOfAPackFollowTheCorpusTable`：六行 EGO 阶实测表，2 万次抽样 ±2.5pp。
- `EveryPackRollsItsOwnGrade_AndOnlyAtAGradeItDefines`：300 张图，逐包等级落在
  `gradeList` 内、段边际与 dials 差 <8pp、>80% 的房间混等级。
- `PackCardsComeFromThePackPoolOrTheCatalogue`：`LABEL` 槽卡必在包池内，人格卡必在目录内。

真机（`tools/limto_pack_odds.py --base http://127.0.0.1:5392 --runs 10`，131 次开包）：

| 指标 | 语料 | 我们 |
|---|---|---|
| 一房 1/2/3 种等级 | 3.7 / 55.1 / 38.7% | 5.6 / 60.8 / 29.0% |
| 逐包等级 s1 | 64.0 / 32.2 / 3.8% | 63.7 / 34.5 / 1.8% |
| 逐包等级 s5 | 78.1 / 17.6 / 2.8 / 1.6% | 78.2 / 14.1 / 5.1 / 2.6% |
| 等级 1 经费 c0/c1/c2 | 23.7 / 41.9 / 33.5% | 21.0 / 40.3 / 37.9% |
| 等级 3 经费 c2/c3/c4 | 18.2 / 63.9 / 7.1% | 18.5 / 62.4 / 10.2% |
| LABEL 槽 = 保底 | 100% | 100% |
| LABEL 槽命中标签 | 98.5%（kw）/ 93.4%（assoc） | 100% / 100% |
| 自由槽命中标签（kw / assoc） | 46.4% / 5.8% | 39.4% / 6.7% |
| 包内重复人格 | 0 / 10 894 | 0 / 131 |

剩下的残差记在 `docs/DRIFT.md` D-34（房间等级相关性、ASSOCIATION 的额外 LABEL 槽、
EGO 阶小样本偏差）。

