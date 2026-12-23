using System;
using System.Collections.Generic;

namespace SimpleTools.Grid
{
    // Result of a search: cost and path for every cell that was reached
    public sealed class MovementRange
    {
        private const int Unreached = int.MaxValue;

        private readonly GridShape _grid;
        private readonly int[] _cost;
        private readonly int[] _cameFrom;

        public GridPosition Start { get; }

        internal MovementRange(GridShape grid, GridPosition start)
        {
            _grid = grid;
            Start = start;
            _cost = new int[grid.CellCount];
            _cameFrom = new int[grid.CellCount];
            Array.Fill(_cost, Unreached);
            _cost[grid.IndexOf(start)] = 0;
            _cameFrom[grid.IndexOf(start)] = -1;
        }

        public bool CanReach(GridPosition position) =>
            _grid.Contains(position) && _cost[_grid.IndexOf(position)] != Unreached;

        // Meaningful only when CanReach is true
        public int CostTo(GridPosition position) => _cost[_grid.IndexOf(position)];

        // Reachable cells, without the starting one
        public IEnumerable<GridPosition> Destinations()
        {
            foreach (GridPosition position in _grid.Positions())
            {
                if (position != Start && CanReach(position))
                {
                    yield return position;
                }
            }
        }

        // Path including both ends, or null if the cell cannot be reached
        public List<GridPosition> PathTo(GridPosition goal)
        {
            if (!CanReach(goal))
            {
                return null;
            }

            var path = new List<GridPosition>();
            for (int i = _grid.IndexOf(goal); i >= 0; i = _cameFrom[i])
            {
                path.Add(_grid.PositionOf(i));
            }

            path.Reverse();
            return path;
        }

        internal bool TryImprove(GridPosition position, GridPosition from, int cost)
        {
            int index = _grid.IndexOf(position);
            if (cost >= _cost[index])
            {
                return false;
            }

            _cost[index] = cost;
            _cameFrom[index] = _grid.IndexOf(from);
            return true;
        }
    }
}
