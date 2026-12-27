using CraftimizerCN.Solver.Live;
using System.Text.Json;

namespace CraftimizerCN.Test.Solver;

[TestClass]
public sealed partial class CraftZeroTests
{
    private static CraftZeroFrame Board()
    {
        var stats = new CharacterStats { Craftsmanship = 5000, Control = 4500, CP = 60, Level = 100, CanUseManipulation = true };
        var recipe = new RecipeInfo
        {
            MaxProgress = 5000, MaxQuality = 4000, MaxDurability = 40, ClassJobLevel = 100, IsExpert = true,
            ConditionsFlag = 995, ProgressDivider = 180, QualityDivider = 180, QualityModifier = 100, ProgressModifier = 100
        };
        var state = new SimulationState(new(stats, recipe)) { StepCount = 1 };
        return new("test", 999999, 744, state, 0, null, false, false, null, false, 0, 0, 0, false, 0, 8);
    }

    [TestMethod]
    public void Actions_RoundTripAllOrdinarySkillsAndSeparateDutySkills()
    {
        for (var i = 0; i < 38; i++)
        {
            if (i is 35 or 37) Assert.IsNull(CraftimizerAdapter.ToAction(i));
            else Assert.AreEqual(i, CraftimizerAdapter.ToId(CraftimizerAdapter.ToAction(i)!.Value));
        }
        Assert.AreEqual(46843u, CraftimizerAdapter.DutyId(35));
        Assert.AreEqual(41269u, CraftimizerAdapter.DutyId(37));
        Assert.IsNull(CraftimizerAdapter.ToId(ActionType.DutyAction2));
        Assert.IsNull(CraftimizerAdapter.ToAction(-1));
    }

    [TestMethod]
    public void Mission_MiracleRemainsVisibleWithoutAnAvailableSlot()
    {
        // WKSMissionUnit 872 -> recipe 37394, task 1038. Two uses across the mission.
        var mission = new CraftZeroDuty().WithMissionAction(41269);
        Assert.IsTrue(mission.Miracle);
        Assert.IsFalse(mission.Steady);
        Assert.IsNull(mission.ReadySlot(41269));
        var live = mission.WithSlot(1, 41269, true, 2, 1);
        Assert.AreEqual((ushort)1, live.ReadySlot(41269));
        Assert.IsNull(live.ReadySlot(46843));

        var frame = Board() with { RecipeId = 37394, Cosmic = true, MiracleAvailable = live.MiracleSlot.HasValue };
        using var doc = JsonDocument.Parse(CraftimizerAdapter.CreateRequest(frame));
        Assert.IsTrue(doc.RootElement.GetProperty("state").GetProperty("material_miracle_available").GetBoolean());
        var spent = mission.WithSlot(1, 41269, true, 2, 0);
        Assert.IsTrue(spent.Miracle);
        Assert.IsNull(spent.ReadySlot(41269));
        Assert.IsNull(mission.WithSlot(1, 41269, false, 2, 1).ReadySlot(41269));
        Assert.AreEqual((ushort)0, mission.WithSlot(0, 41269, true, 0, 0).ReadySlot(41269));
    }

    [TestMethod]
    public void Mission_SteadyUsesLiveChargesAndIgnoresUnrelatedSkills()
    {
        var none = new CraftZeroDuty().WithMissionAction(0).WithSlot(0, 41307, true, 3, 3);
        Assert.IsFalse(none.Miracle);
        Assert.IsFalse(none.Steady);
        var mission = none.WithMissionAction(46843);
        Assert.IsTrue(mission.Steady);
        Assert.IsFalse(mission.Miracle);
        Assert.IsNull(mission.ReadySlot(46843));
        var live = mission.WithSlot(0, 46843, true, 3, 2);
        Assert.AreEqual((ushort)0, live.ReadySlot(46843));
        Assert.AreEqual((byte)3, live.Maximum);
        Assert.AreEqual((byte)2, live.Remaining);
        Assert.IsNull(mission.WithSlot(0, 46843, true, 3, 0).ReadySlot(46843));
    }

    [TestMethod]
    public void Request_ActiveMiracleAndSteadySurviveDisabledRecommendations()
    {
        var f = Board() with { MiracleSeconds = 47, MiracleAvailable = true, SteadyTurns = 2, Cosmic = true };
        using var doc = JsonDocument.Parse(CraftimizerAdapter.CreateRequest(f));
        var state = doc.RootElement.GetProperty("state");
        Assert.IsTrue(doc.RootElement.GetProperty("recipe").GetProperty("is_cosmic").GetBoolean());
        Assert.AreEqual(45, state.GetProperty("material_miracle_remaining_seconds").GetInt32());
        Assert.IsFalse(state.GetProperty("material_miracle_available").GetBoolean());
        Assert.AreEqual(2, state.GetProperty("stellar_steady_hand").GetInt32());
        Assert.AreEqual(0, state.GetProperty("stellar_steady_hand_charges").GetInt32());
    }

    [TestMethod]
    public void Request_PreservesRealFirstStepComboChargesAndCollectability()
    {
        var f = Board();
        var state = f.State with { StepCount = 0, Condition = Condition.GoodOmen, ActionStates = new() { Combo = ActionProc.AdvancedTouch } };
        f = f with { State = state, InitialCharges = 3, Charges = 1, AfterObserve = true, Observed = 37,
            StartingQuality = 240, Target = 3000, MiracleAvailable = true };
        using var doc = JsonDocument.Parse(CraftimizerAdapter.CreateRequest(f));
        var root = doc.RootElement;
        Assert.AreEqual(3, root.GetProperty("recipe").GetProperty("stellar_steady_hand_charges").GetInt32());
        Assert.AreEqual(1, root.GetProperty("state").GetProperty("stellar_steady_hand_charges").GetInt32());
        Assert.AreEqual(0, root.GetProperty("state").GetProperty("step").GetInt32());
        Assert.AreEqual(9, root.GetProperty("state").GetProperty("condition").GetInt32());
        Assert.AreEqual(3, root.GetProperty("state").GetProperty("combo").GetInt32());
        Assert.AreEqual(37, root.GetProperty("observed_action").GetInt32());
        Assert.AreEqual(240, root.GetProperty("starting_quality").GetInt32());
        Assert.AreEqual(3000, root.GetProperty("target_quality").GetInt32());
        Assert.IsTrue(root.GetProperty("state").GetProperty("material_miracle_available").GetBoolean());
    }

    [TestMethod]
    public void Target_UsesRecipeDefaultOrScalesChosenCollectabilityTier()
    {
        var recipe = Board().State.Input.Recipe with { CollectableTargetQuality = 3100 };
        int?[] tiers = [null, 209, 490];
        Assert.AreEqual(3100, CraftimizerAdapter.TargetQuality(-1, tiers, recipe));
        Assert.IsNull(CraftimizerAdapter.TargetQuality(0, tiers, recipe));
        Assert.AreEqual(3100, CraftimizerAdapter.TargetQuality(1, tiers, recipe));
        Assert.AreEqual(2090, CraftimizerAdapter.TargetQuality(2, tiers, recipe));
        Assert.AreEqual(4000, CraftimizerAdapter.TargetQuality(3, tiers, recipe));
    }

    [TestMethod]
    public void History_ReplacesRetryAndRejectsStaleReplyButKeepsZeroStepAction()
    {
        var f = Board();
        var history = new CraftZeroHistory();
        history.Record(f);
        var retry = f with { Target = 900 };
        history.Record(retry);
        var reply = CraftZeroAdvice.Parse("""
        {"action":35,"meta":{"decision_source":"search"},"heads":{"p_success":0.91,"rem_steps":7.2},
         "candidates":[{"action":1,"prob":0.1},{"action":35,"prob":0.9,"q_value":0.8,"visits":11}]}
        """);
        history.Complete(f, reply);
        Assert.IsNull(history.Points.Single().Advice);
        history.Complete(retry, reply);
        Assert.AreEqual(0.91f, history.Points.Single().Advice!.Heads!.PSuccess);
        Assert.AreEqual(35, reply.Candidates[0].Action);
        Assert.AreEqual(0.8, reply.Candidates[0].QValue);
        history.Record(f with { State = f.State with { ActionCount = 1 }, MiracleSeconds = 44 });
        Assert.AreEqual(2, history.Points.Count);
        history.Record(f with { CraftId = "another" });
        Assert.HasCount(1, history.Points);
    }

    [TestMethod]
    public void History_MarksOnlyMpcDecisionsIncludingTurnsWithActiveBuffs()
    {
        var history = new CraftZeroHistory();
        var frame = Board() with { MiracleSeconds = 32, SteadyTurns = 2 };
        history.Record(frame);
        Assert.IsFalse(history.Points[0].IsMpc);
        var mpc = CraftZeroAdvice.Parse("""
        {"action":1,"meta":{"decision_source":"mpc_handoff"},"heads":null,"candidates":[]}
        """);
        history.Complete(frame, mpc);
        Assert.IsTrue(history.Points[0].IsMpc);

        var next = frame with { State = frame.State with { ActionCount = 1 } };
        history.Record(next);
        history.Complete(next, mpc);
        Assert.IsTrue(history.Points[1].IsMpc);
        var retry = next with { Target = 1200 };
        history.Record(retry);
        history.Complete(next, mpc);
        Assert.IsFalse(history.Points[1].IsMpc);
        var finish = CraftZeroAdvice.Parse("""
        {"action":0,"meta":{"decision_source":"finish"},"heads":null,"candidates":[]}
        """);
        history.Complete(retry, finish);
        Assert.IsFalse(history.Points[1].IsMpc);
        Assert.IsTrue(history.Points[0].IsMpc);
    }

    [TestMethod]
    public async Task LocalEngine_SolvesRealBoardWithDiagnostics()
    {
        if (Environment.GetEnvironmentVariable("CRAFTZERO_NATIVE_TEST") != "1")
            Assert.Inconclusive("Set CRAFTZERO_NATIVE_TEST=1 with the native library and signed local model cache.");
        using var engine = new CraftZeroSolver();
        var result = await engine.Solve(Board());
        Assert.IsNotNull(result.Action);
        Assert.AreEqual(8, result.SimsExecuted);
        Assert.IsNotNull(result.Heads);
        Assert.IsTrue(result.Heads.PSuccess is >= 0 and <= 1);
        Assert.IsTrue(result.Candidates.Length > 0);
        Console.WriteLine($"Action {result.Action}, P(success) {result.Heads.PSuccess:F5}, candidates {result.Candidates.Length}");
    }
}
