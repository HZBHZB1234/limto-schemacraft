<div align="center">

# SchemaCraft (Limtochess) server plugin

**Adds the 15 SchemaCraft endpoints the private server was missing — from a 404 resync loop to a full clear**

[简体中文](README.md) · English

[![Plugin version](https://img.shields.io/badge/plugin-v0.1.1-crimson)](https://github.com/HZBHZB1234/limto-schemacraft/releases/latest)
[![Host](https://img.shields.io/badge/host-PortableLethe%20v0.1.10%20%2F%20OpenLethe%20v0.1.6-555555)](https://github.com/HZBHZB1234/PortableLethe)
![Tests](https://img.shields.io/badge/tests-63%2F63-brightgreen)
![Dependencies](https://img.shields.io/badge/dependencies-none%20(stdlib)-blueviolet)

</div>

---

## Purpose

Implements the SchemaCraft mode that the original private server never implemented: it adds the 15 API routes, so you can actually play SchemaCraft on your local server client.

## Custom identities (Lethe mods)

With custom-identity mods installed (`<mod>/custom_limbus_data/personality/*.json`), a manual
start formation may include a custom identity: the server resolves its real `characterId` and
client-matching cost from the local Lethe mods tree and fills the correct sinner slot. Automatic
decks and pack/event pools still use official personalities only (a custom identity is a starting
unit and can be replaced by an official card); custom E.G.O is not supported.

- Mods root defaults to `Lethe\mods` under `MOD_FILES_DIR` (the game's `BepInEx\plugins`, exported
  by PortableLethe); override with env `LIMTO_MODS_DIR` or config key `LimtoModsDir`.
- The tree is read once per server process: restart the server after installing/removing a custom
  identity mod, and finish or abandon a run before removing its mod.
- Details and limits: [`docs/DRIFT.md`](docs/DRIFT.md) D-36 (Chinese).

## Install

**Prerequisite**: [PortableLethe](https://github.com/HZBHZB1234/PortableLethe) is already installed and the private server has run at least once.

1. Download `limto-schemacraft-0.1.1.zip` (about 93 KB, two DLLs) from [Releases](https://github.com/HZBHZB1234/limto-schemacraft/releases/latest)
2. Create a subfolder under the server's plugin directory and drop both DLLs in:

```
PortableLethe\server\plugins\limto-schemacraft\
    OpenLethe.LimtoSchemaCraft.dll
    LimtoSchemaCraft.Core.dll
```

3. **Restart the game**

Once you are back in game, SchemaCraft should work normally.

## Known differences and non-guarantees

The full list lives in [`docs/DRIFT.md`](docs/DRIFT.md); no known visible issues at the moment.

## Project layout

```
src/LimtoSchemaCraft.Core/    pure logic engine, zero external dependencies (references no OpenLethe assembly)
src/LimtoSchemaCraft.Plugin/  IPlugin shell: 15 routes + envelope + state persistence
tests/                        xunit: replayable maps, seq invariants, pending dispatch, settlement formulas, distribution gates
tools/                        corpus -> statistical calibration / protocol schema / live HTTP smoke test (Python, stdlib only)
data/calibration.json         corpus aggregate baseline (data, not code constants)
data/wire-schema.json         live-response schema (key sets per endpoint and object path)
docs/                         contract, generator spec, pack odds, drift log
```

## Developer: build and deploy

```powershell
powershell -File tools\build.ps1                 # build Core + Plugin + all tests + package
powershell -File tools\build.ps1 -SkipTest       # build only
powershell -File tools\build.ps1 -ServerRoot D:\path\to\PortableLethe\server\src
```

The plugin project needs the host's `IPlugin` contract assembly (`OpenLetheServerRoot`). Packages land in `artifacts/` (gitignored, not committed): `limto-schemacraft-<version>.zip` + `.sha256`.

Deploy (`-ServerHome` points at `PortableLethe\server`):

```powershell
powershell -File tools\install.ps1 -ServerHome E:\path\to\game\PortableLethe\server
```
