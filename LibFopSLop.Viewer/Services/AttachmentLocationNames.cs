namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The official ATTACH_* location strings (skins/default/xui/en/strings.xml), used where the server names an
    /// attachment location by key, such as AttachmentResources (LLTrans::getString in llfloatermyscripts.cpp:154).
    /// </summary>
    public static class AttachmentLocationNames
    {
        private static readonly Dictionary<string, string> s_names = new(StringComparer.Ordinal)
        {
            ["ATTACH_CHEST"] = "Chest",
            ["ATTACH_HEAD"] = "Skull",
            ["ATTACH_LSHOULDER"] = "Left Shoulder",
            ["ATTACH_RSHOULDER"] = "Right Shoulder",
            ["ATTACH_LHAND"] = "Left Hand",
            ["ATTACH_RHAND"] = "Right Hand",
            ["ATTACH_LFOOT"] = "Left Foot",
            ["ATTACH_RFOOT"] = "Right Foot",
            ["ATTACH_BACK"] = "Spine",
            ["ATTACH_PELVIS"] = "Pelvis",
            ["ATTACH_MOUTH"] = "Mouth",
            ["ATTACH_CHIN"] = "Chin",
            ["ATTACH_LEAR"] = "Left Ear",
            ["ATTACH_REAR"] = "Right Ear",
            ["ATTACH_LEYE"] = "Left Eye",
            ["ATTACH_REYE"] = "Right Eye",
            ["ATTACH_NOSE"] = "Nose",
            ["ATTACH_RUARM"] = "Right Upper Arm",
            ["ATTACH_RLARM"] = "Right Forearm",
            ["ATTACH_LUARM"] = "Left Upper Arm",
            ["ATTACH_LLARM"] = "Left Forearm",
            ["ATTACH_RHIP"] = "Right Hip",
            ["ATTACH_RULEG"] = "Right Upper Leg",
            ["ATTACH_RLLEG"] = "Right Lower Leg",
            ["ATTACH_LHIP"] = "Left Hip",
            ["ATTACH_LULEG"] = "Left Upper Leg",
            ["ATTACH_LLLEG"] = "Left Lower Leg",
            ["ATTACH_BELLY"] = "Stomach",
            ["ATTACH_LEFT_PEC"] = "Left Pec",
            ["ATTACH_RIGHT_PEC"] = "Right Pec",
            ["ATTACH_HUD_CENTER_2"] = "HUD Center 2",
            ["ATTACH_HUD_TOP_RIGHT"] = "HUD Top Right",
            ["ATTACH_HUD_TOP_CENTER"] = "HUD Top Center",
            ["ATTACH_HUD_TOP_LEFT"] = "HUD Top Left",
            ["ATTACH_HUD_CENTER_1"] = "HUD Center 1",
            ["ATTACH_HUD_BOTTOM_LEFT"] = "HUD Bottom Left",
            ["ATTACH_HUD_BOTTOM"] = "HUD Bottom",
            ["ATTACH_HUD_BOTTOM_RIGHT"] = "HUD Bottom Right",
            ["ATTACH_NECK"] = "Neck",
            ["ATTACH_AVATAR_CENTER"] = "Avatar Center",
            ["ATTACH_LHAND_RING1"] = "Left Ring Finger",
            ["ATTACH_RHAND_RING1"] = "Right Ring Finger",
            ["ATTACH_TAIL_BASE"] = "Tail Base",
            ["ATTACH_TAIL_TIP"] = "Tail Tip",
            ["ATTACH_LWING"] = "Left Wing",
            ["ATTACH_RWING"] = "Right Wing",
            ["ATTACH_FACE_JAW"] = "Jaw",
            ["ATTACH_FACE_LEAR"] = "Alt Left Ear",
            ["ATTACH_FACE_REAR"] = "Alt Right Ear",
            ["ATTACH_FACE_LEYE"] = "Alt Left Eye",
            ["ATTACH_FACE_REYE"] = "Alt Right Eye",
            ["ATTACH_FACE_TONGUE"] = "Tongue",
            ["ATTACH_GROIN"] = "Groin",
            ["ATTACH_HIND_LFOOT"] = "Left Hind Foot",
            ["ATTACH_HIND_RFOOT"] = "Right Hind Foot",
        };

        /// <summary>The display name for a location key; unknown keys are returned unchanged.</summary>
        public static string Describe(string location) => s_names.GetValueOrDefault(location, location);
    }
}
