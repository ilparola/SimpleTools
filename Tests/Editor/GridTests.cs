using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SimpleTools.Grid;

namespace SimpleTools.Tests
{
    public sealed class GridTests
    {
        private static GridPosition At(int x, int z) => new GridPosition(x, z);

        private static int BaseCost(GridPosition from, GridPosition to) =>
            from.x == to.x || from.z == to.z ? GridPathfinder.StraightCost : GridPathfinder.DiagonalCost;

        [Test]
        public void GridMapVisitsEveryCellOnceAndRejectsOutside()
        {
            var map = new GridMap<GridPosition>(3, 5, position => position);
            Assert.AreEqual(15, map.Positions().Distinct().Count());
            foreach (GridPosition position in map.Positions())
            {
                Assert.AreEqual(position, map[position]);
                Assert.AreEqual(position, map.PositionOf(map.IndexOf(position)));
            }

            Assert.IsFalse(map.Contains(At(3, 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = map[At(0, -1)]);
            Assert.Throws<ArgumentOutOfRangeException>(() => new GridMap<int>(0, 1, _ => 0));
        }

        [Test]
        public void DirectionsTurnAndReturn()
        {
            foreach (Direction direction in Enum.GetValues(typeof(Direction)))
            {
                Assert.AreEqual(At(4, 4), At(4, 4).Step(direction).Step(direction.Opposite()));
                Assert.AreEqual(direction.Opposite(), direction.Clockwise().Clockwise());
            }
        }

        [Test]
        public void DistanceCountsEverySecondDiagonalTwice()
        {
            Assert.AreEqual(1, At(0, 0).DistanceTo(At(1, 1)));
            Assert.AreEqual(3, At(0, 0).DistanceTo(At(-2, 2)));
            Assert.AreEqual(4, At(0, 0).DistanceTo(At(3, 2)));
        }

        [Test]
        public void ReachableCellsRespectTheBudget()
        {
            var map = new GridMap<int>(4, 4, _ => 0);
            MovementRange range = GridPathfinder.FindReachable(map, At(0, 0), 30, (from, to) => BaseCost(from, to));
            Assert.IsTrue(range.CanReach(At(3, 0)));
            Assert.AreEqual(28, range.CostTo(At(2, 2)));
            Assert.IsFalse(range.CanReach(At(3, 3)));
            CollectionAssert.DoesNotContain(range.Destinations(), At(0, 0));
        }

        [Test]
        public void FindPathMatchesTheExhaustiveSearchOnRandomMaps()
        {
            var random = new Random(12345);
            for (int i = 0; i < 100; i++)
            {
                // 0 is a wall, the other values multiply the cost of entering the cell
                var map = new GridMap<int>(9, 9, _ => random.Next(4));
                int? StepCost(GridPosition from, GridPosition to) => map[to] == 0 ? (int?)null : BaseCost(from, to) * map[to];
                GridPosition start = At(random.Next(9), random.Next(9));
                MovementRange all = GridPathfinder.FindReachable(map, start, int.MaxValue, StepCost);
                foreach (GridPosition goal in map.Positions())
                {
                    List<GridPosition> path = GridPathfinder.FindPath(map, start, goal, StepCost);
                    Assert.AreEqual(all.CanReach(goal), path != null, $"map {i}, {start} -> {goal}");
                    if (path != null)
                    {
                        int cost = path.Zip(path.Skip(1), (a, b) => StepCost(a, b).Value).Sum();
                        Assert.AreEqual(all.CostTo(goal), cost, $"map {i}, {start} -> {goal}");
                    }
                }
            }
        }

        [Test]
        public void SightStopsAtHighCellsAndClosedCorners()
        {
            var walls = new HashSet<GridPosition> { At(1, 0) };
            bool Blocks(GridPosition position, double height) => walls.Contains(position) && height < 2;

            Assert.IsFalse(GridLineOfSight.IsClear(At(0, 0), 1, At(2, 0), 1, Blocks));
            Assert.IsTrue(GridLineOfSight.IsClear(At(0, 0), 2, At(2, 0), 2, Blocks), "a line grazing the top passes");
            Assert.IsTrue(GridLineOfSight.IsClear(At(0, 0), 1, At(1, 1), 1, Blocks), "one side of the corner is open");
            walls.Add(At(0, 1));
            Assert.IsFalse(GridLineOfSight.IsClear(At(0, 0), 1, At(1, 1), 1, Blocks));
        }

        [Test]
        public void SightIsAlwaysMutual()
        {
            var random = new Random(7);
            int blocked = 0;
            for (int i = 0; i < 30; i++)
            {
                var heights = new GridMap<int>(7, 7, _ => random.Next(3) == 0 ? random.Next(5) : 0);
                bool Blocks(GridPosition position, double height) => height < heights[position];
                foreach (GridPosition a in heights.Positions())
                {
                    foreach (GridPosition b in heights.Positions())
                    {
                        bool clear = GridLineOfSight.IsClear(a, heights[a] + 1.5, b, heights[b] + 1.5, Blocks);
                        Assert.AreEqual(clear, GridLineOfSight.IsClear(b, heights[b] + 1.5, a, heights[a] + 1.5, Blocks), $"{a} {b}");
                        blocked += clear ? 0 : 1;
                    }
                }
            }

            Assert.Greater(blocked, 0);
        }
    }
}
