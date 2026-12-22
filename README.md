# NavAdapter

[English](README.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

Use Navex with plugins that call vnavmesh.

[Releases](https://github.com/getsetmind/NavAdapter/releases) · [IPC coverage](docs/compatibility.md) · [MIT](LICENSE) · [getsetmind plugins](https://github.com/getsetmind/DalamudPlugins)

## Install

```text
https://repo.adrift.jp/public/pluginmaster.json
```

1. Install [Navex](https://github.com/AtmoOmen/Navex/releases) separately.
2. In Dalamud settings, open **Experimental → Custom Plugin Repositories**. Add the URL below, enable it and save.
3. Install **NavAdapter** from the plugin installer. Open `/navadapter settings` and enable **Use Navex alone when vnavmesh is not loaded**.
4. After movement stops, disable vnavmesh for standalone use. Check `/navadapter status` for `mode=standalone` and `gates=26`.

![NavAdapter](assets/settings-en.png)

Keeping both engines loaded enables per-plugin routing and both engines may build maps. Run `/navadapter set Lifestream navex` to prefer Navex for one caller. To disable standalone mode without clearing preferences, run `/navadapter standalone off`.

Standalone mode supports 26 of 36 tested IPC calls. Plugins that explicitly require vnavmesh to be loaded, including Lifestream's Island Sanctuary NPC route, may skip navigation. Test short routes first. Third-party tools may put your game account at risk.

[Build & contribute](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [Notices](THIRD_PARTY_NOTICES.md) · [Security](SECURITY.md)
