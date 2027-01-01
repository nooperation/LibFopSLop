namespace LibFopSLop.Avalonia.Services
{
    /// <summary>"1 friend", "2 friends".</summary>
    public static class Counted
    {
        /// <param name="what">For one of them.</param>
        /// <param name="several">When it is more than an s at the end.</param>
        public static string Of(int count, string what, string? several = null) => $"{count:N0} {(count == 1 ? what : several ?? what + "s")}";
    }
}
