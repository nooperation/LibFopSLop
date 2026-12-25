namespace LibFopSLop.Avalonia.Models
{
    /// <summary>One step on in a list that goes round.</summary>
    public static class ListStep
    {
        /// <summary>The index <paramref name="step"/> (1 or -1) away from <paramref name="current"/>, which is -1 when nothing is chosen.</summary>
        public static int From(int current, int step, int count)
        {
            if (current < 0)
            {
                return step > 0 ? 0 : count - 1;
            }

            return ((current + step) % count + count) % count;
        }
    }
}
