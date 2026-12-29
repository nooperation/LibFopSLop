namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Fields of a CSV file.</summary>
    public static class CsvText
    {
        /// <summary>
        /// A quoted field. Names come from other people, and a spreadsheet runs a field that begins like a formula, so such a
        /// one gets an apostrophe in front.
        /// </summary>
        public static string Field(string value)
        {
            var guard = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" : string.Empty;
            return $"\"{guard}{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        public static string Row(params IEnumerable<string> values) => string.Join(',', values.Select(Field));
    }
}
