# NavAdapter

[English](README.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

将 vnavmesh 客户端的寻路和 SimpleMove 请求按调用方分配给 vnavmesh、Navex、MappingTheRealm（MTR）、NavReborn 或 Ariadne。

## 对比导航引擎

用 `/navadapter bench ui` 打开「对比」，在目的地记录位置，返回起点后选择地面或飞行。所有引擎使用相同坐标，计算失败时不会转交给其他引擎。结果和 CSV 保存位置会显示在聊天窗口中。仅在路线对比后明确运行 `/navadapter bench move navreborn` 等命令才会开始实际移动。[测试说明](docs/benchmark.md)

用 `/navadapter navreborn` 更改默认引擎，用 `/navadapter set DalamudMCP ariadne` 为单个调用方设置引擎。禁用 vnavmesh 后可通过 `/mtr vnavipc on` 启用 MTR 兼容模式并与 Navex 配合使用。请避免同时启用多个兼容层。

[Releases](https://github.com/getsetmind/NavAdapter/releases) · [IPC coverage](docs/compatibility.md) · [MIT](LICENSE) · [getsetmind plugins](https://github.com/getsetmind/DalamudPlugins)

## 安装 Navex 独立模式

```text
https://repo.adrift.jp/public/pluginmaster.json
```

1. 单独安装 [Navex](https://github.com/AtmoOmen/Navex/releases)。
2. 在 Dalamud 设置的实验性功能中打开自定义插件仓库，添加下方地址，启用并保存。
3. 使用插件安装器安装 **NavAdapter**，打开 `/navadapter settings`，勾选“未加载 vnavmesh 时单独使用 Navex”。
4. 移动结束后禁用 vnavmesh，使用 `/navadapter status` 确认 `mode=standalone` 和 `gates=26`。

![NavAdapter](assets/settings-zh.png)

同时加载两个引擎时，可为每个调用方选择引擎。两个引擎都可能生成地图。使用 `/navadapter set Lifestream navex` 让 Lifestream 优先使用 Navex。使用 `/navadapter standalone off` 可保留设置并关闭独立模式。

独立模式支持测试版本中36个 IPC 的26个。需要确认 vnavmesh 已加载的功能（例如 Lifestream 无人岛 NPC 导航）无法使用。请先测试短距离路线。使用第三方工具可能给游戏账号带来风险。

[Build & contribute](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [Notices](THIRD_PARTY_NOTICES.md) · [Security](SECURITY.md)
