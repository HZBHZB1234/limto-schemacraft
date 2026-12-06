# 图式构筑（SchemaCraft / Limtochess）服务端插件

给 [PortableLethe](https://github.com/HZBHZB1234/PortableLethe) 的 OpenLethe 单机服务端做的
DLL 插件：把游戏里**图式构筑**模式的 15 个 `/api/*LimtoChess*` 端点实现出来，让玩家在本机
私服里能正常游玩该模式。

服务端原本没有任何 Limto 路由（`StaticRoutes.cs` 94 条里 0 条），客户端一调即 404 并进入
`resync` 死循环 —— 所以这不是"增强"，是"补齐"。

## 现状

| 部分 | 状态 |
|---|---|
| wire 契约（15 组 Req/Res + 全部 DTO） | ✅ 反编译 + 抓包双向锁定；并有**协议一致性测试**：把插件输出逐字段对账 51 981 条真机响应（`data/wire-schema.json`） |
| 参数来源 | ✅ `schema-craft.json` + **`schema-craft-dials.json`**（游戏自己的调参表：房间规则、卡包配方、奖励数值、掷骰经济） |
| 地图生成 | ✅ 5 段画布几何 + `SectionRules` 房间规则；几何/分布按 **791 张真机地图** 校准并门禁 |
| 掷骰 | ✅ 表驱动的均匀骰；分布与语料 **9472 次**实测一致（χ²=1.12），并门禁到 1.5pp |
| 引擎（建局/掷骰/移动/战斗/构筑/领奖） | ✅ 15 个操作全部实现，含精英奖励链、段 Boss 奖励→卡包、图式歪曲、事件两阶段、Boss 进度线 |
| 插件外壳（IPlugin + 15 路由） | ✅ 对真实宿主编译通过，`tools/pack.ps1` 出三文件部署包 |
| **真机验证** | ✅ 已在本机 OpenLethe 上跑通：插件加载 → 15 路由挂上 → HTTP 全流程整局通关（见下） |
| 校准与门禁 | ✅ `data/calibration.json` + 分布与协议门禁（**46 测试全绿**） |

### 真机验证（不是单元测试）

`tools/limto_smoke.py` 对**运行中的服务端**打真实 HTTP，像客户端一样把一整局打完：

```
info      : record play=7 best=5 bosses=2
start     : 42 rooms, seq=1, 12 sinner slots
played    : 90 steps, ended as END_CLEAR at section 5, rolls=20
chains    : SECTION_BOSS_REWARD 4 · ELITE_REWARD 2 · PACK 13 · EVENT 5 · EVENT:boss 1 · TEMPTATION 1
boss wins : normal=7 elite=2 boss=5  finalBossKey=CLEANERS
acquire   : status=END_CLEAR reached=5 reward=[ITEM 20051 x104, USERBANNER_RECORD 15 x1]
passExp   : battleExp 74 · bonusExp 30 · acquiredExp 104
OK: 97 requests, every endpoint answered, run completed.
```

`--dawdle` 会刻意在最浅的房间来回走，用来触发**图式歪曲**（实测 penalties 2）并验证
"清过的 Boss 不能重复进"（段 Boss 奖励 4 次，不是 16 次）。

## 测试

```powershell
dotnet test tests\LimtoSchemaCraft.Tests
```

32 项：地图结构不变量（每项 300 张）、同 seed 可重放、整局打通、seq/重复开局/
区段奖励专用端点等状态机约束、掷骰与卡包分布门禁、调参表确实被解析、Boss 进度线
（清 JUN → 下一局出现阶段 1 Boss 事件 → 选最终 Boss）、以及**协议一致性测试**
（整局每个响应逐字段对账真机 schema，任何"官方没发过的字段"直接失败）。

分布基线来自本机抓包语料，由 `tools/limto_calibrate.py` 离线产出到
`data/calibration.json`，协议形状由 `tools/limto_wireschema.py` 产出到
`data/wire-schema.json`（**只在测试里使用**，插件运行时不读它们、也不分发语料）。
没有语料的机器上两个工具都干净退出（exit 0），相关门禁自动 skip。

卡包开包概率（各等级/各类型、必出标签、E.G.O 阶）由 `tools/limto_pack_odds.py` 从
`LimtoPackDials` + `packDefinitionList` 静态算出，再用 `--corpus` 与语料实测对账；
契约与实测数字记在 `docs/PACK-ODDS.md`。

## 组成

```
src/LimtoSchemaCraft.Core/    纯逻辑引擎，零外部依赖（不引用 OpenLethe 任何程序集）
src/LimtoSchemaCraft.Plugin/  IPlugin 外壳：15 个路由 + 信封 + 状态持久化
tests/                        xunit：可重放地图、seq 不变量、pending 分派、结算公式、分布门禁
tools/                        抓包语料 → 统计校准 / 协议 schema / 真机 HTTP 冒烟（Python，stdlib only）
docs/                         契约、生成器规范、卡包概率（PACK-ODDS）、漂移记录
data/calibration.json         语料聚合基线（数据，不是代码常量）
data/wire-schema.json         真机响应 schema（每端点每个对象路径的字段集合），协议门禁用
```

**为什么 Core 不引用宿主**：宿主的 `HandlerContext` 是 `internal`，且插件在 collectible
`AssemblyLoadContext` 里加载 —— 与宿主程序集耦合越少越不容易被宿主重构带崩。Core 自己读
`STATIC_DATA_DIR` 下的静态表、自己序列化。

## 构建

```powershell
powershell -File tools\build.ps1            # Core + Plugin + 全部测试 + 打包
powershell -File tools\build.ps1 -SkipTest
```

插件工程需要 OpenLethe 的 `IPlugin` 契约程序集。默认路径：

```powershell
dotnet build src\LimtoSchemaCraft.Plugin -c Release -p:OpenLetheServerRoot="E:\desktop\work\PortableLethe\server\src"
```

找不到该路径时插件工程自动跳过编译（`Core` + 测试照常构建），所以本仓库在没有
PortableLethe 检出时依然可用。

## 部署

宿主按 BepInEx 语义加载插件：把 `artifacts/plugin/` 里的 dll **丢进服务端插件目录**就完成安装，
不需要清单文件。建议仍放在一个子目录里，纯粹为了好卸载（扫描是递归的）：

```
<server home>/                 ← PortableLethe\server（框架启动，插件根默认就是这里）
  plugins/
    limto-schemacraft/         ← 可选的分类子目录
      OpenLethe.LimtoSchemaCraft.dll
      LimtoSchemaCraft.Core.dll
```

服务端启动时会递归扫 `plugins\**\*.dll`，把每个 `IPlugin` 实例化并在 `app.Run()` 之前挂 15 条路由。
加载失败只写 `plugins` 所在内容根的 `logs/plugins/<dll 文件名>.log` 并跳过，不影响其它功能。
`LimtoSchemaCraft.Core.dll` 没有实现 `IPlugin`，会被记一行 "no IPlugin implementation, skipped" ——
这是正常的，它是插件的私有依赖。

`tools/install.ps1` 做这件事（`-ServerHome` 指向 `PortableLethe\server`）。

升级服务端不会带走插件：框架只替换包内文件，`plugins\`、`data\`、`logs\` 三个目录保留。

## 配置

插件读环境变量（与宿主一致的就用宿主的）：

| 变量 | 默认 | 用途 |
|---|---|---|
| `STATIC_DATA_DIR` | `<contentRoot>/static` | 静态表根；插件读 `StaticData/static-data/schema-craft*/` |
| `LIMTO_DATA_DIR` | `<contentRoot>/data/limto` | 局状态与记录（单用户、JSON、原子写；`data\` 在服务端升级时保留） |
| `LIMTO_UNLOCK_ENTRANCE` | `1` | 是否在 `LoadUserDataAll` 之外自行兜底解锁（默认不需要，见下） |

入口门槛不需要插件处理：客户端要求解锁码 110，而宿主 `LoadUserDataAll` 的
`userUnlockCodeList` 来自 `static-data/unlockcode/` 全表，其中已含 110。

## 许可与边界

- 本仓库**不含**任何游戏 DLL、游戏资源或静态数据表；静态数据在运行时从玩家本机安装读取。
- **不含**抓包语料；`tools/` 只按路径读本机语料做离线统计，语料不存在时干净跳过。
- 生成器按官方**公开在静态表里的参数**实现 + 用语料做统计校准；官方服务端算法不在客户端
  二进制里，因此这里是"分布不可区分"，不是逐位复刻 —— 详见 `docs/GENERATOR-SPEC.md`。
