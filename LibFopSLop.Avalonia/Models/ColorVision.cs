using System.Numerics;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>What happens to the colours of the world for people who see some of them badly, or to see what they see.</summary>
    public enum ColorVisionMode
    {
        None,
        HelpRed,
        HelpGreen,
        HelpBlue,
        ShowWithoutRed,
        ShowWithoutGreen,
        ShowWithoutBlue,
    }

    /// <summary>
    /// The colour matrices for <see cref="ColorVisionMode"/>, for linear light. How the colours look without one kind of cone is from
    /// Machado, Oliveira and Fernandes, "A Physiologically-based Model for Simulation of Color Vision Deficiency" (2009, table for severity 1.0).
    /// The help takes what such an eye loses and adds it to what the eye still tells apart (error redistribution, Fidaner and others, 2005).
    /// Greys stay as they are in both.
    /// </summary>
    public static class ColorVision
    {
        private static readonly Matrix4x4 s_withoutRed = Rows(
            0.152286f, 1.052583f, -0.204868f,
            0.114503f, 0.786281f, 0.099216f,
            -0.003882f, -0.048116f, 1.051998f);

        private static readonly Matrix4x4 s_withoutGreen = Rows(
            0.367322f, 0.860646f, -0.227968f,
            0.280085f, 0.672501f, 0.047413f,
            -0.011820f, 0.042940f, 0.968881f);

        private static readonly Matrix4x4 s_withoutBlue = Rows(
            1.255528f, -0.076749f, -0.178779f,
            -0.078411f, 0.930809f, 0.147602f,
            0.004733f, 0.691367f, 0.303900f);

        private static readonly Matrix4x4 s_redGreenToBlue = Rows(0, 0, 0, 0.7f, 1, 0, 0.7f, 0, 1);

        private static readonly Matrix4x4 s_blueToRedGreen = Rows(1, 0, 0.7f, 0, 1, 0.7f, 0, 0, 0);

        /// <summary>The rows of the matrix, or null when nothing changes. <paramref name="strength"/> goes from 0 to 1.</summary>
        public static (Vector3 Red, Vector3 Green, Vector3 Blue)? Matrix(ColorVisionMode mode, float strength)
        {
            strength = Math.Clamp(strength, 0f, 1f);
            if (strength == 0f || Seen(mode) is not { } seen)
            {
                return null;
            }

            var goal = mode switch
            {
                ColorVisionMode.HelpRed or ColorVisionMode.HelpGreen => Matrix4x4.Identity + (s_redGreenToBlue * (Matrix4x4.Identity - seen)),
                ColorVisionMode.HelpBlue => Matrix4x4.Identity + (s_blueToRedGreen * (Matrix4x4.Identity - seen)),
                _ => seen,
            };
            var result = Matrix4x4.Lerp(Matrix4x4.Identity, goal, strength);
            return (new Vector3(result.M11, result.M12, result.M13), new Vector3(result.M21, result.M22, result.M23), new Vector3(result.M31, result.M32, result.M33));
        }

        /// <summary>A linear colour after a matrix, as the shader does it.</summary>
        public static Vector3 Apply((Vector3 Red, Vector3 Green, Vector3 Blue) matrix, Vector3 color)
        {
            return Vector3.Clamp(new Vector3(Vector3.Dot(matrix.Red, color), Vector3.Dot(matrix.Green, color), Vector3.Dot(matrix.Blue, color)), Vector3.Zero, Vector3.One);
        }

        private static Matrix4x4? Seen(ColorVisionMode mode) => mode switch
        {
            ColorVisionMode.HelpRed or ColorVisionMode.ShowWithoutRed => s_withoutRed,
            ColorVisionMode.HelpGreen or ColorVisionMode.ShowWithoutGreen => s_withoutGreen,
            ColorVisionMode.HelpBlue or ColorVisionMode.ShowWithoutBlue => s_withoutBlue,
            _ => null,
        };

        private static Matrix4x4 Rows(float a, float b, float c, float d, float e, float f, float g, float h, float i) => new(a, b, c, 0, d, e, f, 0, g, h, i, 0, 0, 0, 0, 1);
    }
}
