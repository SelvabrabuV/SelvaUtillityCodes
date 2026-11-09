using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Streaming;
using Vortice.MediaFoundation;

namespace TreeckoRemote.Windows.Video;

/// <summary>
/// H.264 through a Media Foundation encoder MFT.
///  - hardware: true  → first async hardware MFT (NVENC, Quick Sync, AMF, ...), system-memory NV12 input
///  - hardware: false → Microsoft's synchronous software H.264 encoder
/// Configured for real-time use: low-latency mode, CBR, no B-frames, Baseline profile,
/// periodic IDR. SPS/PPS are re-inserted before every IDR (see ParameterSetCache).
/// </summary>
public sealed unsafe class MediaFoundationH264Encoder : IVideoEncoder
{
    private const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    private const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    private const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);
    private const uint MFT_ENUM_FLAG_SYNCMFT = 0x1, MFT_ENUM_FLAG_ASYNCMFT = 0x2, MFT_ENUM_FLAG_HARDWARE = 0x4, MFT_ENUM_FLAG_SORTANDFILTER = 0x40;
    private const int MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x100, MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x200;
    private const int METransformNeedInput = 601, METransformHaveOutput = 602;

    private static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    private static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid MFT_FRIENDLY_NAME = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    private static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
    private static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    private static readonly object StartupGate = new();
    private static bool _started;

    private readonly IMFTransform _mft;
    private readonly bool _async;
    private readonly IMFMediaEventGenerator? _events;
    private readonly Thread? _eventThread;
    private readonly BlockingCollection<int> _eventQueue = new(new ConcurrentQueue<int>());
    private readonly nint _codecApi;
    private readonly bool _providesSamples;
    private readonly int _outputBufferSize;
    private readonly ParameterSetCache _parameterSets = new();
    private readonly long _frameDuration;
    private int _needInput;
    private volatile bool _disposed;

    public MediaFoundationH264Encoder(EncoderSettings s, bool hardware)
    {
        EnsureStartup();
        Width = s.Width;
        Height = s.Height;
        IsHardware = hardware;
        _frameDuration = 10_000_000L / Math.Max(1, s.Fps);

        var output = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 };
        uint flags = MFT_ENUM_FLAG_SORTANDFILTER | (hardware ? MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT : MFT_ENUM_FLAG_SYNCMFT);
        using var activates = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, null, output);
        var list = activates.ToList();
        if (list.Count == 0) throw new EncoderException(hardware ? "No hardware H.264 encoder is installed." : "The Microsoft H.264 encoder is not available.");

        Exception? lastError = null;
        foreach (var activate in list)
        {
            string name = TryGetName(activate) ?? "H.264 encoder";
            IMFTransform? mft = null;
            try
            {
                mft = activate.ActivateObject<IMFTransform>();
                var attrs = mft.Attributes;
                bool isAsync = false;
                try { isAsync = attrs.GetUInt32(TransformAttributeKeys.TransformAsync) != 0; } catch { }
                if (isAsync) attrs.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                try { attrs.Set(MF_LOW_LATENCY, 1u); } catch { }

                Configure(mft, s);
                _mft = mft;
                _async = isAsync;
                Implementation = $"{name} ({(hardware ? "hardware" : "software")})";
                _codecApi = QueryCodecApi(mft);
                SetCodecValue(CODECAPI_AVLowLatencyMode, boolValue: true);
                SetCodecValue(CODECAPI_AVEncCommonRateControlMode, 0u);         // CBR
                SetCodecValue(CODECAPI_AVEncCommonMeanBitRate, (uint)(s.Kbps * 1000));
                SetCodecValue(CODECAPI_AVEncMPVGOPSize, (uint)Math.Max(1, s.Fps * 4)); // IDR every ~4 s; PLI forces more
                SetCodecValue(CODECAPI_AVEncMPVDefaultBPictureCount, 0u);
                SetCodecValue(CODECAPI_AVEncCommonQualityVsSpeed, 33u);         // favour speed

                var osi = mft.GetOutputStreamInfo(0);
                _providesSamples = (osi.Flags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
                _outputBufferSize = Math.Max(osi.Size, Width * Height * 2);

                if (_async)
                {
                    _events = mft.QueryInterface<IMFMediaEventGenerator>();
                    _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "MF H.264 events" };
                    _eventThread.Start();
                }
                mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
                mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
                foreach (var other in list) other.Dispose();
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                try { mft?.Dispose(); } catch { }
                try { activate.ShutdownObject(); } catch { }
            }
        }
        foreach (var a in list) a.Dispose();
        throw new EncoderException("No H.264 encoder accepted the configuration: " + lastError?.Message, lastError);
    }

    public VideoCodec Codec => VideoCodec.H264;
    public string Implementation { get; } = "";
    public bool IsHardware { get; }
    public int Width { get; }
    public int Height { get; }
    public YuvLayout InputLayout => YuvLayout.Nv12;

    private static void EnsureStartup()
    {
        lock (StartupGate)
        {
            if (_started) return;
            MediaFactory.MFStartup(true).CheckError();
            _started = true;
        }
    }

    private void Configure(IMFTransform mft, EncoderSettings s)
    {
        // Output type must be set before the input type on encoders.
        using var outType = MediaFactory.MFCreateMediaType();
        outType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        outType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        outType.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)(s.Kbps * 1000));
        outType.Set(MediaTypeAttributeKeys.FrameSize, MediaFactory.PackSize((uint)s.Width, (uint)s.Height));
        outType.Set(MediaTypeAttributeKeys.FrameRate, MediaFactory.PackRatio(s.Fps, 1));
        outType.Set(MediaTypeAttributeKeys.PixelAspectRatio, MediaFactory.PackRatio(1, 1));
        outType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // progressive
        outType.Set(MediaTypeAttributeKeys.Mpeg2Profile, 66u);   // Baseline: widest browser/MediaCodec support
        mft.SetOutputType(0, outType, 0);

        using var inType = MediaFactory.MFCreateMediaType();
        inType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        inType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
        inType.Set(MediaTypeAttributeKeys.FrameSize, MediaFactory.PackSize((uint)s.Width, (uint)s.Height));
        inType.Set(MediaTypeAttributeKeys.FrameRate, MediaFactory.PackRatio(s.Fps, 1));
        inType.Set(MediaTypeAttributeKeys.PixelAspectRatio, MediaFactory.PackRatio(1, 1));
        inType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        mft.SetInputType(0, inType, 0);
    }

    public IReadOnlyList<EncodedFrame> Encode(byte[] yuv, long timestamp100ns, bool forceKeyFrame)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MediaFoundationH264Encoder));
        if (forceKeyFrame) SetCodecValue(CODECAPI_AVEncVideoForceKeyFrame, 1u);
        var outputs = new List<EncodedFrame>();
        using var sample = CreateInputSample(yuv, timestamp100ns);

        if (!_async)
        {
            _mft.ProcessInput(0, sample, 0);
            DrainSync(outputs);
            return outputs;
        }

        // Async (hardware) MFT: input only after METransformNeedInput; output after METransformHaveOutput.
        var deadline = Environment.TickCount64 + 1000;
        while (Volatile.Read(ref _needInput) == 0)
        {
            int wait = (int)Math.Max(0, deadline - Environment.TickCount64);
            if (!_eventQueue.TryTake(out int ev, wait)) throw new EncoderException("The hardware encoder stopped requesting input.");
            HandleEvent(ev, outputs);
        }
        Interlocked.Decrement(ref _needInput);
        _mft.ProcessInput(0, sample, 0);

        // Wait briefly for this frame's output to keep latency low; leftovers are picked up next time.
        var outDeadline = Environment.TickCount64 + 50;
        while (true)
        {
            int wait = outputs.Count > 0 ? 0 : (int)Math.Max(0, outDeadline - Environment.TickCount64);
            if (!_eventQueue.TryTake(out int ev, wait)) break;
            HandleEvent(ev, outputs);
        }
        return outputs;
    }

    private void HandleEvent(int ev, List<EncodedFrame> outputs)
    {
        if (ev == METransformNeedInput) Interlocked.Increment(ref _needInput);
        else if (ev == METransformHaveOutput) PullOutput(outputs);
    }

    private void EventLoop()
    {
        while (!_disposed)
        {
            try
            {
                using var e = _events!.GetEvent(0);
                _eventQueue.Add((int)e.EventType);
            }
            catch (SharpGen.Runtime.SharpGenException ex) when (ex.HResult == MF_E_SHUTDOWN || _disposed) { return; }
            catch (Exception) when (_disposed) { return; }
            catch (Exception) { Thread.Sleep(10); }
        }
    }

    private void DrainSync(List<EncodedFrame> outputs)
    {
        for (int guard = 0; guard < 8; guard++)
        {
            if (!PullOutput(outputs)) return;
        }
    }

    /// <summary>Calls ProcessOutput once. Returns false when the encoder needs more input.</summary>
    private bool PullOutput(List<EncodedFrame> outputs)
    {
        IMFSample? provided = null;
        if (!_providesSamples)
        {
            provided = MediaFactory.MFCreateSample();
            using var buf = MediaFactory.MFCreateMemoryBuffer(_outputBufferSize);
            provided.AddBuffer(buf);
        }
        var odb = new OutputDataBuffer { StreamID = 0, Sample = provided! };
        var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out _);
        try
        {
            if (hr.Code == MF_E_TRANSFORM_NEED_MORE_INPUT) return false;
            if (hr.Code == MF_E_TRANSFORM_STREAM_CHANGE)
            {
                using var t = _mft.GetOutputAvailableType(0, 0);
                _mft.SetOutputType(0, t, 0);
                return true;
            }
            hr.CheckError();
            var sample = odb.Sample;
            if (sample is null) return false;
            using var contiguous = sample.ConvertToContiguousBuffer();
            contiguous.Lock(out nint ptr, out _, out int length);
            byte[] data;
            try
            {
                data = new byte[length];
                Marshal.Copy(ptr, data, 0, length);
            }
            finally { contiguous.Unlock(); }
            if (!_parameterSets.HasParameterSets) SeedFromOutputType();
            data = _parameterSets.Process(data, out bool key);
            long ts = 0;
            try { ts = sample.SampleTime; } catch { }
            outputs.Add(new EncodedFrame(data, key, ts));
            return true;
        }
        finally
        {
            if (odb.Sample is not null && !ReferenceEquals(odb.Sample, provided)) odb.Sample.Dispose();
            provided?.Dispose();
            odb.Events?.Dispose();
        }
    }

    private void SeedFromOutputType()
    {
        try
        {
            using var t = _mft.GetOutputCurrentType(0);
            var blob = t.GetBlob(MF_MT_MPEG_SEQUENCE_HEADER);
            _parameterSets.Seed(blob);
        }
        catch { /* not all encoders expose it; the bitstream usually carries SPS/PPS */ }
    }

    private IMFSample CreateInputSample(byte[] yuv, long ts)
    {
        int size = FrameConverter.BufferSize(Width, Height);
        var sample = MediaFactory.MFCreateSample();
        using var buffer = MediaFactory.MFCreateMemoryBuffer(size);
        buffer.Lock(out nint ptr, out _, out _);
        try { Marshal.Copy(yuv, 0, ptr, size); }
        finally { buffer.Unlock(); }
        buffer.CurrentLength = size;
        sample.AddBuffer(buffer);
        sample.SampleTime = ts;
        sample.SampleDuration = _frameDuration;
        return sample;
    }

    public bool TrySetBitrate(int kbps) => SetCodecValue(CODECAPI_AVEncCommonMeanBitRate, (uint)(kbps * 1000));

    // ---- ICodecAPI through the raw vtable (Vortice does not wrap it) ----

    private static nint QueryCodecApi(IMFTransform mft)
    {
        var iid = IID_ICodecAPI;
        return Marshal.QueryInterface(mft.NativePointer, in iid, out nint p) == 0 ? p : 0;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public uint UInt;
        [FieldOffset(8)] public short Bool;
    }

    private bool SetCodecValue(Guid key, uint value) => SetVariant(key, new Variant { Vt = 19 /* VT_UI4 */, UInt = value });

    private bool SetCodecValue(Guid key, bool boolValue) => SetVariant(key, new Variant { Vt = 11 /* VT_BOOL */, Bool = (short)(boolValue ? -1 : 0) });

    private bool SetVariant(Guid key, Variant v)
    {
        if (_codecApi == 0) return false;
        // ICodecAPI vtable: QI, AddRef, Release, IsSupported, IsModifiable, GetParameterRange,
        // GetParameterValues, GetDefaultValue, GetValue, SetValue (index 9).
        var setValue = (delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)(*(*(void***)_codecApi + 9));
        int hr = setValue(_codecApi, &key, &v);
        return hr >= 0;
    }

    private static string? TryGetName(IMFActivate a)
    {
        try { return a.GetString(MFT_FRIENDLY_NAME); } catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0); } catch { }
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndStreaming, 0); } catch { }
        if (_async)
        {
            // Shutting the MFT down unblocks GetEvent on the event thread.
            try { MediaFactory.MFShutdownObject(_mft); } catch { }
            _eventThread?.Join(500);
            _events?.Dispose();
        }
        if (_codecApi != 0) Marshal.Release(_codecApi);
        _mft.Dispose();
        _eventQueue.Dispose();
    }
}
