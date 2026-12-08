using BangSimulatorLib.Agent.Model;

namespace BangSimulatorLib.Game;

public enum GameStepKind { Opening, Decision, Finished }

public sealed record GamePlayerSnapshot(
    int Id, PlayerRole Role, int LifePoints, int MaxLifePoints,
    IReadOnlyList<Card> Hand, IReadOnlyList<Card> TableCards);

public sealed record GameActionSnapshot(Card? Card, IReadOnlyList<int> Targets);

public sealed record GameMoveSnapshot(
    int PlayerId, DecisionKind Phase, Card? Card, int Target, Card? Trigger);

// Inspection is separate from the public information sent to agents.
public sealed record GameStepSnapshot(
    GameStepKind Kind, int Turn, int DecisionNumber, int TurnPlayerId, int DecisionPlayerId,
    DecisionKind? Phase, Card? Trigger, int SourceId,
    IReadOnlyList<GamePlayerSnapshot> Players, IReadOnlyList<GameActionSnapshot> Actions,
    GameMoveSnapshot? PreviousMove, int DrawCount, int DiscardCount, Card? TopDiscard,
    PlayerRole? WinningRole, IReadOnlyList<int> WinningPlayerIds);
