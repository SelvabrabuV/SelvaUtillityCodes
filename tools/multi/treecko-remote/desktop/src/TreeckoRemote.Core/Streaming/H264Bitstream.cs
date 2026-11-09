namespace TreeckoRemote.Core.Streaming;

/// <summary>Helpers for H.264 Annex-B access units (NAL units separated by start codes).</summary>
public static class H264Bitstream
{
    public const int NalSlice = 1;
    public const int NalIdr = 5;
    public const int NalSei = 6;
    public const int NalSps = 7;
    public const int NalPps = 8;
    public const int NalAud = 9;

    /// <summary>Returns (offset, length) of each NAL payload, excluding start codes.</summary>
    public static List<(int Offset, int Length)> SplitNals(ReadOnlySpan<byte> data)
    {
        var result = new List<(int, int)>();
        int i = 0, start = -1;
        while (i + 2 < data.Length)
        {
            int sc = 0;
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) sc = 3;
            else if (i + 3 < data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) sc = 4;
            if (sc > 0)
            {
                if (start >= 0) result.Add((start, i - start));
                i += sc;
                start = i;
            }
            else i++;
        }
        if (start >= 0 && start < data.Length) result.Add((start, data.Length - start));
        // Trim trailing zero bytes that belong to the next start code.
        for (int k = 0; k < result.Count; k++)
        {
            var (o, l) = result[k];
            while (l > 0 && data[o + l - 1] == 0 && k < result.Count - 1) l--;
            result[k] = (o, l);
        }
        return result;
    }

    public static int NalType(byte header) => header & 0x1F;

    public static bool ContainsIdr(ReadOnlySpan<byte> accessUnit)
    {
        foreach (var (o, l) in SplitNals(accessUnit))
            if (l > 0 && NalType(accessUnit[o]) == NalIdr) return true;
        return false;
    }
}

/// <summary>
/// Remembers the last SPS and PPS and inserts them before any IDR frame that lacks them.
/// Some Windows encoders only emit parameter sets once, but a browser that joins late or
/// recovers after packet loss needs them in front of every keyframe.
/// </summary>
public sealed class ParameterSetCache
{
    private byte[]? _sps;
    private byte[]? _pps;

    public bool HasParameterSets => _sps is not null && _pps is not null;

    public void Seed(byte[]? sequenceHeaderAnnexB)
    {
        if (sequenceHeaderAnnexB is { Length: > 0 }) Process(sequenceHeaderAnnexB, out _);
    }

    /// <summary>Returns the access unit, with SPS/PPS prepended if it is an IDR without them.</summary>
    public byte[] Process(byte[] accessUnit, out bool isKeyFrame)
    {
        var nals = H264Bitstream.SplitNals(accessUnit);
        bool hasSps = false, hasPps = false, hasIdr = false;
        foreach (var (o, l) in nals)
        {
            if (l == 0) continue;
            switch (H264Bitstream.NalType(accessUnit[o]))
            {
                case H264Bitstream.NalSps: hasSps = true; _sps = accessUnit.AsSpan(o, l).ToArray(); break;
                case H264Bitstream.NalPps: hasPps = true; _pps = accessUnit.AsSpan(o, l).ToArray(); break;
                case H264Bitstream.NalIdr: hasIdr = true; break;
            }
        }
        isKeyFrame = hasIdr;
        if (!hasIdr || (hasSps && hasPps) || _sps is null || _pps is null) return accessUnit;

        var output = new byte[8 + _sps.Length + _pps.Length + accessUnit.Length];
        int p = 0;
        void Put(byte[] nal) { output[p++] = 0; output[p++] = 0; output[p++] = 0; output[p++] = 1; nal.CopyTo(output, p); p += nal.Length; }
        Put(_sps);
        Put(_pps);
        accessUnit.CopyTo(output, p);
        return output;
    }
}
