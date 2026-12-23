using System;
using System.Collections.Generic;

namespace SimpleTools.Grid
{
    // Cost of a step between two neighbouring cells of the grid (diagonals included), or null when it is not
    // allowed. Obstacles, heights, occupants and corner cutting are all decided here, by the game.
    public delegate int? GridStepCost(GridPosition from, GridPosition to);

    // A* on eight directions. The search keeps its state apart from the cells, so an AI can evaluate many moves
    // on the same map.
    public static class GridPathfinder
    {
        // Usual step costs (a diagonal is about 1.4 straight steps). A game may charge more for a step, never less:
        // FindPath relies on them to estimate the distance left.
        public const int StraightCost = 10;
        public const int DiagonalCost = 14;

        // Cheapest path including both ends, or null if there is none
        public static List<GridPosition> FindPath(GridShape grid, GridPosition start, GridPosition goal, GridStepCost stepCost)
        {
            if (!grid.Contains(goal))
            {
                return null;
            }

            return Search(grid, start, goal, int.MaxValue, stepCost).PathTo(goal);
        }

        // Every cell that can be reached spending at most maxCost
        public static MovementRange FindReachable(GridShape grid, GridPosition start, int maxCost, GridStepCost stepCost) =>
            Search(grid, start, null, maxCost, stepCost);

        private static MovementRange Search(GridShape grid, GridPosition start, GridPosition? goal, int maxCost, GridStepCost stepCost)
        {
            if (!grid.Contains(start))
            {
                throw new ArgumentOutOfRangeException(nameof(start));
            }

            var range = new MovementRange(grid, start);
            var closed = new bool[grid.CellCount];
            var open = new MinHeap();
            open.Push(grid.IndexOf(start), 0);

            while (open.Count > 0)
            {
                int currentIndex = open.Pop();
                if (closed[currentIndex])
                {
                    continue;
                }

                closed[currentIndex] = true;
                GridPosition current = grid.PositionOf(currentIndex);
                if (goal != null && current == goal.Value)
                {
                    break;
                }

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var next = new GridPosition(current.x + dx, current.z + dz);
                        if (!grid.Contains(next) || closed[grid.IndexOf(next)])
                        {
                            continue;
                        }

                        int? step = stepCost(current, next);
                        if (step == null)
                        {
                            continue;
                        }

                        int cost = range.CostTo(current) + step.Value;
                        if (cost <= maxCost && range.TryImprove(next, current, cost))
                        {
                            open.Push(grid.IndexOf(next), cost + Estimate(next, goal));
                        }
                    }
                }
            }

            return range;
        }

        private static int Estimate(GridPosition from, GridPosition? goal)
        {
            if (goal == null)
            {
                return 0;
            }

            int dx = Math.Abs(goal.Value.x - from.x);
            int dz = Math.Abs(goal.Value.z - from.z);
            return DiagonalCost * Math.Min(dx, dz) + StraightCost * Math.Abs(dx - dz);
        }

        private sealed class MinHeap
        {
            private readonly List<(int item, int priority)> _items = new List<(int item, int priority)>();

            public int Count => _items.Count;

            public void Push(int item, int priority)
            {
                _items.Add((item, priority));
                int i = _items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (_items[parent].priority <= _items[i].priority)
                    {
                        break;
                    }

                    (_items[parent], _items[i]) = (_items[i], _items[parent]);
                    i = parent;
                }
            }

            public int Pop()
            {
                int result = _items[0].item;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);

                int i = 0;
                while (true)
                {
                    int smallest = i;
                    for (int child = 2 * i + 1; child <= 2 * i + 2 && child < _items.Count; child++)
                    {
                        if (_items[child].priority < _items[smallest].priority)
                        {
                            smallest = child;
                        }
                    }

                    if (smallest == i)
                    {
                        return result;
                    }

                    (_items[smallest], _items[i]) = (_items[i], _items[smallest]);
                    i = smallest;
                }
            }
        }
    }
}
