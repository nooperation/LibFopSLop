using Avalonia.Input;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Maps Avalonia keys to the key codes a gesture asset stores (indra_constants.h:82-125: normal keys
    /// are their ASCII code, special keys start at 0x81, the function keys at 0xA1) and to the gesture
    /// modifier mask (MASK_CONTROL 0x1, MASK_ALT 0x2, MASK_SHIFT 0x4). LLGestureMgr::triggerGesture
    /// matches the active gesture's stored key and mask exactly (llgesturemgr.cpp:724-757).
    /// </summary>
    public static class GestureKeyboard
    {
        public const uint MaskControl = 0x1;
        public const uint MaskAlt = 0x2;
        public const uint MaskShift = 0x4;

        public static bool TryGetAssetKey(Key key, KeyModifiers modifiers, out byte assetKey, out uint mask)
        {
            assetKey = 0;
            mask = 0;
            if ((modifiers & KeyModifiers.Shift) != 0)
            {
                mask |= MaskShift;
            }

            if ((modifiers & KeyModifiers.Control) != 0)
            {
                mask |= MaskControl;
            }

            if ((modifiers & KeyModifiers.Alt) != 0)
            {
                mask |= MaskAlt;
            }

            // Meta/Windows modifiers are not part of the gesture mask; a chord with them never matches.
            if ((modifiers & ~(KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt)) != 0)
            {
                return false;
            }

            switch (key)
            {
                case >= Key.F1 and <= Key.F12:
                    assetKey = (byte)(0xA1 + ((int)key - (int)Key.F1));
                    return true;
                case >= Key.A and <= Key.Z:
                    assetKey = (byte)('A' + ((int)key - (int)Key.A));
                    return true;
                case >= Key.D0 and <= Key.D9:
                    assetKey = (byte)('0' + ((int)key - (int)Key.D0));
                    return true;
            }

            assetKey = key switch
            {
                Key.Space => 0x20,
                Key.Return => 0x81,
                Key.Left => 0x82,
                Key.Right => 0x83,
                Key.Up => 0x84,
                Key.Down => 0x85,
                Key.Escape => 0x86,
                Key.Back => 0x87,
                Key.Delete => 0x88,
                Key.Home => 0x8C,
                Key.End => 0x8D,
                Key.PageUp => 0x8E,
                Key.PageDown => 0x8F,
                Key.OemMinus => 0x90,
                Key.OemPlus => 0x91,
                Key.Insert => 0x92,
                Key.Tab => 0x94,
                Key.Add => 0x95,
                Key.Subtract => 0x96,
                Key.Multiply => 0x97,
                Key.Divide => 0x98,
                _ => 0,
            };
            return assetKey != 0;
        }
    }
}
