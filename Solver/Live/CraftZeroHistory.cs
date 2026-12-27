namespace CraftimizerCN.Solver.Live;

public sealed record CraftZeroPoint(CraftZeroFrame Frame, CraftZeroAdvice? Advice = null)
{
    public bool IsMpc => Advice?.Meta.DecisionSource == "mpc_handoff";
}

public sealed class CraftZeroHistory
{
    private readonly List<CraftZeroPoint> points = [];
    public IReadOnlyList<CraftZeroPoint> Points => points;

    public void Clear() => points.Clear();

    public void Record(CraftZeroFrame frame)
    {
        if (points.Count > 0 && points[^1].Frame.CraftId != frame.CraftId)
            Clear();
        // A zero-step action can change the condition or activate Miracle.
        // Keep these distinct, but a retry replaces the existing observation.
        if (points.Count > 0 && points[^1].Frame.State.StepCount == frame.State.StepCount &&
            points[^1].Frame.State.ActionCount == frame.State.ActionCount)
            points[^1] = new(frame);
        else
            points.Add(new(frame));
    }

    public void Complete(CraftZeroFrame frame, CraftZeroAdvice advice)
    {
        if (points.Count > 0 && ReferenceEquals(points[^1].Frame, frame))
            points[^1] = new(frame, advice);
    }
}
