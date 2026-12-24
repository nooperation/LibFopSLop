using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Which floating texts (llSetText) RLV hides, taken once when the restrictions change so the per-frame text pass
    /// only does set lookups (RlvActions::canShowHoverText): <c>@showhovertextall</c> hides all of them,
    /// <c>@showhovertextworld</c> those not on a HUD (worn attachments included), <c>@showhovertexthud</c> those on
    /// a HUD, and <c>@showhovertext:&lt;uuid&gt;</c> that one prim's.
    /// </summary>
    public sealed class WorldHoverTextFilter
    {
        private readonly HashSet<Guid> _hiddenObjects;
        private readonly Func<string, string>? _textTransform;
        private readonly ConcurrentDictionary<string, string> _transformed = new(StringComparer.Ordinal);

        /// <param name="textTransform">
        /// The <c>@showloc</c>/<c>@shownames</c> text filter for the texts that stay shown (llhudtext.cpp setString); a pure
        /// function over names captured when the filter was built, so the render thread may call it.
        /// </param>
        /// <param name="textKey">What the transform was built from, so an unchanged filter is not replaced.</param>
        public WorldHoverTextFilter(
            bool hideAll,
            bool hideWorld,
            bool hideHud,
            IEnumerable<Guid> hiddenObjects,
            Func<string, string>? textTransform = null,
            string textKey = "")
        {
            HideAll = hideAll;
            HideWorld = hideWorld;
            HideHud = hideHud;
            _hiddenObjects = new HashSet<Guid>(hiddenObjects);
            _textTransform = textTransform;
            TextKey = textTransform is null ? string.Empty : textKey;
        }

        public string TextKey { get; }

        public bool TransformsText => _textTransform is not null;

        /// <summary>The text as shown; each distinct text is filtered once per filter.</summary>
        public string TransformText(string text)
        {
            if (_textTransform is null || string.IsNullOrEmpty(text) == true)
            {
                return text;
            }

            if (_transformed.TryGetValue(text, out var cached) == true)
            {
                return cached;
            }

            if (_transformed.Count > 1024)
            {
                _transformed.Clear();
            }

            var result = _textTransform(text);
            _transformed[text] = result;
            return result;
        }

        public bool HideAll { get; }

        public bool HideWorld { get; }

        public bool HideHud { get; }

        public IReadOnlyCollection<Guid> HiddenObjects => _hiddenObjects;

        public bool IsEmpty => HideAll == false && HideWorld == false && HideHud == false && _hiddenObjects.Count == 0
            && _textTransform is null;

        public bool Allows(Guid objectId, bool onHud)
        {
            if (HideAll || (onHud ? HideHud : HideWorld))
            {
                return false;
            }

            return _hiddenObjects.Contains(objectId) == false;
        }
    }
}
