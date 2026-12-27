using CraftimizerCN.Simulator;
using CraftimizerCN.Simulator.Actions;
using System.Text.Json;

namespace CraftimizerCN.Solver.Live;

// Immutable game-thread snapshot. Only read value fields of SimulationInput, never its RNG.
public sealed record CraftZeroFrame(
    string CraftId, uint RecipeId, uint LevelRow, SimulationState State, int StartingQuality,
    int? Target, bool Cosmic, bool Specialist, int? Observed, bool AfterObserve,
    byte InitialCharges, byte Charges, byte SteadyTurns, bool MiracleAvailable, float MiracleSeconds,
    int Simulations)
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
        ActionType.WasteNot, ActionType.WasteNot2, ActionType.Veneration, ActionType.Innovation,
        ActionType.GreatStrides, ActionType.FinalAppraisal, ActionType.TrainedPerfection,
        ActionType.Observe, ActionType.HeartAndSoul, ActionType.CarefulObservation,
        ActionType.QuickInnovation, null, ActionType.TrainedEye, null,
    ];

    public static ActionType? ToAction(int id) => (uint)id < Actions.Length ? Actions[id] : null;
    public static int? ToId(ActionType action) => Array.IndexOf(Actions, action) is >= 0 and var id ? id : null;
    public static uint DutyId(int? id) => id switch { Steady => SteadyId, Miracle => MiracleId, _ => 0 };

    public static int? TargetQuality(int tier, IReadOnlyList<int?>? thresholds, RecipeInfo recipe)
    {
        if (tier == 0) return null; // Full quality
        if (tier > 0 && tier <= thresholds?.Count && thresholds[tier - 1] is > 0 and var score)
            return Math.Min(recipe.MaxQuality, score * SimulationState.CollectabilityDivisor);
        return recipe.CollectableTargetQuality;
    }

    public string Request()
    {
        var r = State.Input.Recipe;
        var s = State.Input.Stats;
        var e = State.ActiveEffects;
        var a = State.ActionStates;
        return JsonSerializer.Serialize(new
        {
            schema_version = 4, craft_id = CraftId, state_source = "live",
            action_count = State.ActionCount, observed_action = Observed, starting_quality = StartingQuality,
            target_quality = Target, sims = Math.Clamp(Simulations, 1, 2048),
            recipe = new
            {
                recipe_id = RecipeId, rlvl = LevelRow, is_cosmic = Cosmic, job_level = r.ClassJobLevel,
                conditions_flag = r.ConditionsFlag, is_expert = r.IsExpert,
                durability = r.MaxDurability, progress = r.MaxProgress, quality = r.MaxQuality,
                quality_divider = r.QualityDivider, quality_modifier = r.QualityModifier,
                progress_divider = r.ProgressDivider, progress_modifier = r.ProgressModifier,
                stellar_steady_hand_charges = InitialCharges
            },
            stats = new
            {
                craftsmanship = s.Craftsmanship, control = s.Control, cp = s.CP, level = s.Level,
                manipulation = s.CanUseManipulation, specialist = Specialist, splendorous_buff = s.HasSplendorousBuff
            },
            state = new
            {
                step = State.StepCount, progress = State.Progress, quality = State.Quality,
                durability = State.Durability, cp = State.CP, condition = (byte)State.Condition,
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
                    ActionProc.AdvancedTouch => AfterObserve ? 3 : 2,
                    _ => 0,
                },
                stellar_steady_hand = SteadyTurns, stellar_steady_hand_charges = Charges,
                material_miracle_available = MiracleAvailable && MiracleSeconds <= 0,
                material_miracle_remaining_seconds = Math.Clamp(MiracleSeconds, 0, 45)
            }
        });
    }
}

public sealed record CraftZeroHeads(float Value, float PSuccess, float RemSteps, float ExpectedQualityRatio,
    bool CanFinish, double Qub, double Slb, double RootValue);
public sealed record CraftZeroCandidate(int Action, float Prob, float Prior, double QValue, int Visits, bool IsSafe);
public sealed record CraftZeroMeta(string ModelName, string Encoder, string RulesVersion, string DecisionSource,
    int TargetQuality, int BaseProgress, int BaseQuality, bool CacheHit, double PrepareMs);
public sealed record CraftZeroAdvice(int? Action, bool Terminal, bool CanFinish, double ElapsedMs, int SimsExecuted,
    string ValueMode, CraftZeroHeads? Heads, CraftZeroCandidate[] Candidates, CraftZeroMeta Meta)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static CraftZeroAdvice Parse(string response)
    {
        var result = JsonSerializer.Deserialize<CraftZeroAdvice>(response, Json);
        if (result is not { Meta: not null, Candidates: not null } || result.Action is < 0 or > 37)
            throw new InvalidDataException("CraftZero 响应格式错误");
        return result with { Candidates = [.. result.Candidates.OrderByDescending(c => c.Prob).ThenByDescending(c => c.Visits)] };
    }
}
