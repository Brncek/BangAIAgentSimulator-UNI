namespace BangSimulatorLib.Game;

public enum RuleCheck
{
    OpeningHands, SheriffStarts, DeckIntegrity, AfterDynamite, AfterDuel,
    BangTargets, BangTargetsAfterDeath, DuelTargets, JailTargets, DynamiteTargets,
    CatBalouTargets, PanicTargets, PanicTableOnly, AreaAttackTargets,
    SheriffDeath, SheriffPenalty, BanditBounty,
    PpoEvaluation, PpoContinuingGae, PpoTerminalGae,
    DuelEmptyHand, JailEmptyHand, DeckComposition, PanicWithScope
}

public sealed class RuleMeasurement
{
    public long Cases { get; private set; }
    public long Violations { get; private set; }
    public int? FirstFailureTurn { get; private set; }
    public string? FirstFailure { get; private set; }

    internal void Add(long cases, long violations, string? failure, int? turn)
    {
        Cases += cases;
        Violations += violations;
        if (violations > 0 && FirstFailure == null)
        {
            FirstFailure = failure;
            FirstFailureTurn = turn;
        }
    }
}

public sealed class RuleVerification(bool enabled = true)
{
    public bool Enabled { get; } = enabled;
    public Dictionary<RuleCheck, RuleMeasurement> Checks { get; } = [];
    public long PpoEvaluationWrites { get; private set; }

    public static RuleVerification Restore(bool enabled, long ppoEvaluationWrites,
        IEnumerable<(RuleCheck Check, long Cases, long Violations, int? Turn, string? FirstViolation)> checks)
    {
        var result = new RuleVerification(enabled) { PpoEvaluationWrites = ppoEvaluationWrites };
        foreach (var check in checks)
            result.Record(check.Check, check.Cases, check.Violations, check.FirstViolation, check.Turn);
        return result;
    }

    internal void Record(RuleCheck check, int turn, string? failure = null) =>
        Record(check, 1, failure == null ? 0 : 1, failure, turn);

    private void Record(RuleCheck check, long cases, long violations, string? failure, int? turn = null)
    {
        if (cases == 0) return;
        if (!Checks.TryGetValue(check, out var measurement))
            Checks.Add(check, measurement = new RuleMeasurement());
        measurement.Add(cases, violations, failure, turn);
    }

    internal void RecordPpo(int playerId, PpoVerification stats)
    {
        PpoEvaluationWrites += stats.EvaluationWrites;
        string player = $"P{playerId + 1}";
        Record(RuleCheck.PpoEvaluation, stats.EvaluationChecks, stats.EvaluationFailures,
            $"{player}: eval zmenila tréningový stav ({stats.EvaluationWrites} zápisov v hre).");
        Record(RuleCheck.PpoContinuingGae, stats.ContinuingChecks, stats.ContinuingFailures,
            $"{player}: cieľ GAE uprostred hry sa nezhoduje s r + γ·V(next).");
        Record(RuleCheck.PpoTerminalGae, stats.TerminalChecks, stats.TerminalFailures,
            $"{player}: terminálny cieľ GAE sa nezhoduje s odmenou.");
    }
}

public readonly record struct PpoVerification(
    long EvaluationChecks, long EvaluationFailures, long EvaluationWrites,
    long ContinuingChecks, long ContinuingFailures, long TerminalChecks, long TerminalFailures);
