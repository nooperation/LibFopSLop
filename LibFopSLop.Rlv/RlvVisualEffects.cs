using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace LibFopSLop.Rlv
{
    /// <summary>A value that moves linearly to its target over a duration in seconds (one to four numbers).</summary>
    public readonly record struct RlvTween(Vector4 From, Vector4 To, double Start, double Duration)
    {
        public static RlvTween Fixed(Vector4 value)
        {
            return new RlvTween(value, value, 0, 0);
        }

        public static RlvTween Fixed(float value)
        {
            return Fixed(new Vector4(value, 0, 0, 0));
        }

        /// <summary>The value at <paramref name="now"/> (<see cref="RlvVisualEffects.Now"/>).</summary>
        public Vector4 At(double now)
        {
            if (Duration <= 0 || now >= Start + Duration)
            {
                return To;
            }

            return Vector4.Lerp(From, To, (float)Math.Clamp((now - Start) / Duration, 0, 1));
        }

        internal RlvTween MoveTo(Vector4 target, double now, double duration)
        {
            return duration > 0 ? new RlvTween(At(now), target, now, duration) : Fixed(target);
        }
    }

    /// <summary>
    /// <c>@setoverlay</c>: a picture stretched over the world view. Nothing is drawn until a texture is set.
    /// </summary>
    public sealed record RlvOverlay(Guid Sender)
    {
        public Guid? Texture { get; init; }

        public RlvTween Alpha { get; init; } = RlvTween.Fixed(1f);

        public RlvTween Tint { get; init; } = RlvTween.Fixed(new Vector4(1, 1, 1, 0));

        /// <summary><c>@setoverlay_touch</c>: clicks on opaque parts of the picture do not reach the world.</summary>
        public bool BlocksTouch { get; init; }
    }

    public enum RlvSphereMode
    {
        Blend = 0,
        Blur = 1,
        BlurVariable = 2,
        ChromaticAberration = 3,
        Pixelate = 4,
    }

    public enum RlvSphereOrigin
    {
        Avatar = 0,
        Camera = 1,
    }

    /// <summary>Where the effect continues outside the distance range.</summary>
    [Flags]
    public enum RlvSphereExtend
    {
        None = 0,
        BeyondMaximum = 1,
        InsideMinimum = 2,
    }

    /// <summary>
    /// <c>@setsphere</c>: an effect whose strength runs from <see cref="ValueMin"/> at <see cref="DistanceMin"/> metres
    /// from the origin to <see cref="ValueMax"/> at <see cref="DistanceMax"/>.
    /// </summary>
    public sealed record RlvSphere(Guid Sender)
    {
        public RlvSphereMode Mode { get; init; }

        public RlvSphereOrigin Origin { get; init; }

        /// <summary>The colour for Blend, the kernel size or shifts for the others.</summary>
        public RlvTween Parameters { get; init; }

        public RlvTween DistanceMin { get; init; }

        public RlvTween DistanceMax { get; init; }

        public RlvSphereExtend Extend { get; init; } = RlvSphereExtend.BeyondMaximum;

        public RlvTween ValueMin { get; init; } = RlvTween.Fixed(1f);

        public RlvTween ValueMax { get; init; } = RlvTween.Fixed(1f);

        /// <summary>How long later changes of the numbers take, in seconds.</summary>
        public float TweenSeconds { get; init; }
    }

    /// <summary>The effects in force. <see cref="Overlay"/> is the one drawn: the oldest that is still held.</summary>
    public sealed record RlvEffectSnapshot(RlvOverlay? Overlay, ImmutableArray<RlvSphere> Spheres)
    {
        public static RlvEffectSnapshot Empty { get; } = new(null, []);

        public bool IsEmpty => Overlay is null && Spheres.IsEmpty;
    }

    /// <summary>
    /// The state behind <c>@setoverlay</c> and <c>@setsphere</c>: an effect exists while its object holds the
    /// restriction, and <c>@&lt;behaviour&gt;_&lt;modifier&gt;[:&lt;value&gt;]=force</c> from that object changes it
    /// (without a value: back to the default). Drawing is the application's.
    /// </summary>
    public sealed class RlvVisualEffects
    {
        public const int MaximumSpheres = 6;

        private readonly object _gate = new();
        private readonly TimeProvider _time;
        private readonly long _epoch;
        private ImmutableList<RlvOverlay> _overlays = [];
        private ImmutableList<RlvSphere> _spheres = [];
        private volatile RlvEffectSnapshot _current = RlvEffectSnapshot.Empty;

        internal RlvVisualEffects(TimeProvider time)
        {
            _time = time;
            _epoch = time.GetTimestamp();
        }

        /// <summary>Raised after <see cref="Current"/> changed, on the thread that ran the command.</summary>
        public event EventHandler? Changed;

        public RlvEffectSnapshot Current => _current;

        /// <summary>Seconds on the clock the tweens use.</summary>
        public double Now => _time.GetElapsedTime(_epoch).TotalSeconds;

        internal void RestrictionChanged(RlvRestriction restriction, bool added)
        {
            lock (_gate)
            {
                switch (restriction.Behavior)
                {
                    case RlvRestrictionType.SetOverlay:
                        _overlays = _overlays.RemoveAll(overlay => overlay.Sender == restriction.Sender);
                        if (added)
                        {
                            _overlays = _overlays.Add(new RlvOverlay(restriction.Sender));
                        }

                        break;
                    case RlvRestrictionType.SetOverlayTouch:
                        UpdateOverlay(restriction.Sender, overlay => overlay with { BlocksTouch = added });
                        break;
                    case RlvRestrictionType.SetSphere:
                        _spheres = _spheres.RemoveAll(sphere => sphere.Sender == restriction.Sender);
                        if (added)
                        {
                            _spheres = _spheres.Add(new RlvSphere(restriction.Sender));
                        }

                        break;
                    default:
                        return;
                }

                Publish();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>False when the name is no modifier, the value does not parse, or the object has no such effect.</summary>
        internal bool TrySetModifier(Guid sender, string behaviour, string option)
        {
            lock (_gate)
            {
                var changed = behaviour switch
                {
                    "setoverlay_alpha" => TryNumber(option, 1f, out var alpha)
                        && UpdateOverlay(sender, overlay => overlay with { Alpha = RlvTween.Fixed(alpha) }),
                    "setoverlay_tint" => TryVector(option, 3, new Vector4(1, 1, 1, 0), out var tint)
                        && UpdateOverlay(sender, overlay => overlay with { Tint = RlvTween.Fixed(tint) }),
                    "setoverlay_texture" => TryTexture(option, out var texture)
                        && UpdateOverlay(sender, overlay => overlay with { Texture = texture }),
                    "setoverlay_tween" => TryTweenOverlay(sender, option),
                    "setsphere_mode" => TryInteger(option, 0, out var mode)
                        && UpdateSphere(sender, sphere => sphere with { Mode = (RlvSphereMode)Math.Clamp(mode, 0, 4) }),
                    "setsphere_origin" => TryInteger(option, 0, out var origin)
                        && UpdateSphere(sender, sphere => sphere with { Origin = origin == 1 ? RlvSphereOrigin.Camera : RlvSphereOrigin.Avatar }),
                    "setsphere_distextend" => TryInteger(option, 1, out var extend)
                        && UpdateSphere(sender, sphere => sphere with { Extend = (RlvSphereExtend)(extend & 3) }),
                    "setsphere_color" => TryVector(option, 3, Vector4.Zero, out var color)
                        && UpdateSphere(sender, sphere => sphere with { Parameters = Move(sphere, sphere.Parameters, color) }),
                    "setsphere_param" => TryVector(option, 4, Vector4.Zero, out var parameters)
                        && UpdateSphere(sender, sphere => sphere with { Parameters = Move(sphere, sphere.Parameters, parameters) }),
                    "setsphere_distmin" => TryNumber(option, 0f, out var distanceMin)
                        && UpdateSphere(sender, sphere => sphere with { DistanceMin = Move(sphere, sphere.DistanceMin, Single(distanceMin)) }),
                    "setsphere_distmax" => TryNumber(option, 0f, out var distanceMax)
                        && UpdateSphere(sender, sphere => sphere with { DistanceMax = Move(sphere, sphere.DistanceMax, Single(distanceMax)) }),
                    "setsphere_valuemin" => TryNumber(option, 1f, out var valueMin)
                        && UpdateSphere(sender, sphere => sphere with { ValueMin = Move(sphere, sphere.ValueMin, Single(valueMin)) }),
                    "setsphere_valuemax" => TryNumber(option, 1f, out var valueMax)
                        && UpdateSphere(sender, sphere => sphere with { ValueMax = Move(sphere, sphere.ValueMax, Single(valueMax)) }),
                    "setsphere_tween" => TryNumber(option, 0f, out var seconds)
                        && UpdateSphere(sender, sphere => sphere with { TweenSeconds = seconds }),
                    _ => false,
                };
                if (changed == false)
                {
                    return false;
                }

                Publish();
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary><c>@setoverlay_tween:[&lt;alpha&gt;];[&lt;tint&gt;];&lt;seconds&gt;=force</c>; an empty part stays as it is.</summary>
        private bool TryTweenOverlay(Guid sender, string option)
        {
            var parts = option.Split(';');
            if (parts.Length != 3 || TryParse(parts[2], out var seconds) == false)
            {
                return false;
            }

            var now = Now;
            return UpdateOverlay(sender, overlay =>
            {
                if (TryParse(parts[0], out var alpha))
                {
                    overlay = overlay with { Alpha = overlay.Alpha.MoveTo(Single(alpha), now, seconds) };
                }

                if (TryParseVector(parts[1], 3, out var tint))
                {
                    overlay = overlay with { Tint = overlay.Tint.MoveTo(tint, now, seconds) };
                }

                return overlay;
            });
        }

        private RlvTween Move(RlvSphere sphere, RlvTween value, Vector4 target)
        {
            return value.MoveTo(target, Now, sphere.TweenSeconds);
        }

        private bool UpdateOverlay(Guid sender, Func<RlvOverlay, RlvOverlay> change)
        {
            var index = _overlays.FindIndex(overlay => overlay.Sender == sender);
            if (index < 0)
            {
                return false;
            }

            _overlays = _overlays.SetItem(index, change(_overlays[index]));
            return true;
        }

        private bool UpdateSphere(Guid sender, Func<RlvSphere, RlvSphere> change)
        {
            var index = _spheres.FindIndex(sphere => sphere.Sender == sender);
            if (index < 0)
            {
                return false;
            }

            _spheres = _spheres.SetItem(index, change(_spheres[index]));
            return true;
        }

        private void Publish()
        {
            _current = _overlays.IsEmpty && _spheres.IsEmpty
                ? RlvEffectSnapshot.Empty
                : new RlvEffectSnapshot(_overlays.FirstOrDefault(), [.. _spheres]);
        }

        private static Vector4 Single(float value)
        {
            return new Vector4(value, 0, 0, 0);
        }

        private static bool TryTexture(string option, out Guid? texture)
        {
            texture = null;
            if (option.Length == 0)
            {
                return true;
            }

            if (Guid.TryParse(option, out var id) == false)
            {
                return false;
            }

            texture = id == Guid.Empty ? null : id;
            return true;
        }

        private static bool TryInteger(string option, int fallback, out int value)
        {
            value = fallback;
            return option.Length == 0 || int.TryParse(option, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryNumber(string option, float fallback, out float value)
        {
            value = fallback;
            return option.Length == 0 || TryParse(option, out value);
        }

        private static bool TryVector(string option, int count, Vector4 fallback, out Vector4 value)
        {
            value = fallback;
            return option.Length == 0 || TryParseVector(option, count, out value);
        }

        internal static bool TryParse(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        }

        /// <summary>Three or four numbers separated by slashes, the way the effect and camera commands write vectors.</summary>
        internal static bool TryParseVector(string text, int count, out Vector4 value)
        {
            value = default;
            var parts = text.Split('/');
            if (parts.Length != count)
            {
                return false;
            }

            for (var index = 0; index < count; index++)
            {
                if (TryParse(parts[index], out var number) == false)
                {
                    return false;
                }

                value[index] = number;
            }

            return true;
        }
    }
}
