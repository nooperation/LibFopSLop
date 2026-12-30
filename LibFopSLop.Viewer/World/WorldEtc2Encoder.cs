using System.Buffers.Binary;
using System.Runtime.Intrinsics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Managed ETC2 block encoder for GLES hosts without S3TC: <c>GL_COMPRESSED_RGB8_ETC2</c> colour blocks in the
    /// individual, differential and planar modes, and the EAC alpha block that
    /// precedes each colour block in <c>GL_COMPRESSED_RGBA8_ETC2_EAC</c>. Blocks follow the Khronos data format
    /// specification (ETC2/EAC chapter): big-endian 64-bit words, pixel indices in column-major order.
    /// ETC2's planar mode takes the smooth blocks: grass and walls otherwise fall into visible tiles of one rounded
    /// colour each. The T and H modes are not emitted; a differential block never overflows its 5-bit channels, so
    /// an ETC2 decoder never reinterprets one as another mode.
    /// </summary>
    internal static class WorldEtc2Encoder
    {
        /// <summary>ETC1/ETC2 intensity modifier tables: (small, large) magnitudes per codeword.</summary>
        internal static readonly int[,] ColorModifiers =
        {
            { 2, 8 },
            { 5, 17 },
            { 9, 29 },
            { 13, 42 },
            { 18, 60 },
            { 24, 80 },
            { 33, 106 },
            { 47, 183 },
        };

        /// <summary>EAC alpha modifier tables (16 tables × 8 entries).</summary>
        internal static readonly int[,] AlphaModifiers =
        {
            { -3, -6, -9, -15, 2, 5, 8, 14 },
            { -3, -7, -10, -13, 2, 6, 9, 12 },
            { -2, -5, -8, -13, 1, 4, 7, 12 },
            { -2, -4, -6, -13, 1, 3, 5, 12 },
            { -3, -6, -8, -12, 2, 5, 7, 11 },
            { -3, -7, -9, -11, 2, 6, 8, 10 },
            { -4, -7, -8, -11, 3, 6, 7, 10 },
            { -3, -5, -8, -11, 2, 4, 7, 10 },
            { -2, -6, -8, -10, 1, 5, 7, 9 },
            { -2, -5, -8, -10, 1, 4, 7, 9 },
            { -2, -4, -8, -10, 1, 3, 7, 9 },
            { -2, -5, -7, -10, 1, 4, 6, 9 },
            { -3, -4, -7, -10, 2, 3, 6, 9 },
            { -1, -2, -3, -10, 0, 1, 2, 9 },
            { -4, -6, -8, -9, 3, 5, 7, 8 },
            { -3, -5, -7, -9, 2, 4, 6, 8 },
        };

        /// <summary>
        /// Modifier for a 2-bit colour pixel index (msb:lsb): 0 → +small, 1 → +large, 2 → −small, 3 → −large.
        /// </summary>
        internal static int ColorModifier(int table, int index)
        {
            var magnitude = ColorModifiers[table, index & 1];
            return (index & 2) == 0 ? magnitude : -magnitude;
        }

        /// <summary>
        /// Encodes one 4×4 block (64 bytes, row-major RGBA, alpha ignored) into an 8-byte ETC2 RGB8 block.
        /// Tries both sub-block orientations in the individual (RGB444 ×2) and differential (RGB555 + delta)
        /// modes and the planar one, and keeps the lowest squared error.
        /// </summary>
        public static void EncodeColorBlock(ReadOnlySpan<byte> block, Span<byte> destination)
        {
            if (block.Length < 64)
            {
                throw new ArgumentException("A block is 16 RGBA pixels.", nameof(block));
            }

            if (destination.Length < 8)
            {
                throw new ArgumentException("An ETC2 colour block is 8 bytes.", nameof(destination));
            }

            var bestError = long.MaxValue;
            ulong bestWord = 0;
            Span<int> averages = stackalloc int[6];
            Span<int> base1 = stackalloc int[3];
            Span<int> base2 = stackalloc int[3];
            Span<int> delta = stackalloc int[3];
            for (var flip = 0; flip < 2; flip++)
            {
                SubBlockAverages(block, flip, averages);

                // Individual mode: each sub-block quantized to RGB444 on its own.
                for (var channel = 0; channel < 3; channel++)
                {
                    base1[channel] = Quantize(averages[channel], 15);
                    base2[channel] = Quantize(averages[3 + channel], 15);
                }

                var error = EncodeWithBases(block, flip, base1, base2, bits: 4, out var tables, out var indices);
                if (error < bestError)
                {
                    bestError = error;
                    bestWord = PackIndividual(base1, base2, tables, flip, indices);
                }

                // Differential mode: RGB555 bases whose difference fits a signed 3-bit delta (−4..3).
                var differentialFits = true;
                for (var channel = 0; channel < 3; channel++)
                {
                    var first = Quantize(averages[channel], 31);
                    var second = Quantize(averages[3 + channel], 31);
                    var difference = Math.Clamp(second - first, -4, 3);
                    second = first + difference;
                    if (second is < 0 or > 31)
                    {
                        differentialFits = false;
                        break;
                    }

                    base1[channel] = first;
                    base2[channel] = second;
                    delta[channel] = difference;
                }

                if (differentialFits == false)
                {
                    continue;
                }

                error = EncodeWithBases(block, flip, base1, base2, bits: 5, out tables, out indices);
                if (error < bestError)
                {
                    bestError = error;
                    bestWord = PackDifferential(base1, delta, tables, flip, indices);
                }
            }

            if (bestError > 0 && EncodePlanar(block, out var planarWord) < bestError)
            {
                bestWord = planarWord;
            }

            BinaryPrimitives.WriteUInt64BigEndian(destination, bestWord);
        }

        /// <summary>
        /// The plane through the block's colours: one colour at the first pixel (O), one four pixels to the right (H) and one
        /// four down (V), in RGB676. Returns the squared error.
        /// </summary>
        private static long EncodePlanar(ReadOnlySpan<byte> block, out ulong word)
        {
            Span<int> corners = stackalloc int[9];
            long error = 0;
            for (var channel = 0; channel < 3; channel++)
            {
                // Least squares: the mean, and the slopes over x - 1.5 and y - 1.5 (kept doubled, hence whole numbers)
                var sum = 0;
                var slopeX = 0;
                var slopeY = 0;
                for (var y = 0; y < 4; y++)
                {
                    for (var x = 0; x < 4; x++)
                    {
                        var value = block[Offset(x, y) + channel];
                        sum += value;
                        slopeX += ((2 * x) - 3) * value;
                        slopeY += ((2 * y) - 3) * value;
                    }
                }

                var perX = slopeX / 40f;
                var perY = slopeY / 40f;
                var origin = (sum / 16f) - (1.5f * (perX + perY));
                var bits = channel == 1 ? 7 : 6;
                var maximum = (1 << bits) - 1;
                var first = QuantizeCorner(origin, maximum);
                var right = QuantizeCorner(origin + (4f * perX), maximum);
                var down = QuantizeCorner(origin + (4f * perY), maximum);
                corners[channel] = first;
                corners[3 + channel] = right;
                corners[6 + channel] = down;
                var o = ExpandCorner(first, bits);
                var h = ExpandCorner(right, bits) - o;
                var v = ExpandCorner(down, bits) - o;
                for (var y = 0; y < 4; y++)
                {
                    for (var x = 0; x < 4; x++)
                    {
                        var difference = Math.Clamp(((x * h) + (y * v) + (4 * o) + 2) >> 2, 0, 255) - block[Offset(x, y) + channel];
                        error += difference * difference;
                    }
                }
            }

            word = PackPlanar(corners);
            return error;
        }

        private static int QuantizeCorner(float value, int maximum)
        {
            return Math.Clamp((int)MathF.Round(value * maximum / 255f), 0, maximum);
        }

        /// <summary>Expands a 6- or 7-bit corner channel to 8 bits by bit replication.</summary>
        internal static int ExpandCorner(int value, int bits)
        {
            return bits == 6 ? (value << 2) | (value >> 4) : (value << 1) | (value >> 6);
        }

        /// <summary>
        /// A planar block is a differential one whose blue leaves its range while red and green stay in theirs. The bits that
        /// carry no colour are set to make it so.
        /// </summary>
        private static ulong PackPlanar(ReadOnlySpan<int> corners)
        {
            var red = corners[0];
            var green = corners[1];
            var blue = corners[2];
            ulong word = 0;
            word |= (ulong)red << 57;
            word |= (ulong)(green >> 6) << 56;
            word |= (ulong)(green & 0x3F) << 49;
            word |= (ulong)(blue >> 5) << 48;
            word |= (ulong)((blue >> 3) & 3) << 43;
            word |= (ulong)(blue & 7) << 39;
            word |= (ulong)(corners[3] >> 1) << 34;
            word |= 1UL << 33;
            word |= (ulong)(corners[3] & 1) << 32;
            word |= (ulong)corners[4] << 25;
            word |= (ulong)corners[5] << 19;
            word |= (ulong)corners[6] << 13;
            word |= (ulong)corners[7] << 6;
            word |= (uint)corners[8];
            if (DifferentialSum(word, 56) < 0)
            {
                word |= 1UL << 63;
            }

            if (DifferentialSum(word, 48) < 0)
            {
                word |= 1UL << 55;
            }

            var low = (int)(word >> 43) & 3;
            var step = (int)(word >> 40) & 3;
            return low + step >= 4
                ? word | (7UL << 45)
                : word | (1UL << 42);
        }

        /// <summary>What a decoder adds up for one channel of a differential block: 5 bits and a signed 3-bit step.</summary>
        internal static int DifferentialSum(ulong word, int shift)
        {
            var step = (int)(word >> shift) & 7;
            return ((int)(word >> (shift + 3)) & 31) + (step >= 4 ? step - 8 : step);
        }

        /// <summary>
        /// The eight alphas an EAC block can use, by index.
        /// </summary>
        internal static void ReadEacAlphas(int baseValue, int multiplier, int table, Span<int> alphas)
        {
            for (var index = 0; index < 8; index++)
            {
                alphas[index] = Math.Clamp(baseValue + (AlphaModifiers[table, index] * multiplier), 0, 255);
            }
        }

        /// <summary>
        /// Encodes the alpha of one 4×4 block (64 bytes, row-major RGBA) into an 8-byte EAC block. For each of
        /// the 16 tables, the multipliers around the one that spans the block's alpha range are tried with the
        /// base that centres the table on it; uniform blocks are exact.
        /// </summary>
        public static void EncodeAlphaBlock(ReadOnlySpan<byte> block, Span<byte> destination)
        {
            if (block.Length < 64)
            {
                throw new ArgumentException("A block is 16 RGBA pixels.", nameof(block));
            }

            if (destination.Length < 8)
            {
                throw new ArgumentException("An EAC block is 8 bytes.", nameof(destination));
            }

            var minimum = 255;
            var maximum = 0;
            Span<int> alpha = stackalloc int[16];
            for (var pixel = 0; pixel < 16; pixel++)
            {
                var value = block[pixel * 4 + 3];
                alpha[pixel] = value;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }

            if (minimum == maximum)
            {
                // Table 13 has a zero modifier at index 4: every pixel decodes to the base exactly.
                BinaryPrimitives.WriteUInt64BigEndian(destination, PackAlpha(minimum, 1, 13, UniformAlphaIndices));
                return;
            }

            var bestError = long.MaxValue;
            ulong bestWord = 0;
            Span<int> indices = stackalloc int[16];
            Span<int> bestIndices = stackalloc int[16];
            for (var table = 0; table < 16; table++)
            {
                var low = AlphaModifiers[table, 3];
                var high = AlphaModifiers[table, 7];
                var span = high - low;
                var ideal = (maximum - minimum) / (double)span;
                var first = Math.Max(1, (int)Math.Floor(ideal) - 1);
                var last = Math.Min(15, (int)Math.Ceiling(ideal) + 1);
                for (var multiplier = first; multiplier <= last; multiplier++)
                {
                    var centre = (minimum + maximum) * 0.5 - (low + high) * 0.5 * multiplier;
                    var baseCentre = (int)Math.Round(centre);
                    for (var baseValue = baseCentre - 1; baseValue <= baseCentre + 1; baseValue++)
                    {
                        if (baseValue is < 0 or > 255)
                        {
                            continue;
                        }

                        long error = 0;
                        for (var pixel = 0; pixel < 16 && error < bestError; pixel++)
                        {
                            var bestPixelError = int.MaxValue;
                            var bestPixelIndex = 0;
                            // Entries 0–3 are the negative modifiers, 4–7 the non-negative ones; with clamping
                            // a pixel above the base is never served better by a negative entry, and vice versa.
                            var firstIndex = alpha[pixel] >= baseValue ? 4 : 0;
                            for (var index = firstIndex; index < firstIndex + 4; index++)
                            {
                                var decoded = Math.Clamp(baseValue + AlphaModifiers[table, index] * multiplier, 0, 255);
                                var difference = decoded - alpha[pixel];
                                var pixelError = difference * difference;
                                if (pixelError < bestPixelError)
                                {
                                    bestPixelError = pixelError;
                                    bestPixelIndex = index;
                                }
                            }

                            indices[pixel] = bestPixelIndex;
                            error += bestPixelError;
                        }

                        if (error < bestError)
                        {
                            bestError = error;
                            indices.CopyTo(bestIndices);
                            bestWord = PackAlpha(baseValue, multiplier, table, bestIndices);
                            if (error == 0)
                            {
                                BinaryPrimitives.WriteUInt64BigEndian(destination, bestWord);
                                return;
                            }
                        }
                    }
                }
            }

            BinaryPrimitives.WriteUInt64BigEndian(destination, bestWord);
        }

        private static ReadOnlySpan<int> UniformAlphaIndices => [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4];

        /// <summary>Row-major pixel index of (x, y) inside the 64-byte block, times 4.</summary>
        private static int Offset(int x, int y) => ((y * 4) + x) * 4;

        /// <summary>True when (x, y) belongs to the second sub-block for this flip bit.</summary>
        internal static bool InSecondSubBlock(int x, int y, int flip) => flip == 0 ? x >= 2 : y >= 2;

        private static void SubBlockAverages(ReadOnlySpan<byte> block, int flip, Span<int> averages)
        {
            Span<int> sums = stackalloc int[6];
            for (var y = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    var target = InSecondSubBlock(x, y, flip) ? 3 : 0;
                    var offset = Offset(x, y);
                    sums[target] += block[offset];
                    sums[target + 1] += block[offset + 1];
                    sums[target + 2] += block[offset + 2];
                }
            }

            for (var channel = 0; channel < 6; channel++)
            {
                // Eight pixels per sub-block: rounded mean.
                averages[channel] = (sums[channel] + 4) / 8;
            }
        }

        private static int Quantize(int value, int maximum)
        {
            return Math.Clamp((int)Math.Round(value * maximum / 255.0), 0, maximum);
        }

        /// <summary>Expands a 4- or 5-bit base channel to 8 bits by bit replication.</summary>
        internal static int Expand(int value, int bits)
        {
            return bits == 4 ? (value << 4) | value : (value << 3) | (value >> 2);
        }

        private static ReadOnlySpan<int> SmallModifiers => [2, 5, 9, 13, 18, 24, 33, 47];

        private static ReadOnlySpan<int> LargeModifiers => [8, 17, 29, 42, 60, 80, 106, 183];

        // Byte offsets (row-major RGBA) and column-major pixel numbers of the eight pixels in each sub-block,
        // indexed [flip * 2 + subBlock][pixel]: flip 0 splits columns 0–1 | 2–3, flip 1 rows 0–1 | 2–3.
        private static readonly byte[][] SubBlockOffsets = BuildSubBlockPixels(offsets: true);
        private static readonly byte[][] SubBlockPixelNumbers = BuildSubBlockPixels(offsets: false);

        private static byte[][] BuildSubBlockPixels(bool offsets)
        {
            var result = new byte[4][];
            for (var flip = 0; flip < 2; flip++)
            {
                for (var subBlock = 0; subBlock < 2; subBlock++)
                {
                    var list = new byte[8];
                    var count = 0;
                    for (var x = 0; x < 4; x++)
                    {
                        for (var y = 0; y < 4; y++)
                        {
                            if (InSecondSubBlock(x, y, flip) == (subBlock == 1))
                            {
                                list[count++] = (byte)(offsets ? Offset(x, y) : (x * 4) + y);
                            }
                        }
                    }

                    result[(flip * 2) + subBlock] = list;
                }
            }

            return result;
        }

        private static long EncodeWithBases(
            ReadOnlySpan<byte> block,
            int flip,
            ReadOnlySpan<int> base1,
            ReadOnlySpan<int> base2,
            int bits,
            out (int First, int Second) tables,
            out uint indices)
        {
            var first = EncodeSubBlock(block, flip * 2, Expand(base1[0], bits), Expand(base1[1], bits), Expand(base1[2], bits), out var firstTable, out var firstBits);
            var second = EncodeSubBlock(block, (flip * 2) + 1, Expand(base2[0], bits), Expand(base2[1], bits), Expand(base2[2], bits), out var secondTable, out var secondBits);
            tables = (firstTable, secondTable);
            indices = firstBits | secondBits;
            return first + second;
        }

        /// <summary>
        /// Best table and per-pixel indices for one sub-block around an expanded base colour. With
        /// S = Σ(p − b) and Q = Σ(p − b)² over the three channels, an unclamped modifier ±m costs
        /// Q + 3m² ∓ 2mS, so a pixel's best unclamped choice costs Q + min(3s² − 2s|S|, 3l² − 2l|S|): table
        /// errors are summed four pixels at a time and indices are derived only for the winner. Tables that
        /// can push a channel past 0 or 255 take the exact clamped path.
        /// </summary>
        private static long EncodeSubBlock(
            ReadOnlySpan<byte> block,
            int subBlockKey,
            int red,
            int green,
            int blue,
            out int bestTable,
            out uint bestBits)
        {
            var offsets = SubBlockOffsets[subBlockKey];
            var pixelNumbers = SubBlockPixelNumbers[subBlockKey];
            Span<int> sums = stackalloc int[8];
            Span<int> magnitudes = stackalloc int[8];
            Span<int> channels = stackalloc int[24];
            long squareTotal = 0;
            for (var pixel = 0; pixel < 8; pixel++)
            {
                var offset = offsets[pixel];
                channels[pixel] = block[offset];
                channels[8 + pixel] = block[offset + 1];
                channels[16 + pixel] = block[offset + 2];
                var dr = block[offset] - red;
                var dg = block[offset + 1] - green;
                var db = block[offset + 2] - blue;
                var sum = dr + dg + db;
                sums[pixel] = sum;
                magnitudes[pixel] = Math.Abs(sum);
                squareTotal += (dr * dr) + (dg * dg) + (db * db);
            }

            var absLow = Vector128.Create(magnitudes[0], magnitudes[1], magnitudes[2], magnitudes[3]);
            var absHigh = Vector128.Create(magnitudes[4], magnitudes[5], magnitudes[6], magnitudes[7]);
            var redLow = Vector128.Create(channels[0], channels[1], channels[2], channels[3]);
            var redHigh = Vector128.Create(channels[4], channels[5], channels[6], channels[7]);
            var greenLow = Vector128.Create(channels[8], channels[9], channels[10], channels[11]);
            var greenHigh = Vector128.Create(channels[12], channels[13], channels[14], channels[15]);
            var blueLow = Vector128.Create(channels[16], channels[17], channels[18], channels[19]);
            var blueHigh = Vector128.Create(channels[20], channels[21], channels[22], channels[23]);
            var low = Math.Min(red, Math.Min(green, blue));
            var high = Math.Max(red, Math.Max(green, blue));
            var bestError = long.MaxValue;
            var bestClamped = false;
            bestTable = 0;
            bestBits = 0;
            var small = SmallModifiers;
            var large = LargeModifiers;
            Span<int> candidates = stackalloc int[12];
            for (var table = 0; table < 8; table++)
            {
                var smallModifier = small[table];
                var largeModifier = large[table];
                if (low - largeModifier >= 0 && high + largeModifier <= 255)
                {
                    var smallBase = Vector128.Create(3 * smallModifier * smallModifier);
                    var largeBase = Vector128.Create(3 * largeModifier * largeModifier);
                    var smallSlope = Vector128.Create(2 * smallModifier);
                    var largeSlope = Vector128.Create(2 * largeModifier);
                    var first = Vector128.Min(smallBase - (smallSlope * absLow), largeBase - (largeSlope * absLow));
                    var second = Vector128.Min(smallBase - (smallSlope * absHigh), largeBase - (largeSlope * absHigh));
                    var error = squareTotal + Vector128.Sum(first + second);
                    if (error < bestError)
                    {
                        bestError = error;
                        bestTable = table;
                        bestClamped = false;
                    }

                    continue;
                }

                var minimumLow = Vector128.Create(int.MaxValue);
                var minimumHigh = Vector128.Create(int.MaxValue);
                for (var index = 0; index < 4; index++)
                {
                    var modifier = ColorModifier(table, index);
                    var candidateRed = Vector128.Create(Math.Clamp(red + modifier, 0, 255));
                    var candidateGreen = Vector128.Create(Math.Clamp(green + modifier, 0, 255));
                    var candidateBlue = Vector128.Create(Math.Clamp(blue + modifier, 0, 255));
                    var dr = redLow - candidateRed;
                    var dg = greenLow - candidateGreen;
                    var db = blueLow - candidateBlue;
                    minimumLow = Vector128.Min(minimumLow, (dr * dr) + (dg * dg) + (db * db));
                    dr = redHigh - candidateRed;
                    dg = greenHigh - candidateGreen;
                    db = blueHigh - candidateBlue;
                    minimumHigh = Vector128.Min(minimumHigh, (dr * dr) + (dg * dg) + (db * db));
                }

                long clampedError = Vector128.Sum(minimumLow + minimumHigh);
                if (clampedError < bestError)
                {
                    bestError = clampedError;
                    bestTable = table;
                    bestClamped = true;
                }
            }

            if (bestClamped == true)
            {
                // Clamped winner: exact per-pixel argmin over its four clamped candidates (first wins ties).
                for (var index = 0; index < 4; index++)
                {
                    var modifier = ColorModifier(bestTable, index);
                    candidates[index * 3] = Math.Clamp(red + modifier, 0, 255);
                    candidates[(index * 3) + 1] = Math.Clamp(green + modifier, 0, 255);
                    candidates[(index * 3) + 2] = Math.Clamp(blue + modifier, 0, 255);
                }

                bestBits = 0;
                for (var pixel = 0; pixel < 8; pixel++)
                {
                    var pixelError = int.MaxValue;
                    var bestIndex = 0;
                    for (var index = 0; index < 4; index++)
                    {
                        var dr = candidates[index * 3] - channels[pixel];
                        var dg = candidates[(index * 3) + 1] - channels[8 + pixel];
                        var db = candidates[(index * 3) + 2] - channels[16 + pixel];
                        var candidateError = (dr * dr) + (dg * dg) + (db * db);
                        if (candidateError < pixelError)
                        {
                            pixelError = candidateError;
                            bestIndex = index;
                        }
                    }

                    var pixelNumber = pixelNumbers[pixel];
                    bestBits |= (uint)(bestIndex & 1) << pixelNumber;
                    bestBits |= (uint)(bestIndex >> 1) << (16 + pixelNumber);
                }
            }

            if (bestClamped == false)
            {
                // Unclamped winner: large when it is strictly cheaper, the sign follows S (ties keep +small).
                var smallModifier = small[bestTable];
                var largeModifier = large[bestTable];
                var smallSquare = 3 * smallModifier * smallModifier;
                var largeSquare = 3 * largeModifier * largeModifier;
                bestBits = 0;
                for (var pixel = 0; pixel < 8; pixel++)
                {
                    var magnitude = magnitudes[pixel];
                    var useLarge = largeSquare - (2 * largeModifier * magnitude) < smallSquare - (2 * smallModifier * magnitude);
                    var index = (useLarge ? 1 : 0) | (sums[pixel] < 0 ? 2 : 0);
                    var pixelNumber = pixelNumbers[pixel];
                    bestBits |= (uint)(index & 1) << pixelNumber;
                    bestBits |= (uint)(index >> 1) << (16 + pixelNumber);
                }
            }

            return bestError;
        }

        private static ulong PackIndividual(
            ReadOnlySpan<int> base1,
            ReadOnlySpan<int> base2,
            (int First, int Second) tables,
            int flip,
            uint indices)
        {
            ulong word = 0;
            word |= (ulong)base1[0] << 60;
            word |= (ulong)base2[0] << 56;
            word |= (ulong)base1[1] << 52;
            word |= (ulong)base2[1] << 48;
            word |= (ulong)base1[2] << 44;
            word |= (ulong)base2[2] << 40;
            word |= (ulong)tables.First << 37;
            word |= (ulong)tables.Second << 34;
            word |= (ulong)flip << 32;
            return word | indices;
        }

        private static ulong PackDifferential(
            ReadOnlySpan<int> base1,
            ReadOnlySpan<int> delta,
            (int First, int Second) tables,
            int flip,
            uint indices)
        {
            ulong word = 0;
            word |= (ulong)base1[0] << 59;
            word |= (ulong)(delta[0] & 7) << 56;
            word |= (ulong)base1[1] << 51;
            word |= (ulong)(delta[1] & 7) << 48;
            word |= (ulong)base1[2] << 43;
            word |= (ulong)(delta[2] & 7) << 40;
            word |= (ulong)tables.First << 37;
            word |= (ulong)tables.Second << 34;
            word |= 1UL << 33;
            word |= (ulong)flip << 32;
            return word | indices;
        }

        private static ulong PackAlpha(int baseValue, int multiplier, int table, ReadOnlySpan<int> rowMajorIndices)
        {
            ulong word = ((ulong)baseValue << 56) | ((ulong)multiplier << 52) | ((ulong)table << 48);
            for (var x = 0; x < 4; x++)
            {
                for (var y = 0; y < 4; y++)
                {
                    // Pixel a (x0, y0) occupies bits 47..45; the order runs down each column.
                    var pixelNumber = (x * 4) + y;
                    var index = (ulong)rowMajorIndices[(y * 4) + x] & 7;
                    word |= index << (45 - (3 * pixelNumber));
                }
            }

            return word;
        }
    }
}
