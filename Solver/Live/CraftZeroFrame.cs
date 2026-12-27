using CraftimizerCN.Simulator;
using System.Text.Json;

namespace CraftimizerCN.Solver.Live;

// Immutable game-thread snapshot. Only read value fields of SimulationInput, never its RNG.
public sealed record CraftZeroFrame(
    string CraftId, uint RecipeId, uint LevelRow, SimulationState State, int StartingQuality,
    int? Target, bool Cosmic, bool Specialist, int? Observed, bool AfterObserve,
    byte InitialCharges, byte Charges, byte SteadyTurns, bool MiracleAvailable, float MiracleSeconds,
    int Simulations);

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
