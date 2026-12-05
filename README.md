# 图式构筑（SchemaCraft / Limtochess）服务端插件

给 [PortableLethe](https://github.com/HZBHZB1234/PortableLethe) 的 OpenLethe 单机服务端做的
DLL 插件：把游戏里**图式构筑**模式的 15 个 `/api/*LimtoChess*` 端点实现出来，让玩家在本机
私服里能正常游玩该模式。

服务端原本没有任何 Limto 路由（`StaticRoutes.cs` 94 条里 0 条），客户端一调即 404 并进入
`resync` 死循环 —— 所以这不是"增强"，是"补齐"。

## 现状

| 部分 | 状态 |
|---|---|
| wire 契约（15 组 Req/Res + 全部 DTO） | ✅ 已从反编译 + 抓包双向锁定，见 `docs/WIRE-CONTRACT.md` |
| 生成器规范（地图/掷骰/卡包/奖励） | ✅ 参数来自静态表；几何/分布按 **791 张真机地图 + 9472 次掷骰** 校准，见 `docs/GENERATOR-SPEC.md` §7 |
| 引擎（建局/掷骰/移动/战斗/构筑/领奖） | ✅ 15 个操作全部实现，整局可打通（测试驱动到终态并领奖） |
| 插件外壳（IPlugin + 15 路由） | ✅ 对真实宿主编译通过，`tools/pack.ps1` 出三文件部署包 |
| 校准与门禁（真机分布对比） | ✅ `data/calibration.json` + 4 项分布门禁（17 测试全绿） |

## 测试\n\n`powershell\ndotnet test tests\\LimtoSchemaCraft.Tests\n`\n\n17 项：地图结构不变量（每项 300 张）、同 seed 可重放、整局打通、seq/重复开局/\n区段奖励专用端点等状态机约束、以及 4 项**真机分布门禁**。\n\n分布基线来自本机抓包语料，由 `tools/limto_calibrate.py` 离线产出到\n`data/calibration.json`（**只在测试里使用**，插件运行时不读它、也不分发语料）。\n没有语料的机器上该工具干净退出（exit 0），门禁测试自动 skip。\n\n## 组成

```
src/LimtoSchemaCraft.Core/    纯逻辑引擎，零外部依赖（不引用 OpenLethe 任何程序集）
src/LimtoSchemaCraft.Plugin/  IPlugin 外壳：15 个路由 + 信封 + 状态持久化
tests/                        xunit：可重放地图、seq 不变量、pending 分派、结算公式、分布门禁
tools/                        抓包语料 → 统计校准（Python，stdlib only）
docs/                         契约、生成器规范、漂移记录
data/calibration.json         语料聚合基线（数据，不是代码常量）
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

把 `artifacts/plugin/` 整个目录拷到服务端内容根下的 `plugins\limto-schemacraft\`：

```
<OpenLethe content root>/
  plugins/
    limto-schemacraft/
      plugin.json
      OpenLethe.LimtoSchemaCraft.dll
```

服务端启动时 `PluginLoader` 会加载它并把 15 条路由挂在 `app.Run()` 之前。
加载失败只写 `logs/plugins/limto-schemacraft.log` 并跳过，不影响其它功能。

`tools/install.ps1` 做这件事。

## 配置

插件读环境变量（与宿主一致的就用宿主的）：

| 变量 | 默认 | 用途 |
|---|---|---|
| `STATIC_DATA_DIR` | `<contentRoot>/static` | 静态表根；插件读 `StaticData/static-data/schema-craft*/` |
| `LIMTO_DATA_DIR` | `<contentRoot>/data/limto` | 局状态与记录（单用户、JSON、原子写） |
| `LIMTO_UNLOCK_ENTRANCE` | `1` | 是否在 `LoadUserDataAll` 之外自行兜底解锁（默认不需要，见下） |

入口门槛不需要插件处理：客户端要求解锁码 110，而宿主 `LoadUserDataAll` 的
`userUnlockCodeList` 来自 `static-data/unlockcode/` 全表，其中已含 110。

## 许可与边界

- 本仓库**不含**任何游戏 DLL、游戏资源或静态数据表；静态数据在运行时从玩家本机安装读取。
- **不含**抓包语料；`tools/` 只按路径读本机语料做离线统计，语料不存在时干净跳过。
- 生成器按官方**公开在静态表里的参数**实现 + 用语料做统计校准；官方服务端算法不在客户端
  二进制里，因此这里是"分布不可区分"，不是逐位复刻 —— 详见 `docs/GENERATOR-SPEC.md`。
