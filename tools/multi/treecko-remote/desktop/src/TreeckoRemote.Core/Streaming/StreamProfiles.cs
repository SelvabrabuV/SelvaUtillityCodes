namespace TreeckoRemote.Core.Streaming;

public enum QualityMode { DataSaver, Balanced, High, Auto }

/// <summary>One quality tier. Bitrates in kbit/s.</summary>
public sealed record StreamTier(string Name, int MaxWidth, int MaxHeight, int Fps, int MinKbps, int StartKbps, int MaxKbps);

public readonly record struct StreamTarget(StreamTier Tier, int Width, int Height, int Fps, int Kbps);

public static class StreamTiers
{
    // Desktop content (text, sharp edges) needs far more bits than camera video to stay readable.
    // These suit Wi-Fi and 4G/5G; adaptive mode drops lower only while the network shows real congestion.
    public static readonly StreamTier Low = new("480p", 854, 480, 24, 400, 1200, 2000);
    public static readonly StreamTier Medium = new("720p", 1280, 720, 30, 1000, 3000, 5000);
    public static readonly StreamTier High = new("1080p", 1920, 1080, 30, 2500, 6000, 12000);

    public static readonly IReadOnlyList<StreamTier> All = [Low, Medium, High];

    public static StreamTier ForMode(QualityMode mode) => mode switch
    {
        QualityMode.DataSaver => Low,
        QualityMode.High => High,
        _ => Medium,
    };

    public static QualityMode ParseMode(string? s) => s?.ToLowerInvariant() switch
    {
        "datasaver" or "data-saver" or "low" => QualityMode.DataSaver,
        "high" or "highquality" or "high-quality" => QualityMode.High,
        "auto" => QualityMode.Auto,
        _ => QualityMode.Balanced,
    };

    /// <summary>
    /// Fits a source size into the tier's box, keeping aspect ratio, never upscaling.
    /// Width is rounded down to a multiple of 16 and height to an even number: hardware
    /// H.264 encoders fed system-memory NV12 need 16-aligned rows (an 852-wide frame came out
    /// solid green on an AMD encoder), and 4:2:0 needs even sizes. Portrait sources use a
    /// rotated box so a 1080x1920 monitor gets 720x1280 at the 720p tier, not 405x720.
    /// </summary>
    public static (int Width, int Height) Fit(int srcWidth, int srcHeight, StreamTier tier)
    {
        if (srcWidth <= 0 || srcHeight <= 0) return (2, 2);
        int boxW = tier.MaxWidth, boxH = tier.MaxHeight;
        if (srcHeight > srcWidth) (boxW, boxH) = (boxH, boxW);
        double scale = Math.Min(1.0, Math.Min(boxW / (double)srcWidth, boxH / (double)srcHeight));
        int w = Math.Max(16, (int)Math.Round(srcWidth * scale) & ~15);
        int h = Math.Max(2, (int)Math.Round(srcHeight * scale) & ~1);
        return (w, h);
    }
}

/// <summary>Network and decoder feedback reported by the client every couple of seconds.</summary>
public readonly record struct NetworkSample(
    double RttMs,
    double LossFraction,
    double ReceivedKbps,
    double DecodedFps,
    double? AvailableKbps = null);

/// <summary>
/// Picks bitrate and tier from client feedback. It backs off when congestion persists (two
/// samples in a row, so a single loss spike at start-up or during a Wi-Fi hiccup is ignored)
/// and climbs back quickly once the link is clean. In fixed modes it only adjusts bitrate
/// inside the chosen tier.
/// </summary>
public sealed class AdaptiveBitrateController
{
    private readonly TimeProvider _time;
    private QualityMode _mode;
    private StreamTier _tier = StreamTiers.Medium;
    private int _kbps;
    private long _goodSince;
    private long _lastChange;
    private int _badStreak;

    public AdaptiveBitrateController(QualityMode mode, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        SetMode(mode);
    }

    public QualityMode Mode => _mode;
    public StreamTier Tier => _tier;
    public int Kbps => _kbps;

    /// <summary>Seconds of clean samples before raising bitrate.</summary>
    public double IncreaseAfterSeconds { get; init; } = 4;

    /// <summary>Minimum seconds between two changes in the same direction.</summary>
    public double MinSecondsBetweenChanges { get; init; } = 2;

    /// <summary>Consecutive congested samples needed before backing off.</summary>
    public int CongestedSamplesToBackOff { get; init; } = 2;

    public void SetMode(QualityMode mode)
    {
        _mode = mode;
        _tier = StreamTiers.ForMode(mode);
        _kbps = _tier.StartKbps;
        _goodSince = _time.GetTimestamp();
        _lastChange = 0;
        _badStreak = 0;
    }

    /// <summary>Feeds one sample. Returns true when tier or bitrate changed.</summary>
    public bool Update(NetworkSample s)
    {
        long now = _time.GetTimestamp();
        // A bandwidth estimate only means something when we actually fill the link. With a static
        // screen we send ~1 frame/s, the browser's estimate stays low, and trusting it would
        // ratchet quality down for no reason.
        double? available = s.AvailableKbps is { } av && av > 0 && s.ReceivedKbps >= av * 0.6 ? av : null;
        bool congested = s.LossFraction > 0.05 || s.RttMs > 500 || (available is { } a && a < _kbps * 0.8);
        bool severe = s.LossFraction > 0.15 || s.RttMs > 1200;
        double sinceChange = _lastChange == 0 ? double.MaxValue : _time.GetElapsedTime(_lastChange, now).TotalSeconds;

        if (congested)
        {
            _goodSince = now;
            if (++_badStreak < CongestedSamplesToBackOff) return false;
            if (sinceChange < MinSecondsBetweenChanges / 2) return false;
            int target = (int)(_kbps * (severe ? 0.5 : 0.7));
            if (available is { } avail) target = Math.Min(target, (int)(avail * 0.85));
            return Apply(target, now, allowTierDown: true);
        }

        _badStreak = 0;
        if (_time.GetElapsedTime(_goodSince, now).TotalSeconds < IncreaseAfterSeconds) return false;
        if (sinceChange < MinSecondsBetweenChanges) return false;
        int up = (int)(_kbps * 1.5) + 100;
        if (available is { } room) up = Math.Min(up, (int)(room * 0.85));
        if (up <= _kbps) return false;
        _goodSince = now;
        return Apply(up, now, allowTierDown: false);
    }

    private bool Apply(int targetKbps, long now, bool allowTierDown)
    {
        var oldTier = _tier;
        int oldKbps = _kbps;
        if (_mode == QualityMode.Auto)
        {
            int idx = IndexOf(_tier);
            if (allowTierDown && targetKbps < _tier.MinKbps && idx > 0)
            {
                _tier = StreamTiers.All[idx - 1];
            }
            else if (!allowTierDown && targetKbps > _tier.MaxKbps && idx < StreamTiers.All.Count - 1)
            {
                _tier = StreamTiers.All[idx + 1];
                targetKbps = _tier.StartKbps;
            }
        }
        _kbps = Math.Clamp(targetKbps, _tier.MinKbps, _tier.MaxKbps);
        bool changed = _kbps != oldKbps || !ReferenceEquals(_tier, oldTier);
        if (changed) _lastChange = now;
        return changed;
    }

    private static int IndexOf(StreamTier t)
    {
        for (int i = 0; i < StreamTiers.All.Count; i++) if (ReferenceEquals(StreamTiers.All[i], t)) return i;
        return 1;
    }
}
