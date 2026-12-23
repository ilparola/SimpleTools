using System;

namespace SimpleTools.Grid
{
    // Cell coordinates on a horizontal grid: x towards east, z towards north
    public readonly struct GridPosition : IEquatable<GridPosition>
    {
        public readonly int x;
        public readonly int z;

        public GridPosition(int x, int z)
        {
            this.x = x;
            this.z = z;
        }

        public GridPosition Step(Direction direction)
        {
            var (dx, dz) = direction.Delta();
            return new GridPosition(x + dx, z + dz);
        }

        // Distance in cells where every second diagonal counts twice, as in many tabletop games
        public int DistanceTo(GridPosition other)
        {
            int dx = Math.Abs(other.x - x);
            int dz = Math.Abs(other.z - z);
            return Math.Max(dx, dz) + Math.Min(dx, dz) / 2;
        }

        public bool Equals(GridPosition other) => x == other.x && z == other.z;
        public override bool Equals(object obj) => obj is GridPosition other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(x, z);
        public static bool operator ==(GridPosition a, GridPosition b) => a.Equals(b);
        public static bool operator !=(GridPosition a, GridPosition b) => !a.Equals(b);
        public override string ToString() => $"(x:{x}, z:{z})";
    }
}
