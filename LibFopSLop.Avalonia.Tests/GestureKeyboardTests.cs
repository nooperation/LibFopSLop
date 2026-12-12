using Avalonia.Input;
using LibFopSLop.Avalonia.Input;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GestureKeyboardTests
    {
        [Theory]
        [InlineData(Key.F1, 0xA1)]
        [InlineData(Key.F5, 0xA5)]
        [InlineData(Key.F12, 0xAC)]
        [InlineData(Key.A, 0x41)]
        [InlineData(Key.Z, 0x5A)]
        [InlineData(Key.D0, 0x30)]
        [InlineData(Key.D9, 0x39)]
        [InlineData(Key.Space, 0x20)]
        [InlineData(Key.Return, 0x81)]
        [InlineData(Key.PageDown, 0x8F)]
        [InlineData(Key.Divide, 0x98)]
        public void MapsAvaloniaKeysToStoredGestureCodes(Key key, int expected)
        {
            Assert.True(GestureKeyboard.TryGetAssetKey(key, KeyModifiers.None, out var assetKey, out var mask));
            Assert.Equal((byte)expected, assetKey);
            Assert.Equal(0u, mask);
        }

        [Fact]
        public void MapsTheOfficialGestureModifierMask()
        {
            Assert.True(GestureKeyboard.TryGetAssetKey(Key.F5, KeyModifiers.Shift, out _, out var shift));
            Assert.Equal(0x4u, shift);
            Assert.True(GestureKeyboard.TryGetAssetKey(Key.F5, KeyModifiers.Control, out _, out var control));
            Assert.Equal(0x1u, control);
            Assert.True(GestureKeyboard.TryGetAssetKey(Key.F5, KeyModifiers.Alt, out _, out var alt));
            Assert.Equal(0x2u, alt);
            Assert.True(GestureKeyboard.TryGetAssetKey(
                Key.F5,
                KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt,
                out _,
                out var all));
            Assert.Equal(0x7u, all);
        }

        [Fact]
        public void RejectsUnmappedKeysAndMetaChords()
        {
            Assert.False(GestureKeyboard.TryGetAssetKey(Key.OemTilde, KeyModifiers.None, out _, out _));
            Assert.False(GestureKeyboard.TryGetAssetKey(Key.F5, KeyModifiers.Meta, out _, out _));
        }
    }
}
