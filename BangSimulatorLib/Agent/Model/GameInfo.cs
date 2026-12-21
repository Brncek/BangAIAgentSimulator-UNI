using BangSimulatorLib.Game;

namespace BangSimulatorLib.Agent.Model
{
    public enum DecisionKind { Turn, Defend, SaveLife, StorePick, Discard, CardPick }

    public class GameInfo
    {
        public PlayerRole PlayerRole { get; set; }

        public int[] GamePlayerLifes { get; set; } = [];

        public int ScherifId { get; set; }

        public int PlayerHelth { get; set; } = 0;

        public int SelfPlayerId { get; set; } = -1;
        // Fixed clockwise seat order for this game. Entries are stable player IDs.
        public int[] SeatOrder { get; set; } = [];
        public int SelfSeatIndex => Array.IndexOf(SeatOrder, SelfPlayerId);
        public Card[] Hand { get; set; } = [];
        // Indexed by player ID. Only public cards on the table are included.
        public Card[][] CardsInPlayByPlayer { get; set; } = [];

        // Indexed by player ID. A role becomes public only after elimination.
        public PlayerRole?[] DeadPlayerRoles { get; set; } = [];
        public DecisionKind Decision { get; set; }

        // -1 also applies to damage without an attacker (Dynamite).
        public int CardFromId { get; set; } = -1;

        public Card? ReactingToCard { get; set; }

        public List<Action> AvanableActions { get; set; } = [];

        public List<Card> CardsOut { get; set; } = [];

        public DeckMemory[] DeckMemory { get; set; } = [];

        // The encoded action indices are shared by every supported roster size.
        public int NumTargets => GameEngine.MaxPlayers + 2;
        public const int MaxCardChoices = 8;
        public int EndTurnIndex => Enum.GetValues<CardBangType>().Length * NumTargets;
        public int ActionSpaceSize => EndTurnIndex + 1 + MaxCardChoices;
        public bool IsCardChoice => Decision is DecisionKind.StorePick or DecisionKind.CardPick;


        public (float[] State, float[] Mask) Encode()
        {
            const int playerSlots = GameEngine.MaxPlayers;
            int playerCount = GamePlayerLifes.Length;
            if (playerCount > playerSlots)
                throw new InvalidOperationException($"The observation supports at most {playerSlots} players.");
            List<float> features = [];

            features.AddRange(OneHot((int)PlayerRole, 0, Enum.GetValues(typeof(PlayerRole)).Length - 1));
            // Unoccupied player IDs have zero life, no table cards or revealed role.
            for (int id = 0; id < playerSlots; id++)
                features.Add(NormalizeLife(GamePlayerLifes.ElementAtOrDefault(id), id));

            features.AddRange(OneHot(ScherifId, 0, playerSlots - 1));

            //---REACTION CONTEXT
            // The source id and card type tell an agent who initiated an
            // interaction and what it is responding to (for example, a Duel).
            int cardTypeCount = Enum.GetValues(typeof(CardBangType)).Length;

            features.AddRange(OneHot(CardFromId, -1, playerSlots - 1));
            features.Add(ReactingToCard != null ? 1f : 0f);
            features.AddRange(OneHot(
                ReactingToCard == null ? -1 : (int)ReactingToCard.Type,
                0,
                cardTypeCount - 1));

            features.AddRange(OneHot(SelfPlayerId, 0, playerSlots - 1));
            features.AddRange(OneHot(SelfSeatIndex, 0, playerSlots - 1));
            features.Add(NormalizeLife(PlayerHelth, SelfPlayerId));
            // Negative raw life matters during a rescue, e.g. after Dynamite.
            features.Add(Decision == DecisionKind.SaveLife
                ? Math.Clamp((1f - PlayerHelth) / 3f, 0f, 1f) : 0f);
            features.AddRange(EncodeCardCounts(Hand, cardTypeCount));
            int blueTypeCount = (int)CardBangType.Bang;
            for (int i = 0; i < playerSlots; i++)
            {
                int occupant = i < playerCount && i < SeatOrder.Length ? SeatOrder[i] : -1;
                features.AddRange(OneHot(occupant, 0, playerSlots - 1));
            }
            for (int id = 0; id < playerSlots; id++)
            {
                var cards = id < playerCount && id < CardsInPlayByPlayer.Length
                    ? CardsInPlayByPlayer[id] : Array.Empty<Card>();
                features.AddRange(EncodeCardCounts(cards, blueTypeCount));
            }

            //---DECK MEMORY

            int memoryLimit = Math.Max(0, Deck.MemLimit);

            if (memoryLimit > 0)
            {
                int memorySize = Math.Clamp(Deck.MemSize, 0, memoryLimit);

                int cardValueCount = Enum.GetValues(typeof(CardValue)).Length;
                int cardSuitCount = Enum.GetValues(typeof(CardSuit)).Length;

                int eventSize = 1 + cardTypeCount + playerSlots
                                + NumTargets + cardValueCount + cardSuitCount;

                var recentMemory = (DeckMemory ?? Array.Empty<DeckMemory>())
                    .Where(m => m != null && m.plaied != null)
                    .TakeLast(memorySize)
                    .ToArray();

                // Always reserve MemLimit slots in the state.
                // Events are right-aligned; unused slots remain all zero.
                int padding = memoryLimit - recentMemory.Length;

                for (int slot = 0; slot < memoryLimit; slot++)
                {
                    if (slot < padding)
                    {
                        features.AddRange(Enumerable.Repeat(0f, eventSize));
                        continue;
                    }

                    var item = recentMemory[slot - padding];

                    features.Add(1f); // This memory slot contains an event.
                    features.AddRange(OneHot((int)item.plaied.Type, 0, cardTypeCount - 1));
                    features.AddRange(OneHot(item.pId, 0, playerSlots - 1));
                    features.AddRange(OneHot(item.targetId, -2, playerSlots - 1));
                    features.AddRange(OneHot((int)item.plaied.Value, 0, cardValueCount - 1));
                    features.AddRange(OneHot((int)item.plaied.Suit, 0, cardSuitCount - 1));
                }
            }

            features.AddRange(OneHot((int)Decision, 0, Enum.GetValues<DecisionKind>().Length - 1));
            int roleCount = Enum.GetValues<PlayerRole>().Length;
            for (int id = 0; id < playerSlots; id++)
            {
                var role = id < playerCount && id < DeadPlayerRoles.Length ? DeadPlayerRoles[id] : null;
                features.AddRange(OneHot(role.HasValue ? (int)role.Value : -1, 0, roleCount - 1));
            }
            for (int i = 0; i < MaxCardChoices; i++)
            {
                bool offered = IsCardChoice && i < AvanableActions.Count;
                var card = offered ? AvanableActions[i].PlayedCard : null;
                features.Add(offered ? 1f : 0f);
                features.AddRange(OneHot(card == null ? -1 : (int)card.Type, 0, cardTypeCount - 1));
                features.AddRange(OneHot(card == null ? -1 : (int)card.Value, 0, Enum.GetValues<CardValue>().Length - 1));
                features.AddRange(OneHot(card == null ? -1 : (int)card.Suit, 0, Enum.GetValues<CardSuit>().Length - 1));
            }
            return (features.ToArray(), BuildMask());
        }


        private float NormalizeLife(int life, int playerId)
        {
            // Player.Reset sets the sheriff to five lives and all other roles to four.
            int maxLife = playerId == ScherifId ? 5 : 4;
            return Math.Clamp(life / (float)maxLife, 0f, 1f);
        }

        private static float[] EncodeCardCounts(Card[] cards, int typeCount)
        {
            var counts = new float[typeCount];
            foreach (var card in cards)
            {
                int type = (int)card.Type;
                if (type >= 0 && type < typeCount)
                    counts[type]++;
            }
            for (int i = 0; i < counts.Length; i++)
                counts[i] /= 1f + counts[i];
            return counts;
        }

        private float[] BuildMask()
        {
            float[] mask = new float[ActionSpaceSize];
            if (IsCardChoice)
            {
                if (AvanableActions.Count > MaxCardChoices)
                    throw new InvalidOperationException("Too many visible card choices.");
                for (int i = 0; i < AvanableActions.Count; i++)
                    mask[EndTurnIndex + 1 + i] = 1f;
                return mask;
            }

            foreach (var action in AvanableActions)
            {
                if (action.PlayedCard == null)
                {
                    mask[EndTurnIndex] = 1f;
                    continue;
                }

                foreach (var t in action.PotencialTargets)
                {
                    int slot = TargetSlot(t);
                    if (slot < 0 || t >= GamePlayerLifes.Length || slot >= NumTargets) continue;
                    mask[ActionIndex(action.PlayedCard.Type, t)] = 1f;
                }
            }

            return mask;
        }

        private int TargetSlot(int target) => target + 2;

        private int ActionIndex(CardBangType card, int target)
            => (int)card * NumTargets + TargetSlot(target);

        // Decode a flat action index back into (card, target) for stepping the env.
        // Use this on the agent side after argmax / sampling.
        public (CardBangType? Card, int Target, bool EndTurn) DecodeAction(int index)
        {
            if (IsCardChoice)
            {
                var selected = ResolveEncodedAction(index);
                return (selected.PlayedCard?.Type, selected.target, false);
            }
            if (index == EndTurnIndex) return (null, -1, true);
            int card = index / NumTargets;
            int slot = index % NumTargets;
            return ((CardBangType)card, slot - 2, false);
        }

        public AgentAction ResolveEncodedAction(int index)
        {
            if (IsCardChoice)
            {
                int choice = index - EndTurnIndex - 1;
                if (choice >= 0 && choice < AvanableActions.Count && choice < MaxCardChoices)
                {
                    var selected = AvanableActions[choice];
                    return new AgentAction { PlayedCard = selected.PlayedCard, target = selected.PotencialTargets[0] };
                }
                throw new InvalidOperationException($"Action index {index} is not an offered card choice.");
            }
            if (index < 0 || index > EndTurnIndex)
                throw new InvalidOperationException($"Action index {index} is out of range.");
            var (type, target, _) = DecodeAction(index);
            if (target >= GamePlayerLifes.Length)
                throw new InvalidOperationException($"Action index {index} targets an unoccupied player ID.");
            var action = AvanableActions.FirstOrDefault(a => a.PlayedCard?.Type == type && a.PotencialTargets.Contains(target))
                ?? throw new InvalidOperationException($"Action index {index} is not offered.");
            return new AgentAction { PlayedCard = action.PlayedCard, target = target };
        }

        private float[] OneHot(int data, int minNum, int maxNum)
        {
            int range = maxNum - minNum + 1;
            float[] oneHot = new float[range];
            if (data >= minNum && data <= maxNum)
            {
                oneHot[data - minNum] = 1f;
            }
            return oneHot;
        }
    }


    public class Action
    {
        public Card? PlayedCard { get; set; }
        public int[] PotencialTargets { get; set; } = [];

        public override string ToString()
        {
            return "PlayedCard: " + (PlayedCard != null ? PlayedCard.ToString() : "None") + ", PotencialTargets: [" + string.Join(", ", PotencialTargets) + "]";
        }
    }
}
