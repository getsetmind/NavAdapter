namespace NavAdapter;

internal sealed class Localization
{
    public static readonly string[] Codes = ["ja", "en", "zh"];
    public static readonly string[] Names = ["日本語", "English", "简体中文"];
    internal static readonly Dictionary<string, (string English, string Chinese)> Translations = new()
    {
        ["設定"] = ("Settings", "设置"),
        ["表示言語"] = ("Display language", "显示语言"),
        ["vnavmesh が未ロードのときは Navex 単独で動かす"] = ("Use Navex alone when vnavmesh is not loaded", "未加载 vnavmesh 时单独使用 Navex"),
        ["vnavmesh をロードすると、呼び出し元ごとの設定に戻ります。"] = ("Loading vnavmesh restores routing by caller.", "加载 vnavmesh 后将恢复各调用方的路由设置。"),
        ["Navex 単独で動作中"] = ("Running on Navex alone", "仅使用 Navex"),
        ["IPC を登録できませんでした。設定から再試行できます。"] = ("IPC registration failed. Retry in Settings.", "IPC 注册失败，请在设置中重试。"),
        ["Navex が未ロードです。"] = ("Navex is not loaded.", "未加载 Navex。"),
        ["ナビゲーションは無効です。"] = ("Navigation is inactive.", "导航未启用。"),
        ["依頼を受けると呼び出し元が表示されます。"] = ("Callers appear after their first request.", "收到请求后将显示调用方。"),
        ["個別設定をすべて解除しますか？ 単独モードは維持されます。"] = ("Clear all overrides and keep standalone mode enabled?", "清除所有单独设置并保留独立模式？"),
        ["Navex 受理  {0} 件      拒否  {1} 件"] = ("Accepted by Navex  {0}      Rejected  {1}", "Navex 已接受  {0} 次      拒绝  {1} 次"),
        ["計算中  {0} 件      Navex 採用  {1} 件      失敗  {2} 件"] = ("Pending  {0}      Navex paths used  {1}      Failed  {2}", "计算中  {0}      采用 Navex  {1} 次      失败  {2} 次"),
        ["直近の失敗理由    {0}"] = ("Last failure    {0}", "上次失败原因    {0}"),
        ["座標または距離が無効です"] = ("Invalid coordinates or range", "坐标或距离无效"),
        ["別の移動が進行中です"] = ("Another move is in progress", "另一移动正在进行中"),
        ["振り分け"] = ("Routing", "路由"),
        ["診断"] = ("Diagnostics", "诊断"),
        ["確認中"] = ("Checking", "检查中"),
        ["未読込"] = ("Not loaded", "未加载"),
        ["準備完了"] = ("Ready", "已就绪"),
        ["未準備"] = ("Not ready", "未就绪"),
        ["対象外"] = ("N/A", "不适用"),
        ["取得失敗"] = ("Unavailable", "获取失败"),
        ["Navex 地上"] = ("Navex ground", "Navex 地面"),
        ["Navex 飛行"] = ("Navex flight", "Navex 飞行"),
        ["振り分けを開始できません。実行先と互換機能の設定を確認してください。"] = ("Routing unavailable. Check the engine and compatibility settings.", "无法启用路由，请检查导航引擎和兼容设置。"),
        ["振り分け有効"] = ("Routing enabled", "路由已启用"),
        ["既定の vnavmesh を使用"] = ("Using vnavmesh by default", "默认使用 vnavmesh"),
        ["設定を保存できませんでした。"] = ("Could not save settings.", "无法保存设置。"),
        ["再試行"] = ("Retry", "重试"),
        ["既定のエンジン"] = ("Default engine", "默认引擎"),
        ["既定に戻す"] = ("Reset routing", "重置路由"),
        ["呼び出し元"] = ("Caller", "调用方"),
        ["エンジン"] = ("Engine", "引擎"),
        ["移動モード"] = ("Move mode", "移动模式"),
        ["自動騎乗"] = ("Auto-mount", "自动骑乘"),
        ["呼び出し元を追加して、エンジンを選択してください。"] = ("Add a caller and choose an engine.", "请添加调用方并选择引擎。"),
        ["＋ 呼び出し元を手動追加"] = ("+ Add caller manually", "＋ 手动添加调用方"),
        ["プラグイン名で検索"] = ("Search by plugin name", "按插件名称搜索"),
        ["インストール済みのプラグインから選択"] = ("Choose an installed plugin", "选择已安装的插件"),
        ["個別設定をすべて解除し、既定を vnavmesh に戻しますか？"] = ("Clear all overrides and restore vnavmesh as the default?", "清除所有单独设置并将默认引擎恢复为 vnavmesh？"),
        ["戻す"] = ("Reset", "重置"),
        ["キャンセル"] = ("Cancel", "取消"),
        ["個別に Navex を選択してください。"] = ("Select Navex for this caller.", "请为此调用方选择 Navex。"),
        ["これまでの依頼は経路計算のみです。"] = ("Only path requests have been detected.", "目前仅检测到寻路请求。"),
        ["SimpleMove の移動依頼を検知すると設定できます。"] = ("Available after the first SimpleMove request.", "检测到 SimpleMove 移动请求后即可设置。"),
        ["一覧から削除"] = ("Remove from list", "从列表移除"),
        ["{0} の個別設定と検知履歴を削除しますか？"] = ("Remove settings and detected activity for {0}?", "删除 {0} 的单独设置和检测记录？"),
        ["次に依頼を検知すると、既定の設定で再表示されます。"] = ("The next request will add this caller back with default settings.", "下次检测到请求时将按默认设置重新显示。"),
        ["削除"] = ("Remove", "删除"),
        ["直近の受理先    {0}"] = ("Last accepted by    {0}", "最近接收方    {0}"),
        ["Navex 受理  {0} 件      vnavmesh に切り替え  {1} 件"] = ("Accepted by Navex  {0}      Fallbacks to vnavmesh  {1}", "Navex 已接受  {0} 次      回退至 vnavmesh  {1} 次"),
        ["直近の切り替え理由    {0}"] = ("Last fallback reason    {0}", "上次回退原因    {0}"),
        ["経路計算のみ"] = ("Path requests only", "仅寻路"),
        ["計算中  {0} 件      Navex 採用  {1} 件      vnavmesh に切り替え  {2} 件"] = ("Pending  {0}      Navex paths used  {1}      Fallbacks to vnavmesh  {2}", "计算中  {0}      采用 Navex  {1} 次      回退至 vnavmesh  {2} 次"),
        ["直近の Navex 経路取得時間    {0}"] = ("Last Navex path latency    {0}", "上次 Navex 寻路耗时    {0}"),
        ["IPC 呼び出し  {0} 回      再利用  {1} 回      再利用率  {2}"] = ("IPC calls  {0}      Reused  {1}      Reuse rate  {2}", "IPC 调用  {0} 次      复用  {1} 次      复用率  {2}"),
        ["プラグインの再読み込みで集計がリセットされます。"] = ("Reloading the plugin resets these counters.", "重新加载插件后，统计数据将清零。"),
        ["なし"] = ("None", "无"),
        ["既定"] = ("Default", "默认"),
        ["自動"] = ("Auto", "自动"),
        ["地上"] = ("Ground", "地面"),
        ["飛行"] = ("Flight", "飞行"),
        ["Hybrid"] = ("Hybrid", "混合"),
        ["待機中"] = ("Idle", "待命"),
        ["受理済み"] = ("Accepted", "已接受"),
        ["経路を計算中"] = ("Planning", "正在寻路"),
        ["一時停止中"] = ("Paused", "已暂停"),
        ["移動中"] = ("Moving", "移动中"),
        ["終了処理中"] = ("Finishing", "即将结束"),
        ["地上移動中"] = ("Walking", "地面移动中"),
        ["ジャンプ中"] = ("Jumping", "跳跃中"),
        ["降下中"] = ("Descending", "下降中"),
        ["離陸中"] = ("Taking off", "起飞中"),
        ["飛行中"] = ("Flying", "飞行中"),
        ["着陸中"] = ("Landing", "降落中"),
        ["潜水中"] = ("Diving", "潜水中"),
        ["入水中"] = ("Entering water", "入水中"),
        ["浮上中"] = ("Surfacing", "上浮中"),
        ["地図の準備中"] = ("Map not ready", "地图尚未就绪"),
        ["Navex が経路計算を受理できませんでした"] = ("Navex rejected the path request", "Navex 未接受寻路请求"),
        ["計算開始時の通信エラー"] = ("IPC error starting the path request", "发起寻路请求时通信失败"),
        ["30秒でタイムアウト"] = ("Timed out after 30 seconds", "等待 30 秒后超时"),
        ["経路が不完全、または座標が無効"] = ("Incomplete path or invalid coordinates", "路径不完整或坐标无效"),
        ["Navex が移動を受理できませんでした"] = ("Navex rejected the move", "Navex 未接受移动请求"),
        ["移動前の通信エラー"] = ("IPC error before moving", "移动前通信失败"),
        ["移動エンジンと NavAdapter は呼び出し元に指定できません。"] = ("Navigation engines and NavAdapter cannot be callers.", "不能将导航引擎或 NavAdapter 设为调用方。"),
        ["比較"] = ("Compare", "对比"),
        ["経路比較"] = ("Compare routes", "路线对比"),
        ["目的地で位置を記録し、出発点に戻って地上か飛行を選びます。キャラクターは移動しません。"] = ("Mark the goal, return to the start and choose ground or flight. This only calculates paths.", "在目的地记录位置，返回起点后选择地面或飞行。仅计算路线，不会移动角色。"),
        ["目的地を記録"] = ("Mark goal", "记录目的地"),
        ["試行回数"] = ("Rounds", "测试轮数"),
        ["次のエリアの準備時間"] = ("Time to readiness in the next zone", "下个区域的就绪时间"),
        ["計測を停止"] = ("Stop benchmark", "停止测试"),
        ["結果と CSV の保存先をチャットに表示します。"] = ("Chat shows results and the CSV location.", "结果和 CSV 保存位置会显示在聊天窗口中。"),
        ["表示言語を変更しました。"] = ("Display language updated.", "已更改显示语言。"),
    };

    public int Index { get; }
    internal static readonly string[] Engines = ["vnavmesh", "Navex", "MTR", "NavReborn", "Ariadne"];
    public string[] Choices { get; }
    public string[] Modes { get; }

    public Localization(string? code)
    {
        Index = Math.Max(0, Array.IndexOf(Codes, code));
        Choices = [Text("既定"), .. Engines];
        Modes = [Text("自動"), Text("地上"), Text("飛行"), Text("Hybrid")];
    }

    public string Text(string source)
    {
        if (Index == 0 || !Translations.TryGetValue(source, out var pair)) return source;
        return Index == 1 ? pair.English : pair.Chinese;
    }
}
