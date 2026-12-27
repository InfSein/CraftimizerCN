using CraftimizerCN.Plugin;
using CraftimizerCN.Simulator;
using CraftimizerCN.Solver.Live;
using CraftimizerCN.Utils;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ActionType = CraftimizerCN.Simulator.Actions.ActionType;

namespace CraftimizerCN.Windows;

public sealed unsafe partial class SynthHelper
{
    private readonly CraftZeroSolver live = new(Service.PluginInterface.AssemblyLocation.DirectoryName);
    private readonly CraftZeroDebug debug = new();
    private bool liveEnabled;
    private string craftId = "";
    private Task<CraftZeroAdvice>? job;
    private CraftZeroFrame? frame;
    private CraftZeroAdvice? advice;
    private string? error;
    private int? observed;
    private bool afterObserve;
    private bool cosmic;
    private bool miracleUsed;
    private byte steadyMaximum;
    private int startingQuality;
    private int tier;
    private IReadOnlyList<int?>? thresholds;
    private long readAfter;
    private long nextRead;
    private float miracleSeconds;
    private byte steadyTurns;
    private DutySkills duty;

    private ActionType? LiveAction => advice?.Action is int id ? CraftZeroFrame.ToAction(id) : null;
    internal uint LiveDutyId => CraftZeroFrame.DutyId(advice?.Action);

    private readonly record struct DutySkills(bool Miracle, bool MiracleReady, byte Maximum, byte Remaining)
    {
        public static DutySkills Read()
        {
            var manager = DutyActionManager.GetInstanceIfReady();
            if (manager == null || !manager->ActionsPresent) return default;
            var result = new DutySkills();
            for (ushort i = 0; i < 2; i++)
            {
                var id = DutyActionManager.GetDutyActionId(i);
                if (id == CraftZeroFrame.MiracleId)
                    result = result with { Miracle = true, MiracleReady = manager->ActionActive[i] &&
                        (manager->MaxCharges[i] == 0 || manager->CurCharges[i] > 0) };
                else if (id == CraftZeroFrame.SteadyId)
                    result = result with { Maximum = Math.Max(manager->MaxCharges[i], manager->CurCharges[i]),
                        Remaining = manager->ActionActive[i] ? manager->CurCharges[i] : (byte)0 };
            }
            return result;
        }
    }

    private void BeginLive()
    {
        ClearLive();
        craftId = Guid.NewGuid().ToString("N");
        startingQuality = currentState.StepCount == 0 ? currentState.Quality : 0;
        observed = null;
        afterObserve = miracleUsed = false;
        tier = -1;
        thresholds = RecipeData!.CollectableThresholds;
        steadyMaximum = steadyTurns = 0;
        miracleSeconds = 0;
        duty = default;
        readAfter = 0;
        cosmic = RecipeData!.Recipe.CollectableMetadataKey == 7 || RecipeData.AdjustedJobLevel != null;
        if (liveEnabled)
        {
            Macro.Clear();
            Macro.InitialState = currentState;
        }
        debug.Begin(RecipeData.ClassJob, RecipeData.RecipeId);
    }

    private void CheckCosmicMission()
    {
        var wks = WKSManager.Instance();
        if (wks != null && wks->IsLoaded && wks->State.CurrentMission.MissionUnitRowId != 0 &&
            Service.DataManager.GetExcelSheet<WKSMissionUnit>().TryGetRow(wks->State.CurrentMission.MissionUnitRowId, out var mission) &&
            mission.WKSMissionRecipe.ValueNullable is { } recipes)
        {
            foreach (var recipe in recipes.Recipe)
                if (recipe.RowId == RecipeData!.RecipeId) cosmic = true;
        }
    }

    private void ClearLive()
    {
        if (frame != null) live.Cancel();
        frame = null;
        job = null;
        advice = null;
        error = null;
        nextRead = 0;
    }

    private void ObserveAction(ActionType action)
    {
        observed = CraftZeroFrame.ToId(action);
        afterObserve = action == ActionType.Observe;
        if (!liveEnabled) return;
        ClearLive();
        readAfter = Environment.TickCount64 + 250;
    }

    internal bool ObserveDuty(uint actionId)
    {
        if (!ShouldOpen || actionId is not (CraftZeroFrame.MiracleId or CraftZeroFrame.SteadyId)) return false;
        miracleUsed |= actionId == CraftZeroFrame.MiracleId;
        if (!liveEnabled) return false;
        observed = actionId == CraftZeroFrame.MiracleId ? CraftZeroFrame.Miracle : CraftZeroFrame.Steady;
        if (observed == CraftZeroFrame.Steady)
        {
            afterObserve = false;
            CurrentActionStates = CurrentActionStates with { Combo = ActionProc.None };
        }
        CurrentActionCount++;
        ClearLive();
        readAfter = Environment.TickCount64 + 250;
        return true;
    }

    private bool ExecuteDuty()
    {
        for (ushort i = 0; i < 2; i++)
        {
            if (DutyActionManager.GetDutyActionId(i) != LiveDutyId) continue;
            var skill = LuminaSheets.GeneralActionSheet.GetRow((uint)(26 + i));
            Chat.SendMessage($"/ac \"{skill.Name}\"");
            return true;
        }
        return false;
    }

    private void UpdateLive()
    {
        var now = Environment.TickCount64;
        if (Service.Condition[ConditionFlag.ExecutingCraftingAction] || now < readAfter)
        {
            ClearLive();
            return;
        }
        if (now >= nextRead || job?.IsCompleted == true)
        {
            nextRead = now + 120;
            var state = GetCurrentState();
            if (state.StepCount < 0 || state.Durability <= 0 || state.Progress >= state.Input.Recipe.MaxProgress)
            {
                ClearLive();
                return;
            }
            var data = RecipeData!;
            var cfg = Service.Configuration;
            if (!cosmic && frame == null) CheckCosmicMission();
            duty = DutySkills.Read();
            steadyMaximum = Math.Max(steadyMaximum, duty.Maximum);
            miracleSeconds = 0;
            steadyTurns = 0;
            foreach (var status in Service.Objects.LocalPlayer!.StatusList)
            {
                if (status.StatusId == 4220) miracleSeconds = Math.Clamp(status.RemainingTime, 0, 45);
                if (status.StatusId == 4839) steadyTurns = (byte)status.Param;
            }
            miracleUsed |= miracleSeconds > 0;
            if (state.StepCount == 0 && CurrentActionCount == 0) startingQuality = state.Quality;
            var specialist = state.Input.Stats.IsSpecialist && (!cfg.CheckDelineations || Gearsets.HasDelineations());
            thresholds ??= new SynthesisValues(Addon).ReadLiveThresholds();
            var target = CraftZeroFrame.TargetQuality(tier, thresholds, data.RecipeInfo);
            var snapshot = new CraftZeroFrame(craftId, data.RecipeId, data.Table.RowId, state, startingQuality,
                target, cosmic || steadyMaximum > 0 || duty.Miracle, specialist, observed, afterObserve,
                cfg.CraftZeroSteady ? steadyMaximum : (byte)0, cfg.CraftZeroSteady ? duty.Remaining : (byte)0,
                steadyTurns, cfg.CraftZeroMiracle && duty.MiracleReady && !miracleUsed, miracleSeconds, cfg.CraftZeroSimulations);

            // Never chase the countdown every frame. Re-evaluate at expiry or on the next change.
            if (frame == null || (frame.MiracleSeconds > 0) != (miracleSeconds > 0) ||
                frame with { MiracleSeconds = miracleSeconds } != snapshot)
            {
                ClearLive();
                currentState = state;
                hoveredState = null;
                Macro.InitialState = state;
                frame = snapshot;
                debug.Record(snapshot);
                job = live.Solve(snapshot);
            }
        }

        if (job is not { IsCompleted: true } done) return;
        job = null;
        if (done.IsCompletedSuccessfully)
        {
            advice = done.Result;
            debug.Complete(frame!, advice);
        }
        else error = done.Exception?.GetBaseException().Message ?? "求解已取消";
    }

    private void DrawBackend()
    {
        var enabled = liveEnabled;
        if (ImGui.Checkbox("CraftZero 本地求解", ref enabled))
        {
            Service.Configuration.UseCraftZero = enabled;
            Service.Configuration.Save();
        }
        if (ImGui.IsItemHovered()) ImGuiUtils.Tooltip("仅推荐下一步，后台检查模型更新。不会上传制作数据。");
        if (!liveEnabled) return;
        ImGui.SameLine();
        if (ImGui.SmallButton("调试曲线")) debug.Toggle();
        ImGui.SameLine();
        if (ImGui.SmallButton("重新求解")) ClearLive();
    }

    private CraftZeroAdvice? DrawLive()
    {
        var cfg = Service.Configuration;
        var data = RecipeData!;
        var miracle = cfg.CraftZeroMiracle;
        var steady = cfg.CraftZeroSteady;
        if (duty.Miracle || miracleUsed)
        {
            var status = miracleSeconds > 0 ? $"{miracleSeconds:F1}s" : miracleUsed ? "已用" :
                duty.MiracleReady ? "可用" : "不可用";
            ImGui.Checkbox($"奇迹之材  {status}###czMiracle", ref miracle);
        }
        if (steadyMaximum > 0 || steadyTurns > 0)
        {
            ImGui.Checkbox($"宇宙稳手  {duty.Remaining}/{steadyMaximum}  生效 {steadyTurns} 步###czSteady", ref steady);
        }
        if (cfg.CraftZeroMiracle != miracle || cfg.CraftZeroSteady != steady)
        {
            cfg.CraftZeroMiracle = miracle;
            cfg.CraftZeroSteady = steady;
            cfg.Save();
            ClearLive();
        }
        if (data.IsCollectable || thresholds != null)
        {
            var targets = thresholds;
            string Label(int i) => i switch
            {
                -1 => "自动", 0 => "满品质", _ => $"第 {i} 档 · {targets![i - 1]}"
            };
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * .58f);
            using var combo = ImRaii.Combo("收藏品目标", Label(tier));
            if (combo)
            {
                for (var i = -1; i <= (targets?.Count ?? 0); i++)
                {
                    if (i > 0 && targets![i - 1] is not > 0) continue;
                    if (!ImGui.Selectable(Label(i), tier == i)) continue;
                    tier = i;
                    ClearLive();
                }
            }
        }

        if (advice is { Action: int id } result)
        {
            var icon = CraftZeroFrame.ToAction(id)?.GetIcon(data.ClassJob) ??
                Service.IconManager.GetIconCached(LuminaSheets.ActionSheet.GetRow(CraftZeroFrame.DutyId(id)).Icon);
            var clicked = ImGui.ImageButton(icon.Handle, new(ImGui.GetFrameHeight() * 2), default, System.Numerics.Vector2.One,
                0, default, System.Numerics.Vector4.One);
            ImGui.SameLine();
            using var group = ImRaii.Group();
            ImGui.TextUnformatted($"{CraftZeroDebug.ActionName(id, data.ClassJob)}    {result.ElapsedMs:F0} ms");
            ImGui.TextUnformatted(result.Heads is { } h ? $"预估胜率 {h.PSuccess:P1}    预计剩余 {h.RemSteps:F1} 步" :
                result.Meta.DecisionSource);
            return clicked ? result : null;
        }
        if (error != null)
            ImGui.TextWrapped($"CraftZero  ·  {error}");
        else ImGui.TextColored(ImGuiColors.DalamudGrey3, job != null ? "正在求解下一步…" :
            advice == null ? "等待盘面更新…" : "没有可推荐的动作");
        return null;
    }
}
