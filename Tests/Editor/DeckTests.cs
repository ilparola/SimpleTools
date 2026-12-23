using System;
using System.Linq;
using NUnit.Framework;
using SimpleTools.Cards;

namespace SimpleTools.Tests
{
    public sealed class DeckTests
    {
        [Test]
        public void DiscardsComeBackOnlyWhenTheDrawPileIsEmpty()
        {
            var deck = new Deck<string>(new[] { "a", "b", "c" }, new Random(3));
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(deck.Draw());
            }

            Assert.IsFalse(deck.Draw(), "every card is in hand");
            Assert.IsTrue(deck.Discard("a"));
            Assert.IsFalse(deck.Discard("a"), "no longer in hand");
            Assert.IsTrue(deck.Discard("b"));
            Assert.AreEqual(2, deck.DiscardCount);

            Assert.IsTrue(deck.Draw());
            Assert.AreEqual(0, deck.DiscardCount);
            Assert.AreEqual(1, deck.DrawCount);
            Assert.IsTrue(deck.Draw());
            CollectionAssert.AreEquivalent(new[] { "a", "b", "c" }, deck.Hand);
        }

        [Test]
        public void TheSameSeedGivesTheSameOrder()
        {
            int[] DrawAll(int seed)
            {
                var deck = new Deck<int>(Enumerable.Range(0, 20), new Random(seed));
                while (deck.Draw())
                {
                }

                return deck.Hand.ToArray();
            }

            CollectionAssert.AreEqual(DrawAll(5), DrawAll(5));
            CollectionAssert.AreNotEqual(DrawAll(5), DrawAll(6));
        }
    }
}
