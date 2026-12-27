using CraftimizerCN.Plugin;
using CraftimizerCN.Simulator;
using CraftimizerCN.Solver.Live;
using CraftimizerCN.Utils;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Numerics;

namespace CraftimizerCN.Windows;

internal sealed class CraftZeroDebug : Window
{
    private static readonly Vector4 Progress = new(.38f, .78f, 1, 1);
    private static readonly Vector4 Quality = new(1, .74f, .29f, 1);
    private static readonly Vector4 Win = new(.36f, .91f, .64f, 1);
    private static readonly Vector4 Miracle = new(.85f, .57f, 1, 1);
    private static readonly Vector4 Steady = new(.28f, .83f, .88f, 1);
    private static readonly Vector4 Mpc = new(1, .47f, .36f, 1);
    private readonly CraftZeroHistory history = new();
    private ClassJob job;
    private uint recipe;
    private int selected = -1;
    private int top = 5;
    private bool details;

    public CraftZeroDebug() : base("CraftZero · 制作分析###CraftZeroDebug", ImGuiWindowFlags.NoFocusOnAppearing)
    {
        Size = new(720, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new() { MinimumSize = new(520, 360), MaximumSize = new(2000, 1600) };
    }

    public void Begin(ClassJob classJob, uint recipeId)
    {
        job = classJob;
        recipe = recipeId;
        selected = -1;
        history.Clear();
    }

    public void Record(CraftZeroFrame frame) => history.Record(frame);
    public void Complete(CraftZeroFrame frame, CraftZeroAdvice advice) => history.Complete(frame, advice);

    public static string ActionName(int? id, ClassJob job) => id switch
    {
        CraftimizerAdapter.Steady => "宇宙稳手",
        CraftimizerAdapter.Miracle => "奇迹之材",
        int value => CraftimizerAdapter.ToAction(value)?.GetName(job) ?? "未知技能",
        _ => "—"
    };

    public override void Draw()
    {
        var points = history.Points;
        if (points.Count == 0)
        {
            ImGui.TextUnformatted("等待 CraftZero 读取制作盘面…");
            return;
        }
        ImGui.TextUnformatted($"配方 {recipe}    ·    第 {points[^1].Frame.State.StepCount + 1} 步");
        ImGui.SameLine();
        if (ImGui.SmallButton(details ? "收起调试" : "调试 · 输出头 / Top K")) details = !details;
        if (selected >= 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("跟随最新")) selected = -1;
        }
        ImGui.Spacing();
        var index = Chart();
        var point = points[index];
        var f = point.Frame;
        var s = f.State;
        var r = s.Input.Recipe;
        ImGui.TextUnformatted($"第 {s.StepCount + 1} 步    {s.Condition.Name()}    进展 {s.Progress}/{r.MaxProgress}    品质 {s.Quality}/{r.MaxQuality}");
        ImGui.TextUnformatted($"制作力 {s.CP}    耐久 {s.Durability}    奇迹之材 {f.MiracleSeconds:F1} 秒    宇宙稳手 {f.SteadyTurns} 步");
        if (point.Advice is not { } result)
        {
            ImGui.TextDisabled("该盘面暂无求解结果");
            return;
        }
        var estimate = result.Heads is { } h ? $"{h.PSuccess:P1}" : "—";
        ImGui.TextUnformatted($"推荐 {ActionName(result.Action, job)}    预估胜率 {estimate}    模拟 {result.SimsExecuted} 次    {result.ElapsedMs:F1} ms");
        if (point.IsMpc)
        {
            ImGui.SameLine();
            ImGui.TextColored(Mpc, "MPC 接管");
        }
        if (details) DrawDetails(result);
    }

    private int Chart()
    {
        var points = history.Points;
        var scale = ImGuiHelpers.GlobalScale;
        var rowHeight = Math.Max(16 * scale, ImGui.GetTextLineHeight());
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 148 * scale + 5.5f * rowHeight);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##CraftZeroGraph", size);
        var draw = ImGui.GetWindowDrawList();
        var left = origin.X + 52 * scale;
        var right = origin.X + size.X - 14 * scale;
        var y = origin.Y + 14 * scale;
        var bottom = y + 126 * scale;
        var stride = (right - left) / Math.Max(1, points.Count - 1);
        var grid = ImGui.GetColorU32(ImGuiCol.TableBorderLight);
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(ImGuiCol.FrameBg), 5 * scale);
        for (var i = 0; i <= 4; i++)
        {
            var row = bottom - (bottom - y) * i / 4;
            draw.AddLine(new(left, row), new(right, row), grid);
            draw.AddText(new(origin.X + 5 * scale, row - ImGui.GetTextLineHeight() / 2), text, $"{25 * i}%");
        }
        var index = selected >= 0 ? selected : points.Count - 1;
        var hover = ImGui.IsItemHovered();
        if (hover)
        {
            index = Math.Clamp((int)MathF.Round((ImGui.GetMousePos().X - left) / stride), 0, points.Count - 1);
            if (ImGui.IsItemClicked()) selected = index;
        }
        var cursor = left + index * stride;
        float Row(int n) => bottom + n * rowHeight;
        float LabelY(int n) => Row(n) - ImGui.GetTextLineHeight() / 2;
        draw.AddLine(new(cursor, y), new(cursor, Row(5) + 4 * scale), text);
        draw.AddText(new(origin.X + 5 * scale, LabelY(1)), text, "步数");
        draw.AddText(new(origin.X + 5 * scale, LabelY(2)), text, "球色");
        draw.AddText(new(origin.X + 5 * scale, LabelY(3)), ImGui.GetColorU32(Miracle), "奇迹");
        draw.AddText(new(origin.X + 5 * scale, LabelY(4)), ImGui.GetColorU32(Steady), "稳手");
        draw.AddText(new(origin.X + 5 * scale, LabelY(5)), ImGui.GetColorU32(Mpc), "MPC");
        var every = Math.Max(1, (int)MathF.Ceiling(27 * scale / stride));
        var radius = Math.Min(6 * scale, stride * .45f);
        for (var i = 0; i < points.Count; i++)
        {
            var x = left + stride * i;
            var p = points[i];
            var s = p.Frame.State;
            if (i % every == 0)
            {
                var label = (s.StepCount + 1).ToString();
                draw.AddText(new(x - ImGui.CalcTextSize(label).X / 2, LabelY(1)), text, label);
            }
            var color = new Vector4(.35f, .35f, .35f, 0) + s.Condition.GetColor(.24f);
            draw.AddCircleFilled(new(x, Row(2)), radius, ImGui.GetColorU32(color));
            if (p.Frame.MiracleSeconds > 0) Band(3, Miracle);
            if (p.Frame.SteadyTurns > 0) Band(4, Steady);
            if (p.IsMpc) Band(5, Mpc);

            void Band(int row, Vector4 c)
            {
                var cy = Row(row);
                var half = Math.Min(stride / 2, 14 * scale);
                draw.AddRectFilled(new(x - half, cy - 4 * scale), new(x + half, cy + 4 * scale), ImGui.GetColorU32(c));
            }
        }
        Line(Progress, static p => (float)p.Frame.State.Progress / p.Frame.State.Input.Recipe.MaxProgress);
        Line(Quality, static p => p.Frame.State.Input.Recipe.MaxQuality > 0 ?
            (float)p.Frame.State.Quality / p.Frame.State.Input.Recipe.MaxQuality : null);
        Line(Win, static p => p.Advice?.Heads?.PSuccess);

        void Line(Vector4 color, Func<CraftZeroPoint, float?> sample)
        {
            Vector2? previous = null;
            for (var i = 0; i < points.Count; i++)
            {
                if (sample(points[i]) is not float value) { previous = null; continue; }
                var pos = new Vector2(left + i * stride, bottom - (bottom - y) * Math.Clamp(value, 0, 1));
                if (previous is { } prev) draw.AddLine(prev, pos, ImGui.GetColorU32(color), 2 * scale);
                draw.AddCircleFilled(pos, (i == index ? 4 : 2) * scale, ImGui.GetColorU32(color));
                previous = pos;
            }
        }
        ImGui.TextColored(Progress, "━ 进展");
        ImGui.SameLine();
        ImGui.TextColored(Quality, "━ 品质");
        ImGui.SameLine();
        ImGui.TextColored(Win, "━ 预估胜率");
        ImGui.SameLine();
        ImGui.TextDisabled("悬停查看，点击锁定回合");
        return index;
    }

    private void DrawDetails(CraftZeroAdvice result)
    {
        ImGui.Separator();
        var m = result.Meta;
        ImGui.TextUnformatted($"{m.ModelName}  ·  {m.Encoder}  ·  {m.RulesVersion}  ·  {m.DecisionSource}  ·  {result.ValueMode}");
        ImGui.TextUnformatted($"目标品质 {m.TargetQuality}    基础进展 {m.BaseProgress}    基础品质 {m.BaseQuality}    缓存 {(m.CacheHit ? "命中" : "未命中")}");
        if (result.Heads is { } h)
        {
            ImGui.TextUnformatted($"Value {h.Value:F4}    P(success) {h.PSuccess:P2}    预计剩余 {h.RemSteps:F2} 步    预计品质 {h.ExpectedQualityRatio:P1}");
            ImGui.TextUnformatted($"Root {h.RootValue:F4}    QUB {h.Qub:F2}    SLB {h.Slb:F2}    可完工 {(h.CanFinish ? "是" : "否")}");
        }
        else ImGui.TextDisabled("当前决策未返回模型输出头");
        if (result.Candidates.Length == 0)
        {
            ImGui.TextDisabled("当前决策未返回候选动作");
            return;
        }
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        ImGui.SliderInt("Top K", ref top, 1, 38);
        using var table = ImRaii.Table("##CZCandidates", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table) return;
        ImGui.TableSetupColumn("技能");
        ImGui.TableSetupColumn("概率");
        ImGui.TableSetupColumn("先验");
        ImGui.TableSetupColumn("Q");
        ImGui.TableSetupColumn("访问");
        ImGui.TableSetupColumn("安全");
        ImGui.TableHeadersRow();
        for (var i = 0; i < Math.Min(top, result.Candidates.Length); i++)
        {
            var c = result.Candidates[i];
            ImGui.TableNextRow();
            Cell(ActionName(c.Action, job));
            Cell($"{c.Prob:P1}");
            Cell($"{c.Prior:P1}");
            Cell($"{c.QValue:F4}");
            Cell($"{c.Visits}");
            Cell(c.IsSafe ? "是" : "否");
        }
        static void Cell(string value)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(value);
        }
    }
}
