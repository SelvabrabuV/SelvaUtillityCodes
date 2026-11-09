using System.Diagnostics;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Display;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace TreeckoRemote.Windows.Capture;

/// <summary>
/// DXGI Desktop Duplication for one monitor. Copies each new desktop image into a staging
/// texture, then into a CPU buffer, rotating it if the monitor is rotated, and composites
/// the mouse pointer so the phone sees the cursor.
/// </summary>
public sealed unsafe class DesktopDuplicationCapturer : IScreenCapturer
{
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly ModeRotation _rotation;
    private ID3D11Texture2D? _staging;
    private readonly int _texWidth, _texHeight;
    private readonly byte[] _clean;
    private bool _haveImage;

    // Pointer state
    private byte[] _pointerShape = new byte[64 * 64 * 4];
    private OutduplPointerShapeInfo _pointerInfo;
    private int _pointerX, _pointerY;
    private bool _pointerVisible;
    private bool _hasPointerShape;

    public DesktopDuplicationCapturer(MonitorInfo monitor)
    {
        Monitor = monitor;
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? adapter = null;
        IDXGIOutput1? output1 = null;
        for (uint a = 0; factory.EnumAdapters1(a, out var candidate).Success; a++)
        {
            for (uint o = 0; candidate.EnumOutputs(o, out var output).Success; o++)
            {
                var desc = output.Description;
                if (string.Equals(desc.DeviceName, monitor.Id, StringComparison.OrdinalIgnoreCase))
                {
                    output1 = output.QueryInterface<IDXGIOutput1>();
                    output.Dispose();
                    adapter = candidate;
                    _rotation = desc.Rotation;
                    break;
                }
                output.Dispose();
            }
            if (adapter is not null) break;
            candidate.Dispose();
        }
        if (adapter is null || output1 is null) throw new CaptureException($"No DXGI output found for {monitor.Id}.");

        try
        {
            var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
            var hr = D3D11.D3D11CreateDevice(adapter.NativePointer, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out var device, out var context);
            if (hr.Failure || device is null || context is null) throw new CaptureException($"D3D11CreateDevice failed: 0x{hr.Code:X8}");
            _device = device;
            _context = context;
            try
            {
                _duplication = output1.DuplicateOutput(_device);
            }
            catch (SharpGen.Runtime.SharpGenException ex)
            {
                _context.Dispose();
                _device.Dispose();
                throw new CaptureException($"DuplicateOutput failed (0x{ex.HResult:X8}). Another app may hold duplication, or this session does not support it.", ex);
            }
        }
        finally
        {
            output1.Dispose();
            adapter.Dispose();
        }

        var mode = _duplication.Description.ModeDescription;
        _texWidth = (int)mode.Width;
        _texHeight = (int)mode.Height;
        bool swap = _rotation is ModeRotation.Rotate90 or ModeRotation.Rotate270;
        int w = swap ? _texHeight : _texWidth, h = swap ? _texWidth : _texHeight;
        _clean = new byte[w * h * 4];
        Frame = new CapturedFrame { Bgra = new byte[w * h * 4], Width = w, Height = h };
    }

    public string Method => "desktop-duplication";
    public MonitorInfo Monitor { get; }
    public CapturedFrame Frame { get; }

    public CaptureStatus Capture(int timeoutMs)
    {
        var hr = _duplication.AcquireNextFrame((uint)Math.Max(0, timeoutMs), out var info, out var resource);
        if (hr.Code == DXGI_ERROR_WAIT_TIMEOUT) return CaptureStatus.NoChange;
        if (hr.Code is DXGI_ERROR_ACCESS_LOST or DXGI_ERROR_INVALID_CALL) return CaptureStatus.AccessLost;
        if (hr.Code == E_ACCESSDENIED) return CaptureStatus.Unavailable;
        if (hr.Failure) throw new CaptureException($"AcquireNextFrame failed: 0x{hr.Code:X8}");

        bool imageChanged = false, pointerChanged = false;
        try
        {
            if (info.LastPresentTime != 0 && resource is not null)
            {
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                CopyToClean(texture);
                imageChanged = true;
                _haveImage = true;
            }
            if (info.LastMouseUpdateTime != 0)
            {
                pointerChanged = true;
                _pointerVisible = info.PointerPosition.Visible;
                _pointerX = info.PointerPosition.Position.X;
                _pointerY = info.PointerPosition.Position.Y;
                if (info.PointerShapeBufferSize > 0) ReadPointerShape(info.PointerShapeBufferSize);
            }
        }
        finally
        {
            resource?.Dispose();
            _duplication.ReleaseFrame();
        }

        if (!_haveImage) return CaptureStatus.NoChange;
        if (!imageChanged && !pointerChanged) return CaptureStatus.NoChange;
        Buffer.BlockCopy(_clean, 0, Frame.Bgra, 0, _clean.Length);
        if (_pointerVisible && _hasPointerShape) DrawPointer();
        Frame.CapturedAtTicks = Stopwatch.GetTimestamp();
        return CaptureStatus.NewFrame;
    }

    private void CopyToClean(ID3D11Texture2D texture)
    {
        if (_staging is null)
        {
            var d = texture.Description;
            _staging = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = d.Width,
                Height = d.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = d.Format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None,
            });
        }
        _context.CopyResource(_staging, texture);
        var map = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* src = (byte*)map.DataPointer;
            int pitch = (int)map.RowPitch;
            int outW = Frame.Width;
            fixed (byte* dst = _clean)
            {
                uint* d32 = (uint*)dst;
                switch (_rotation)
                {
                    case ModeRotation.Rotate90:
                        // Texture (tw x th) → output (th x tw); output(x,y) = tex(y, th-1-x)
                        for (int ty = 0; ty < _texHeight; ty++)
                        {
                            uint* row = (uint*)(src + ty * pitch);
                            int ox = _texHeight - 1 - ty;
                            for (int tx = 0; tx < _texWidth; tx++) d32[tx * outW + ox] = row[tx];
                        }
                        break;
                    case ModeRotation.Rotate180:
                        for (int ty = 0; ty < _texHeight; ty++)
                        {
                            uint* row = (uint*)(src + ty * pitch);
                            uint* orow = d32 + (_texHeight - 1 - ty) * outW;
                            for (int tx = 0; tx < _texWidth; tx++) orow[_texWidth - 1 - tx] = row[tx];
                        }
                        break;
                    case ModeRotation.Rotate270:
                        for (int ty = 0; ty < _texHeight; ty++)
                        {
                            uint* row = (uint*)(src + ty * pitch);
                            for (int tx = 0; tx < _texWidth; tx++) d32[(_texWidth - 1 - tx) * outW + ty] = row[tx];
                        }
                        break;
                    default:
                        int rowBytes = _texWidth * 4;
                        for (int y = 0; y < _texHeight; y++)
                            Buffer.MemoryCopy(src + y * pitch, dst + y * rowBytes, rowBytes, rowBytes);
                        break;
                }
            }
        }
        finally
        {
            _context.Unmap(_staging, 0);
        }
    }

    private void ReadPointerShape(uint size)
    {
        if (_pointerShape.Length < size) _pointerShape = new byte[size];
        fixed (byte* p = _pointerShape)
        {
            var hr = _duplication.GetFramePointerShape(size, (nint)p, out _, out var shapeInfo);
            if (hr.Success)
            {
                _pointerInfo = shapeInfo;
                _hasPointerShape = true;
            }
        }
    }

    /// <summary>Draws the pointer into Frame. Handles color, masked-color, and monochrome shapes.</summary>
    private void DrawPointer()
    {
        const uint Monochrome = 1, Color = 2, MaskedColor = 4;
        int frameW = Frame.Width, frameH = Frame.Height;
        int shapeW = (int)_pointerInfo.Width;
        int shapeH = (int)(_pointerInfo.Type == Monochrome ? _pointerInfo.Height / 2 : _pointerInfo.Height);
        int pitch = (int)_pointerInfo.Pitch;
        fixed (byte* framePtr = Frame.Bgra)
        fixed (byte* shape = _pointerShape)
        {
            uint* fb = (uint*)framePtr;
            for (int sy = 0; sy < shapeH; sy++)
            {
                int y = _pointerY + sy;
                if (y < 0 || y >= frameH) continue;
                for (int sx = 0; sx < shapeW; sx++)
                {
                    int x = _pointerX + sx;
                    if (x < 0 || x >= frameW) continue;
                    uint* dst = fb + y * frameW + x;
                    switch (_pointerInfo.Type)
                    {
                        case Color:
                        {
                            uint s = ((uint*)(shape + sy * pitch))[sx];
                            uint a = s >> 24;
                            if (a == 0) break;
                            if (a == 255) { *dst = s | 0xFF000000; break; }
                            *dst = Blend(*dst, s, a);
                            break;
                        }
                        case MaskedColor:
                        {
                            uint s = ((uint*)(shape + sy * pitch))[sx];
                            if ((s >> 24) == 0xFF) *dst = (*dst ^ s) | 0xFF000000; // XOR mask
                            else *dst = s | 0xFF000000;                         // replace
                            break;
                        }
                        case Monochrome:
                        {
                            byte bit = (byte)(0x80 >> (sx % 8));
                            bool and = (shape[sy * pitch + sx / 8] & bit) != 0;
                            bool xor = (shape[(sy + shapeH) * pitch + sx / 8] & bit) != 0;
                            uint v = and ? *dst : 0xFF000000;
                            if (xor) v ^= 0x00FFFFFF;
                            *dst = v | 0xFF000000;
                            break;
                        }
                    }
                }
            }
        }
    }

    private static uint Blend(uint dst, uint src, uint a)
    {
        uint inv = 255 - a;
        uint r = (((src >> 16) & 0xFF) * a + ((dst >> 16) & 0xFF) * inv) / 255;
        uint g = (((src >> 8) & 0xFF) * a + ((dst >> 8) & 0xFF) * inv) / 255;
        uint b = ((src & 0xFF) * a + (dst & 0xFF) * inv) / 255;
        return 0xFF000000 | (r << 16) | (g << 8) | b;
    }

    public void Dispose()
    {
        _staging?.Dispose();
        _duplication.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
