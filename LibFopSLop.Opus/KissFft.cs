// Port of libopus 1.6.1 celt/kiss_fft.c, celt/_kiss_fft_guts.h and celt/mdct.c (float build) (see docs/opus-upstream.md).
// Copyright (c) 2003-2004 Mark Borgerding, 2005-2007 Xiph.Org Foundation, 2008 Gregory Maxwell, 2007-2008 CSIRO.
// SPDX-License-Identifier: BSD-3-Clause (see LICENSE-Opus.txt)
//
// Complex values are interleaved floats (r, i). Operation order follows the C butterflies.

namespace LibFopSLop.Opus;

/// <summary>One kiss_fft_state of the static 48 kHz / 960 mode.</summary>
internal sealed class KissFftState(int nfft, float scale, int shift, short[] factors, short[] bitrev, float[] twiddles)
{
    public int Nfft { get; } = nfft;
    public float Scale { get; } = scale;
    public int Shift { get; } = shift;
    public short[] Factors { get; } = factors;
    public short[] Bitrev { get; } = bitrev;

    /// <summary>Interleaved (r, i) twiddles shared by every state of the mode.</summary>
    public float[] Twiddles { get; } = twiddles;
}

internal static unsafe class KissFft
{
    private const int MaxFactors = 8;

    private static void Bfly2(float* fout, int m, int n)
    {
        const float tw = 0.7071067812f;
        for (var i = 0; i < n; i++)
        {
            var fout2 = fout + 8;
            float tr, ti;
            tr = fout2[0];
            ti = fout2[1];
            fout2[0] = fout[0] - tr;
            fout2[1] = fout[1] - ti;
            fout[0] += tr;
            fout[1] += ti;

            tr = (fout2[2] + fout2[3]) * tw;
            ti = (fout2[3] - fout2[2]) * tw;
            fout2[2] = fout[2] - tr;
            fout2[3] = fout[3] - ti;
            fout[2] += tr;
            fout[3] += ti;

            tr = fout2[5];
            ti = -fout2[4];
            fout2[4] = fout[4] - tr;
            fout2[5] = fout[5] - ti;
            fout[4] += tr;
            fout[5] += ti;

            tr = (fout2[7] - fout2[6]) * tw;
            ti = -(fout2[7] + fout2[6]) * tw;
            fout2[6] = fout[6] - tr;
            fout2[7] = fout[7] - ti;
            fout[6] += tr;
            fout[7] += ti;
            fout += 16;
        }
    }

    private static void Bfly4(float* fout, int fstride, float* twiddles, int m, int n, int mm)
    {
        if (m == 1)
        {
            for (var i = 0; i < n; i++)
            {
                var s0r = fout[0] - fout[4];
                var s0i = fout[1] - fout[5];
                fout[0] += fout[4];
                fout[1] += fout[5];
                var s1r = fout[2] + fout[6];
                var s1i = fout[3] + fout[7];
                fout[4] = fout[0] - s1r;
                fout[5] = fout[1] - s1i;
                fout[0] += s1r;
                fout[1] += s1i;
                s1r = fout[2] - fout[6];
                s1i = fout[3] - fout[7];
                fout[2] = s0r + s1i;
                fout[3] = s0i - s1r;
                fout[6] = s0r - s1i;
                fout[7] = s0i + s1r;
                fout += 8;
            }

            return;
        }

        var m2 = 2 * m;
        var m3 = 3 * m;
        var foutBeg = fout;
        for (var i = 0; i < n; i++)
        {
            fout = foutBeg + (2 * i * mm);
            float* tw1 = twiddles, tw2 = twiddles, tw3 = twiddles;
            for (var j = 0; j < m; j++)
            {
                var a = fout + (2 * m);
                var b = fout + (2 * m2);
                var c = fout + (2 * m3);
                var s0r = (a[0] * tw1[0]) - (a[1] * tw1[1]);
                var s0i = (a[0] * tw1[1]) + (a[1] * tw1[0]);
                var s1r = (b[0] * tw2[0]) - (b[1] * tw2[1]);
                var s1i = (b[0] * tw2[1]) + (b[1] * tw2[0]);
                var s2r = (c[0] * tw3[0]) - (c[1] * tw3[1]);
                var s2i = (c[0] * tw3[1]) + (c[1] * tw3[0]);
                var s5r = fout[0] - s1r;
                var s5i = fout[1] - s1i;
                fout[0] += s1r;
                fout[1] += s1i;
                var s3r = s0r + s2r;
                var s3i = s0i + s2i;
                var s4r = s0r - s2r;
                var s4i = s0i - s2i;
                b[0] = fout[0] - s3r;
                b[1] = fout[1] - s3i;
                tw1 += 2 * fstride;
                tw2 += 2 * fstride * 2;
                tw3 += 2 * fstride * 3;
                fout[0] += s3r;
                fout[1] += s3i;
                a[0] = s5r + s4i;
                a[1] = s5i - s4r;
                c[0] = s5r - s4i;
                c[1] = s5i + s4r;
                fout += 2;
            }
        }
    }

    private static void Bfly3(float* fout, int fstride, float* twiddles, int m, int n, int mm)
    {
        var m2 = 2 * m;
        var epi3i = twiddles[(2 * fstride * m) + 1];
        var foutBeg = fout;
        for (var i = 0; i < n; i++)
        {
            fout = foutBeg + (2 * i * mm);
            float* tw1 = twiddles, tw2 = twiddles;
            var k = m;
            do
            {
                var a = fout + (2 * m);
                var b = fout + (2 * m2);
                var s1r = (a[0] * tw1[0]) - (a[1] * tw1[1]);
                var s1i = (a[0] * tw1[1]) + (a[1] * tw1[0]);
                var s2r = (b[0] * tw2[0]) - (b[1] * tw2[1]);
                var s2i = (b[0] * tw2[1]) + (b[1] * tw2[0]);
                var s3r = s1r + s2r;
                var s3i = s1i + s2i;
                var s0r = s1r - s2r;
                var s0i = s1i - s2i;
                tw1 += 2 * fstride;
                tw2 += 2 * fstride * 2;
                a[0] = fout[0] - (s3r * .5f);
                a[1] = fout[1] - (s3i * .5f);
                s0r *= epi3i;
                s0i *= epi3i;
                fout[0] += s3r;
                fout[1] += s3i;
                b[0] = a[0] + s0i;
                b[1] = a[1] - s0r;
                a[0] -= s0i;
                a[1] += s0r;
                fout += 2;
            }
            while (--k != 0);
        }
    }

    private static void Bfly5(float* fout, int fstride, float* tw, int m, int n, int mm)
    {
        var yar = tw[2 * fstride * m];
        var yai = tw[(2 * fstride * m) + 1];
        var ybr = tw[2 * fstride * 2 * m];
        var ybi = tw[(2 * fstride * 2 * m) + 1];
        var foutBeg = fout;
        for (var i = 0; i < n; i++)
        {
            fout = foutBeg + (2 * i * mm);
            var f0 = fout;
            var f1 = f0 + (2 * m);
            var f2 = f0 + (4 * m);
            var f3 = f0 + (6 * m);
            var f4 = f0 + (8 * m);
            for (var u = 0; u < m; ++u)
            {
                var s0r = f0[0];
                var s0i = f0[1];
                var t1 = tw + (2 * u * fstride);
                var t2 = tw + (2 * 2 * u * fstride);
                var t3 = tw + (2 * 3 * u * fstride);
                var t4 = tw + (2 * 4 * u * fstride);
                var s1r = (f1[0] * t1[0]) - (f1[1] * t1[1]);
                var s1i = (f1[0] * t1[1]) + (f1[1] * t1[0]);
                var s2r = (f2[0] * t2[0]) - (f2[1] * t2[1]);
                var s2i = (f2[0] * t2[1]) + (f2[1] * t2[0]);
                var s3r = (f3[0] * t3[0]) - (f3[1] * t3[1]);
                var s3i = (f3[0] * t3[1]) + (f3[1] * t3[0]);
                var s4r = (f4[0] * t4[0]) - (f4[1] * t4[1]);
                var s4i = (f4[0] * t4[1]) + (f4[1] * t4[0]);
                var s7r = s1r + s4r;
                var s7i = s1i + s4i;
                var s10r = s1r - s4r;
                var s10i = s1i - s4i;
                var s8r = s2r + s3r;
                var s8i = s2i + s3i;
                var s9r = s2r - s3r;
                var s9i = s2i - s3i;
                f0[0] += s7r + s8r;
                f0[1] += s7i + s8i;
                var s5r = s0r + ((s7r * yar) + (s8r * ybr));
                var s5i = s0i + ((s7i * yar) + (s8i * ybr));
                var s6r = (s10i * yai) + (s9i * ybi);
                var s6i = -((s10r * yai) + (s9r * ybi));
                f1[0] = s5r - s6r;
                f1[1] = s5i - s6i;
                f4[0] = s5r + s6r;
                f4[1] = s5i + s6i;
                var s11r = s0r + ((s7r * ybr) + (s8r * yar));
                var s11i = s0i + ((s7i * ybr) + (s8i * yar));
                var s12r = (s9i * yai) - (s10i * ybi);
                var s12i = (s10r * ybi) - (s9r * yai);
                f2[0] = s11r + s12r;
                f2[1] = s11i + s12i;
                f3[0] = s11r - s12r;
                f3[1] = s11i - s12i;
                f0 += 2;
                f1 += 2;
                f2 += 2;
                f3 += 2;
                f4 += 2;
            }
        }
    }

    /// <summary>opus_fft_impl: in-place FFT of <paramref name="fout"/> already in bit-reversed order.</summary>
    public static void FftImpl(KissFftState st, float* fout)
    {
        Span<int> fstride = stackalloc int[MaxFactors];
        var shift = st.Shift > 0 ? st.Shift : 0;
        fstride[0] = 1;
        var l = 0;
        int m;
        do
        {
            var p = st.Factors[2 * l];
            m = st.Factors[(2 * l) + 1];
            fstride[l + 1] = fstride[l] * p;
            l++;
        }
        while (m != 1);

        m = st.Factors[(2 * l) - 1];
        fixed (float* twiddles = st.Twiddles)
        {
            for (var i = l - 1; i >= 0; i--)
            {
                var m2 = i != 0 ? st.Factors[(2 * i) - 1] : 1;
                switch (st.Factors[2 * i])
                {
                    case 2:
                        Bfly2(fout, m, fstride[i]);
                        break;
                    case 4:
                        Bfly4(fout, fstride[i] << shift, twiddles, m, fstride[i], m2);
                        break;
                    case 3:
                        Bfly3(fout, fstride[i] << shift, twiddles, m, fstride[i], m2);
                        break;
                    case 5:
                        Bfly5(fout, fstride[i] << shift, twiddles, m, fstride[i], m2);
                        break;
                }

                m = m2;
            }
        }
    }

    /// <summary>opus_fft_c: forward FFT with scaling (fin and fout must differ).</summary>
    public static void Fft(KissFftState st, float* fin, float* fout)
    {
        var scale = st.Scale;
        for (var i = 0; i < st.Nfft; i++)
        {
            var rev = st.Bitrev[i];
            fout[2 * rev] = fin[2 * i] * scale;
            fout[(2 * rev) + 1] = fin[(2 * i) + 1] * scale;
        }

        FftImpl(st, fout);
    }
}

/// <summary>The MDCT lookup of the static mode (mdct_lookup) and clt_mdct_backward / clt_mdct_forward.</summary>
internal sealed unsafe class Mdct
{
    public Mdct(int n, int maxShift, KissFftState[] kfft, float[] trig)
    {
        N = n;
        MaxShift = maxShift;
        Kfft = kfft;
        Trig = trig;
    }

    public int N { get; }
    public int MaxShift { get; }
    public KissFftState[] Kfft { get; }
    public float[] Trig { get; }

    /// <summary>clt_mdct_forward_c: trashes nothing (reads <paramref name="input"/>), writes N/2 coefficients with <paramref name="stride"/>.</summary>
    public void Forward(float* input, float* output, float[] window, int overlap, int shift, int stride)
    {
        var st = Kfft[shift];
        var scale = st.Scale;
        var n = N;
        var trigOffset = 0;
        for (var i = 0; i < shift; i++)
        {
            n >>= 1;
            trigOffset += n;
        }

        var n2 = n >> 1;
        var n4 = n >> 2;
        var f = stackalloc float[n2];
        var f2 = stackalloc float[n4 * 2];
        fixed (float* trigBase = Trig)
        fixed (short* bitrev = st.Bitrev)
        fixed (float* windowBase = window)
        {
            var trig = trigBase + trigOffset;
            {
                // Window, shuffle, fold: the input is four blocks [a, b, c, d].
                var xp1 = input + (overlap >> 1);
                var xp2 = input + n2 - 1 + (overlap >> 1);
                var yp = f;
                var wp1 = windowBase + (overlap >> 1);
                var wp2 = windowBase + (overlap >> 1) - 1;
                var i = 0;
                for (; i < ((overlap + 3) >> 2); i++)
                {
                    *yp++ = (xp1[n2] * *wp2) + (*xp2 * *wp1);
                    *yp++ = (*xp1 * *wp1) - (xp2[-n2] * *wp2);
                    xp1 += 2;
                    xp2 -= 2;
                    wp1 += 2;
                    wp2 -= 2;
                }

                wp1 = windowBase;
                wp2 = windowBase + overlap - 1;
                for (; i < n4 - ((overlap + 3) >> 2); i++)
                {
                    *yp++ = *xp2;
                    *yp++ = *xp1;
                    xp1 += 2;
                    xp2 -= 2;
                }

                for (; i < n4; i++)
                {
                    *yp++ = -(xp1[-n2] * *wp1) + (*xp2 * *wp2);
                    *yp++ = (*xp1 * *wp2) + (xp2[n2] * *wp1);
                    xp1 += 2;
                    xp2 -= 2;
                    wp1 += 2;
                    wp2 -= 2;
                }
            }

            {
                // Pre-rotation, scaled after the rotation like the float build.
                var yp = f;
                for (var i = 0; i < n4; i++)
                {
                    var t0 = trig[i];
                    var t1 = trig[n4 + i];
                    var re = *yp++;
                    var im = *yp++;
                    var yr = (re * t0) - (im * t1);
                    var yi = (im * t0) + (re * t1);
                    int rev = bitrev[i];
                    f2[2 * rev] = yr * scale;
                    f2[(2 * rev) + 1] = yi * scale;
                }
            }

            KissFft.FftImpl(st, f2);
            {
                // Post-rotation.
                var fp = f2;
                var yp1 = output;
                var yp2 = output + (stride * (n2 - 1));
                for (var i = 0; i < n4; i++)
                {
                    var t0 = trig[i];
                    var t1 = trig[n4 + i];
                    var yr = (fp[1] * t1) - (fp[0] * t0);
                    var yi = (fp[0] * t1) + (fp[1] * t0);
                    *yp1 = yr;
                    *yp2 = yi;
                    fp += 2;
                    yp1 += 2 * stride;
                    yp2 -= 2 * stride;
                }
            }
        }
    }

    /// <summary>clt_mdct_backward_c: <paramref name="input"/> read with <paramref name="stride"/>, output windowed for TDAC.</summary>
    public void Backward(float* input, float* output, float[] window, int overlap, int shift, int stride)
    {
        var n = N;
        var trigOffset = 0;
        for (var i = 0; i < shift; i++)
        {
            n >>= 1;
            trigOffset += n;
        }

        var n2 = n >> 1;
        var n4 = n >> 2;
        fixed (float* trigBase = Trig)
        fixed (short* bitrevBase = Kfft[shift].Bitrev)
        fixed (float* windowBase = window)
        {
            var trig = trigBase + trigOffset;
            {
                var xp1 = input;
                var xp2 = input + (stride * (n2 - 1));
                var yp = output + (overlap >> 1);
                var bitrev = bitrevBase;
                for (var i = 0; i < n4; i++)
                {
                    int rev = *bitrev++;
                    var x1 = *xp1;
                    var x2 = *xp2;
                    var yr = (x2 * trig[i]) + (x1 * trig[n4 + i]);
                    var yi = (x1 * trig[i]) - (x2 * trig[n4 + i]);
                    yp[(2 * rev) + 1] = yr;
                    yp[2 * rev] = yi;
                    xp1 += 2 * stride;
                    xp2 -= 2 * stride;
                }
            }

            KissFft.FftImpl(Kfft[shift], output + (overlap >> 1));
            {
                var yp0 = output + (overlap >> 1);
                var yp1 = output + (overlap >> 1) + n2 - 2;
                for (var i = 0; i < (n4 + 1) >> 1; i++)
                {
                    var re = yp0[1];
                    var im = yp0[0];
                    var t0 = trig[i];
                    var t1 = trig[n4 + i];
                    var yr = (re * t0) + (im * t1);
                    var yi = (re * t1) - (im * t0);
                    re = yp1[1];
                    im = yp1[0];
                    yp0[0] = yr;
                    yp1[1] = yi;
                    t0 = trig[n4 - i - 1];
                    t1 = trig[n2 - i - 1];
                    yr = (re * t0) + (im * t1);
                    yi = (re * t1) - (im * t0);
                    yp1[0] = yr;
                    yp0[1] = yi;
                    yp0 += 2;
                    yp1 -= 2;
                }
            }

            {
                var xp1 = output + overlap - 1;
                var yp1 = output;
                var wp1 = windowBase;
                var wp2 = windowBase + overlap - 1;
                for (var i = 0; i < overlap / 2; i++)
                {
                    var x1 = *xp1;
                    var x2 = *yp1;
                    *yp1++ = (x2 * *wp2) - (x1 * *wp1);
                    *xp1-- = (x2 * *wp1) + (x1 * *wp2);
                    wp1++;
                    wp2--;
                }
            }
        }
    }
}
