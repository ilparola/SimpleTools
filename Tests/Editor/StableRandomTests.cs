using System.Linq;
using NUnit.Framework;
using SimpleTools.Randomness;

namespace SimpleTools.Tests
{
    public sealed class StableRandomTests
    {
        private static float[] Values(string key, int salt) =>
            Enumerable.Range(0, 900).Select(i => StableRandom.Value(key, i % 30, i / 30, salt)).ToArray();

        [Test]
        public void ValuesRepeatAndDependOnKeyAndSalt()
        {
            CollectionAssert.AreEqual(Values("room", 0), Values("room", 0));
            CollectionAssert.AreNotEqual(Values("room", 0), Values("room", 1));
            CollectionAssert.AreNotEqual(Values("room", 0), Values("other", 0));
        }

        [Test]
        public void ValuesSpreadEvenly()
        {
            float[] values = Values("room", 0);
            Assert.IsTrue(values.All(value => value >= 0f && value < 1f));
            for (int tenth = 0; tenth < 10; tenth++)
            {
                Assert.That(values.Count(value => (int)(value * 10f) == tenth), Is.InRange(55, 130), $"tenth {tenth}");
            }
        }
    }
}
