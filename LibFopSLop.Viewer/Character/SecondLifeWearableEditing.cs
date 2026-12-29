namespace LibFopSLop.Avalonia.Character
{
    /// <summary>One accordion section of the wearable editor: the avatar_lad edit group and its tab title.</summary>
    public sealed record SecondLifeWearableEditSection(string EditGroup, string Title, SecondLifeVisualParamSex Sex);

    /// <summary>
    /// A subpart's customize camera (SubpartEntry mTargetJoint / mTargetOffset / mCameraOffset, llpaneleditwearable.cpp:262-306):
    /// LLMorphView::updateCamera focuses the joint plus the target offset and places the eye at the joint plus the camera
    /// offset, both rotated by the avatar's root rotation (llmorphview.cpp:128-153).
    /// </summary>
    public sealed record SecondLifeSubpartCamera(string Joint, System.Numerics.Vector3 TargetOffset, System.Numerics.Vector3 CameraOffset);

    /// <summary>
    /// One texture picker of the edit panel (LLEditWearableDictionary::PickerControlEntry): the local texture slot, its
    /// label, the picker's Default image and whether None is offered (allow_no_texture).
    /// </summary>
    public sealed record SecondLifeWearableTexturePicker(int Slot, string Label, Guid DefaultTexture, bool AllowNone)
    {
        /// <summary>Alpha slots get the invisible-alpha checkbox (onInvisibleAlphaCheck).</summary>
        public bool IsAlpha => Slot is >= 21 and <= 25;
    }

    /// <summary>
    /// The appearance editor's layout rules: the subpart tabs each wearable type shows (llpaneleditwearable.cpp:268-314 with
    /// tab titles from panel_edit_*.xml), the slider filter and order (LLPanelEditWearable::getSortedParams,
    /// llpaneleditwearable.cpp:1497-1520), the fabric colour params (LLAvatarAppearance::teToColorParams,
    /// llavatarappearance.cpp:1360-1445) and a geometry/texture split used to keep live preview cheap.
    /// </summary>
    public static class SecondLifeWearableEditing
    {
        private static readonly SecondLifeWearableEditSection[][] Sections = BuildSections();

        private static readonly int[]?[] ColorParams =
        [
            null, null, null, null,
            [803, 804, 805],
            [806, 807, 808],
            [812, 813, 817],
            [818, 819, 820],
            [834, 835, 836],
            [827, 829, 830],
            [821, 822, 823],
            [824, 825, 826],
            [921, 922, 923],
            null,
            [1071, 1072, 1073],
            null,
            [1238, 1239, 1240],
        ];

        public static IReadOnlyList<SecondLifeWearableEditSection> SectionsFor(int type, SecondLifeVisualParamSex sex)
        {
            if ((uint)type >= (uint)Sections.Length)
            {
                return [];
            }

            var sections = Sections[type];
            var result = new List<SecondLifeWearableEditSection>(sections.Length);
            foreach (var section in sections)
            {
                if ((section.Sex & sex) != 0)
                {
                    result.Add(section);
                }
            }

            return result;
        }

        /// <summary>UIImgDefaultAlphaUUID / the clothing pickers' Default (settings.xml); IMG_DEFAULT_AVATAR is "None".</summary>
        public static readonly Guid DefaultPickerTexture = new("5748decc-f629-461c-9a36-a35a221fe21f");

        private static readonly Guid DefaultEyesPickerTexture = new("6522e74d-1660-4e7f-b601-6f48c1659a77");
        private static readonly Guid DefaultHairPickerTexture = new("7ca39b4c-bd19-4699-aff7-f93fd03d3e7b");

        private static readonly SecondLifeWearableTexturePicker[][] s_pickers = BuildPickers();

        /// <summary>
        /// The texture pickers of a wearable type in panel order (WearableEntry texture lists and PickerControlEntry rows,
        /// llpaneleditwearable.cpp:230-246, 354-387). Shape and physics have none.
        /// </summary>
        public static IReadOnlyList<SecondLifeWearableTexturePicker> TexturePickers(int type)
        {
            return (uint)type < (uint)s_pickers.Length ? s_pickers[type] : [];
        }

        private static SecondLifeWearableTexturePicker[][] BuildPickers()
        {
            static SecondLifeWearableTexturePicker Fabric(int slot, string label = "Fabric") => new(slot, label, DefaultPickerTexture, false);
            static SecondLifeWearableTexturePicker Paint(int slot, string label) => new(slot, label, Guid.Empty, true);
            static SecondLifeWearableTexturePicker Alpha(int slot, string label) => new(slot, label, DefaultPickerTexture, true);
            var pickers = new SecondLifeWearableTexturePicker[SecondLifeWearableTypes.Count][];
            Array.Fill(pickers, []);
            pickers[SecondLifeWearableTypes.Skin] = [Paint(0, "Head"), Paint(5, "Upper Body"), Paint(6, "Lower Body")];
            pickers[SecondLifeWearableTypes.Hair] = [new(4, "Texture", DefaultHairPickerTexture, false)];
            pickers[SecondLifeWearableTypes.Eyes] = [new(3, "Iris", DefaultEyesPickerTexture, false)];
            pickers[4] = [Fabric(1)];
            pickers[5] = [Fabric(2)];
            pickers[6] = [Fabric(7)];
            pickers[7] = [Fabric(12)];
            pickers[8] = [Fabric(13, "Upper Fabric"), Fabric(14, "Lower Fabric")];
            pickers[SecondLifeWearableTypes.Gloves] = [Fabric(15)];
            pickers[10] = [Fabric(16)];
            pickers[11] = [Fabric(17)];
            pickers[SecondLifeWearableTypes.Skirt] = [Fabric(18)];
            pickers[SecondLifeWearableTypes.Alpha] =
            [
                Alpha(21, "Lower Alpha"), Alpha(22, "Upper Alpha"), Alpha(23, "Head Alpha"), Alpha(24, "Eye Alpha"), Alpha(25, "Hair Alpha"),
            ];
            pickers[SecondLifeWearableTypes.Tattoo] = [Paint(28, "Lower Tattoo"), Paint(27, "Upper Tattoo"), Paint(26, "Head Tattoo")];
            pickers[SecondLifeWearableTypes.Universal] =
            [
                Paint(29, "Head Universal Tattoo"), Paint(30, "Upper Universal Tattoo"), Paint(31, "Lower Universal Tattoo"),
                Paint(32, "Skirt Tattoo"), Paint(33, "Hair Tattoo"), Paint(34, "Eyes Tattoo"), Paint(35, "Left Arm Tattoo"),
                Paint(36, "Left Leg Tattoo"), Paint(37, "Aux1 Tattoo"), Paint(38, "Aux2 Tattoo"), Paint(39, "Aux3 Tattoo"),
            ];
            return pickers;
        }

        /// <summary>The red, green and blue fabric params of a clothing type, or empty when it has no colour swatch.</summary>
        public static ReadOnlySpan<int> FabricColorParams(int type)
        {
            return (uint)type < (uint)ColorParams.Length && ColorParams[type] is { } ids ? ids : [];
        }

        /// <summary>
        /// The sliders of one edit group: tweakable params (group 0 or 2) the wearable type owns that apply to the avatar's
        /// sex, in ascending edit_group_order as the official scrolling list ends up.
        /// </summary>
        public static IReadOnlyList<SecondLifeVisualParamDefinition> ParamsInGroup(
            SecondLifeAvatarDefinition definition,
            int type,
            string editGroup,
            SecondLifeVisualParamSex sex)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var typeName = SecondLifeWearableTypes.Name(type);
            var result = new List<SecondLifeVisualParamDefinition>();
            foreach (var parameter in definition.ParametersById.Values)
            {
                if (parameter.Editor is not { } editor
                    || parameter.Group is not (0 or 2)
                    || string.Equals(editor.Wearable, typeName, StringComparison.Ordinal) == false
                    || string.Equals(editor.EditGroup, editGroup, StringComparison.Ordinal) == false
                    || (parameter.Sex & sex) == 0)
                {
                    continue;
                }

                result.Add(parameter);
            }

            result.Sort(static (left, right) =>
            {
                var order = left.Editor!.EditGroupOrder.CompareTo(right.Editor!.EditGroupOrder);
                return order != 0 ? order : left.Id.CompareTo(right.Id);
            });
            return result;
        }

        /// <summary>
        /// True when a param (or anything it drives) moves vertices or bones; false for pure colour/alpha layer params,
        /// which only need the body textures recomposed.
        /// </summary>
        public static bool AffectsGeometry(SecondLifeAvatarDefinition definition, int id)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return AffectsGeometry(definition, id, 0);
        }

        /// <summary>True when a param (or anything it drives) is a texture layer param rather than a morph or bone delta.</summary>
        public static bool AffectsTextures(SecondLifeAvatarDefinition definition, int id)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return AffectsTextures(definition, id, 0);
        }

        private static bool AffectsGeometry(SecondLifeAvatarDefinition definition, int id, int depth)
        {
            if (depth > 4 || definition.ParametersById.TryGetValue(id, out var parameter) == false)
            {
                return false;
            }

            if (parameter.IsMorph || parameter.BoneDeltas.Count > 0)
            {
                return true;
            }

            foreach (var driven in parameter.DrivenParameters)
            {
                if (AffectsGeometry(definition, driven.DrivenId, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AffectsTextures(SecondLifeAvatarDefinition definition, int id, int depth)
        {
            if (depth > 4 || definition.ParametersById.TryGetValue(id, out var parameter) == false)
            {
                return false;
            }

            if (parameter.IsDriver == false)
            {
                return parameter.IsMorph == false && parameter.BoneDeltas.Count == 0;
            }

            foreach (var driven in parameter.DrivenParameters)
            {
                if (AffectsTextures(definition, driven.DrivenId, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        private static readonly Dictionary<string, SecondLifeSubpartCamera> s_subpartCameras = BuildSubpartCameras();

        /// <summary>
        /// The customize camera for one section of a wearable type, or null when the type has no camera switch (physics,
        /// LLWearableType::getDisableCameraSwitch). The Color section and section-less types (alpha) use the type's main
        /// subpart camera.
        /// </summary>
        public static SecondLifeSubpartCamera? CameraFor(int type, string? editGroup)
        {
            if (type == SecondLifeWearableTypes.Physics || (uint)type >= SecondLifeWearableTypes.Count)
            {
                return null;
            }

            if (editGroup is not null && s_subpartCameras.TryGetValue(editGroup, out var camera))
            {
                return camera;
            }

            var main = type switch
            {
                SecondLifeWearableTypes.Alpha => "alpha",
                SecondLifeWearableTypes.Tattoo => "tattoo",
                SecondLifeWearableTypes.Universal => "universal",
                _ => Sections[type].Length > 0 ? Sections[type][0].EditGroup : "shape_body",
            };
            return s_subpartCameras.GetValueOrDefault(main) ?? s_subpartCameras["shape_body"];
        }

        private static Dictionary<string, SecondLifeSubpartCamera> BuildSubpartCameras()
        {
            static System.Numerics.Vector3 V(float x, float y, float z) => new(x, y, z);
            var head = new SecondLifeSubpartCamera("mHead", V(0, 0, 0.05f), V(-0.5f, 0.05f, 0.07f));
            var torso = new SecondLifeSubpartCamera("mTorso", V(0, 0, 0.3f), V(-1f, 0.15f, 0.3f));
            var legs = new SecondLifeSubpartCamera("mPelvis", V(0, 0, -0.5f), V(-1.6f, 0.15f, -0.5f));
            var whole = new SecondLifeSubpartCamera("mPelvis", V(0, 0, 0.1f), V(-2.5f, 0.5f, 0.8f));
            var hair = new SecondLifeSubpartCamera("mHead", V(0, 0, 0.10f), V(-0.4f, 0.05f, 0.10f));
            return new Dictionary<string, SecondLifeSubpartCamera>(StringComparer.Ordinal)
            {
                ["shape_body"] = whole,
                ["shape_head"] = head, ["shape_eyes"] = head, ["shape_ears"] = head, ["shape_nose"] = head,
                ["shape_mouth"] = head, ["shape_chin"] = head,
                ["shape_torso"] = torso,
                ["shape_legs"] = legs,
                ["skin_color"] = head, ["skin_facedetail"] = head, ["skin_makeup"] = head,
                ["skin_bodydetail"] = new SecondLifeSubpartCamera("mPelvis", V(0, 0, -0.2f), V(-2.5f, 0.5f, 0.5f)),
                ["hair_color"] = hair, ["hair_style"] = hair, ["hair_eyebrows"] = head, ["hair_facial"] = head,
                ["eyes"] = head,
                ["shirt"] = torso, ["undershirt"] = torso,
                ["pants"] = legs, ["shoes"] = legs, ["socks"] = legs, ["underpants"] = legs, ["skirt"] = legs,
                ["jacket"] = new SecondLifeSubpartCamera("mTorso", V(0, 0, 0f), V(-2f, 0.1f, 0.3f)),
                ["gloves"] = new SecondLifeSubpartCamera("mTorso", V(0, 0, 0f), V(-1f, 0.15f, 0f)),
                ["alpha"] = whole, ["tattoo"] = whole, ["universal"] = whole,
            };
        }

        private static SecondLifeWearableEditSection[][] BuildSections()
        {
            const SecondLifeVisualParamSex Both = SecondLifeVisualParamSex.Both;
            static SecondLifeWearableEditSection S(string group, string title, SecondLifeVisualParamSex sex = Both) => new(group, title, sex);
            static SecondLifeWearableEditSection[] One(string group, string title) => [S(group, title), S("colorpicker", "Color")];
            return
            [
                [
                    S("shape_body", "Body"), S("shape_head", "Head"), S("shape_eyes", "Eyes"), S("shape_ears", "Ears"),
                    S("shape_nose", "Nose"), S("shape_mouth", "Mouth"), S("shape_chin", "Chin"), S("shape_torso", "Torso"),
                    S("shape_legs", "Legs"),
                ],
                [S("skin_color", "Skin Color"), S("skin_facedetail", "Face Detail"), S("skin_makeup", "Makeup"), S("skin_bodydetail", "Body Detail")],
                [S("hair_color", "Color"), S("hair_style", "Style"), S("hair_eyebrows", "Eyebrows"), S("hair_facial", "Facial", SecondLifeVisualParamSex.Male)],
                [S("eyes", "Eyes")],
                One("shirt", "Shirt"),
                One("pants", "Pants"),
                One("shoes", "Shoes"),
                One("socks", "Socks"),
                One("jacket", "Jacket"),
                One("gloves", "Gloves"),
                One("undershirt", "Undershirt"),
                One("underpants", "Underpants"),
                One("skirt", "Skirt"),
                [],
                [S("colorpicker", "Color")],
                [
                    S("physics_breasts_updown", "Breasts Bounce", SecondLifeVisualParamSex.Female),
                    S("physics_breasts_inout", "Breasts Cleavage", SecondLifeVisualParamSex.Female),
                    S("physics_breasts_leftright", "Breasts Sway", SecondLifeVisualParamSex.Female),
                    S("physics_belly_updown", "Belly Bounce"), S("physics_butt_updown", "Butt Bounce"),
                    S("physics_butt_leftright", "Butt Sway"), S("physics_advanced", "Advanced Parameters"),
                ],
                [S("colorpicker", "Color")],
            ];
        }
    }
}
