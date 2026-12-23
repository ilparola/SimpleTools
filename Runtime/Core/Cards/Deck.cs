using System;
using System.Collections.Generic;

namespace SimpleTools.Cards
{
    // Draw pile, hand and discard pile. The discard pile is shuffled back when the draw pile runs out; cards in
    // hand stay there until discarded. The injected Random makes a game repeatable.
    public sealed class Deck<TCard>
    {
        private readonly Random _random;
        private readonly List<TCard> _drawPile;
        private readonly List<TCard> _hand = new List<TCard>();
        private readonly List<TCard> _discardPile = new List<TCard>();

        public IReadOnlyList<TCard> Hand => _hand;
        public int DrawCount => _drawPile.Count;
        public int DiscardCount => _discardPile.Count;

        public Deck(IEnumerable<TCard> cards, Random random)
        {
            _random = random;
            _drawPile = new List<TCard>(cards);
            Shuffle(_drawPile);
        }

        // Draws one card into the hand; false when every card is already there
        public bool Draw()
        {
            if (_drawPile.Count == 0)
            {
                if (_discardPile.Count == 0)
                {
                    return false;
                }

                _drawPile.AddRange(_discardPile);
                _discardPile.Clear();
                Shuffle(_drawPile);
            }

            int top = _drawPile.Count - 1;
            _hand.Add(_drawPile[top]);
            _drawPile.RemoveAt(top);
            return true;
        }

        // Moves a card from the hand to the discard pile; false when it is not in the hand
        public bool Discard(TCard card)
        {
            if (!_hand.Remove(card))
            {
                return false;
            }

            _discardPile.Add(card);
            return true;
        }

        private void Shuffle(List<TCard> cards)
        {
            for (int i = cards.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (cards[i], cards[j]) = (cards[j], cards[i]);
            }
        }
    }
}
