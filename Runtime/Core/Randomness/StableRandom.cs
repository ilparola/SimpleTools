namespace SimpleTools.Randomness
{
    // Random-looking values that never change for the same key, coordinates and salt, on any platform and in any
    // order. For choices that must look the same at every load, such as visual variants of the cells of a level.
    public static class StableRandom
    {
        // From 0 (included) to 1 (excluded). A different salt gives an independent choice for the same place.
        public static float Value(string key, int x, int y, int salt = 0)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (char letter in key ?? "")
                {
                    hash = (hash ^ letter) * 16777619;
                }

                hash = (hash ^ (uint)x) * 16777619;
                hash = (hash ^ (uint)y) * 16777619;
                hash = (hash ^ (uint)salt) * 16777619;

                // Final mixing: without it, neighbouring coordinates would give similar values
                hash = (hash ^ (hash >> 16)) * 0x85ebca6b;
                hash = (hash ^ (hash >> 13)) * 0xc2b2ae35;
                hash ^= hash >> 16;
                return (hash >> 8) / 16777216f;
            }
        }
    }
}
