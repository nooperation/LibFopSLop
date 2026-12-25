namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The texts of scripts and notecards read this session, by item, so that a second search inside them needs no
    /// downloads. In memory only. UI thread.
    /// </summary>
    public sealed class ItemTextCache(int maximumCharacters = 16 * 1024 * 1024)
    {
        private readonly Dictionary<Guid, (Guid AssetId, string Text)> _texts = [];
        private int _characters;

        /// <summary>The text, unless the item has another asset by now. The grid does not tell the asset of a script.</summary>
        public string? Find(Guid itemId, Guid assetId)
        {
            return _texts.TryGetValue(itemId, out var entry) && entry.AssetId == assetId ? entry.Text : null;
        }

        /// <summary>Keeps a text while there is room.</summary>
        public void Remember(Guid itemId, Guid assetId, string text)
        {
            Forget(itemId);
            if (_characters + text.Length <= maximumCharacters)
            {
                _texts[itemId] = (assetId, text);
                _characters += text.Length;
            }
        }

        public void Forget(Guid itemId)
        {
            if (_texts.Remove(itemId, out var entry))
            {
                _characters -= entry.Text.Length;
            }
        }
    }
}
