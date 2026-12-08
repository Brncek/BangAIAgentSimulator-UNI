using System;
using System.Collections.Generic;
using System.Text;

namespace BangSimulatorLib.Game
{
    public class Card
    {
        public CardBangType Type {  get; init; }
        public CardValue Value { get; init; }
        public CardSuit Suit { get; init; }
        public CardBangColor Color => (int)Type >= (int)CardBangType.Bang ? CardBangColor.Brown : CardBangColor.Blue;
        public string DisplayName => Type switch
        {
            CardBangType.Dinamite => "Dynamite",
            CardBangType.Vulcanic => "Volcanic",
            CardBangType.scope => "Scope",
            CardBangType.Carabine => "Rev. Carabine",
            CardBangType.Salon => "Saloon",
            CardBangType.Bang => "BANG!",
            CardBangType.Missed => "Missed!",
            CardBangType.Panic => "Panic!",
            CardBangType.Indians => "Indians!",
            CardBangType.CatBalou => "Cat Balou",
            CardBangType.GeneralStore => "General Store",
            CardBangType.WellsFargo => "Wells Fargo",
            _ => Type.ToString()
        };


        public Card(CardBangType type, CardValue value, CardSuit suit)
        {
            Type = type;
            Value = value;
            Suit = suit;
        }

        public bool IsGun()
        {
            return Type >= CardBangType.Remington && Type <= CardBangType.Winchester;
        }

        public override string ToString()
        {
            return $"{DisplayName} of {Suit} ({Value})";
        }
    }

    public enum CardBangType
    {
        //Blue

        //Perks
        Barrel,  
        scope,
        Mustang,

        // BadBlues
        Dinamite,
        Jail,
        //

        // Guns
        Remington, 
        Carabine, 
        Schofield,
        Vulcanic,
        Winchester,
        //

        // Brown
        Bang, // BANG!! 
        Beer, // +1 life when the effect is available

        CatBalou, // take someone's card and put it in the discard pile
        Duel, // challenge someone to a duel, they have to play a bang card or lose a life point, then you have to do the same, until one of you can't play a bang card
        Gatling, // play a bang card for each player, all players have to play a miss card or lose a life point
        GeneralStore, // all players choose a displayed card in turn order
        Indians, // all players have to play a bang card or lose a life point, starting with the player who played the card
        Missed, // play this card to avoid losing a life point when someone plays a bang card against you
        Panic, // take a card from a player at effective distance 1
        Salon, // everybody gets +1 lifr if posible
        Stagecoach, // + 2 cards
        WellsFargo // + 3 cards

    }

    public enum CardBangColor
    {
        Blue, Brown
    }

    public enum CardValue
    {
        Two, Three, Four, Five, Six, Seven, Eight, Nine, Ten, Jack, Queen, King, Ace
    }

    public enum CardSuit
    {
        Hearts, Diamonds, Clubs, Spades
    }


}
