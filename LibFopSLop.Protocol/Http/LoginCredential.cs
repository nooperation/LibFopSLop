using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>The legacy Second Life login credential. Treat its digest as a password equivalent.</summary>
    public sealed class LoginCredential
    {
        private readonly byte[] _digest;

        private LoginCredential(byte[] digest)
        {
            _digest = digest;
        }

        public static LoginCredential FromPassword(ReadOnlySpan<char> password)
        {
            var bytes = new byte[Encoding.UTF8.GetByteCount(password)];
            try
            {
                Encoding.UTF8.GetBytes(password, bytes);
                return FromUtf8Password(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        public static LoginCredential FromUtf8Password(ReadOnlySpan<byte> password)
        {
            if (password.IsEmpty || password.Contains((byte)0))
            {
                throw new GridException(GridErrorCode.InvalidCredentials);
            }

            // MD5 is required by the legacy login protocol, not used to protect stored credentials.
            return new LoginCredential(MD5.HashData(password));
        }

        public static LoginCredential FromDigest(ReadOnlySpan<byte> digest)
        {
            if (digest.Length != MD5.HashSizeInBytes)
            {
                throw new GridException(GridErrorCode.InvalidCredentials);
            }

            return new LoginCredential(digest.ToArray());
        }

        /// <summary>Returns a password-equivalent copy; clear it once it is securely stored.</summary>
        public byte[] ExportDigest()
        {
            return (byte[])_digest.Clone();
        }

        internal string FormatForLogin()
        {
            return "$1$" + Convert.ToHexStringLower(_digest);
        }
    }
}
