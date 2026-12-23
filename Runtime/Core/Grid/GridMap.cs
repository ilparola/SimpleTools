using System;
using System.Collections.Generic;

namespace SimpleTools.Grid
{
    // Size of a rectangular grid and the numbering of its cells
    public abstract class GridShape
    {
        public int Width { get; }
        public int Depth { get; }
        public int CellCount => Width * Depth;

        protected GridShape(int width, int depth)
        {
            if (width <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width));
            }

            if (depth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(depth));
            }

            Width = width;
            Depth = depth;
        }

        public bool Contains(GridPosition position) =>
            position.x >= 0 && position.z >= 0 && position.x < Width && position.z < Depth;

        public int IndexOf(GridPosition position) => position.z * Width + position.x;
        public GridPosition PositionOf(int index) => new GridPosition(index % Width, index / Width);

        public IEnumerable<GridPosition> Positions()
        {
            for (int index = 0; index < CellCount; index++)
            {
                yield return PositionOf(index);
            }
        }
    }

    // Rectangular grid of data, with no graphics and no world coordinates
    public sealed class GridMap<T> : GridShape
    {
        private readonly T[] _cells;

        public GridMap(int width, int depth, Func<GridPosition, T> create) : base(width, depth)
        {
            _cells = new T[CellCount];
            foreach (GridPosition position in Positions())
            {
                _cells[IndexOf(position)] = create(position);
            }
        }

        public T this[GridPosition position]
        {
            get => _cells[CheckedIndex(position)];
            set => _cells[CheckedIndex(position)] = value;
        }

        private int CheckedIndex(GridPosition position)
        {
            if (!Contains(position))
            {
                throw new ArgumentOutOfRangeException(nameof(position), $"{position} is outside the {Width}x{Depth} grid");
            }

            return IndexOf(position);
        }
    }
}
