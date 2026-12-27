namespace CraftimizerCN.Solver.Live;

// Mission data controls which options are visible. Only a live slot can make a skill usable.
public readonly record struct CraftZeroDuty
{
    public bool Miracle { get; private init; }
    public bool Steady { get; private init; }
    public ushort? MiracleSlot { get; private init; }
    public ushort? SteadySlot { get; private init; }
    public byte Maximum { get; private init; }
    public byte Remaining { get; private init; }

    public CraftZeroDuty WithMissionAction(uint action) => action switch
    {
        CraftimizerAdapter.MiracleId => this with { Miracle = true },
        CraftimizerAdapter.SteadyId => this with { Steady = true },
        _ => this
    };

    public CraftZeroDuty WithSlot(ushort slot, uint action, bool active, byte maximum, byte remaining) => action switch
    {
        CraftimizerAdapter.MiracleId => this with
        {
            Miracle = true,
            MiracleSlot = active && (maximum == 0 || remaining > 0) ? slot : null
        },
        CraftimizerAdapter.SteadyId => this with
        {
            Steady = true,
            Maximum = Math.Max(maximum, remaining),
            Remaining = active ? remaining : (byte)0,
            SteadySlot = active && remaining > 0 ? slot : null
        },
        _ => this
    };

    public ushort? ReadySlot(uint action) => action switch
    {
        CraftimizerAdapter.MiracleId => MiracleSlot,
        CraftimizerAdapter.SteadyId => SteadySlot,
        _ => null
    };
}
