# LimtoSchemaCraft v0.1.0

图式构筑（SchemaCraft / Limtochess）的服务端实现，作为 **OpenLethe / PortableLethe** 的插件运行，
让单机版能把这一局完整玩下来：随机编队、地图、掷骰、战斗、卡包、奖励、结算、报表。

## 安装

1. 服务端根目录（PortableLethe 里是 `PortableLethe\server`）下建 `plugins\limto-schemacraft\`
2. 把压缩包里的两个 dll 放进去：

```
<server home>/plugins/limto-schemacraft/
  OpenLethe.LimtoSchemaCraft.dll
  LimtoSchemaCraft.Core.dll
```

3. 重启服务端。`<server home>\logs\plugins\OpenLethe.LimtoSchemaCraft.dll.log` 里出现
   `endpoints mapped` 就是挂上了（15 条 `/api/*LimtoChess*` 路由）。

`LimtoSchemaCraft.Core.dll` 是实现 `IPlugin` 的私有依赖，日志里会有一行
"no IPlugin implementation, skipped"，正常。

可选环境变量：`STATIC_DATA_DIR`（默认 `<contentRoot>/static`）、`LIMTO_DATA_DIR`
（默认 `<contentRoot>/data/limto`，必须已存在的目录）。

## 这一版做了什么

- **15 个端点**：开局/信息/掷骰/移动/战斗/选择/诱惑/放弃/结算/领奖/报表/换人/重掷卡包/重掷卡牌。
- **地图**：五段、段间相邻、段 Boss 是本段最深、REST 紧邻 Boss、死胡同按"残枝"生成
  （度 1 占 16.6%，语料 16.2%），concept（LOOP/BRANCH/SNAKE/MAZE/TREE/CHAIN/STUBS）按权重。
- **编队**：自动编队 `sum(cost)=10` 且 4 名不同罪人（语料 1758/1758）；每个已填槽位带基础
  E.G.O（等级 3）；手选编队按 6/4/6/1 校验。
- **卡包**（这一版的重点）：
  - 开包按卡包界面打印的概率抽：`ValueByGrade × CostAppearanceMultiplier` 归一后的经费分布
    （等级 1 出 COST 0~1 70.1%、等级 3 出 COST 3 66.1% …）；
  - **必出标签**按 `gradeList[].labelGuaranteeCount` 发槽位（关键词包 3 张、联盟包 1 张、
    罪人包 0 张），位置随机，槽位类型如实标 `LABEL`/`REST`/`EGO`；
  - 自由槽 30% 回到标签池、70% 全目录；罪人包恒在自家池；
  - E.G.O 按等级的阶权重抽（ZAYIN/TETH/HE/WAW），阶不齐时按 `tierFallbackOffsets` 就近；
  - 每个包各自掷等级（一房里 96% 有两个以上等级），包只在它 `gradeList` 列出的等级出现；
  - 一个包里不重复人格。
- **掷骰**：可达集是整段的距离球（含已访问房间），只有站在段 Boss 上才跨段；输掉战斗有两次重试。
- **分布校准**：所有分布基线来自本机抓包语料（2 823 局），由 `tools/` 离线统计，
  语料不进仓库；`docs/DRIFT.md` 逐条记录"近似"和"没做"的地方。

## 验收

- `dotnet test`：52/52 通过（Debug 与 Release）。
- 真机对照（`tools/limto_pack_odds.py --base ... --runs 10`，131 次开包）：
  LABEL 槽数 100% 等于保底、标签命中 100%、包内重复 0、逐包等级边际与语料差 ≤3pp。
- 整局冒烟（`tools/limto_smoke.py`）：138 个请求跑完五段并 `END_CLEAR`。

## 边界

- 仓库**不含**任何游戏 DLL、游戏资源、静态数据表或抓包语料；静态数据在运行时从玩家本机安装读取。
- 官方服务端算法不在客户端二进制里，这里实现的是"分布不可区分"，不是逐位复刻；
  差异与残差见 `docs/DRIFT.md`（D-28、D-35 是当前清单）。
- 仅用于单机/离线环境，请自行确认与游戏服务条款的关系。

## 校验

```
sha256sum -c limto-schemacraft-0.1.0.zip.sha256
```
