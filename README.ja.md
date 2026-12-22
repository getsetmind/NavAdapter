# NavAdapter

[English](README.md) · [日本語](README.ja.md) · [简体中文](README.zh-CN.md)

vnavmesh 対応プラグインから Navex を使うための Dalamud プラグインです。

[Releases](https://github.com/getsetmind/NavAdapter/releases) · [IPC coverage](docs/compatibility.md) · [MIT](LICENSE) · [getsetmind plugins](https://github.com/getsetmind/DalamudPlugins)

## インストール

```text
https://repo.adrift.jp/public/pluginmaster.json
```

1. [Navex](https://github.com/AtmoOmen/Navex/releases) を別途導入します。
2. Dalamud の設定で「試験的機能」からカスタムプラグインリポジトリを開き、下の URL を追加して有効化・保存します。
3. プラグインインストーラーで **NavAdapter** を導入し、`/navadapter settings` から「vnavmesh が未ロードのときは Navex 単独で動かす」をオンにします。
4. 移動が終わったら vnavmesh を無効にし、`/navadapter status` で `mode=standalone` と `gates=26` を確認します。

![NavAdapter](assets/settings-ja.png)

両方のエンジンをロードすると呼び出し元ごとに振り分けられます。両方で地図生成が走る場合があります。`/navadapter set Lifestream navex` で Lifestream に Navex を優先します。`/navadapter standalone off` は個別設定を残して単独モードを解除します。

単独モードは検証対象の36個中26個の IPC に対応します。Lifestream の無人島 NPC 移動など、vnavmesh 本体のロードを確認する処理は利用できません。まず短距離で試してください。外部ツールの使用にはアカウント上のリスクがあります。

[Build & contribute](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [Notices](THIRD_PARTY_NOTICES.md) · [Security](SECURITY.md)
