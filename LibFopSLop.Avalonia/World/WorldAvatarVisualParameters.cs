using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public static class WorldAvatarVisualParameters
    {
        // The viewer transmits visual parameters in ID order; Height (ID 33) and Thickness (ID 34) are entries 25 and 26.
        private const int HeightParameterTransmissionIndex = 25;
        private const int ThicknessParameterTransmissionIndex = 26;
        private const float HeightMinimumWeight = -2.3f;
        private const float HeightMaximumWeight = 2f;
        private const float ThicknessMinimumWeight = -0.7f;
        private const float ThicknessMaximumWeight = 1.5f;
        private const float ProxyScaleRange = 0.15f;

        public static bool TryGetProxyScale(ReadOnlySpan<byte> transmittedParameters, out Vector3 scale)
        {
            var hasHeight = TryGetParameterScale(
                transmittedParameters,
                HeightParameterTransmissionIndex,
                HeightMinimumWeight,
                HeightMaximumWeight,
                out var heightScale);
            var hasThickness = TryGetParameterScale(
                transmittedParameters,
                ThicknessParameterTransmissionIndex,
                ThicknessMinimumWeight,
                ThicknessMaximumWeight,
                out var thicknessScale);

            scale = new Vector3(thicknessScale, thicknessScale, heightScale);
            return hasHeight || hasThickness;
        }

        private static bool TryGetParameterScale(
            ReadOnlySpan<byte> transmittedParameters,
            int transmissionIndex,
            float minimumWeight,
            float maximumWeight,
            out float scale)
        {
            scale = 1f;
            if (transmittedParameters.Length <= transmissionIndex)
            {
                return false;
            }

            var encodedWeight = transmittedParameters[transmissionIndex] / (float)byte.MaxValue;
            var weight = minimumWeight + encodedWeight * (maximumWeight - minimumWeight);
            if (weight < 0)
            {
                scale += weight / -minimumWeight * ProxyScaleRange;
            }
            else
            {
                scale += weight / maximumWeight * ProxyScaleRange;
            }

            return true;
        }
    }
}
