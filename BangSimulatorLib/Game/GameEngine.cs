using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Agent.Model;
using Action = BangSimulatorLib.Agent.Model.Action;

namespace BangSimulatorLib.Game
{


    public class GameEngine
    {
        public const int MaxPlayers = 7;

        public Player[] Players { get; set; } = [];
        public Deck Deck { get; set; }
        private Player[] previousSeating = [];
        private int turn;
        private int? sheriffDeathTurn;
        public bool RunVerification { get; set; } = true;
        public bool AutomaticBarrel { get; set; } = true;
        private RuleVerification? verification;
        private Player? turnPlayer;
        private CardBangType? turnDeathCause;
        private Action<GameStepSnapshot>? observeStep;
        private CancellationToken observationCancellation;
        private int observedDecisions;
        private GameMoveSnapshot? previousMove;

        public GameEngine(Player[] players)
        {
            if (SetupIssue(players.Select(player => player.Role)) is string issue)
                throw new ArgumentException(issue, nameof(players));
            Players = players;

            for (int i = 0; i < Players.Length; i++)
            {
                Players[i].Id = i;
            }

            Deck = new Deck(players.Length);
        }

        public GameEngine(IAgent[] agents) : this(CreatePlayers(agents)) { }

        private static Player[] CreatePlayers(IAgent[] agents)
        {
            var roles = StandardRoles(agents.Length) ??
                throw new ArgumentException($"Number of agents must be between 4 and {MaxPlayers}.", nameof(agents));
            return agents.Select((agent, index) => new Player(roles[index], agent)).ToArray();
        }

        private static PlayerRole[]? StandardRoles(int count) => count switch
        {
            4 => [PlayerRole.Sheriff, PlayerRole.Bandit, PlayerRole.Bandit, PlayerRole.Renegade],
            5 => [.. StandardRoles(4)!, PlayerRole.Deputy],
            6 => [.. StandardRoles(5)!, PlayerRole.Bandit],
            MaxPlayers => [.. StandardRoles(6)!, PlayerRole.Deputy],
            _ => null
        };

        public static string? SetupIssue(IEnumerable<PlayerRole> roles)
        {
            var actual = roles.ToArray();
            var expected = StandardRoles(actual.Length);
            if (expected == null)
                return $"Base-game setup requires 4 to {MaxPlayers} players.";
            return actual.Order().SequenceEqual(expected.Order()) ? null :
                $"For {actual.Length} players select one Sheriff, one Renegade, " +
                $"{expected.Count(role => role == PlayerRole.Bandit)} Outlaws and " +
                $"{expected.Count(role => role == PlayerRole.Deputy)} Deputies.";
        }

        public GameResoult Play() => PlayCore();

        public GameResoult Play(Action<GameStepSnapshot> observe, CancellationToken cancellationToken = default,
            bool reportAgentOutcome = true)
        {
            ArgumentNullException.ThrowIfNull(observe);
            observeStep = observe;
            observationCancellation = cancellationToken;
            observedDecisions = 0;
            previousMove = null;
            try
            {
                return PlayCore(reportAgentOutcome);
            }
            finally
            {
                observeStep = null;
                observationCancellation = default;
                previousMove = null;
            }
        }

        private GameResoult PlayCore(bool reportAgentOutcome = true)
        {
            observationCancellation.ThrowIfCancellationRequested();
            if (SetupIssue(Players.Select(player => player.Role)) is string issue)
                throw new InvalidOperationException(issue);

            // IDs index the roster and statistics. Only this game's table order changes.
            List<Player> alivePlayers = Players.ToList();
            if (alivePlayers.Count > 1)
            {
                do
                {
                    for (int seat = alivePlayers.Count - 1; seat > 0; seat--)
                    {
                        int other = GlobalRnd.Rnd.Next(seat + 1);
                        (alivePlayers[seat], alivePlayers[other]) = (alivePlayers[other], alivePlayers[seat]);
                    }
                } while (alivePlayers.SequenceEqual(previousSeating));
            }
            previousSeating = alivePlayers.ToArray();
            bool runVerification = RunVerification;
            verification = runVerification ? new RuleVerification() : null;
            foreach (var player in alivePlayers)
            {
                player.Agent.SetVerificationEnabled(runVerification);
                player.Reset();
            }
            bool resetClean = verification == null || alivePlayers.All(p => p.Hand.Count == 0 && p.CardsInPlay.Count == 0);
            Deck.Reset(trackIntegrity: runVerification);
            verification?.Record(RuleCheck.DeckComposition, 1, Deck.BaseDeckCompositionIssue());

            foreach (var player in alivePlayers)
                DrawCards(player.Hand, player.MaxLifePoints);
            int playerIndex = alivePlayers.FindIndex(p => p.Role == PlayerRole.Sheriff);

            turn = 0;
            turnPlayer = alivePlayers[playerIndex];
            sheriffDeathTurn = null;
            if (verification != null)
            {
                var badOpening = alivePlayers.FirstOrDefault(p =>
                    p.Hand.Count != (p.Role == PlayerRole.Sheriff ? 5 : 4) || p.CardsInPlay.Count != 0);
                verification.Record(RuleCheck.OpeningHands, 1, !resetClean
                    ? "Po resete zostala karta v ruke alebo na stole."
                    : badOpening == null ? null : $"P{badOpening.Id + 1}: ruka {badOpening.Hand.Count}, stôl {badOpening.CardsInPlay.Count}.");
                verification.Record(RuleCheck.SheriffStarts, 1,
                    alivePlayers[playerIndex].Role == PlayerRole.Sheriff ? null : $"Začína P{alivePlayers[playerIndex].Id + 1}.");
                CheckCardIntegrity();
            }
            long handCardTotal = 0;
            long handCardSamples = 0;
            var sheriff = Players.First(p => p.Role == PlayerRole.Sheriff);
            List<int[]> lives = [];
            PublishStep(GameStepKind.Opening);

            while (true)
            {
                observationCancellation.ThrowIfCancellationRequested();
                lives.Add(Players.Select(p => p.LifePoints).ToArray());
                // Sample all living players before the active player draws.
                foreach (var living in alivePlayers)
                    handCardTotal += living.Hand.Count;
                handCardSamples += alivePlayers.Count;
                turn++;

                var player = alivePlayers[playerIndex];
                turnPlayer = player;
                turnDeathCause = null;
                bool skipTurn = ResolveTurnHazards(playerIndex, alivePlayers);
                GameResoult? result = null;

                //agent turns
                if (!skipTurn)
                {
                    DrawCards(player.Hand, 2);
                    CheckCardIntegrity();

                    AgentAction? playedAction = null;

                    bool bangNotUsed = true;

                    while ((playedAction == null || playedAction.PlayedCard != null) && player.LifePoints > 0)
                    {
                        playerIndex = alivePlayers.FindIndex(p => p.Id == player.Id);

                        var actions = BuildActions(playerIndex, alivePlayers, bangNotUsed);
                        CheckTargetOffers(playerIndex, alivePlayers, bangNotUsed, actions);
                        actions.RemoveAll(action => action.PotencialTargets.Length == 0);
                        playedAction = AskAction(player, alivePlayers, actions);

                        result = PlayAction(playerIndex, playedAction, alivePlayers, ref bangNotUsed);
                        if (playedAction.PlayedCard != null)
                            CheckCardIntegrity();

                        if (result != null)
                            break;
                    }
                    if (result == null && player.LifePoints > 0)
                        DiscardExcess(player, alivePlayers);
                }
                else
                {
                    result = CheckForWin(alivePlayers);
                }


                if (result != null)
                {
                    lives.Add(Players.Select(p => p.LifePoints).ToArray());

                    result.LastRoundmemory = Deck.DeckMemory.ToArray();
                    result.Turns = turn;
                    result.LivesData = lives;
                    result.PlayerToPlayerBang = (int[,])Deck.PlayerToPlayerBang.Clone();
                    result.SeatOrder = previousSeating.Select(p => p.Id).ToArray();
                    result.HandCardTotal = handCardTotal;
                    result.HandCardSamples = handCardSamples;
                    result.DeputyBangsAtSheriff = Players.Where(p => p.Role == PlayerRole.Deputy)
                        .Sum(p => result.PlayerToPlayerBang[p.Id, sheriff.Id]);
                    result.HasDeputy = Players.Any(p => p.Role == PlayerRole.Deputy);
                    result.SheriffDeathTurn = sheriffDeathTurn;
                    if (sheriffDeathTurn is int deathTurn)
                        verification?.Record(RuleCheck.SheriffDeath, deathTurn,
                            deathTurn == result.Turns && result.WinningRole != PlayerRole.Sheriff ? null
                                : $"Šerif zomrel v ťahu {deathTurn}, koniec v ťahu {result.Turns}, víťaz {result.WinningRole}.");

                    foreach (var item in Players)
                    {
                        if (reportAgentOutcome)
                            item.Agent.GameOver(result.WinningRole);
                        if (verification != null && item.Agent.GetPpoVerification() is PpoVerification ppo)
                            verification.RecordPpo(item.Id, ppo);
                    }
                    if (verification != null)
                        result.Verification = verification;

                    PublishStep(GameStepKind.Finished, result: result);
                    return result;
                }
                AdvanceToNextLivingPlayer(ref playerIndex, alivePlayers, player);
                CheckSuccessorAfterDeath(player, alivePlayers, alivePlayers[playerIndex]);
            }
        }

        private bool ResolveTurnHazards(int playerIndex, List<Player> alive)
        {
            var player = alive[playerIndex];
            var dynamite = player.HasDinamite();
            if (dynamite != null)
            {
                var drawn = DrawForCheck();
                if (drawn is { Suit: CardSuit.Spades, Value: >= CardValue.Two and <= CardValue.Nine })
                {
                    Deck.DiscardCard(dynamite, -1, -1);
                    ApplyDamage(player, 3, null, dynamite, alive, alive.Count);
                    if (player.LifePoints == 0)
                    {
                        CheckCardIntegrity();
                        return true;
                    }
                }
                else
                {
                    alive[(playerIndex + 1) % alive.Count].CardsInPlay.Add(dynamite);
                }
            }

            var jail = player.HasJail();
            if (jail == null)
            {
                if (dynamite != null) CheckCardIntegrity();
                return false;
            }

            bool escaped = DrawForCheck()?.Suit == CardSuit.Hearts;
            Deck.DiscardCard(jail, -1, -1);
            CheckCardIntegrity();
            return !escaped;
        }

        private void DrawCards(List<Card> destination, int quantity)
        {
            for (int i = 0; i < quantity; i++)
            {
                if (Deck.TryDrawCard() is not Card card)
                    break;
                destination.Add(card);
            }
        }

        private Card? DrawForCheck()
        {
            var drawn = Deck.TryDrawCard();
            if (drawn != null)
                Deck.DiscardCard(drawn, -1, -1);
            return drawn;
        }

        private AgentAction AskAction(Player player, List<Player> alive, List<Action> actions,
            Card? cause = null, Player? source = null, DecisionKind decision = DecisionKind.Turn)
        {
            observationCancellation.ThrowIfCancellationRequested();
            if (observeStep != null)
            {
                observedDecisions++;
                PublishStep(GameStepKind.Decision, player, decision, cause, source, actions);
                observationCancellation.ThrowIfCancellationRequested();
            }
            var offered = actions.Select(action => new Action
            {
                PlayedCard = action.PlayedCard,
                PotencialTargets = [.. action.PotencialTargets]
            }).ToList();
            var reply = player.Agent.Step(CreateInfo(player, alive, offered, cause, source, decision));
            observationCancellation.ThrowIfCancellationRequested();
            if (reply == null || !actions.Any(action =>
                ReferenceEquals(action.PlayedCard, reply.PlayedCard) && action.PotencialTargets.Contains(reply.target)))
                throw new InvalidOperationException($"Player {player.Id + 1} chose an action that was not offered during {decision}.");
            if (observeStep != null)
                previousMove = new GameMoveSnapshot(player.Id, decision, reply.PlayedCard, reply.target, cause);
            return reply;
        }

        private void PublishStep(GameStepKind kind, Player? player = null, DecisionKind? phase = null,
            Card? trigger = null, Player? source = null, List<Action>? actions = null, GameResoult? result = null)
        {
            if (observeStep == null) return;
            var players = previousSeating.Select(p => new GamePlayerSnapshot(
                p.Id, p.Role, p.LifePoints, p.MaxLifePoints, p.Hand.ToArray(), p.CardsInPlay.ToArray())).ToArray();
            var choices = actions?.Select(a => new GameActionSnapshot(a.PlayedCard, a.PotencialTargets.ToArray())).ToArray();
            observeStep(new GameStepSnapshot(kind, turn, observedDecisions, turnPlayer?.Id ?? -1, player?.Id ?? -1,
                phase, trigger, source?.Id ?? -1, players, choices ?? [], previousMove,
                Deck.DrawCount, Deck.DiscardCount, Deck.TopDiscard, result?.WinningRole,
                result?.WinningPlayers.Select(p => p.Id).ToArray() ?? []));
        }

        private void DiscardExcess(Player player, List<Player> alive)
        {
            while (player.Hand.Count > player.LifePoints)
            {
                var offers = player.Hand.Select(card => new Action { PlayedCard = card, PotencialTargets = [-2] }).ToList();
                var choice = AskAction(player, alive, offers, decision: DecisionKind.Discard).PlayedCard!;
                player.Hand.Remove(choice);
                Deck.DiscardCard(choice, -1, -1);
            }
            CheckCardIntegrity();
        }

        private List<Action> BuildActions(int playerIndex, List<Player> alivePlayers, bool bangNotUsed)
        {

            var player = alivePlayers[playerIndex];
            var actions = new List<Action>();

            foreach (var card in player.Hand)
            {
                if (card.Color == CardBangColor.Blue && card.Type != CardBangType.Jail &&
                    player.CardsInPlay.Any(placed => placed.Type == card.Type))
                    continue;

                switch (card.Type)
                {
                    case CardBangType.Bang:
                        {
                            if (bangNotUsed || player.InfiniteBangs())
                            {
                                actions.Add(new Action
                                {
                                    PlayedCard = card,
                                    PotencialTargets = GetAllPlayersInRange(playerIndex, alivePlayers, player.GetRange())
                                });
                            }
                            else
                            {
                                actions.Add(new Action
                                {
                                    PlayedCard = card,
                                    PotencialTargets = []
                                });
                            }
                        }
                        break;
                    case CardBangType.Duel:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = alivePlayers.Select(p => p.Id).Where(id => id != alivePlayers[playerIndex].Id).ToArray()
                            });
                        }
                        break;

                    case CardBangType.CatBalou:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = alivePlayers
                                                     .Where(HasAnyCards)
                                                     .Select(p => p.Id)
                                                     .Where(id => id != alivePlayers[playerIndex].Id).ToArray()
                            });
                        }
                        break;
                    case CardBangType.Jail:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = alivePlayers
                                                    .Where(p => p.Role != PlayerRole.Sheriff && !p.CardsInPlay.Any(c => c.Type == CardBangType.Jail))
                                                    .Select(p => p.Id)
                                                    .Where(id => id != alivePlayers[playerIndex].Id).ToArray()
                            });
                        }
                        break;
                    case CardBangType.Dinamite:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = [alivePlayers[playerIndex].Id]
                            });
                        }
                        break;
                    case CardBangType.Panic:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = GetAllPlayersInRange(playerIndex, alivePlayers,
                                    1 + (player.HasScope() ? 1 : 0), requireCards: true)
                            });
                        }
                        break;
                    case CardBangType.Beer:
                        actions.Add(new Action { PlayedCard = card, PotencialTargets = [-1] });
                        break;
                    case CardBangType.Missed:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = []
                            });
                        }
                        break;

                    default:
                        {
                            actions.Add(new Action
                            {
                                PlayedCard = card,
                                PotencialTargets = [-1]
                            });
                        }
                        break;
                }

            }


            actions.Add(new Action { PotencialTargets = [-1] });
            return actions;
        }

        private GameResoult? PlayAction(int playerIndex, AgentAction action, List<Player> alivePlayers, ref bool bangNotUsed)
        {
            if (action.PlayedCard == null)
            {
                return null;
            }

            var actor = alivePlayers[playerIndex];
            if (!actor.Hand.Remove(action.PlayedCard))
                throw new InvalidOperationException("The selected card is not in the active player's hand.");

            if (action.PlayedCard.Color != CardBangColor.Blue)
                Deck.DiscardCard(action.PlayedCard, actor.Id, action.target);
            if (action.PlayedCard.Color == CardBangColor.Blue)
            {
                if (action.PlayedCard.IsGun())
                {
                    var potencialGun = alivePlayers[playerIndex].CardsInPlay.FirstOrDefault(c => c.IsGun());
                    if (potencialGun != null)
                    {
                        Deck.DiscardCard(potencialGun, -1, -1);
                        alivePlayers[playerIndex].CardsInPlay.Remove(potencialGun);
                    }

                    alivePlayers[playerIndex].CardsInPlay.Add(action.PlayedCard);
                }
                else if (action.PlayedCard.Type == CardBangType.Barrel
                    || action.PlayedCard.Type == CardBangType.scope
                    || action.PlayedCard.Type == CardBangType.Mustang)
                {

                    alivePlayers[playerIndex].CardsInPlay.Add(action.PlayedCard);

                }
                else if (action.PlayedCard.Type == CardBangType.Dinamite
                    || action.PlayedCard.Type == CardBangType.Jail)
                {
                    GetPlayerById(action.target).CardsInPlay.Add(action.PlayedCard);
                }

                return null;
            }

            var cause = action.PlayedCard;
            switch (action.PlayedCard.Type)
            {
                case CardBangType.Beer:
                    if (alivePlayers.Count > 2 && actor.LifePoints < actor.MaxLifePoints)
                        actor.LifePoints++;
                    break;
                case CardBangType.Bang:
                    bangNotUsed = false;
                    var target = GetPlayerById(action.target);
                    if (!Defended(target, actor, cause, alivePlayers))
                        ApplyDamage(target, 1, actor, cause, alivePlayers, alivePlayers.Count);
                    return CheckForWin(alivePlayers);

                case CardBangType.CatBalou:
                    Deck.DiscardCard(ChooseTargetCard(actor, GetPlayerById(action.target), cause, alivePlayers), -1, -1);
                    break;

                case CardBangType.Duel:
                    var responder = GetPlayerById(action.target);
                    var opponent = actor;
                    while (Defended(responder, opponent, cause, alivePlayers))
                        (responder, opponent) = (opponent, responder);
                    ApplyDamage(responder, 1, responder == actor ? null : actor, cause, alivePlayers, alivePlayers.Count);
                    return CheckForWin(alivePlayers);

                case CardBangType.Gatling:
                case CardBangType.Indians:
                    // All targets of one card use the original participant count for Beer.
                    var targets = alivePlayers.Skip(playerIndex + 1).Concat(alivePlayers.Take(playerIndex)).ToArray();
                    verification?.Record(RuleCheck.AreaAttackTargets, turn,
                        !targets.Contains(actor) && targets.ToHashSet().SetEquals(alivePlayers.Where(p => p != actor))
                            && targets.Length == alivePlayers.Count - 1 ? null : $"{cause.Type}: nesprávny zoznam zasiahnutých hráčov.");
                    int participants = alivePlayers.Count;
                    foreach (var other in targets)
                    {
                        if (!Defended(other, actor, cause, alivePlayers))
                            ApplyDamage(other, 1, actor, cause, alivePlayers, participants);
                    }
                    return CheckForWin(alivePlayers);

                case CardBangType.GeneralStore:
                    var market = new List<Card>();
                    DrawCards(market, alivePlayers.Count);
                    foreach (var buyer in alivePlayers.Skip(playerIndex).Concat(alivePlayers.Take(playerIndex)))
                    {
                        if (market.Count == 0)
                            break;
                        var offers = market.Select(c => new Action { PlayedCard = c, PotencialTargets = [-1] }).ToList();
                        var pick = AskAction(buyer, alivePlayers, offers, cause, actor, DecisionKind.StorePick).PlayedCard!;
                        market.Remove(pick);
                        buyer.Hand.Add(pick);
                    }
                    break;
                case CardBangType.Panic:
                    actor.Hand.Add(ChooseTargetCard(actor, GetPlayerById(action.target), cause, alivePlayers));
                    break;
                case CardBangType.Salon:
                    {
                        alivePlayers.ForEach(p =>
                        {
                            if (p.LifePoints < p.MaxLifePoints)
                            {
                                p.LifePoints++;
                            }
                        });

                    }
                    break;
                case CardBangType.Stagecoach:
                    DrawCards(actor.Hand, 2);
                    break;
                case CardBangType.WellsFargo:
                    DrawCards(actor.Hand, 3);
                    break;
            }

            return null;
        }

        private GameInfo CreateInfo(Player player, List<Player> alive, List<Action> actions,
            Card? cause = null, Player? source = null, DecisionKind decision = DecisionKind.Turn)
        {
            return new GameInfo
            {
                PlayerRole = player.Role,
                PlayerHelth = player.LifePoints,
                SelfPlayerId = player.Id,
                SeatOrder = previousSeating.Select(p => p.Id).ToArray(),
                Hand = player.Hand.ToArray(),
                CardsInPlayByPlayer = Players.Select(p => p.CardsInPlay.ToArray()).ToArray(),
                GamePlayerLifes = Players.Select(p => p.LifePoints).ToArray(),
                DeadPlayerRoles = Players.Select(p => alive.Contains(p) ? (PlayerRole?)null : p.Role).ToArray(),
                ScherifId = Players.First(p => p.Role == PlayerRole.Sheriff).Id,
                CardsOut = [.. player.CardsInPlay],
                DeckMemory = Deck.DeckMemory.ToArray(),
                AvanableActions = actions,
                CardFromId = source?.Id ?? -1,
                ReactingToCard = cause,
                Decision = decision
            };
        }

        private Card? ChooseResponse(Player player, Player? source, Card cause, List<Player> alive,
            DecisionKind decision, IEnumerable<Card> options, int target)
        {
            var actions = options.Select(c => new Action { PlayedCard = c, PotencialTargets = [target] }).ToList();
            actions.Add(new Action { PlayedCard = null, PotencialTargets = [-1] });
            return AskAction(player, alive, actions, cause, source, decision).PlayedCard;
        }

        private bool Defended(Player player, Player source, Card cause, List<Player> alive)
        {
            bool dodge = cause.Type is CardBangType.Bang or CardBangType.Gatling;
            var barrel = dodge ? player.CardsInPlay.FirstOrDefault(card => card.Type == CardBangType.Barrel) : null;
            if (barrel != null && AutomaticBarrel && DrawForCheck()?.Suit == CardSuit.Hearts)
                return true;

            var answer = dodge ? CardBangType.Missed : CardBangType.Bang;
            var answers = player.Hand.Where(c => c.Type == answer);
            var choice = ChooseResponse(player, source, cause, alive, DecisionKind.Defend,
                barrel != null && !AutomaticBarrel ? answers.Append(barrel) : answers, source.Id);
            if (barrel != null && ReferenceEquals(choice, barrel))
            {
                if (DrawForCheck()?.Suit == CardSuit.Hearts)
                    return true;
                choice = ChooseResponse(player, source, cause, alive, DecisionKind.Defend, answers, source.Id);
            }
            if (choice == null) return false;
            player.Hand.Remove(choice);
            Deck.DiscardCard(choice, player.Id, -1);
            return true;
        }

        private void ApplyDamage(Player player, int damage, Player? killer, Card cause,
            List<Player> alive, int participants)
        {
            player.LifePoints -= damage;
            while (player.LifePoints <= 0 && participants > 2)
            {
                var beer = ChooseResponse(player, killer, cause, alive, DecisionKind.SaveLife,
                    player.Hand.Where(c => c.Type == CardBangType.Beer), -1);
                if (beer == null) break;
                player.Hand.Remove(beer);
                Deck.DiscardCard(beer, player.Id, -1);
                player.LifePoints++;
            }
            if (player.LifePoints > 0) return;
            player.LifePoints = 0;
            alive.Remove(player);
            if (ReferenceEquals(player, turnPlayer))
                turnDeathCause = cause.Type;
            if (player.Role == PlayerRole.Sheriff)
                sheriffDeathTurn = turn;
            DiscardAll(player);
            if (killer == null) return;
            int killerHandBefore = killer.Hand.Count;
            int bounty = Math.Min(3, Deck.AvailableCount);
            if (player.Role == PlayerRole.Bandit)
            {
                DrawCards(killer.Hand, 3);
            }
            else if (killer.Role == PlayerRole.Sheriff && player.Role == PlayerRole.Deputy)
                DiscardAll(killer);

            if (player.Role == PlayerRole.Bandit)
                verification?.Record(RuleCheck.BanditBounty, turn, killer.Hand.Count == killerHandBefore + bounty
                    ? null : $"P{killer.Id + 1} získal {killer.Hand.Count - killerHandBefore} kariet, v balíčku bolo dostupných {bounty}.");
            if (killer.Role == PlayerRole.Sheriff && player.Role == PlayerRole.Deputy)
                verification?.Record(RuleCheck.SheriffPenalty, turn, killer.Hand.Count == 0 && killer.CardsInPlay.Count == 0
                    ? null : $"Šerifovi ostalo {killer.Hand.Count} v ruke a {killer.CardsInPlay.Count} na stole.");
        }

        private void CheckCardIntegrity() =>
            verification?.Record(RuleCheck.DeckIntegrity, Math.Max(1, turn), Deck.CardIntegrityIssue(Players));

        private void CheckSuccessorAfterDeath(Player player, List<Player> alive, Player actual)
        {
            if (verification == null) return;
            RuleCheck? check = turnDeathCause switch
            {
                CardBangType.Dinamite => RuleCheck.AfterDynamite,
                CardBangType.Duel => RuleCheck.AfterDuel,
                _ => null
            };
            if (check == null) return;

            int formerSeat = Array.IndexOf(previousSeating, player);
            Player expected = previousSeating.Skip(formerSeat + 1)
                .Concat(previousSeating.Take(formerSeat)).First(alive.Contains);
            verification.Record(check.Value, turn,
                actual == expected ? null : $"Po P{player.Id + 1} mal ísť P{expected.Id + 1}, nasledoval P{actual.Id + 1}.");
        }

        private void CheckTargetOffers(int actorIndex, List<Player> alive, bool bangNotUsed, List<Action> actions)
        {
            if (verification == null) return;
            Player actor = alive[actorIndex];
            var opponents = alive.Where(p => p != actor);
            IEnumerable<Player> InRange(int range) => alive.Where((player, index) =>
            {
                int gap = Math.Abs(index - actorIndex);
                return gap > 0 && Math.Min(gap, alive.Count - gap) + (player.HasMustang() ? 1 : 0) <= range;
            });

            foreach (var action in actions)
            {
                (RuleCheck Check, IEnumerable<Player> Expected)? rule = action.PlayedCard?.Type switch
                {
                    CardBangType.Bang => (RuleCheck.BangTargets,
                        bangNotUsed || actor.InfiniteBangs() ? InRange(actor.GetRange()) : []),
                    CardBangType.Duel => (RuleCheck.DuelTargets, opponents),
                    CardBangType.Jail => (RuleCheck.JailTargets, opponents.Where(p =>
                        p.Role != PlayerRole.Sheriff && !p.CardsInPlay.Any(c => c.Type == CardBangType.Jail))),
                    CardBangType.Dinamite => (RuleCheck.DynamiteTargets, [actor]),
                    CardBangType.CatBalou => (RuleCheck.CatBalouTargets,
                        opponents.Where(p => p.Hand.Count + p.CardsInPlay.Count > 0)),
                    CardBangType.Panic => (RuleCheck.PanicTargets,
                        InRange(1 + (actor.CardsInPlay.Any(card => card.Type == CardBangType.scope) ? 1 : 0))
                            .Where(p => p.Hand.Count + p.CardsInPlay.Count > 0)),
                    _ => null
                };
                if (rule is not { } targetRule) continue;

                int[] actual = action.PotencialTargets.Where(id => id != -2).ToArray();
                var expected = targetRule.Expected.Select(p => p.Id).ToHashSet();
                var offered = actual.ToHashSet();
                string? issue = offered.Count == actual.Length && offered.SetEquals(expected) ? null
                    : $"P{actor.Id + 1}: očakávané [{string.Join(", ", expected.Order().Select(id => $"P{id + 1}"))}], "
                    + $"ponúknuté [{string.Join(", ", actual.Select(id => id < 0 ? id.ToString() : $"P{id + 1}"))}].";
                verification.Record(targetRule.Check, turn, issue);
                RuleCheck? emptyHandCheck = targetRule.Check switch
                {
                    RuleCheck.DuelTargets => RuleCheck.DuelEmptyHand,
                    RuleCheck.JailTargets => RuleCheck.JailEmptyHand,
                    _ => null
                };
                if (emptyHandCheck is RuleCheck check)
                {
                    foreach (var p in alive.Where(p => p.Hand.Count == 0 && expected.Contains(p.Id)))
                        verification.Record(check, turn,
                            offered.Contains(p.Id) ? null : $"P{p.Id + 1} má prázdnu ruku a chýba medzi cieľmi.");
                }
                if (targetRule.Check == RuleCheck.BangTargets && alive.Count < Players.Length && (bangNotUsed || actor.InfiniteBangs()))
                    verification.Record(RuleCheck.BangTargetsAfterDeath, turn, issue);
                if (targetRule.Check == RuleCheck.PanicTargets)
                {
                    if (actor.HasScope())
                        verification.Record(RuleCheck.PanicWithScope, turn, issue);
                    foreach (var p in alive.Where(p => expected.Contains(p.Id) && p.Hand.Count == 0))
                        verification.Record(RuleCheck.PanicTableOnly, turn,
                            offered.Contains(p.Id) ? null : $"P{p.Id + 1} má kartu na stole a chýba medzi cieľmi.");
                }
            }
        }

        private static void AdvanceToNextLivingPlayer(ref int playerIndex, List<Player> alivePlayers, Player player)
        {
            int currentIndex = alivePlayers.FindIndex(candidate => candidate.Id == player.Id);
            playerIndex = currentIndex >= 0
                ? (currentIndex + 1) % alivePlayers.Count
                : playerIndex % alivePlayers.Count;
        }

        private int[] GetAllPlayersButMe(int playerIndex, List<Player> alivePlayers, bool hasCards = false)
        {
            if (hasCards)
            {
                return alivePlayers.Where(p => p.Hand.Count > 0).Select((p, i) => p.Id).Where(id => id != alivePlayers[playerIndex].Id).ToArray();
            }

            return alivePlayers.Select((p, i) => p.Id).Where(id => id != alivePlayers[playerIndex].Id).ToArray();
        }

        private static bool HasAnyCards(Player player) =>
            player.Hand.Count > 0 || player.CardsInPlay.Count > 0;

        private Card ChooseTargetCard(Player actor, Player victim, Card cause, List<Player> alive)
        {
            var options = victim.CardsInPlay.Select(card => new Action { PlayedCard = card, PotencialTargets = [-1] }).ToList();
            if (victim.Hand.Count > 0)
                options.Add(new Action { PotencialTargets = [-1] });
            var choice = AskAction(actor, alive, options, cause, victim, DecisionKind.CardPick);
            var zone = choice.PlayedCard == null ? victim.Hand : victim.CardsInPlay;
            int index = choice.PlayedCard == null ? GlobalRnd.Rnd.Next(zone.Count) : zone.IndexOf(choice.PlayedCard);
            var card = zone[index];
            zone.RemoveAt(index);
            return card;
        }

        private int[] GetAllPlayersInRange(int playerIndex, List<Player> alivePlayers, int range, bool requireCards = false)
        {
            List<int> result = new List<int>();

            //TO RIGHT
            for (int i = 1; i <= range; i++)
            {
                int targetIndex = (playerIndex + i) % alivePlayers.Count;

                if (targetIndex == playerIndex)
                    break;
                else if (alivePlayers[targetIndex].HasMustang() && i == range)
                    break;
                else if (requireCards && !HasAnyCards(alivePlayers[targetIndex]))
                    continue;

                result.Add(alivePlayers[targetIndex].Id);
            }

            //TO LEFT
            for (int i = 1; i <= range; i++)
            {
                int targetIndex = (playerIndex - i + alivePlayers.Count) % alivePlayers.Count;

                if (targetIndex == playerIndex)
                    break;
                else if (alivePlayers[targetIndex].HasMustang() && i == range)
                    break;
                else if (result.Contains(alivePlayers[targetIndex].Id))
                    break;
                else if (requireCards && !HasAnyCards(alivePlayers[targetIndex]))
                    continue;

                result.Add(alivePlayers[targetIndex].Id);
            }

            return result.ToArray();
        }

        private void DiscardAll(Player player)
        {
            player.Hand.ForEach(c => Deck.DiscardCard(c, -1, -1));
            player.CardsInPlay.ForEach(c => Deck.DiscardCard(c, -1, -1));
            player.Hand.Clear();
            player.CardsInPlay.Clear();
        }

        private GameResoult? CheckForWin(List<Player> alivePlayers)
        {
            List<Player> bandits = [];
            List<Player> deputys = [];
            Player? scheriff = null;
            Player? renegad = null;

            for (int i = 0; i < alivePlayers.Count; i++)
            {
                switch (alivePlayers[i].Role)
                {
                    case PlayerRole.Bandit:
                        bandits.Add(alivePlayers[i]);
                        break;
                    case PlayerRole.Renegade:
                        renegad = alivePlayers[i];
                        break;
                    case PlayerRole.Deputy:
                        deputys.Add(alivePlayers[i]);
                        break;
                    case PlayerRole.Sheriff:
                        scheriff = alivePlayers[i];
                        break;
                }
            }

            // A dead sheriff always ends the game.  The renegade wins only when
            // they are the sole survivor; in every other case the bandit side
            // wins.  This also prevents a deputy-only game from continuing.
            if (scheriff == null)
            {
                if (bandits.Count == 0 && deputys.Count == 0 && renegad != null)
                {
                    return new GameResoult
                    {
                        WinningRole = PlayerRole.Renegade,
                        WinningPlayers = [renegad]
                    };
                }

                return new GameResoult
                {
                    WinningRole = PlayerRole.Bandit,
                    WinningPlayers = Players.Where(player => player.Role == PlayerRole.Bandit).ToArray()
                };
            }
            else if (scheriff != null && bandits.Count == 0 && renegad == null)
            {
                return new GameResoult
                {
                    WinningRole = PlayerRole.Sheriff,
                    WinningPlayers = Players.Where(player => player.Role is PlayerRole.Sheriff or PlayerRole.Deputy).ToArray()
                };
            }
            return null;
        }

        private Player GetPlayerById(int id)
        {
            return Players.First(p => p.Id == id);
        }
    }
}
