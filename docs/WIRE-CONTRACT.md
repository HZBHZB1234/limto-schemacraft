# Wire 契约：图式构筑（Limtochess）15 端点

双源锁定：

- **反编译**（字段名/类型）：`il2csharp/out/limbus-live/live20261126/Assembly-CSharp/Server/`
  的 `ReqPacket_*LimtoChess*` / `ResPacket_*LimtoChess*` / `LimtoChess*.cs`（构建 1.120.0）
- **抓包**（实际在线形状）：`.local/captures/**/events.jsonl`（2669 份 run，含 785 张完整地图；
  现役构建 1.120.1）

两者不一致时**以抓包为准**（DTO 缺字段但线上确实在传的，本文件单列"仅抓包可见"）。

## 0. 信封

与镜牢同构，六个键：

```json
{"serverInfo":{"version":"product"},"state":"ok","updated":{...},
 "result":{...},"synchronized":{"version":1132,"noticeList":[],"mailContentList":[]},
 "packetId":<n>}
```

- 宿主 `PacketRouting.PacketId` 恒 67，客户端不读该值 → **无需按构建注入 packetId**。
- 图式构筑特有内容全在 `result`；`updated` 是通用增量（`isInitialized/mailList/missionList/...`）。
- `GetLimtoChessInfo` 在无进行中局时 `result` **不含 `run`**。

## 1. 端点与形状

`seq` 是局内单调序号：请求 `seq` == 当前 `state.seq`，成功后 `state.seq += 1` 随回包带回。

| # | 路由 | 请求字段 | 回包 `result` 字段 |
|---|---|---|---|
| 1 | `/api/GetLimtoChessInfo` | `runningId` | `run?` `record` `startPersonalitySelect` `autoSelectPreview` `autoSelectChanceLeft` `autoSelectBonusCount` `bossClearList` |
| 2 | `/api/RollLimtoChessAutoSelect` | `runningId` | `autoSelectPreview` `autoSelectChanceLeft` `autoSelectBonusCount` |
| 3 | `/api/StartLimtoChess` | `runningId` `startPersonalityIds` `isAutoSelect` `deckId` | `run` |
| 4 | `/api/RollLimtoChessDice` | `runningId` `seq` | `state` `revealedRooms` `map` `vision` |
| 5 | `/api/MoveLimtoChessRoom` | `runningId` `seq` `roomId` | `state` `map` `vision` |
| 6 | `/api/EndLimtoChessBattle` | `runningId` `seq` `isWin` `mpList` `damageList` `formationOrder` `retryCount` `isGiveUp` `danteAbilityUsageLogs` `abnormalityLogs` | `state` |
| 7 | `/api/SelectLimtoChessChoice` | `runningId` `seq` `kind` `selectedIndexes` `shardIndexes` `targetSinnerIds` `targetGiftIds` `cardIndex` `rosterDropSinnerIds` | `state` `map` `vision` |
| 8 | `/api/SelectLimtoChessSectionBossReward` | `runningId` `seq` `giftIndex` `optionIndex` `targetGiftIds` `targetSinnerIds` `cardIndex` `rosterDropSinnerIds` `packSinnerId` | `state` |
| 9 | `/api/SelectLimtoChessTemptation` | `runningId` `seq` `isAccept` `slotIndex` `isEgoOverwrite` `rosterDropSinnerIds` | `state` `map` `vision` |
| 10 | `/api/UseLimtoChessUniversalShard` | `runningId` `seq` `targetSinnerId` | `state` |
| 11 | `/api/RerollLimtoChessPack` | `runningId` `seq` `index` | `state` |
| 12 | `/api/RerollLimtoChessPackCard` | `runningId` `seq` `cardIndex`（`-1`/`uint.MaxValue` = 全部） | `state` |
| 13 | `/api/GiveUpLimtoChess` | `runningId` `seq` | `state` |
| 14 | `/api/GetLimtoChessReport` | `runningId` | `damageList` `packList` `replaceHistoryList` `completionStage` `completionMaxSyncSinnerIds` `completionEgoCompleteSinnerIds` `completionSingleKeyword` `completionSingleKeywordCount` `packStats` `rewardPreview` |
| 15 | `/api/AcquireLimtoChessReward` | `runningId` `seq` | `status` `reachedSection` `rewardList` `record` `passExp` `autoSelectBonusCount` |

## 2. DTO 字段（逐字照抄，勿改名）

### 2.1 权威局状态

```
LimtoChessRunStateView:
  seed, clientSeed, status, endedByWeeklyReset, seq, section, currentRoomId,
  visitedRoomIds[], rollCountInSection, reserveRoll, reserveRollUsedInSection,
  lastRoll{value, reachableRoomIds[]}, rerollChance, rerollCountInBattle,
  normalWinCount, eliteWinCount, bossWinCount, universalShard, isAutoSelect,
  sinners[], pending, currentBattle, temptation, gifts[], hardships[],
  choicePenalties[], rollPenalties[], finalBossKey, bossChoice{bossKey?},
  bossClearsAtStart[], bossStageUnlocked, bossDeclined, sectionBossOverrides[],
  sectionSetPoolKey, sectionSetPoolSection, sectionRerollChance, stats{rollCount}, startDate
LimtoChessRunStatus: NONE=0 EXPLORE=1 MOVE_SELECT=2 IN_BATTLE=3 CHOICE=4
                     END_CLEAR=5 END_FAIL=6 END_GIVE_UP=7
```

### 2.2 地图与视野

```
LimtoChessRunInfo:  map, state, vision
LimtoChessMapData:  rooms[], links[], startRoomId, sectionBossRoomIds[], sectionAreas[]
LimtoChessRoom:     id, section, x, y, type, enemySetId, packGrade, bonus, eliteEffects[], eventStage
LimtoChessRoomLink: a, b
LimtoChessEliteEffect: id, section
LimtoChessVisionData: rooms[]            (LimtoChessVisionRoom)
LimtoChessVisionRoom: roomId, packs[]    (LimtoChessRoomPack)
LimtoChessRoomPack:   packId, grade, personalityCards, personalityKeep, egoCards, egoKeep
LimtoChessRoomType: START NORMAL ELITE REST TEMPTATION SECTION_BOSS FINAL_BOSS EMPTY EVENT
```

`sectionAreas` **元素形状（仅抓包可见，DTO 未声明）**：

```json
{"x":5,"y":0,"width":4,"height":5,"concept":"LOOP"}
```

`concept` 可缺；`map.rooms[].(x,y)` 落在自己 section 的 rect 内。

### 2.3 待选（`state.pending`）

DTO 声明与线上并集的差：

| 字段 | DTO | 线上 | 说明 |
|---|---|---|---|
| `kind` `roomId` `selectCount` `egoSelectCount` `packLabel` `cards` `roomPacks` `offerIndexes` `shownIndexes` `slotRerollCounts` `cardSlots` `giftIds` `rewardOptions` `universalShardUseCount` `eventId` `eventOptions` `eventPick` | ✔ | ✔ | |
| `packDraw` | ✘ | ✔ | 与 `LimtoChessRoomPack` 同形，`PACK` 用 |
| `cardSlotRerollCost` | ✘ | ✔ | int，`PACK` 用 |
| `rerolledOutCards` | ✘ | ✔ | 重抽掉的卡 |

真机样例（1.120.0/1.120.1）：

```jsonc
// PACK_OFFER   selectCount 恒 1，roomPacks 6 个，offerIndexes/shownIndexes 各 3
{"kind":"PACK_OFFER","roomId":4,"selectCount":1,
 "roomPacks":[{"packId":101,"grade":1,"personalityCards":3,"personalityKeep":1,"egoCards":2,"egoKeep":1}, ...],
 "offerIndexes":[5,3,1],"shownIndexes":[5,3,1]}

// PACK         selectCount ∈ {2,3} 且含 EGO 槽
{"kind":"PACK","roomId":4,"selectCount":2,"egoSelectCount":1,
 "packLabel":{"packId":101,"grade":1},
 "cards":[{"cardType":"PERSONALITY","id":10502,"sinnerId":5,"sync":1}, ...,
          {"cardType":"EGO","id":20205,"sinnerId":2}],
 "packDraw":{"packIndex":0,"personalityCards":3,"personalityKeep":1,"egoCards":2,"egoKeep":1},
 "cardSlotRerollCost":1,
 "cardSlots":[{"kind":"LABEL"},{"kind":"LABEL"},{"kind":"LABEL"},{"kind":"EGO"},{"kind":"EGO"}]}

// REST
{"kind":"REST","roomId":6,"selectCount":1,
 "rewardOptions":[{"type":"REROLL_CHANCE","amount":2},
                  {"type":"SYNC_UP","targetCount":1,"amount":1,"maxTargetSync":2},
                  {"type":"FREE_ROLL","amount":1}]}

// EVENT
{"kind":"EVENT","roomId":4,"selectCount":1,"eventId":4,
 "eventOptions":[{"hardship":{"axis":"hp","percent":7.5}},
                 {"hardship":{"axis":"dmg","percent":20}}, {}]}

// SECTION_BOSS_REWARD   ← 必须走专用端点，不能塞进 SelectLimtoChessChoice
{"kind":"SECTION_BOSS_REWARD","roomId":9,"selectCount":1,"giftIds":[],
 "rewardOptions":[{"type":"REROLL_CHANCE","amount":3,
                   "pack":{"kind":"SINNER","minGrade":2,"maxGrade":3}},
                  {"type":"SYNC_UP","targetCount":1,"amount":1,"maxTargetSync":2,
                   "pack":{"kind":"RANDOM","minGrade":1,"maxGrade":3}}]}

// ELITE_REWARD
{"kind":"ELITE_REWARD","roomId":8,"selectCount":1,
 "rewardOptions":[{"type":"CHANGE_PERSONALITY","cards":[{"cardType":"PERSONALITY","id":10907,"sinnerId":9,"sync":1}, ...]},
                  {"type":"NEW_PERSONALITY","cards":[...]},
                  {"type":"SHARD","targetCount":1,"amount":3},
                  {"type":"SKIP"}]}
```

```
LimtoChessChoiceKind:    PACK REST PACK_OFFER SECTION_BOSS_REWARD ELITE_REWARD EVENT
LimtoChessCardType:      PERSONALITY EGO
LimtoChessRewardOptionType: MP_RECOVER REROLL_CHANCE SYNC_UP FREE_ROLL GIFT_ENHANCE
                            CHANGE_PERSONALITY NEW_PERSONALITY SHARD UNIVERSAL_SHARD SKIP
LimtoChessRewardOption:  type, targetCount, amount, maxTargetSync, cards[], pack
LimtoChessRewardPack:    kind(RANDOM|SINNER), minGrade, maxGrade
LimtoChessPackCard:      cardType, id, sinnerId, sync
LimtoChessPackCardSlot:  kind, isRerolled, isNoCandidate
LimtoChessPackLabel:     packId, grade
LimtoChessEliteEffect / Hardship: {id,section} / {eventId, axis, percent}
LimtoChessEventOptionView: blockReason, missingBossKeys[], hardship, skipPenalty
LimtoChessEventPick:       optionIndex, kind, ids[], keys[], keyword
LimtoChessSkipPenaltyPreview: kind, count, amount, targetSinnerIds[]
LimtoChessTemptation:      roomId, type, slots[], mpChange
LimtoChessTemptationSlot:  kind(EMPTY_SINNER|JOINED_SINNER|ANY_SINNER), rollCost, cards[]
LimtoChessCurrentBattle:   roomId, roomType, eliteEffects[], retryCount
LimtoChessGiftSlot:        giftId, enhance
LimtoChessChoicePenalty:   eventId, kind, count, amount, isConsumed, targetSinnerIds[], targetSeed
LimtoChessRollPenalty:     section, id, value
LimtoChessSinnerSlot:      sinnerId, personalityId, sync, isOwned, mp, shard, shardInSync, egos[], order
LimtoChessEgoSlot:         egoId, level
LimtoChessBossChoice:      eventId
LimtoChessBossClear:       bossKey, count, state(ENCOUNTER|CLEAR)
LimtoChessSectionBossOverride: section, bossKey
LimtoChessRunStats:        rollCount
LimtoChessStartPersonalitySelect: manualBudget, manualMaxCount, manualTopCost,
                                  manualTopCostMaxCount, autoBudget, autoMaxCount
LimtoChessAutoSelectPreview: personalityIds[], decks[] (deckId, personalityIds[], rolledAt)
LimtoChessRecordData:      playCount, clearCount, bestSection
LimtoChessDamageReport:    personalityId, dealtDamage, takenDamage, egoDamage,
                           killCount, clashWinCount, clashCount
LimtoChessDamageSummary:   同上 + battleCount
LimtoChessMpReport:        sinnerId, mp
LimtoChessFormationOrder:  sinnerId, order
LimtoChessPackSummary:     packId, grade, personalityCount, egoCount
LimtoChessPackStats:       joinCount, replaceCount, egoEquipCount, egoReplaceCount,
                           universalShardGained, rerollChanceSpent
LimtoChessReplaceHistory:  sinnerId, cardType, fromId, toId
LimtoChessPassExpResult:   battleExp, bonusExp, acquiredExp, weeklyExp, weeklyLimit
LimtoChessRewardPreview:   rewardList[] (Element), passExp
```

复用宿主的共享类型：`Element{type,id,num,tags}``、`DanteAbilityUsedLogFormat{abilityId,count}`、
`AbnormalityUnlockInformationFormat{id,k,s[],p[],ps[]}`、
`PartResistFormat{id,atrr[],atkr[]}`。

## 3. 错误语义

| 码 | 含义 | 触发 |
|---|---|---|
| 59016 | 无进行中局 | 写请求而 `run == null` |
| 59017 | `seq` 不一致 | 请求 seq ≠ 当前 state.seq |
| 59018 | 已有进行中局 | `StartLimtoChess` 时 `run != null` |
| 59021 | 当前状态不可执行 | 例：`MOVE_SELECT` 时发 `EndLimtoChessBattle` |

客户端 `OnError` 对写操作统一置 `resync=true` → 自动 `GetLimtoChessInfo` 重拉，
**绝不重放原写请求**。因此服务端宁可返回业务错误让客户端 resync，也不要静默错位。

## 4. 真机实测的事实（用于裁定实现）

| 事实 | 数值 |
|---|---|
| `PACK_OFFER.offerIndexes` 长度 | **恒 3**（7087 次） |
| `PACK.selectCount` | ∈ {2 (7992), 3 (1925)}；`egoSelectCount` 单独给 |
| `shardIndexes ⊆ selectedIndexes` | 455/455 |
| 单局请求数 | 9–179，常见 ~60 |
| 掷骰 `lastRoll.value` | 1: 25.2% / 2: 37.9% / 3: 36.9%（n=9350）→ **不等于** `faces` 字面分布（见 GENERATOR-SPEC §4） |
| `sectionBossRoomIds` | 长度 5，每段一个 |
| 起始 `startRoomId` | 0（房间 id 全局 0..N-1） |

---

## 附：响应形状以 `data/wire-schema.json` 为准（机器可校验）

上面各节是"每个端点该有什么"的散文描述；**真正的判据**是
`data/wire-schema.json`（`tools/limto_wireschema.py` 从 51 981 条真机响应里挖出来）：
它对 **15 个端点 / 229 个对象路径**记录官方实际发出过的**字段集合**，
并标出该路径是否出现过空数组、是否为 nullable。

`tests/LimtoSchemaConformanceTests.cs` 把插件完整打一局（覆盖全部 15 个端点），
把每个响应序列化后**逐字段**对账这张表：出现表外字段即失败，字段类型不符即失败。
它已经抓到并修掉了 8 处"看起来合理但官方从不发"的东西：

| 曾被我方多发 | 官方事实 |
|---|---|
| `state.seed` | 官方不发 seed（`clientSeed` 单发） |
| `state.choicePenalties` | `PenaltyEnabled=false`，从不出现 |
| `room.bonus` / `room.eliteEffects` / `room.eventStage` | 房间上只有 8 个字段 |
| Roll/Move 响应带 `map` / `vision` | 只有选择类响应带 |
| `sinners[].egos` 恒存在（空数组） | 为空时**整个字段省略** |
| `currentBattle.retryCount` 新战斗即有 | 首次战斗不发，重试后才发 |
| `start` 时 `vision.rooms` 非空 | 开局 `vision` 只有 `rooms: []` |
| 段推进后 `rollPenalties` 残留 | 换段即清空 |

维护方式：游戏更新后重跑 `python tools/limto_wireschema.py`，diff 结论写进 DRIFT。
