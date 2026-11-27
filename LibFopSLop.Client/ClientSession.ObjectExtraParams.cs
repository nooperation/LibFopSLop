using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Light parameters as the viewer sends them; colour channels are linear 0-255 with intensity in alpha.</summary>
    public sealed record ObjectLight(byte Red, byte Green, byte Blue, byte Alpha, float Radius, float Cutoff, float Falloff)
    {
        public const float MinimumRadius = 0;
        public const float MaximumRadius = 20;
        public const float MinimumFalloff = 0;
        public const float MaximumFalloff = 2;
        public const float MinimumCutoff = 0;
        public const float MaximumCutoff = 180;
    }

    /// <summary>Flexible-path parameters quantised to tenths; simulate LOD selects the two low detail bits.</summary>
    public sealed record ObjectFlexible(float Tension, float AirFriction, float Gravity, float WindSensitivity, Vector3 UserForce, int SimulateLod = 0)
    {
        public const float MaximumTension = 10;
        public const float MaximumAirFriction = 10;
        public const float MinimumGravity = -10;
        public const float MaximumGravity = 10;
        public const float MaximumWindSensitivity = 10;
    }

    /// <summary>Sculpt mapping: type is the masked shape (sphere 1 through gltf 6) plus the invert/mirror flags.</summary>
    public sealed record ObjectSculpt(Guid TextureId, byte SculptType)
    {
        public const byte TypeMask = 0x07;
        public const byte MaximumType = 6;
        public const byte InvertFlag = 64;
        public const byte MirrorFlag = 128;
    }

    public sealed record ObjectLightImage(Guid TextureId, Vector3 Direction);

    public sealed record ObjectExtraParamsUpdatedEvent(Guid ObjectId, SimExtraParamType Type, WorldObjectSnapshot Result) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<WorldObjectSnapshot> SetObjectLightAsync(Guid objectId, ObjectLight light, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(light);
            ValidateLight(light);
            var data = SimMessages.EncodeLight(new SimLightParams(light.Red, light.Green, light.Blue, light.Alpha,
                light.Radius, light.Cutoff, light.Falloff));
            return SendExtraParamsAsync(objectId, SimExtraParamType.Light, true, data,
                snapshot => MatchesLight(snapshot.ExtraParams?.Light, light), token);
        }

        public Task<WorldObjectSnapshot> ClearObjectLightAsync(Guid objectId, CancellationToken token)
        {
            return ClearExtraParamsAsync(objectId, SimExtraParamType.Light, params_ => params_.Light is null, token);
        }

        public Task<WorldObjectSnapshot> SetObjectFlexibleAsync(Guid objectId, ObjectFlexible flexible, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(flexible);
            ValidateFlexible(flexible);
            var data = SimMessages.EncodeFlexible(new SimFlexibleParams(flexible.SimulateLod, flexible.Tension,
                flexible.AirFriction, flexible.Gravity, flexible.WindSensitivity, flexible.UserForce));
            return SendExtraParamsAsync(objectId, SimExtraParamType.Flexible, true, data,
                snapshot => MatchesFlexible(snapshot.ExtraParams?.Flexible, flexible), token);
        }

        public Task<WorldObjectSnapshot> ClearObjectFlexibleAsync(Guid objectId, CancellationToken token)
        {
            return ClearExtraParamsAsync(objectId, SimExtraParamType.Flexible, params_ => params_.Flexible is null, token);
        }

        public Task<WorldObjectSnapshot> SetObjectSculptAsync(Guid objectId, ObjectSculpt sculpt, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(sculpt);
            ValidateSculpt(sculpt);
            var data = SimMessages.EncodeSculpt(new SimSculptParams(sculpt.TextureId, sculpt.SculptType));
            return SendExtraParamsAsync(objectId, SimExtraParamType.Sculpt, true, data,
                snapshot => snapshot.ExtraParams?.Sculpt == new SimSculptParams(sculpt.TextureId, sculpt.SculptType), token);
        }

        public Task<WorldObjectSnapshot> SetObjectLightImageAsync(Guid objectId, ObjectLightImage lightImage, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(lightImage);
            ArgumentOutOfRangeException.ThrowIfEqual(lightImage.TextureId, Guid.Empty);
            ValidateDirection(lightImage.Direction);
            var data = SimMessages.EncodeLightImage(new SimLightImageParams(lightImage.TextureId, lightImage.Direction));
            return SendExtraParamsAsync(objectId, SimExtraParamType.LightImage, true, data,
                snapshot => snapshot.ExtraParams?.LightImage == new SimLightImageParams(lightImage.TextureId, lightImage.Direction), token);
        }

        private Task<WorldObjectSnapshot> ClearExtraParamsAsync(Guid objectId, SimExtraParamType type,
            Func<SimExtraParams, bool> cleared, CancellationToken token)
        {
            var current = Objects.GetStateSnapshot(objectId) ?? throw new ObjectException("ObjectNotObserved", objectId);
            var existing = current.ExtraParams;
            var data = existing switch
            {
                { Light: { } light } when type == SimExtraParamType.Light => SimMessages.EncodeLight(light),
                { Flexible: { } flexible } when type == SimExtraParamType.Flexible => SimMessages.EncodeFlexible(flexible),
                { Sculpt: { } sculpt } when type == SimExtraParamType.Sculpt => SimMessages.EncodeSculpt(sculpt),
                { LightImage: { } lightImage } when type == SimExtraParamType.LightImage => SimMessages.EncodeLightImage(lightImage),
                _ => throw new ObjectException("ObjectExtraParamsNotPresent", objectId),
            };

            return SendExtraParamsAsync(objectId, type, false, data,
                snapshot => cleared(snapshot.ExtraParams ?? new SimExtraParams()), token);
        }

        private Task<WorldObjectSnapshot> SendExtraParamsAsync(Guid objectId, SimExtraParamType type, bool inUse, byte[] data,
            Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            return Objects.RunMutationAsync(objectId, "SetExtraParams", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                await Objects.EnsureOwnedAsync(objectId, regionStop.Token, requireModify: true).ConfigureAwait(false);
                var observed = Objects.GetStateSnapshot(objectId) ?? throw new ObjectException("ObjectNotObserved", objectId);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectExtraParamsRequiresRootObject", objectId);
                }

                var login = _login!;
                await Objects.SendAsync(MessageId.ObjectExtraParams,
                    SimMessages.ObjectExtraParams(login.Agent, login.Session, observed.LocalId, type, inUse, data), regionStop.Token).ConfigureAwait(false);
                var confirmed = await Objects.ConfirmExtraParamsAsync(objectId, matches, regionStop.Token).ConfigureAwait(false);
                _events.TryWrite(new ObjectExtraParamsUpdatedEvent(objectId, type, confirmed));
                return confirmed;
            }, token);
        }

        private static bool MatchesLight(SimLightParams? actual, ObjectLight expected)
        {
            return actual == new SimLightParams(expected.Red, expected.Green, expected.Blue, expected.Alpha,
                expected.Radius, expected.Cutoff, expected.Falloff);
        }

        private static bool MatchesFlexible(SimFlexibleParams? actual, ObjectFlexible expected)
        {
            if (actual is null)
            {
                return false;
            }

            // The wire stores tenths, so compare the decoded quantised values rather than the requested floats.
            return actual.SimulateLod == (expected.SimulateLod & 3)
                && NearlyEqual(actual.Tension, Quantize(expected.Tension))
                && NearlyEqual(actual.AirFriction, Quantize(expected.AirFriction))
                && NearlyEqual(actual.Gravity, Quantize(expected.Gravity + 10) - 10)
                && NearlyEqual(actual.WindSensitivity, Quantize(expected.WindSensitivity))
                && actual.UserForce == expected.UserForce;
        }

        private static bool NearlyEqual(float actual, float expected)
        {
            return MathF.Abs(actual - expected) < 1e-4f;
        }

        private static float Quantize(float value)
        {
            return (float)Math.Floor((double)(value * 10.01f)) / 10f;
        }

        private static void ValidateLight(ObjectLight light)
        {
            ValidateRange(light.Radius, ObjectLight.MinimumRadius, ObjectLight.MaximumRadius, "radius");
            ValidateRange(light.Cutoff, ObjectLight.MinimumCutoff, ObjectLight.MaximumCutoff, "cutoff");
            ValidateRange(light.Falloff, ObjectLight.MinimumFalloff, ObjectLight.MaximumFalloff, "falloff");
        }

        private static void ValidateFlexible(ObjectFlexible flexible)
        {
            ValidateRange(flexible.Tension, 0, ObjectFlexible.MaximumTension, "tension");
            ValidateRange(flexible.AirFriction, 0, ObjectFlexible.MaximumAirFriction, "airFriction");
            ValidateRange(flexible.Gravity, ObjectFlexible.MinimumGravity, ObjectFlexible.MaximumGravity, "gravity");
            ValidateRange(flexible.WindSensitivity, 0, ObjectFlexible.MaximumWindSensitivity, "windSensitivity");
            if (flexible.SimulateLod is < 0 or > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(flexible), flexible.SimulateLod, "Simulate LOD must be 0-3.");
            }

            ValidateDirection(flexible.UserForce);
        }

        private static void ValidateSculpt(ObjectSculpt sculpt)
        {
            var type = (byte)(sculpt.SculptType & ObjectSculpt.TypeMask);
            if (type is 0 or > ObjectSculpt.MaximumType)
            {
                throw new ArgumentOutOfRangeException(nameof(sculpt), sculpt.SculptType, "Sculpt type must be sphere through gltf.");
            }

            if ((sculpt.SculptType & ~(ObjectSculpt.TypeMask | ObjectSculpt.InvertFlag | ObjectSculpt.MirrorFlag)) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sculpt), sculpt.SculptType, "Sculpt type carries unknown flag bits.");
            }

            ArgumentOutOfRangeException.ThrowIfEqual(sculpt.TextureId, Guid.Empty);
        }

        private static void ValidateDirection(Vector3 value)
        {
            if (float.IsFinite(value.X) == false || float.IsFinite(value.Y) == false || float.IsFinite(value.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The vector must be finite.");
            }
        }

        private static void ValidateRange(float value, float minimum, float maximum, string name)
        {
            if (float.IsFinite(value) == false || value < minimum || value > maximum)
            {
                throw new ArgumentOutOfRangeException(name, value, "The value is outside the viewer's range.");
            }
        }
    }
}
