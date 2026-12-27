# NavAdapter

[English](README.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

Route paths and SimpleMove requests from vnavmesh clients to vnavmesh, Navex, MappingTheRealm (MTR), NavReborn or Ariadne.

## Compare engines

Open `/navadapter bench ui`, mark the goal and return to the starting point. Choose ground or flight to compare paths without moving. All engines get the same coordinates and no fallback. Results and the CSV location appear in chat. Only an explicit command such as `/navadapter bench move navreborn` starts a movement trial. See the [benchmark guide](docs/benchmark.md).

Use `/navadapter navreborn` for the default engine or `/navadapter set DalamudMCP ariadne` for one caller. To run MTR and Navex without vnavmesh, enable MTR's compatibility mode with `/mtr vnavipc on`. Only one plugin should supply vnavmesh compatibility at a time.

[Releases](https://github.com/getsetmind/NavAdapter/releases) · [IPC coverage](docs/compatibility.md) · [MIT](LICENSE) · [getsetmind plugins](https://github.com/getsetmind/DalamudPlugins)

## Install for Navex standalone mode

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
