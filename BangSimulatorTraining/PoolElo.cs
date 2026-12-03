using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;

namespace BangSimulatorTraining;

internal sealed class PoolElo
{
    private readonly Dictionary<string, PoolEloRow> rows = [];

    public void Register(string name, PlayerRole role, string stage, double rating = FactionElo.InitialRating) =>
        rows.Add(name, new(name, role, stage, rating, 0, 0));

    public double Rating(string name) => rows[name].Elo;

    public void Observe(string[] identities, PlayerRole winner)
    {
        // All changes use ratings from before this match, including repeated baseline seats.
        var participants = identities.Select(name =>
            new EloParticipant(rows[name].Role, rows[name].Elo)).ToArray();
        var changes = FactionElo.CalculateChanges(participants, winner);
        for (int index = 0; index < identities.Length; index++)
        {
            var row = rows[identities[index]];
            rows[identities[index]] = row with
            {
                Elo = row.Elo + changes[index],
                Games = row.Games + 1,
                Wins = row.Wins + (FactionElo.TeamFor(row.Role) == winner ? 1 : 0)
            };
        }
    }

    public PoolEloRow[] Snapshot() => rows.Values.OrderByDescending(row => row.Elo).ToArray();
}

internal sealed record PoolEloRow(string Agent, PlayerRole Role, string Stage, double Elo, int Games, int Wins);
