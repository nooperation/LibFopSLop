using System.Buffers.Binary;

namespace LibFopSLop.Client.Animations
{
    /// <summary>Reads how long an animation plays before the simulator has to be told that it ended.</summary>
    public static class AnimationLength
    {
        // Emotes are not played from an asset: 0.3 s in, 1.1 s hold, 1.4 s out (llemote.h:38-40)
        private static readonly TimeSpan s_emote = TimeSpan.FromSeconds(1.4);
        private static readonly HashSet<Guid> s_emotes =
        [
            new("aa2df84d-cf8f-7218-527b-424a52de766e"), // afraid
            new("1a03b575-9634-b62a-5767-3a679e81f4de"), // anger
            new("214aa6c1-ba6a-4578-f27c-ce7688f61d0d"), // bored
            new("d535471b-85bf-3b4d-a542-93bea4f59d33"), // cry
            new("d4416ff1-09d3-300f-4183-1b68a19b9fc1"), // disdain
            new("0b8c8211-d78c-33e8-fa28-c51a9594e424"), // embarrassed
            new("fee3df48-fa3d-1015-1e26-a205810e3001"), // frown
            new("1e8d90cc-a84e-e135-884c-7c82c8b03a14"), // kiss
            new("62570842-0950-96f8-341c-809e65110823"), // laugh
            new("d63bc1f9-fc81-9625-a0c6-007176d82eb7"), // open mouth
            new("f76cda94-41d4-a229-2872-e0296e58afe1"), // repulsed
            new("eb6ebfb2-a4b3-a19c-d388-4dd5c03823f7"), // sad
            new("a351b1bc-cc94-aac2-7bea-a7e6ebad15ef"), // shrug
            new("b7c7c833-e3d3-c4e3-9fc0-131237446312"), // smile
            new("728646d9-cc79-08b2-32d6-937f0a835c24"), // surprise
            new("835965c6-7f2f-bda2-5deb-2478737f91bf"), // tongue out
            new("b92ec1a5-e7ce-a76b-2b05-bcdb9311417e"), // tooth smile
            new("da020525-4d94-59d6-23d7-81fdebf33148"), // wink
            new("9c05e5c7-6f07-6ca4-ed5a-b230390c3950"), // worry
        ];

        /// <summary>The time a face expression is held, or null for every other animation.</summary>
        public static TimeSpan? OfEmote(Guid animationId) => s_emotes.Contains(animationId) ? s_emote : null;

        /// <summary>
        /// The time from the start to the ease-out (LLMotionController::startMotionInstance, llmotioncontroller.cpp:961-979),
        /// or null when the animation loops, has no length, or cannot be read.
        /// </summary>
        public static TimeSpan? Read(ReadOnlySpan<byte> asset)
        {
            // Version, sub-version, priority, duration, then the expression's name
            const int NameOffset = 12;
            const int AfterName = 20;
            if (asset.Length <= NameOffset)
            {
                return null;
            }

            var nameLength = asset[NameOffset..].IndexOf((byte)0);
            if (nameLength < 0)
            {
                return null;
            }

            // Loop in, loop out, loop, ease in, ease out
            var rest = asset[(NameOffset + nameLength + 1)..];
            if (rest.Length < AfterName)
            {
                return null;
            }

            var duration = BinaryPrimitives.ReadSingleLittleEndian(asset[8..]);
            var loops = BinaryPrimitives.ReadInt32LittleEndian(rest[8..]) != 0;
            var easeOut = BinaryPrimitives.ReadSingleLittleEndian(rest[16..]);
            if (loops || float.IsFinite(duration) == false || float.IsFinite(easeOut) == false || duration <= 0 || duration > 3600)
            {
                return null;
            }

            return TimeSpan.FromSeconds(Math.Clamp(duration - easeOut, 0, duration));
        }
    }
}
