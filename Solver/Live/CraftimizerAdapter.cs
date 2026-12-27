// Adapted from CraftZero/inference/bindings/CraftimizerAdapter.cs (e9d3174).
// Use ABI v1's JSON entry point to retain heads and search candidates in one call.
using CraftimizerCN.Simulator;
using CraftimizerCN.Simulator.Actions;
using System.Text.Json;

namespace CraftimizerCN.Solver.Live;

public static class CraftimizerAdapter
{
    public const int Steady = 35;
    public const int Miracle = 37;
    public const uint SteadyId = 46843;
    public const uint MiracleId = 41269;

    // Duty actions are selected by their actual slot, not a fixed Simulator action.
    private static readonly ActionType?[] Actions =
    [
        ActionType.BasicSynthesis, ActionType.CarefulSynthesis, ActionType.RapidSynthesis,
        ActionType.Groundwork, ActionType.PrudentSynthesis, ActionType.IntensiveSynthesis,
        ActionType.BasicTouch, ActionType.StandardTouch, ActionType.AdvancedTouch,
        ActionType.HastyTouch, ActionType.DaringTouch, ActionType.ByregotsBlessing,
        ActionType.PreciseTouch, ActionType.PrudentTouch, ActionType.PreparatoryTouch,
        ActionType.TrainedFinesse, ActionType.RefinedTouch, ActionType.DelicateSynthesis,
        ActionType.MuscleMemory, ActionType.Reflect, ActionType.MastersMend,
        ActionType.ImmaculateMend, ActionType.Manipulation, ActionType.TricksOfTheTrade,
        ActionType.WasteNot, ActionType.WasteNot2, ActionType.Veneration,
        ActionType.Innovation, ActionType.GreatStrides, ActionType.FinalAppraisal,
        ActionType.TrainedPerfection, ActionType.Observe, ActionType.HeartAndSoul,
        ActionType.CarefulObservation, ActionType.QuickInnovation,
        null, // Stellar Steady Hand
        ActionType.TrainedEye,
        null, // Material Miracle
    ];

    public static ActionType? ToAction(int id) =>
        (uint)id < Actions.Length ? Actions[id] : null;

    public static int? ToId(ActionType action) => Array.IndexOf(Actions, action) is >= 0 and var id ? id : null;
    public static uint DutyId(int? id) => id switch { Steady => SteadyId, Miracle => MiracleId, _ => 0 };

    public static int? TargetQuality(int tier, IReadOnlyList<int?>? thresholds, RecipeInfo recipe)
    {
        if (tier == 0) return null; // Full quality
        if (tier > 0 && tier <= thresholds?.Count && thresholds[tier - 1] is > 0 and var score)
            return Math.Min(recipe.MaxQuality, score * SimulationState.CollectabilityDivisor);
        return recipe.CollectableTargetQuality;
    }

    public static string CreateRequest(CraftZeroFrame frame)
    {
        var state = frame.State;
        var r = state.Input.Recipe;
        var s = state.Input.Stats;
        var e = state.ActiveEffects;
        var a = state.ActionStates;
        return JsonSerializer.Serialize(new
        {
            schema_version = 4, craft_id = frame.CraftId, state_source = "live",
            action_count = state.ActionCount, observed_action = frame.Observed, starting_quality = frame.StartingQuality,
            target_quality = frame.Target, sims = Math.Clamp(frame.Simulations, 1, 2048),
            recipe = new
            {
                recipe_id = frame.RecipeId, rlvl = frame.LevelRow, is_cosmic = frame.Cosmic, job_level = r.ClassJobLevel,
                conditions_flag = r.ConditionsFlag, is_expert = r.IsExpert,
                durability = r.MaxDurability, progress = r.MaxProgress, quality = r.MaxQuality,
                quality_divider = r.QualityDivider, quality_modifier = r.QualityModifier,
                progress_divider = r.ProgressDivider, progress_modifier = r.ProgressModifier,
                stellar_steady_hand_charges = frame.InitialCharges
            },
            stats = new
            {
                craftsmanship = s.Craftsmanship, control = s.Control, cp = s.CP, level = s.Level,
                manipulation = s.CanUseManipulation, specialist = frame.Specialist, splendorous_buff = s.HasSplendorousBuff
            },
            state = new
            {
                step = state.StepCount, progress = state.Progress, quality = state.Quality,
                durability = state.Durability, cp = state.CP, condition = (byte)state.Condition,
                inner_quiet = e.InnerQuiet, muscle_memory = e.MuscleMemory,
                waste_not = Math.Max(e.WasteNot, e.WasteNot2), veneration = e.Veneration,
                innovation = e.Innovation, great_strides = e.GreatStrides, manipulation = e.Manipulation,
                final_appraisal = e.FinalAppraisal, expedience_active = e.Expedience > 0,
                trained_perfection_active = e.TrainedPerfection, trained_perfection_used = a.UsedTrainedPerfection,
                heart_and_soul_active = e.HeartAndSoul, heart_and_soul_used = a.UsedHeartAndSoul,
                quick_innovation_used = a.UsedQuickInnovation, careful_obs_used = a.CarefulObservationCount,
                combo = a.Combo switch
                {
                    ActionProc.UsedBasicTouch => 1,
                    ActionProc.AdvancedTouch => frame.AfterObserve ? 3 : 2,
                    _ => 0,
                },
                stellar_steady_hand = frame.SteadyTurns, stellar_steady_hand_charges = frame.Charges,
                material_miracle_available = frame.MiracleAvailable && frame.MiracleSeconds <= 0,
                material_miracle_remaining_seconds = Math.Clamp(frame.MiracleSeconds, 0, 45)
            }
        });
    }
}
