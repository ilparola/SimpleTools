using System;

namespace SimpleTools.Grid
{
    // True when a cell stops a line that crosses it at the given height
    public delegate bool GridSightBlocker(GridPosition position, double lineHeight);

    // Straight line between the centres of two cells, with a height at each end. Always mutual: if A sees B,
    // B sees A. The two end cells never block.
    public static class GridLineOfSight
    {
        private const double Tolerance = 1e-9;

        public static bool IsClear(GridPosition from, double fromHeight, GridPosition to, double toHeight, GridSightBlocker blocks)
        {
            int dx = to.x - from.x;
            int dz = to.z - from.z;
            int cornersBlocked = 0;
            double lastCorner = -1;

            for (int along = 0; along <= Math.Abs(dx); along++)
            {
                for (int across = 0; across <= Math.Abs(dz); across++)
                {
                    var position = new GridPosition(from.x + along * Math.Sign(dx), from.z + across * Math.Sign(dz));
                    if (position == from || position == to)
                    {
                        continue;
                    }

                    // Part of the line, from 0 to 1, inside the cell
                    double enter = Math.Max(Enter(along, dx), Enter(across, dz));
                    double exit = Math.Min(Exit(along, dx), Exit(across, dz));
                    if (exit < enter - Tolerance)
                    {
                        continue;
                    }

                    // The tolerance forgives a line that just grazes the top of a cell
                    double lowest = Math.Min(fromHeight + (toHeight - fromHeight) * enter, fromHeight + (toHeight - fromHeight) * exit);
                    if (!blocks(position, lowest + Tolerance))
                    {
                        continue;
                    }

                    if (exit > enter + Tolerance)
                    {
                        return false;
                    }

                    // The line only touches the corner: it stops when both sides of the corner are closed
                    cornersBlocked = Math.Abs(enter - lastCorner) < Tolerance ? cornersBlocked + 1 : 1;
                    lastCorner = enter;
                    if (cornersBlocked == 2)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static double Enter(int step, int length) => length == 0 ? 0 : (step - 0.5) / Math.Abs(length);
        private static double Exit(int step, int length) => length == 0 ? 1 : (step + 0.5) / Math.Abs(length);
    }
}
