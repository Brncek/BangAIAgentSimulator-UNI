using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace BangSimulatorLib.Game
{
    public class Deck
    {
        private Stack<Card> deck;
        private List<Card> discardPile;
        private readonly HashSet<Card> originalCards = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Card> seenCards = new(ReferenceEqualityComparer.Instance);

        public static int MemSize { get; private set; }

        public static int MemLimit { get; private set; }

        public int[,] PlayerToPlayerBang { get; set; }
        public LinkedList<DeckMemory> DeckMemory { get; set; } = [];
        public int AvailableCount => deck.Count + discardPile.Count;
        public int DrawCount => deck.Count;
        public int DiscardCount => discardPile.Count;
        public Card? TopDiscard => discardPile.Count > 0 ? discardPile[^1] : null;
        
        static Deck()
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("GameConfig.json", optional: false, reloadOnChange: true)
                .Build();

            MemSize = configuration.GetValue<int>("MemSize");
        }

        public static void SetDeckMemory(int size, int limit)
        {
            MemSize = size;
            MemLimit = limit;
        }

        public Deck(int pCount)
        {
            deck = new Stack<Card>();
            discardPile = [];
            PlayerToPlayerBang = new int[pCount, pCount];

            Reset(trackIntegrity: false);
        }

        public void Reset(bool trackIntegrity = true)
        {
            discardPile.Clear();
            deck.Clear();
            DeckMemory.Clear();

            for (int i = 0; i < PlayerToPlayerBang.GetLength(0); i++)
            {
                for (int j = 0; j < PlayerToPlayerBang.GetLength(1); j++)
                {
                    PlayerToPlayerBang[i, j] = 0;
                }
            }

            discardPile = getDeck();
            originalCards.Clear();
            seenCards.Clear();
            if (trackIntegrity)
                originalCards.UnionWith(discardPile);
            ShuffleFromDiscard();
        }

        internal string? CardIntegrityIssue(IEnumerable<Player> players)
        {
            seenCards.Clear();
            string? CheckZone(IEnumerable<Card> cards, string zone)
            {
                foreach (var card in cards)
                {
                    if (!originalCards.Contains(card))
                        return $"Karta mimo pôvodného balíčka: {card} ({zone}).";
                    if (!seenCards.Add(card))
                        return $"Tá istá karta je evidovaná viackrát: {card} ({zone}).";
                }
                return null;
            }

            var issue = CheckZone(deck, "balíček") ?? CheckZone(discardPile, "odhadzovací balík");
            if (issue != null) return issue;
            foreach (var player in players)
            {
                issue = CheckZone(player.Hand, $"ruka P{player.Id + 1}")
                    ?? CheckZone(player.CardsInPlay, $"stôl P{player.Id + 1}");
                if (issue != null) return issue;
            }
            return seenCards.Count == originalCards.Count
                ? null : $"V herných zónach chýba {originalCards.Count - seenCards.Count} kariet.";
        }

        internal string? BaseDeckCompositionIssue()
        {
            (CardBangType Type, int Count)[] expected = [
                (CardBangType.Barrel, 2), (CardBangType.scope, 1), (CardBangType.Mustang, 2),
                (CardBangType.Dinamite, 1), (CardBangType.Jail, 3), (CardBangType.Remington, 1),
                (CardBangType.Carabine, 1), (CardBangType.Schofield, 3), (CardBangType.Vulcanic, 2),
                (CardBangType.Winchester, 1), (CardBangType.Bang, 25), (CardBangType.Beer, 6),
                (CardBangType.CatBalou, 4), (CardBangType.Duel, 3), (CardBangType.Gatling, 1),
                (CardBangType.GeneralStore, 2), (CardBangType.Indians, 2), (CardBangType.Missed, 12),
                (CardBangType.Panic, 4), (CardBangType.Salon, 1), (CardBangType.Stagecoach, 2),
                (CardBangType.WellsFargo, 1)
            ];
            if (originalCards.Count != 80)
                return $"Balíček obsahuje {originalCards.Count} kariet, očakáva sa 80.";
            foreach (var (type, count) in expected)
            {
                int actual = originalCards.Count(card => card.Type == type);
                if (actual != count)
                    return $"{type}: {actual} kariet, očakáva sa {count}.";
            }
            return null;
        }

        public Card DrawCard() => TryDrawCard() ?? throw new InvalidOperationException("The draw and discard piles are empty.");

        public Card? TryDrawCard()
        {
            if (deck.Count == 0)
                ShuffleFromDiscard();
            return deck.TryPop(out var card) ? card : null;
        }

        public void DiscardCard(Card card,  int playerIndex, int targetId)
        {
            if (card == null)
                return;

            if (card.Type == CardBangType.Bang && targetId >= 0)
            {
                PlayerToPlayerBang[playerIndex, targetId]++;
            }

            discardPile.Add(card);
        
            if (playerIndex != -1)
            {
                if(Deck.MemSize > 0)
                {
                    DeckMemory.AddFirst(new DeckMemory(card, playerIndex, targetId));
                    if (DeckMemory.Count > Deck.MemSize)
                        DeckMemory.RemoveLast();
                }
            }
        }

        private void ShuffleFromDiscard()
        {
            Random rnd = GlobalRnd.Rnd;

            for (int i = discardPile.Count - 1; i > 0; i--)
            {
                int j = rnd.Next(0, i + 1);
                var temp = discardPile[i];
                discardPile[i] = discardPile[j];
                discardPile[j] = temp;
            }

            foreach (var card in discardPile)
            {
                deck.Push(card);
            }

            discardPile.Clear();
        }

        private List<Card> getDeck()
        {
            List<Card> cards = new List<Card>();

            cards.Add(new Card(CardBangType.Barrel, CardValue.Queen, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Barrel, CardValue.King, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Dinamite, CardValue.Two, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.Jail, CardValue.Jack, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Jail, CardValue.Four, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Jail, CardValue.Ten, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Mustang, CardValue.Eight, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Mustang, CardValue.Nine, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.Remington, CardValue.King, CardSuit.Clubs));
            
            cards.Add(new Card(CardBangType.Carabine, CardValue.Ace, CardSuit.Clubs));

            cards.Add(new Card(CardBangType.Schofield, CardValue.Jack, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Schofield, CardValue.Queen, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Schofield, CardValue.King, CardSuit.Spades));

            cards.Add(new Card(CardBangType.scope, CardValue.Ace, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Vulcanic, CardValue.Ten, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Vulcanic, CardValue.Ten, CardSuit.Clubs));

            cards.Add(new Card(CardBangType.Winchester, CardValue.Eight, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Bang, CardValue.Ace, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Bang, CardValue.Two, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Three, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Four, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Five, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Six, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Seven, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Eight, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Nine, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Ten, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Jack, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Queen, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.King, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Ace, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Bang, CardValue.Two, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Three, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Four, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Five, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Six, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Seven, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Eight, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Nine, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Bang, CardValue.Queen, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Bang, CardValue.King, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Bang, CardValue.Ace, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.Beer, CardValue.Six, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Beer, CardValue.Seven, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Beer, CardValue.Eight, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Beer, CardValue.Nine, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Beer, CardValue.Ten, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Beer, CardValue.Jack, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.CatBalou, CardValue.King, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.CatBalou, CardValue.Nine, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.CatBalou, CardValue.Ten, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.CatBalou, CardValue.Jack, CardSuit.Diamonds));

            cards.Add(new Card(CardBangType.Duel, CardValue.Queen, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Duel, CardValue.Jack, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Duel, CardValue.Eight, CardSuit.Clubs));

            cards.Add(new Card(CardBangType.Gatling, CardValue.Ten, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.GeneralStore, CardValue.Nine, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.GeneralStore, CardValue.Queen, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Indians, CardValue.King, CardSuit.Diamonds));
            cards.Add(new Card(CardBangType.Indians, CardValue.Ace, CardSuit.Diamonds));

            cards.Add(new Card(CardBangType.Missed, CardValue.Ten, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Missed, CardValue.Jack, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Missed, CardValue.Queen, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Missed, CardValue.King, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Missed, CardValue.Ace, CardSuit.Clubs));
            cards.Add(new Card(CardBangType.Missed, CardValue.Two, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Three, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Four, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Five, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Six, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Seven, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Missed, CardValue.Eight, CardSuit.Spades));

            cards.Add(new Card(CardBangType.Panic, CardValue.Jack, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Panic, CardValue.Queen, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Panic, CardValue.Ace, CardSuit.Hearts));
            cards.Add(new Card(CardBangType.Panic, CardValue.Eight, CardSuit.Diamonds));

            cards.Add(new Card(CardBangType.Salon, CardValue.Five, CardSuit.Hearts));

            cards.Add(new Card(CardBangType.Stagecoach, CardValue.Nine, CardSuit.Spades));
            cards.Add(new Card(CardBangType.Stagecoach, CardValue.Nine, CardSuit.Spades));

            cards.Add(new Card(CardBangType.WellsFargo, CardValue.Three, CardSuit.Hearts));

            return cards;
        }
    }


    public class DeckMemory
    {
        public DeckMemory(Card card, int pId, int targetId)
        {
            this.plaied = card;
            this.pId = pId;
            this.targetId = targetId;
        }

        public Card plaied { get; set; }
        public int pId { get; set; }
        public int targetId { get; set; }
    }
}
