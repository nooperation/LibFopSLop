using System.Security.Cryptography;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class AesGcmCipherTests
    {
        // McGrew & Viega, "The Galois/Counter Mode of Operation", AES-128 test cases 2-4.
        [Theory]
        [InlineData("00000000000000000000000000000000", "000000000000000000000000", "00000000000000000000000000000000", "",
            "0388dace60b6a392f328c2b971b2fe78", "ab6e47d42cec13bdf53a67b21257bddf")]
        [InlineData("feffe9928665731c6d6a8f9467308308", "cafebabefacedbaddecaf888",
            "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b391aafd255", "",
            "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091473f5985",
            "4d5c2af327cd64a62cf35abd2ba6fab4")]
        [InlineData("feffe9928665731c6d6a8f9467308308", "cafebabefacedbaddecaf888",
            "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39",
            "feedfacedeadbeeffeedfacedeadbeefabaddad2",
            "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091",
            "5bc94fbc3221a5db94fae95ae7121a47")]
        public void PortableMatchesTheSpecificationVectors(string key, string nonce, string plain, string aad, string cipher, string tag)
        {
            using var gcm = new AesGcmCipher(Convert.FromHexString(key), forcePortable: true);
            Assert.False(gcm.IsNative);
            var plaintext = Convert.FromHexString(plain);
            var output = new byte[plaintext.Length];
            var computedTag = new byte[16];
            gcm.Encrypt(Convert.FromHexString(nonce), plaintext, output, computedTag, Convert.FromHexString(aad));
            Assert.Equal(cipher, Convert.ToHexString(output), ignoreCase: true);
            Assert.Equal(tag, Convert.ToHexString(computedTag), ignoreCase: true);

            var decrypted = new byte[plaintext.Length];
            gcm.Decrypt(Convert.FromHexString(nonce), output, computedTag, decrypted, Convert.FromHexString(aad));
            Assert.Equal(plaintext, decrypted);
        }

        [Fact]
        public void PortableAgreesWithThePlatformOnRandomRecords()
        {
            if (!AesGcm.IsSupported)
            {
                return;
            }

            var random = new Random(11);
            for (var trial = 0; trial < 200; trial++)
            {
                var key = new byte[16];
                var nonce = new byte[12];
                var plain = new byte[random.Next(0, 1500)];
                var aad = new byte[random.Next(0, 40)];
                random.NextBytes(key);
                random.NextBytes(nonce);
                random.NextBytes(plain);
                random.NextBytes(aad);
                using var portable = new AesGcmCipher(key, forcePortable: true);
                using var native = new AesGcm(key, 16);
                var a = new byte[plain.Length];
                var b = new byte[plain.Length];
                var tagA = new byte[16];
                var tagB = new byte[16];
                portable.Encrypt(nonce, plain, a, tagA, aad);
                native.Encrypt(nonce, plain, b, tagB, aad);
                Assert.Equal(b, a);
                Assert.Equal(tagB, tagA);
            }
        }

        [Fact]
        public void TamperedRecordsFailWithTheSameException()
        {
            var key = new byte[16];
            var nonce = new byte[12];
            using var gcm = new AesGcmCipher(key, forcePortable: true);
            var plain = new byte[40];
            var cipher = new byte[40];
            var tag = new byte[16];
            gcm.Encrypt(nonce, plain, cipher, tag, [1, 2, 3]);
            cipher[5] ^= 1;
            var output = new byte[40];
            Assert.Throws<AuthenticationTagMismatchException>(() => gcm.Decrypt(nonce, cipher, tag, output, [1, 2, 3]));
            cipher[5] ^= 1;
            Assert.Throws<AuthenticationTagMismatchException>(() => gcm.Decrypt(nonce, cipher, tag, output, [1, 2, 4]));
            gcm.Decrypt(nonce, cipher, tag, output, [1, 2, 3]);
        }
    }
}
