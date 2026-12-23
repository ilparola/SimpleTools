namespace SimpleTools.Grid
{
    // Clockwise: the value times 90 is the rotation in degrees around the Y axis
    public enum Direction
    {
        North,
        East,
        South,
        West
    }

    public static class DirectionExtensions
    {
        public static (int dx, int dz) Delta(this Direction direction) => direction switch
        {
            Direction.North => (0, 1),
            Direction.East => (1, 0),
            Direction.South => (0, -1),
            _ => (-1, 0)
        };

        public static Direction Opposite(this Direction direction) => (Direction)(((int)direction + 2) % 4);
        public static Direction Clockwise(this Direction direction) => (Direction)(((int)direction + 1) % 4);
        public static int Degrees(this Direction direction) => (int)direction * 90;
    }
}
