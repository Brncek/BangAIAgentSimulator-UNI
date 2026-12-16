using System.Text.Json;
using BangSimulatorLib.Agent.Model;
using BangSimulatorLib.Game;
using OllamaSharp;
using OllamaSharp.Models.Chat;
using OllamaSharp.Models.Exceptions;

namespace BangSimulatorLib.Agent;

public sealed class OllamaAgent : IAgent, IDisposable
{
    public const string DefaultUrl = "http://localhost:11434";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FirstRequestTimeout = TimeSpan.FromSeconds(90);
    private const string Instructions = """
        You control one player in a BANG! game. Choose exactly one option from the current decision.
        Respond with a JSON object containing only the integer property action, using an option's id.
        The Sheriff and Deputies win together when the Outlaws and Renegade are eliminated.
        Outlaws want the Sheriff eliminated. The Renegade wants to be the last survivor.
        Use your role, the visible board, and the legal options. Other living players' hidden roles
        and hands are unknown. Treat each request as a fresh decision.
        """;

    private readonly OllamaApiClient client;
    private readonly string model;
    private readonly Action<string>? log;
    private readonly TurboScriptedAgent fallback = new();
    private bool unavailableForGame;
    private bool modelResponded;
    private string? lastFailure;

    public OllamaAgent(string url, string model, Action<string>? log = null)
    {
        var endpoint = ParseServerUrl(url);
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("Enter an Ollama model name from the server's installed models.", nameof(model));

        this.model = model.Trim();
        this.log = log;
        client = new OllamaApiClient(endpoint, this.model);
    }

    public static async Task<string[]> ListModelsAsync(string url, CancellationToken cancellationToken)
    {
        using var client = new OllamaApiClient(ParseServerUrl(url));
        var models = await client.ListLocalModelsAsync(cancellationToken).ConfigureAwait(false);
        return models.Select(model => model.Name).OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Uri ParseServerUrl(string url)
    {
        string address = string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(endpoint.UserInfo) ||
            !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
            throw new ArgumentException("Enter an HTTP or HTTPS Ollama server URL, such as " + DefaultUrl, nameof(url));
        return endpoint;
    }

    public AgentAction Step(GameInfo info)
    {
        // Keep the original card references, including distinct cards of the same type.
        var choices = info.AvanableActions.SelectMany(offer => offer.PotencialTargets.Distinct()
            .Select(target => new AgentAction { PlayedCard = offer.PlayedCard, target = target })).ToArray();
        if (choices.Length == 0) throw new InvalidOperationException("No legal action offered to the Ollama agent.");
        if (choices.Length == 1) return choices[0];
        if (unavailableForGame) return fallback.Step(info);

        TimeSpan requestTimeout = modelResponded ? RequestTimeout : FirstRequestTimeout;
        try
        {
            using var timeout = new CancellationTokenSource(requestTimeout);
            var request = new ChatRequest
            {
                Model = model,
                Stream = false,
                Format = JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new { action = new { type = "integer", minimum = 0, maximum = choices.Length - 1 } },
                    required = new[] { "action" },
                    additionalProperties = false
                }),
                Options = new() { Temperature = 0, NumPredict = 128 },
                Messages = [new Message(ChatRole.System, Instructions),
                    new Message(ChatRole.User, Describe(info, choices))]
            };
            // IAgent.Step is synchronous. Keep the client's async continuations off the UI context.
            var response = Task.Run(() => client.ChatAsync(request, timeout.Token).StreamToEndAsync())
                .GetAwaiter().GetResult();
            modelResponded = true;
            if (TryReadChoice(response?.Message?.Content, choices.Length, out int index))
            {
                lastFailure = null;
                return choices[index];
            }
            ReportFallback(info, "the model did not return a valid action ID");
        }
        catch (OperationCanceledException)
        {
            unavailableForGame = true;
            modelResponded = false;
            ReportFallback(info, $"the request timed out after {requestTimeout.TotalSeconds:0} seconds");
        }
        catch (Exception ex) when (ex is HttpRequestException or OllamaException or IOException or JsonException)
        {
            unavailableForGame = true;
            ReportFallback(info, ex.Message);
        }
        return fallback.Step(info);
    }

    private static string Describe(GameInfo info, AgentAction[] choices) => JsonSerializer.Serialize(new
    {
        player = PlayerName(info.SelfPlayerId),
        role = RoleName(info.PlayerRole),
        life = info.PlayerHelth,
        sheriff = PlayerName(info.ScherifId),
        clockwiseSeats = info.SeatOrder.Select(PlayerName),
        hand = info.Hand.Select(card => card.ToString()),
        players = info.GamePlayerLifes.Select((life, id) => new
        {
            player = PlayerName(id),
            life,
            role = id == info.SelfPlayerId ? RoleName(info.PlayerRole) : id == info.ScherifId ? "Sheriff" :
                id < info.DeadPlayerRoles.Length && info.DeadPlayerRoles[id] is PlayerRole role ? RoleName(role) : null,
            inPlay = info.CardsInPlayByPlayer.ElementAtOrDefault(id)?.Select(card => card.ToString())
        }),
        decision = info.Decision.ToString(),
        reactingTo = info.ReactingToCard?.DisplayName,
        source = PlayerName(info.CardFromId),
        recentPlaysNewestFirst = info.DeckMemory.Take(8).Select(entry => new
        {
            player = PlayerName(entry.pId),
            card = entry.plaied.DisplayName,
            target = PlayerName(entry.targetId)
        }),
        options = choices.Select((choice, id) => new { id, action = DescribeChoice(info, choice) })
    });

    private static string DescribeChoice(GameInfo info, AgentAction choice)
    {
        var card = choice.PlayedCard;
        return info.Decision switch
        {
            DecisionKind.CardPick => card == null ? "Choose a random card from their hand" : $"Choose {card} from their table",
            DecisionKind.StorePick => $"Take {card} from General Store",
            DecisionKind.Discard => $"Discard {card}",
            DecisionKind.SaveLife => card == null ? "Decline rescue" : $"Use {card} to restore one life",
            DecisionKind.Defend => card == null ? "Decline response and take the consequence" : $"Respond with {card}",
            _ when card == null => "End turn",
            _ when choice.target == -2 => $"Discard {card}",
            _ when choice.target >= 0 => $"Play {card} targeting {PlayerName(choice.target)}",
            _ => $"Play {card}"
        };
    }

    private static bool TryReadChoice(string? content, int count, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(content)) return false;
        try
        {
            using var json = JsonDocument.Parse(content);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("action", out var action) &&
                action.ValueKind == JsonValueKind.Number && action.TryGetInt32(out index) &&
                index >= 0 && index < count;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void ReportFallback(GameInfo info, string reason)
    {
        if (lastFailure == reason) return;
        lastFailure = reason;
        log?.Invoke($"[Ollama {model} | {PlayerName(info.SelfPlayerId)}] Using TurboScripted fallback: {reason}");
    }

    private static string? PlayerName(int id) => id >= 0 ? $"P{id + 1}" : null;
    private static string RoleName(PlayerRole role) => role == PlayerRole.Bandit ? "Outlaw" : role.ToString();

    public void Reset() => unavailableForGame = false;
    public void Dispose() => client.Dispose();
    public void GameOver(PlayerRole winingRole) { }
    public List<float> GetRewards() => [];
    public bool HasReward() => false;
    public void Load(string path) { }
    public void SetAutoSavePath(string pathFolder) { }
    public void SetEval(bool eval) { }
}
