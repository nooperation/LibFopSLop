using System;
using System.Collections.Generic;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// LLVOAvatar::remapMotionID (llvoavatar.cpp:6384-6433) with UseNewWalkRun on (settings.xml default): the
    /// simulator signals the generic walk, run and sit; the viewer plays the new walk/run cycles and the
    /// female variants for female shapes. startMotion and stopMotion both remap, so a playback keyed by the
    /// remapped id still stops when the generic id leaves the signal set.
    /// </summary>
    public static class SecondLifeMotionRemap
    {
        public static Guid Walk { get; } = new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");
        public static Guid Run { get; } = new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445");
        public static Guid Sit { get; } = new("1a5fe8ac-a804-8a5d-7cbd-56bd83184568");
        public static Guid SitFemale { get; } = new("b1709c8d-ecd3-54a1-4f28-d55ac0840782");
        public static Guid WalkNew { get; } = new("33339176-7ddc-9397-94a4-bf3403cbc8f5");
        public static Guid RunNew { get; } = new("1ab1b236-cd08-21e6-0cbc-0d923fc6eca2");
        public static Guid FemaleWalkNew { get; } = new("d60c41d2-7c24-7074-d3fa-6101cea22a51");
        public static Guid FemaleRunNew { get; } = new("85995026-eade-5d78-d364-94a64512cb66");

        /// <summary>The visual parameter id of "male" (avatar_lad.xml).</summary>
        public const int MaleParameterId = 80;

        public static Guid Remap(Guid id, bool female)
        {
            if (female == true)
            {
                if (id == Walk)
                {
                    return FemaleWalkNew;
                }

                if (id == Run)
                {
                    return FemaleRunNew;
                }

                return id == Sit ? SitFemale : id;
            }

            if (id == Walk)
            {
                return WalkNew;
            }

            if (id == Run)
            {
                return RunNew;
            }

            return id == SitFemale ? Sit : id;
        }

        /// <summary>
        /// LLVOAvatar::getSex: the "male" parameter above 0.5 is male. Wearable weights (the self avatar's worn shape)
        /// win over the transmitted appearance bytes; with neither the default weight 0 is female.
        /// </summary>
        public static bool IsFemale(
            SecondLifeAvatarDefinition definition,
            ReadOnlySpan<byte> visualParameters,
            IReadOnlyDictionary<int, float>? wearableWeights)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (wearableWeights is not null && wearableWeights.TryGetValue(MaleParameterId, out var worn) == true)
            {
                return worn <= 0.5f;
            }

            var transmitted = definition.TransmittedParameters;
            for (var index = 0; index < transmitted.Count && index < visualParameters.Length; index++)
            {
                if (transmitted[index].Id == MaleParameterId)
                {
                    return SecondLifeAvatarDefinition.DecodeTransmittedWeight(transmitted[index], visualParameters[index]) <= 0.5f;
                }
            }

            return true;
        }
    }
}
