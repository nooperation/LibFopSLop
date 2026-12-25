using System.Globalization;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// The faces of the classic avatar head: LLEmote (llemote.cpp), a morph that fades in, stays and fades out while the
    /// closed mouth does the opposite. They are built into the viewer, there is no asset to load for them.
    /// </summary>
    public static class SecondLifeExpression
    {
        /// <summary>Express_Closed_Mouth of avatar_lad.xml, on by default.</summary>
        public const int ClosedMouthParameter = 300;

        /// <summary>EMOTE_MORPH_FADEIN_TIME, EMOTE_MORPH_IN_TIME and EMOTE_MORPH_FADEOUT_TIME.</summary>
        public const float FadeIn = 0.3f;
        public const float Hold = 1.1f;
        public const float FadeOut = 1.4f;
        public const float Duration = FadeIn + Hold + FadeOut;

        // ANIM_AGENT_EXPRESS_* (llanimationstates.cpp:68-86), its name there, and the Express_* parameter of that name
        private static readonly (Guid Id, string Name, int Parameter)[] s_all =
        [
            (new("aa2df84d-cf8f-7218-527b-424a52de766e"), "express_afraid_emote", 310),
            (new("1a03b575-9634-b62a-5767-3a679e81f4de"), "express_anger_emote", 314),
            (new("214aa6c1-ba6a-4578-f27c-ce7688f61d0d"), "express_bored_emote", 307),
            (new("d535471b-85bf-3b4d-a542-93bea4f59d33"), "express_cry_emote", 312),
            (new("d4416ff1-09d3-300f-4183-1b68a19b9fc1"), "express_disdain", 309),
            (new("0b8c8211-d78c-33e8-fa28-c51a9594e424"), "express_embarrassed_emote", 304),
            (new("fee3df48-fa3d-1015-1e26-a205810e3001"), "express_frown", 315),
            (new("1e8d90cc-a84e-e135-884c-7c82c8b03a14"), "express_kiss", 306),
            (new("62570842-0950-96f8-341c-809e65110823"), "express_laugh_emote", 316),
            (new("d63bc1f9-fc81-9625-a0c6-007176d82eb7"), "express_open_mouth", 632),
            (new("f76cda94-41d4-a229-2872-e0296e58afe1"), "express_repulsed_emote", 308),
            (new("eb6ebfb2-a4b3-a19c-d388-4dd5c03823f7"), "express_sad_emote", 313),
            (new("a351b1bc-cc94-aac2-7bea-a7e6ebad15ef"), "express_shrug_emote", 305),
            (new("b7c7c833-e3d3-c4e3-9fc0-131237446312"), "express_smile", 318),
            (new("728646d9-cc79-08b2-32d6-937f0a835c24"), "express_surprise_emote", 302),
            (new("835965c6-7f2f-bda2-5deb-2478737f91bf"), "express_tongue_out", 301),
            (new("b92ec1a5-e7ce-a76b-2b05-bcdb9311417e"), "express_toothsmile", 317),
            (new("da020525-4d94-59d6-23d7-81fdebf33148"), "express_wink_emote", 303),
            (new("9c05e5c7-6f07-6ca4-ed5a-b230390c3950"), "express_worry_emote", 311),
        ];

        private static readonly Dictionary<Guid, int> s_byId = s_all.ToDictionary(static item => item.Id, static item => item.Parameter);
        private static readonly Dictionary<string, int> s_byName = s_all.ToDictionary(static item => item.Name, static item => item.Parameter, StringComparer.Ordinal);

        /// <summary>The morph of an animation id, or null when it is not a face.</summary>
        public static int? ParameterOf(Guid animationId) => s_byId.TryGetValue(animationId, out var parameter) ? parameter : null;

        /// <summary>The morph of an animation file's emote_name; an id written as text works too (stringToAnimState).</summary>
        public static int? ParameterOf(string emoteName) =>
            s_byName.TryGetValue(emoteName, out var parameter) ? parameter
            : Guid.TryParse(emoteName, CultureInfo.InvariantCulture, out var id) ? ParameterOf(id)
            : null;

        /// <summary>How far the face is on, 0 to 1 (LLMotionController::updateMotionsByType, cubic_step).</summary>
        public static float Weight(float seconds)
        {
            if (seconds <= 0 || seconds >= Duration)
            {
                return 0;
            }

            var step = seconds < FadeIn ? seconds / FadeIn : seconds < FadeIn + Hold ? 1 : (Duration - seconds) / FadeOut;
            return step * step * (3 - (2 * step));
        }
    }
}
