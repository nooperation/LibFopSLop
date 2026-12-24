using System;
using System.Collections.Generic;
using System.Globalization;

namespace LibFopSLop.Rlv
{
    /// <summary>
    /// The debug settings <c>@getdebug_*</c> and <c>@setdebug_*</c> may touch, as the reference allows them
    /// (rlvextensions.cpp:37 RlvExtGetSet). Any other name reads as empty and cannot be set. <c>AvatarSex</c> is a
    /// pseudo setting: a value set is kept here for the session and read back, without changing the avatar.
    /// </summary>
    internal sealed class RlvDebugSettings
    {
        [Flags]
        private enum Access
        {
            Read = 1,
            Write = 2,
            Pseudo = 4,
        }

        private static readonly Dictionary<string, (string Name, Access Access)> _allowed = new(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(RlvGetDebugType.AvatarSex)] = (nameof(RlvGetDebugType.AvatarSex), Access.Read | Access.Write | Access.Pseudo),
            [nameof(RlvGetDebugType.AspectRatio)] = (nameof(RlvGetDebugType.AspectRatio), Access.Read | Access.Pseudo),
            [nameof(RlvGetDebugType.RenderResolutionDivisor)] = (nameof(RlvGetDebugType.RenderResolutionDivisor), Access.Read | Access.Write),
            [nameof(RlvGetDebugType.RestrainedLoveForbidGiveToRLV)] = (nameof(RlvGetDebugType.RestrainedLoveForbidGiveToRLV), Access.Read),
            [nameof(RlvGetDebugType.RestrainedLoveNoSetEnv)] = (nameof(RlvGetDebugType.RestrainedLoveNoSetEnv), Access.Read),
            [nameof(RlvGetDebugType.WindLightUseAtmosShaders)] = (nameof(RlvGetDebugType.WindLightUseAtmosShaders), Access.Read),
        };

        private volatile string? _avatarSex;

        /// <summary>The setting's own spelling when scripts may read it.</summary>
        public static bool TryGetReadable(string name, out string canonicalName)
        {
            return TryGet(name, Access.Read, out canonicalName);
        }

        /// <summary>The setting's own spelling when scripts may set it.</summary>
        public static bool TryGetWritable(string name, out string canonicalName)
        {
            return TryGet(name, Access.Write, out canonicalName);
        }

        /// <summary>The value <c>@setdebug_avatarsex</c> stored, if any.</summary>
        public string? AvatarSex => _avatarSex;

        /// <summary>
        /// Checks a value for a writable setting: a boolean for <c>AvatarSex</c> (then kept here), an unsigned
        /// whole number for <c>RenderResolutionDivisor</c>. Returns false for a value the reference would refuse.
        /// </summary>
        public bool TryAccept(string canonicalName, string value)
        {
            if (canonicalName == nameof(RlvGetDebugType.AvatarSex))
            {
                if (TryParseBoolean(value, out _) == false)
                {
                    return false;
                }

                _avatarSex = value;
                return true;
            }

            return uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        }

        /// <summary>LLStringUtil::convertToBOOL.</summary>
        public static bool TryParseBoolean(string value, out bool result)
        {
            switch (value)
            {
                case "1":
                case "t":
                case "T":
                case "true":
                case "TRUE":
                case "True":
                    result = true;
                    return true;
                case "0":
                case "f":
                case "F":
                case "false":
                case "FALSE":
                case "False":
                    result = false;
                    return true;
                default:
                    result = false;
                    return false;
            }
        }

        private static bool TryGet(string name, Access access, out string canonicalName)
        {
            if (_allowed.TryGetValue(name, out var entry) && (entry.Access & access) == access)
            {
                canonicalName = entry.Name;
                return true;
            }

            canonicalName = string.Empty;
            return false;
        }
    }
}
