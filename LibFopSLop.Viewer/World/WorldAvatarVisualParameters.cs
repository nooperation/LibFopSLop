using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Bounded proxy proportions decoded from the AvatarAppearance VisualParam list. The viewer sends the tweakable
    /// parameters in ascending LLVisualParam id order; the indices below are that order (Height id 33 is entry 25,
    /// matching the existing viewer-ordered fixture).
    /// </summary>
    public readonly record struct WorldAvatarProportions(
        float HeightScale,
        float ThicknessScale,
        float ShoulderScale,
        float HipWidthScale,
        float HipLengthScale,
        float TorsoScale,
        float LegScale,
        float ArmScale,
        float NeckLengthScale,
        float NeckThicknessScale,
        float HeadScale,
        float HeadLengthScale,
        float HandScale,
        float FootScale,
        float BellyScale)
    {
        public static WorldAvatarProportions Neutral { get; } = new(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1);
    }

    public static class WorldAvatarVisualParameters
    {
        private const int HeightIndex = 25;
        private const int ThicknessIndex = 26;
        private const int ShouldersIndex = 28;
        private const int HipWidthIndex = 29;
        private const int TorsoLengthIndex = 30;
        private const int FootSizeIndex = 85;
        private const int HandSizeIndex = 117;
        private const int HeadSizeIndex = 120;
        private const int NeckThicknessIndex = 121;
        private const int LegLengthIndex = 125;
        private const int ArmLengthIndex = 126;
        private const int NeckLengthIndex = 147;
        private const int HeadLengthIndex = 157;
        private const int BellySizeIndex = 60;
        private const int HipLengthIndex = 200;

        private const float HeightMinimumWeight = -2.3f;
        private const float HeightMaximumWeight = 2f;
        private const float ThicknessMinimumWeight = -0.7f;
        private const float ThicknessMaximumWeight = 1.5f;
        private const float ProxyScaleRange = 0.15f;

        public static bool TryGetProxyScale(ReadOnlySpan<byte> transmittedParameters, out Vector3 scale)
        {
            var proportions = Decode(transmittedParameters);
            scale = new Vector3(proportions.ThicknessScale, proportions.ThicknessScale, proportions.HeightScale);
            return transmittedParameters.Length > HeightIndex || transmittedParameters.Length > ThicknessIndex;
        }

        /// <summary>
        /// Decodes body-shape tweaks. Missing entries keep their neutral value; the caller can use the returned flag to
        /// distinguish a neutral decode from an absent payload.
        /// </summary>
        public static bool TryGetProportions(ReadOnlySpan<byte> transmittedParameters, out WorldAvatarProportions proportions)
        {
            if (transmittedParameters.IsEmpty == true)
            {
                proportions = WorldAvatarProportions.Neutral;
                return false;
            }

            proportions = Decode(transmittedParameters);
            return true;
        }

        private static WorldAvatarProportions Decode(ReadOnlySpan<byte> parameters)
        {
            return new WorldAvatarProportions(
                TryGetScale(parameters, HeightIndex, HeightMinimumWeight, HeightMaximumWeight, ProxyScaleRange),
                TryGetScale(parameters, ThicknessIndex, ThicknessMinimumWeight, ThicknessMaximumWeight, ProxyScaleRange),
                TryGetScale(parameters, ShouldersIndex, -1.8f, 1.4f, 0.18f),
                TryGetScale(parameters, HipWidthIndex, -3.2f, 2.8f, 0.18f),
                TryGetScale(parameters, HipLengthIndex, -1f, 1f, 0.12f),
                TryGetScale(parameters, TorsoLengthIndex, -1f, 1f, 0.14f),
                TryGetScale(parameters, LegLengthIndex, -1f, 1f, 0.14f),
                TryGetScale(parameters, ArmLengthIndex, -1f, 1f, 0.14f),
                TryGetScale(parameters, NeckLengthIndex, -1f, 1f, 0.16f),
                TryGetScale(parameters, NeckThicknessIndex, -0.4f, 0.2f, 0.16f),
                TryGetScale(parameters, HeadSizeIndex, 0f, 1f, 0.14f),
                TryGetScale(parameters, HeadLengthIndex, 0f, 1f, 0.14f),
                TryGetScale(parameters, HandSizeIndex, -0.3f, 0.3f, 0.18f),
                TryGetScale(parameters, FootSizeIndex, -1f, 3f, 0.15f),
                TryGetScale(parameters, BellySizeIndex, 0f, 1f, 0.2f));
        }

        private static float TryGetScale(
            ReadOnlySpan<byte> transmittedParameters,
            int transmissionIndex,
            float minimumWeight,
            float maximumWeight,
            float amplitude)
        {
            if (transmittedParameters.Length <= transmissionIndex)
            {
                return 1f;
            }

            var encodedWeight = transmittedParameters[transmissionIndex] / (float)byte.MaxValue;
            var weight = minimumWeight + encodedWeight * (maximumWeight - minimumWeight);
            var normalized = weight < 0
                ? weight / -minimumWeight
                : weight / maximumWeight;
            return 1 + normalized * amplitude;
        }
    }
}
