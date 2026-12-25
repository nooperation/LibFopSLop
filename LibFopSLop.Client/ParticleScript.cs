using System.Globalization;
using System.Numerics;
using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Who or what the particles of a script fly to.</summary>
    public enum ParticleTarget
    {
        None,
        /// <summary>The object itself.</summary>
        Self,
        Owner,
        /// <summary>The id in the particle system.</summary>
        Id,
    }

    /// <summary>Writes the LSL script that gives an object a particle system.</summary>
    public static class ParticleScript
    {
        /// <summary>The first line of every script made here, by which it is found again.</summary>
        public const string Header = "// Made with the particle editor. Changes made by hand are lost when the editor saves again.";

        /// <summary>The flags a script can set; the others are for the viewer's own beams and for the packing.</summary>
        public const uint ScriptFlags = SimParticleFlags.InterpolateColor | SimParticleFlags.InterpolateScale | SimParticleFlags.Bounce
            | SimParticleFlags.Wind | SimParticleFlags.FollowSource | SimParticleFlags.FollowVelocity | SimParticleFlags.TargetPosition
            | SimParticleFlags.TargetLinear | SimParticleFlags.Emissive | SimParticleFlags.Ribbon;

        private const byte NormalBlendSource = 7;
        private const byte NormalBlendDest = 9;

        private static readonly (uint Flag, string Name)[] s_flags =
        [
            (SimParticleFlags.InterpolateColor, "PSYS_PART_INTERP_COLOR_MASK"),
            (SimParticleFlags.InterpolateScale, "PSYS_PART_INTERP_SCALE_MASK"),
            (SimParticleFlags.Bounce, "PSYS_PART_BOUNCE_MASK"),
            (SimParticleFlags.Wind, "PSYS_PART_WIND_MASK"),
            (SimParticleFlags.FollowSource, "PSYS_PART_FOLLOW_SRC_MASK"),
            (SimParticleFlags.FollowVelocity, "PSYS_PART_FOLLOW_VELOCITY_MASK"),
            (SimParticleFlags.TargetPosition, "PSYS_PART_TARGET_POS_MASK"),
            (SimParticleFlags.TargetLinear, "PSYS_PART_TARGET_LINEAR_MASK"),
            (SimParticleFlags.Emissive, "PSYS_PART_EMISSIVE_MASK"),
            (SimParticleFlags.Ribbon, "PSYS_PART_RIBBON_MASK"),
        ];

        /// <summary>The script that ends the particles. An object keeps them when the script that made them is deleted.</summary>
        public static string WriteStop() => Write(["        llParticleSystem([]);"], resetsForOwner: false);

        public static string Write(SimParticleSystem system, ParticleTarget target)
        {
            ArgumentNullException.ThrowIfNull(system);
            var particle = system.Particle;
            var rules = new List<string>
            {
                $"PSYS_PART_FLAGS, {DescribeFlags(particle.Flags)}",
                $"PSYS_SRC_PATTERN, {DescribePattern(system.Pattern)}",
                $"PSYS_PART_MAX_AGE, {Real(particle.MaxAge)}",
                $"PSYS_PART_START_COLOR, {Color(particle.StartColor)}",
                $"PSYS_PART_END_COLOR, {Color(particle.EndColor)}",
                $"PSYS_PART_START_ALPHA, {Real(particle.StartColor.W)}",
                $"PSYS_PART_END_ALPHA, {Real(particle.EndColor.W)}",
                $"PSYS_PART_START_SCALE, <{Real(particle.StartScale.X)}, {Real(particle.StartScale.Y)}, 0.0>",
                $"PSYS_PART_END_SCALE, <{Real(particle.EndScale.X)}, {Real(particle.EndScale.Y)}, 0.0>",
                $"PSYS_SRC_BURST_RATE, {Real(system.BurstRate)}",
                $"PSYS_SRC_BURST_PART_COUNT, {system.BurstPartCount.ToString(CultureInfo.InvariantCulture)}",
                $"PSYS_SRC_BURST_RADIUS, {Real(system.BurstRadius)}",
                $"PSYS_SRC_BURST_SPEED_MIN, {Real(system.BurstSpeedMinimum)}",
                $"PSYS_SRC_BURST_SPEED_MAX, {Real(system.BurstSpeedMaximum)}",
                // The older pair of angles is used differently by the viewer, so a system that has it keeps it
                $"{(system.UsesNewAngle ? "PSYS_SRC_ANGLE_BEGIN" : "PSYS_SRC_INNERANGLE")}, {Real(system.InnerAngle)}",
                $"{(system.UsesNewAngle ? "PSYS_SRC_ANGLE_END" : "PSYS_SRC_OUTERANGLE")}, {Real(system.OuterAngle)}",
                $"PSYS_SRC_ACCEL, {Vector(system.Acceleration)}",
                $"PSYS_SRC_OMEGA, {Vector(system.AngularVelocity)}",
                $"PSYS_SRC_MAX_AGE, {Real(system.MaxAge)}",
            };
            if (system.TextureId != Guid.Empty)
            {
                rules.Add($"PSYS_SRC_TEXTURE, \"{system.TextureId:D}\"");
            }

            if (particle.StartGlow > 0 || particle.EndGlow > 0)
            {
                rules.Add($"PSYS_PART_START_GLOW, {Real(particle.StartGlow)}");
                rules.Add($"PSYS_PART_END_GLOW, {Real(particle.EndGlow)}");
            }

            if (particle.BlendSource != NormalBlendSource || particle.BlendDest != NormalBlendDest)
            {
                rules.Add($"PSYS_PART_BLEND_FUNC_SOURCE, {DescribeBlend(particle.BlendSource)}");
                rules.Add($"PSYS_PART_BLEND_FUNC_DEST, {DescribeBlend(particle.BlendDest)}");
            }

            if (DescribeTarget(system, target) is { } key)
            {
                rules.Add($"PSYS_SRC_TARGET_KEY, {key}");
            }

            return Write(
                ["        llParticleSystem([", string.Join(",\n", rules.Select(static rule => $"            {rule}")), "        ]);"],
                resetsForOwner: target == ParticleTarget.Owner);
        }

        /// <summary>
        /// Whether what a region reports is the wanted system. The numbers are packed into one or two bytes on the way
        /// (llpartdata.cpp), so they come back rounded.
        /// </summary>
        public static bool IsSame(SimParticleSystem wanted, SimParticleSystem seen)
        {
            ArgumentNullException.ThrowIfNull(wanted);
            ArgumentNullException.ThrowIfNull(seen);
            var (first, second) = (wanted.Particle, seen.Particle);
            const float coarse = 1.01f / 32;
            const float fine = 1.01f / 128;
            return (first.Flags & ScriptFlags) == (second.Flags & ScriptFlags)
                && wanted.Pattern == seen.Pattern
                && wanted.BurstPartCount == seen.BurstPartCount
                && wanted.TextureId == seen.TextureId
                && first.BlendSource == second.BlendSource
                && first.BlendDest == second.BlendDest
                && Near(first.MaxAge, second.MaxAge, fine)
                && Near(first.StartGlow, second.StartGlow, fine)
                && Near(first.EndGlow, second.EndGlow, fine)
                && Vector4.Distance(first.StartColor, second.StartColor) < coarse
                && Vector4.Distance(first.EndColor, second.EndColor) < coarse
                && Near(first.StartScale.X, second.StartScale.X, coarse)
                && Near(first.StartScale.Y, second.StartScale.Y, coarse)
                && Near(first.EndScale.X, second.EndScale.X, coarse)
                && Near(first.EndScale.Y, second.EndScale.Y, coarse)
                && Near(wanted.BurstRate, seen.BurstRate, 0.011f)
                && Near(wanted.BurstRadius, seen.BurstRadius, fine)
                && Near(wanted.BurstSpeedMinimum, seen.BurstSpeedMinimum, fine)
                && Near(wanted.BurstSpeedMaximum, seen.BurstSpeedMaximum, fine)
                && Near(wanted.InnerAngle, seen.InnerAngle, coarse)
                && Near(wanted.OuterAngle, seen.OuterAngle, coarse)
                && Near(wanted.MaxAge, seen.MaxAge, fine)
                && Vector3.Distance(wanted.Acceleration, seen.Acceleration) < 2 * fine
                && Vector3.Distance(wanted.AngularVelocity, seen.AngularVelocity) < 2 * fine;
        }

        private static bool Near(float first, float second, float step) => MathF.Abs(first - second) <= step;

        private static string Write(IEnumerable<string> call, bool resetsForOwner)
        {
            var text = new StringBuilder();
            text.Append(Header).Append("\ndefault\n{\n    state_entry()\n    {\n");
            foreach (var line in call)
            {
                text.Append(line).Append('\n');
            }

            text.Append("    }\n");
            if (resetsForOwner)
            {
                text.Append("\n    changed(integer change)\n    {\n        if (change & CHANGED_OWNER)\n        {\n            llResetScript();\n        }\n    }\n");
            }

            return text.Append("}\n").ToString();
        }

        private static string? DescribeTarget(SimParticleSystem system, ParticleTarget target) => target switch
        {
            ParticleTarget.Self => "llGetKey()",
            ParticleTarget.Owner => "llGetOwner()",
            ParticleTarget.Id when system.TargetId != Guid.Empty => $"(key)\"{system.TargetId:D}\"",
            _ => null,
        };

        private static string DescribeFlags(uint flags)
        {
            var names = s_flags.Where(entry => (flags & entry.Flag) != 0).Select(static entry => entry.Name).ToArray();
            return names.Length == 0 ? "0" : string.Join(" | ", names);
        }

        private static string DescribePattern(byte pattern) => pattern switch
        {
            SimParticlePatterns.Drop => "PSYS_SRC_PATTERN_DROP",
            SimParticlePatterns.Explode => "PSYS_SRC_PATTERN_EXPLODE",
            SimParticlePatterns.Angle => "PSYS_SRC_PATTERN_ANGLE",
            SimParticlePatterns.AngleCone => "PSYS_SRC_PATTERN_ANGLE_CONE",
            SimParticlePatterns.AngleConeEmpty => "PSYS_SRC_PATTERN_ANGLE_CONE_EMPTY",
            _ => pattern.ToString(CultureInfo.InvariantCulture),
        };

        // LLRender::eBlendFactor (llrender.h), which the script constants follow
        private static string DescribeBlend(byte factor) => factor switch
        {
            0 => "PSYS_PART_BF_ONE",
            1 => "PSYS_PART_BF_ZERO",
            2 => "PSYS_PART_BF_DEST_COLOR",
            3 => "PSYS_PART_BF_SOURCE_COLOR",
            4 => "PSYS_PART_BF_ONE_MINUS_DEST_COLOR",
            5 => "PSYS_PART_BF_ONE_MINUS_SOURCE_COLOR",
            7 => "PSYS_PART_BF_SOURCE_ALPHA",
            9 => "PSYS_PART_BF_ONE_MINUS_SOURCE_ALPHA",
            _ => factor.ToString(CultureInfo.InvariantCulture),
        };

        private static string Color(Vector4 color) => $"<{Real(color.X)}, {Real(color.Y)}, {Real(color.Z)}>";

        private static string Vector(Vector3 vector) => $"<{Real(vector.X)}, {Real(vector.Y)}, {Real(vector.Z)}>";

        // With a point always: a whole number would be an integer in the list
        private static string Real(float value) => value.ToString("0.0###", CultureInfo.InvariantCulture);
    }
}
