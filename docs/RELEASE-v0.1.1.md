# LimtoSchemaCraft v0.1.1

图式构筑（SchemaCraft / Limtochess）服务端插件。本版修复 **携带自定义人格（Lethe mod）时无法进入图式构筑**。

## 修复

- 手动/默认“直接编成”编队里含自定义人格时，`StartLimtoChess` 不再返回 59021
  `unknown personality`：服务端会从本机 Lethe mods 目录
  （`<MOD_FILES_DIR>/Lethe/mods/<mod>/custom_limbus_data/personality/**/*.json`）解析自定义人格的
  `characterId`、成本与关键词/阵营，按真实罪人槽位组建开局阵容。
- 自定义人格成本按客户端 `LimtoCatalog` 公式从 `schema-craft-dials` 的 `LimtoCatalog` 组计算
  （与官方目录 197/197 对账一致），手动编队的 4 人 / 预算 6 / top-cost 规则继续生效。
- 开局 roster 按自定义人格的 `characterId` 入槽并照常发官方基础 E.G.O（`20N01`，level 3）。
- 事件 KEYWORD 同步与 SwapAffiliation 使用自定义人格的 `skillKeywordList`/`associationList`。
- 新增手动编队“同一罪人两个不同人格”拒绝（客户端本来就拦，服务端补兜底）。
- mods 根目录可用 `LIMTO_MODS_DIR` 环境变量或 `LimtoModsDir` 配置覆盖。

## 限制

- 自动编队（`RollLimtoChessAutoSelect`）仍只从官方目录抽；卡包/精英奖励/事件招募池**不投放**
  自定义人格（自定义人格只作为起始人格参与本局，可被官方卡替换）。
- 不支持自定义 E.G.O。
- 自定义人格索引每个服务端进程加载一次；安装/卸载自定义人格 mod 后需重启服务端；进行中的局
  请先结算或放弃再卸载对应 mod。
- 服务端与客户端需在同一台机器（PortableLethe 的正常形态）才能看到 mods 目录，或用 `LIMTO_MODS_DIR`
  指向同一份 mods 树。

## 验证

- `dotnet test`：63/63 通过（新增 11 条自定义人格测试：扫描/跳过规则、成本公式、官方目录全量对账、
  开局归槽、预算/同罪人校验、未知 ID、带自定义人格的整局流程）。
- 手编自定义人格冒烟：
  `python tools/limto_smoke.py --base http://127.0.0.1:5180 --start-ids 10101,10201,10301,104970`
