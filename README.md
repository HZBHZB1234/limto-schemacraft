<div align="center">

# 图式构筑（SchemaCraft / Limtochess）服务端插件

**给 PortableLethe 单机服务端补上游戏里"图式构筑"模式的 15 个端点——从 404 死循环到完整打完一局**

简体中文 · [English](README.en.md)

[![插件版本](https://img.shields.io/badge/plugin-v0.1.0-crimson)](https://github.com/HZBHZB1234/limto-schemacraft/releases/latest)
[![宿主](https://img.shields.io/badge/host-PortableLethe%20v0.1.10%20%2F%20OpenLethe%20v0.1.6-555555)](https://github.com/HZBHZB1234/PortableLethe)
![测试](https://img.shields.io/badge/tests-52%2F52-brightgreen)
![依赖](https://img.shields.io/badge/dependencies-none%20(stdlib)-blueviolet)

</div>

---

## 用途

实现了原私服服务端还未实现的图式构筑玩法，添加了15个api路由，使得你可以在私服客户端中游玩图式构筑。

## 安装

**前置条件**：已经装好 [PortableLethe](https://github.com/HZBHZB1234/PortableLethe) 并至少运行过一次私服。

1. 从 [Releases](https://github.com/HZBHZB1234/limto-schemacraft/releases/latest) 下载 `limto-schemacraft-0.1.0.zip`（84 KB，含两个 dll）
2. 在服务端插件目录下建一个子目录，把两个 dll 放进去：

```
PortableLethe\server\plugins\limto-schemacraft\
    OpenLethe.LimtoSchemaCraft.dll
    LimtoSchemaCraft.Core.dll
```

3. **重启游戏**

进入游戏后，你的图式构筑玩法应可以正常使用

## 已知差异与不保证

完整清单在 [`docs/DRIFT.md`](docs/DRIFT.md)，暂无明显问题

## 工程结构

```
src/LimtoSchemaCraft.Core/    纯逻辑引擎，零外部依赖（不引用 OpenLethe 任何程序集）
src/LimtoSchemaCraft.Plugin/  IPlugin 外壳：15 条路由 + 信封 + 状态持久化
tests/                        xunit：可重放地图、seq 不变量、pending 分派、结算公式、分布门禁
tools/                        语料 → 统计校准 / 协议 schema / 真机 HTTP 冒烟（Python，仅标准库）
data/calibration.json         语料聚合基线（数据，不是代码常量）
data/wire-schema.json         真机响应 schema（每端点每个对象路径的字段集合）
docs/                         契约、生成器规范、卡包概率、漂移记录
```

## 开发者：构建与部署

```powershell
powershell -File tools\build.ps1                 # 构建 Core + Plugin + 全部测试 + 打包
powershell -File tools\build.ps1 -SkipTest       # 只构建
powershell -File tools\build.ps1 -ServerRoot D:\path\to\PortableLethe\server\src
```

插件工程需要宿主的 `IPlugin` 契约程序集（`OpenLetheServerRoot`）。打包产物在 `artifacts/`（已 gitignore，不提交）：`limto-schemacraft-<版本>.zip` + `.sha256`。

部署（`-ServerHome` 指向 `PortableLethe\server`）：

```powershell
powershell -File tools\install.ps1 -ServerHome E:\path\to\game\PortableLethe\server
```
