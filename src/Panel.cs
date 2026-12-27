using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace NavAdapter;

public sealed partial class Plugin
{
    private enum Page { Routes, Diagnostics, Benchmark, Settings }
    private Page page;
    private Localization locale;
    private bool windowOpen, saveFailed, rowsDirty = true;
    private long nextRefresh;
    private string[] rows = [];
    private string[] installed = [];
    private string search = "";
    private string nativeStatus = "確認中", groundStatus = "確認中", flightStatus = "確認中";
    private static readonly Vector4 Blue = new(.38f, .72f, 1, 1);
    private static readonly Vector4 Green = new(.37f, .86f, .65f, 1);
    private static readonly Vector4 Amber = new(1, .75f, .37f, 1);
    private static readonly Vector4 Muted = new(.68f, .73f, .81f, 1);
    private string T(string text) => locale.Text(text);

    private void OpenPreferences()
    {
        OpenSettings();
        page = Page.Settings;
    }

    private void SetLanguage(string code)
    {
        locale = new(code);
        config.Language = Localization.Codes[locale.Index];
        SaveSettings();
    }

    private void DrawPreferences()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(T("表示言語"));
        int selected = locale.Index;
        for (int i = 0; i < Localization.Names.Length; i++)
            if (ImGui.RadioButton(Localization.Names[i], selected == i) && selected != i)
                SetLanguage(Localization.Codes[i]);
        ImGui.Spacing();
        ImGui.Separator();
        bool allow = config.Standalone;
        if (ImGui.Checkbox(T("vnavmesh が未ロードのときは Navex 単独で動かす"), ref allow))
        {
            config.Standalone = allow;
            if (allow) config.Disabled = false;
            ApplySettings();
        }
        ImGui.TextDisabled(T("vnavmesh をロードすると、呼び出し元ごとの設定に戻ります。"));
        if (attachFailed && ImGui.Button(T("再試行"))) ApplySettings();
    }

    private void OpenSettings()
    {
        windowOpen = true;
        page = Page.Routes;
        rowsDirty = true;
        nextRefresh = 0;
    }

    // Only query readiness while the window is open. Never request plan waypoints here.
    private void RefreshPanel()
    {
        nextRefresh = Environment.TickCount64 + 1000;
        static string Ready(bool loaded, FrameFlag flag)
        {
            if (!loaded) return "未読込";
            try { return flag.Get() ? "準備完了" : "未準備"; }
            catch (Exception) { return "取得失敗"; }
        }
        bool loaded = Loaded("Navex");
        nativeStatus = Loaded("vnavmesh") && hostReady != null
            ? NativeStatus() : Ready(Loaded("vnavmesh"), transport.Native);
        string NativeStatus()
        {
            try { return hostReady!() ? "準備完了" : "未準備"; }
            catch { return "取得失敗"; }
        }
        groundStatus = Ready(loaded, transport.Ground);
        flightStatus = Ready(loaded, transport.Flight);
        if (groundStatus == "準備完了" && flightStatus == "未準備" && Ready(loaded, transport.FlightSupported) == "未準備")
            flightStatus = "対象外";
    }

    private void Draw()
    {
        if (!windowOpen) return;
        float scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize(new Vector2(680, 396) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(585, 320) * scale, new Vector2(10000));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 12) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 5) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 8) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 6) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.068f, .089f, .125f, 1));
        ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(.10f, .13f, .18f, 1));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new Vector4(.12f, .19f, .28f, 1));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.18f, .24f, .32f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.16f, .38f, .62f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.1f, .32f, .55f, 1));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.14f, .18f, .24f, 1));
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, new Vector4(.16f, .2f, .265f, 1));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Blue);
        bool visible = ImGui.Begin("NavAdapter", ref windowOpen, ImGuiWindowFlags.NoCollapse);
        try
        {
            if (!visible) return;
            DrawHeader(scale);
            ImGui.Separator();
            ImGui.TextColored(Blue, router?.OtherMove ?? T(moves.Activity));
            ImGui.SameLine();
            if (bench.Active) ImGui.TextUnformatted(bench.Status);
            else if (moves.CurrentMove is { } active) ImGui.TextUnformatted(active);
            else if (attachFailed) ImGui.TextColored(Amber, T("IPC を登録できませんでした。設定から再試行できます。"));
            else if (NavexOnly) ImGui.TextColored(Green, config.Standalone ? T("Navex 単独で動作中") : T("終了処理中"));
            else if (!enabled && config.Standalone && groundStatus == "未読込") ImGui.TextColored(Amber, T("Navex が未ロードです。"));
            else if (Requested && !enabled) ImGui.TextColored(Amber, T("振り分けを開始できません。実行先と互換機能の設定を確認してください。"));
            else if (!enabled && nativeStatus == "未読込") ImGui.TextDisabled(T("ナビゲーションは無効です。"));
            else ImGui.TextDisabled(enabled ? T("振り分け有効") : T("既定の vnavmesh を使用"));
            ImGui.Separator();
            if (saveFailed)
            {
                ImGui.TextColored(Amber, T("設定を保存できませんでした。"));
                ImGui.SameLine();
                if (ImGui.Button(T("再試行"))) ApplySettings();
            }
            if (page == Page.Settings) DrawPreferences();
            else if (page == Page.Benchmark) DrawBenchmark();
            else if (page == Page.Diagnostics)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 4) * scale);
                try { DrawDiagnostics(); }
                finally { ImGui.PopStyleVar(); }
            }
            else DrawRoutes(scale);
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleColor(10);
            ImGui.PopStyleVar(5);
        }
    }

    private void DrawHeader(float scale)
    {
        float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.22f, .48f, .8f, .17f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.22f, .48f, .8f, .28f));
        Tab(T("振り分け"), Page.Routes, scale);
        ImGui.SameLine(0, 4 * scale);
        Tab(T("診断"), Page.Diagnostics, scale);
        ImGui.SameLine(0, 4 * scale);
        Tab(T("比較"), Page.Benchmark, scale);
        ImGui.SameLine(0, 4 * scale);
        Tab(T("設定"), Page.Settings, scale);
        float start = right - (standalone ? 3 : 5) * ImGui.GetStyle().ItemSpacing.X
            - (standalone ? 0 : ImGui.CalcTextSize("vnavmesh").X + ImGui.CalcTextSize(T(nativeStatus)).X)
            - ImGui.CalcTextSize(T("Navex 地上")).X - ImGui.CalcTextSize(T(groundStatus)).X
            - ImGui.CalcTextSize(T("Navex 飛行")).X - ImGui.CalcTextSize(T(flightStatus)).X;
        float end = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X;
        if (start >= end + 16 * scale)
        {
            ImGui.SameLine(start);
            ImGui.AlignTextToFramePadding();
        }
        if (!standalone)
        {
            Readiness("vnavmesh", nativeStatus);
            ImGui.SameLine();
        }
        Readiness(T("Navex 地上"), groundStatus);
        ImGui.SameLine();
        Readiness(T("Navex 飛行"), flightStatus);
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar(2);
    }

    private void Tab(string label, Page value, float scale)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, page == value ? Blue : Muted);
        if (ImGui.Button(label)) page = value;
        ImGui.PopStyleColor();
        if (page != value) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y - scale),
            new Vector2(max.X, max.Y - scale), ImGui.GetColorU32(Blue), 2 * scale);
    }

    private void Readiness(string name, string status)
    {
        ImGui.TextUnformatted(name);
        ImGui.SameLine();
        ImGui.TextColored(status switch { "準備完了" => Green, "対象外" => Muted, _ => Amber }, T(status));
    }

    private static bool Select(string id, string[] labels, ref int selected, float width = -1)
    {
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo(id, labels[selected])) return false;
        int old = selected;
        for (int i = 0; i < labels.Length; i++)
            if (ImGui.Selectable(labels[i], i == selected)) selected = i;
        ImGui.EndCombo();
        return old != selected;
    }

    private void DrawRoutes(float scale)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("既定のエンジン"));
        ImGui.SameLine();
        int engine = (int)config.DefaultEngine;
        if (NavexOnly) ImGui.TextUnformatted("Navex");
        else if (Select("##default", Localization.Engines, ref engine, 165 * scale))
        {
            config.DefaultEngine = (Engine)engine;
            config.Disabled = false;
            ApplySettings();
        }
        ImGui.SameLine();
        float resetWidth = 116 * scale;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - resetWidth));
        if (ImGui.Button(T("既定に戻す"), new Vector2(resetWidth, 0))) ImGui.OpenPopup("reset");
        if (rowsDirty)
        {
            installed = pi.InstalledPlugins.Select(p => p.InternalName)
                .Where(CallerUsage.IsCaller)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            rows = config.Routes.Keys.Concat(config.Movement.Keys).Select(k => installed.FirstOrDefault(n =>
                    n.Equals(k, StringComparison.OrdinalIgnoreCase)) ?? k)
                .Concat(usage.Names)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            rowsDirty = false;
        }
        if (ImGui.BeginTable("routes", 5, ImGuiTableFlags.BordersInner | ImGuiTableFlags.RowBg |
            ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn(T("呼び出し元"), ImGuiTableColumnFlags.WidthStretch, 1.45f);
            ImGui.TableSetupColumn(T("エンジン"), ImGuiTableColumnFlags.WidthStretch, 1.15f);
            ImGui.TableSetupColumn(T("移動モード"), ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn(T("自動騎乗"), ImGuiTableColumnFlags.WidthFixed, 75 * scale);
            ImGui.TableSetupColumn("##remove", ImGuiTableColumnFlags.WidthFixed, 28 * scale);
            ImGui.TableHeadersRow();
            foreach (string name in rows) DrawRow(name);
            ImGui.EndTable();
        }
        if (rows.Length == 0) ImGui.TextDisabled(standalone ? T("依頼を受けると呼び出し元が表示されます。")
            : T("呼び出し元を追加して、エンジンを選択してください。"));
        if (ImGui.Button(T("＋ 呼び出し元を手動追加")))
        {
            rowsDirty = true;
            search = "";
            ImGui.OpenPopup("addCaller");
        }
        if (ImGui.BeginPopup("addCaller"))
        {
            ImGui.SetNextItemWidth(270 * scale);
            ImGui.InputTextWithHint("##search", T("プラグイン名で検索"), ref search, 96);
            ImGui.TextDisabled(T("インストール済みのプラグインから選択"));
            ImGui.BeginChild("names", new Vector2(285, 180) * scale);
            foreach (var name in installed)
            {
                if (rows.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    !name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ImGui.Selectable(name)) continue;
                config.Routes[name.ToLowerInvariant()] = config.DefaultEngine;
                config.Disabled = false;
                ApplySettings();
                ImGui.CloseCurrentPopup();
                break;
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }
        if (ImGui.BeginPopup("reset"))
        {
            ImGui.TextUnformatted(standalone ? T("個別設定をすべて解除しますか？ 単独モードは維持されます。")
                : T("個別設定をすべて解除し、既定を vnavmesh に戻しますか？"));
            if (ImGui.Button(T("戻す")))
            {
                config.Routes.Clear();
                config.Movement.Clear();
                config.DefaultEngine = Engine.Vnavmesh;
                ApplySettings();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button(T("キャンセル"))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private void DrawRow(string name)
    {
        string key = name.ToLowerInvariant();
        ImGui.PushID(key);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(name);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(name);
        ImGui.TableNextColumn();
        int choice = config.Routes.TryGetValue(key, out var selected) ? (int)selected + 1 : 0;
        if (NavexOnly) ImGui.TextUnformatted("Navex");
        else if (Select("##engine", locale.Choices, ref choice))
        {
            if (choice == 0) config.Routes.Remove(key);
            else config.Routes[key] = (Engine)(choice - 1);
            config.Disabled = false;
            config.Movement.Remove(key);
            ApplySettings();
        }
        ImGui.TableNextColumn();
        if (!usage.CanConfigureMove(key, NavexOnly || choice == 2))
        {
            ImGui.TextDisabled("—");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(!NavexOnly && choice != 2 ? T("個別に Navex を選択してください。")
                    : usage[key] == IpcUsage.Pathfind ? T("これまでの依頼は経路計算のみです。")
                    : T("SimpleMove の移動依頼を検知すると設定できます。"));
            ImGui.TableNextColumn();
            ImGui.TextDisabled("—");
        }
        else
        {
            MoveOptions rule = default;
            if (config.Movement.TryGetValue(key, out string? value))
                MoveOptions.TryParse(value.Split(' '), out rule);
            int mode = (int)rule.Mode;
            bool edit = Select("##mode", locale.Modes, ref mode);
            bool ground = (Travel)mode == Travel.Ground;
            bool mount = !ground && rule.Mount;
            ImGui.TableNextColumn();
            if (ground) ImGui.TextDisabled("—");
            else edit |= ImGui.Checkbox("##mount", ref mount);
            if (edit)
            {
                config.Movement[key] = new MoveOptions((Travel)mode, mount).ToString();
                ApplySettings();
            }
        }
        ImGui.TableNextColumn();
        if (ImGui.Button("×##remove", new Vector2(-1, 0))) ImGui.OpenPopup("removeCaller");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("一覧から削除"));
        if (ImGui.BeginPopup("removeCaller"))
        {
            ImGui.TextUnformatted(string.Format(T("{0} の個別設定と検知履歴を削除しますか？"), name));
            ImGui.TextDisabled(T("次に依頼を検知すると、既定の設定で再表示されます。"));
            if (ImGui.Button(T("削除")))
            {
                RemoveCaller(key);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button(T("キャンセル"))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    // Dispatch on the next framework tick. Drawing the panel never starts movement.
    private string[]? benchRequest;
    private string[] benchSummary = [];
    private int repetitions = 10;

    private void DrawBenchmark()
    {
        ImGui.Spacing();
        ImGui.TextColored(Blue, T("経路比較"));
        ImGui.TextWrapped(T("目的地で位置を記録し、出発点に戻って地上か飛行を選びます。キャラクターは移動しません。"));
        if (!bench.Active)
        {
            if (ImGui.Button(T("目的地を記録"))) benchRequest = ["mark"];
            if (markedGoal is { } goal)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted($"#{goal.Zone}   {goal.Position.X:F2}   {goal.Position.Y:F2}   {goal.Position.Z:F2}");
            }
            ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
            ImGui.SliderInt(T("試行回数"), ref repetitions, 1, 50);
            if (ImGui.Button(T("地上"))) benchRequest = ["ground", "mark", repetitions.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            ImGui.SameLine();
            if (ImGui.Button(T("飛行"))) benchRequest = ["flight", "mark", repetitions.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            ImGui.Spacing();
            ImGui.TextColored(Blue, T("次のエリアの準備時間"));
            if (ImGui.Button(T("地上") + "##ready")) benchRequest = ["ready", "ground"];
            ImGui.SameLine();
            if (ImGui.Button(T("飛行") + "##ready")) benchRequest = ["ready", "flight"];
        }
        else if (ImGui.Button(T("計測を停止"))) benchRequest = ["stop"];
        ImGui.Separator();
        if (bench.Active) ImGui.TextUnformatted(bench.Status);
        else foreach (var line in benchSummary) ImGui.TextUnformatted(line);
        ImGui.TextDisabled(T("結果と CSV の保存先をチャットに表示します。"));
    }

    private void DrawDiagnostics()
    {
        ImGui.TextUnformatted($"MTR  {backends.Mtr}     NavReborn  {backends.NavReborn}     Ariadne  {backends.Ariadne}");
        ImGui.TextUnformatted($"MTR  {queries.Successes}    NavReborn / Ariadne  {direct.Successes}");
        int requests = moves.InfoReads + moves.InfoReuses;
        string reuse = requests == 0 ? "—" : $"{100d * moves.InfoReuses / requests:F1}%";
        ImGui.TextColored(Blue, standalone ? "SimpleMove  /  Path.MoveTo" : "SimpleMove");
        ImGui.TextUnformatted(string.Format(T("直近の受理先    {0}"), moves.LastAccepted ?? "—"));
        ImGui.TextUnformatted(standalone
            ? string.Format(T("Navex 受理  {0} 件      拒否  {1} 件"), moves.Accepted, moves.Rejections)
            : string.Format(T("Navex 受理  {0} 件      vnavmesh に切り替え  {1} 件"), moves.Accepted, moves.Fallbacks));
        if (moves.LastFallback is { } moveReason)
            ImGui.TextUnformatted(string.Format(T(standalone ? "直近の失敗理由    {0}" : "直近の切り替え理由    {0}"), T(moveReason)));
        ImGui.Separator();
        ImGui.TextColored(Blue, T("経路計算のみ"));
        ImGui.TextUnformatted(standalone
            ? string.Format(T("計算中  {0} 件      Navex 採用  {1} 件      失敗  {2} 件"), planner.Count, planner.Successes, planner.Failures)
            : string.Format(T("計算中  {0} 件      Navex 採用  {1} 件      vnavmesh に切り替え  {2} 件"), planner.Count, planner.Successes, planner.Fallbacks));
        if (planner.LastFallback is { } planReason)
            ImGui.TextUnformatted(string.Format(T(standalone ? "直近の失敗理由    {0}" : "直近の切り替え理由    {0}"), T(planReason)));
        string elapsed = planner.LastElapsedMs is long ms ? $"{ms} ms" : "—";
        ImGui.TextUnformatted(string.Format(T("直近の Navex 経路取得時間    {0}"), elapsed));
        ImGui.Separator();
        ImGui.TextColored(Blue, "SimpleMove  /  Plan.GetInfo");
        ImGui.TextUnformatted(string.Format(T("IPC 呼び出し  {0} 回      再利用  {1} 回      再利用率  {2}"), moves.InfoReads, moves.InfoReuses, reuse));
        ImGui.TextDisabled(T("プラグインの再読み込みで集計がリセットされます。"));
    }
}
