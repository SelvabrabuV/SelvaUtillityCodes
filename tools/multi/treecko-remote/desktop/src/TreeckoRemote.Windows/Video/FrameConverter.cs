namespace TreeckoRemote.Windows.Video;

public enum YuvLayout { Nv12, I420 }

/// <summary>
/// Scales a BGRA desktop image and converts it to 4:2:0 YUV (BT.601 limited range) in one
/// pass. Bilinear sampling with precomputed fixed-point weights; rows run in parallel.
/// </summary>
public sealed unsafe class FrameConverter
{
    private int _srcW, _srcH, _dstW, _dstH;
    private int[] _x0 = [], _x1 = [], _wx = [], _y0 = [], _y1 = [], _wy = [];
    private int[] _cx0 = [], _cx1 = [], _cwx = [], _cy0 = [], _cy1 = [], _cwy = [];

    public static int BufferSize(int width, int height) => width * height * 3 / 2;

    public void Convert(byte[] bgra, int srcW, int srcH, byte[] dst, int dstW, int dstH, YuvLayout layout)
    {
        if ((dstW & 1) != 0 || (dstH & 1) != 0) throw new ArgumentException("Output size must be even.");
        if (dst.Length < BufferSize(dstW, dstH)) throw new ArgumentException("Output buffer is too small.");
        if (bgra.Length < srcW * srcH * 4) throw new ArgumentException("Input buffer is too small.");
        Prepare(srcW, srcH, dstW, dstH);

        fixed (byte* src = bgra)
        fixed (byte* outp = dst)
        {
            byte* s = src;
            byte* yPlane = outp;
            byte* uvPlane = outp + dstW * dstH;
            int srcStride = srcW * 4;
            int dw = dstW, dh = dstH;
            var x0 = _x0; var x1 = _x1; var wx = _wx; var y0 = _y0; var y1 = _y1; var wy = _wy;
            var cx0 = _cx0; var cx1 = _cx1; var cwx = _cwx; var cy0 = _cy0; var cy1 = _cy1; var cwy = _cwy;
            nint sp = (nint)s, yp = (nint)yPlane, uvp = (nint)uvPlane;
            bool nv12 = layout == YuvLayout.Nv12;

            Parallel.For(0, dh / 2, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, cy =>
            {
                byte* sb = (byte*)sp;
                byte* yb = (byte*)yp;
                byte* uvb = (byte*)uvp;
                // Two luma rows per chroma row.
                for (int r = 0; r < 2; r++)
                {
                    int y = cy * 2 + r;
                    byte* rowA = sb + y0[y] * srcStride;
                    byte* rowB = sb + y1[y] * srcStride;
                    int fy = wy[y], ify = 256 - fy;
                    byte* yo = yb + y * dw;
                    for (int x = 0; x < dw; x++)
                    {
                        int ax = x0[x] * 4, bx = x1[x] * 4, fx = wx[x], ifx = 256 - fx;
                        int b = Lerp2(rowA[ax], rowA[bx], rowB[ax], rowB[bx], fx, ifx, fy, ify);
                        int g = Lerp2(rowA[ax + 1], rowA[bx + 1], rowB[ax + 1], rowB[bx + 1], fx, ifx, fy, ify);
                        int rr = Lerp2(rowA[ax + 2], rowA[bx + 2], rowB[ax + 2], rowB[bx + 2], fx, ifx, fy, ify);
                        yo[x] = (byte)(((66 * rr + 129 * g + 25 * b + 128) >> 8) + 16);
                    }
                }
                {
                    byte* rowA = sb + cy0[cy] * srcStride;
                    byte* rowB = sb + cy1[cy] * srcStride;
                    int fy = cwy[cy], ify = 256 - fy;
                    int cw = dw / 2;
                    for (int cx = 0; cx < cw; cx++)
                    {
                        int ax = cx0[cx] * 4, bx = cx1[cx] * 4, fx = cwx[cx], ifx = 256 - fx;
                        int b = Lerp2(rowA[ax], rowA[bx], rowB[ax], rowB[bx], fx, ifx, fy, ify);
                        int g = Lerp2(rowA[ax + 1], rowA[bx + 1], rowB[ax + 1], rowB[bx + 1], fx, ifx, fy, ify);
                        int rr = Lerp2(rowA[ax + 2], rowA[bx + 2], rowB[ax + 2], rowB[bx + 2], fx, ifx, fy, ify);
                        byte u = Clamp(((-38 * rr - 74 * g + 112 * b + 128) >> 8) + 128);
                        byte v = Clamp(((112 * rr - 94 * g - 18 * b + 128) >> 8) + 128);
                        if (nv12)
                        {
                            byte* o = uvb + cy * dw + cx * 2;
                            o[0] = u;
                            o[1] = v;
                        }
                        else
                        {
                            uvb[cy * cw + cx] = u;
                            uvb[(dh / 2) * cw + cy * cw + cx] = v;
                        }
                    }
                }
            });
        }
    }

    private static int Lerp2(int a, int b, int c, int d, int fx, int ifx, int fy, int ify) =>
        ((a * ifx + b * fx) * ify + (c * ifx + d * fx) * fy + 32768) >> 16;

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    private void Prepare(int srcW, int srcH, int dstW, int dstH)
    {
        if (srcW == _srcW && srcH == _srcH && dstW == _dstW && dstH == _dstH) return;
        (_x0, _x1, _wx) = Axis(srcW, dstW);
        (_y0, _y1, _wy) = Axis(srcH, dstH);
        (_cx0, _cx1, _cwx) = Axis(srcW, dstW / 2);
        (_cy0, _cy1, _cwy) = Axis(srcH, dstH / 2);
        _srcW = srcW; _srcH = srcH; _dstW = dstW; _dstH = dstH;
    }

    /// <summary>For each output index: the two source indices and the 8-bit weight of the second.</summary>
    private static (int[] i0, int[] i1, int[] w) Axis(int src, int dst)
    {
        var i0 = new int[dst];
        var i1 = new int[dst];
        var w = new int[dst];
        double scale = src / (double)dst;
        for (int i = 0; i < dst; i++)
        {
            double pos = (i + 0.5) * scale - 0.5;
            if (pos < 0) pos = 0;
            int a = (int)pos;
            if (a > src - 1) a = src - 1;
            int b = Math.Min(a + 1, src - 1);
            i0[i] = a;
            i1[i] = b;
            w[i] = (int)Math.Round((pos - a) * 256);
        }
        return (i0, i1, w);
    }
}
