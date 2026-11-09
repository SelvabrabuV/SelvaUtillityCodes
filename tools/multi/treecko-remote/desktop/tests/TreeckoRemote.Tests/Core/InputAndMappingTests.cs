using Microsoft.Extensions.Time.Testing;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;

namespace TreeckoRemote.Tests.Core;

public sealed class CoordinateMapperTests
{
    [Theory]
    [InlineData(0.0, 0.0, 0, 0)]
    [InlineData(1.0, 1.0, 1919, 1079)]
    [InlineData(0.5, 0.5, 960, 540)]
    public void Normalized_maps_to_primary_monitor_pixels(double nx, double ny, int x, int y)
    {
        Assert.Equal((x, y), CoordinateMapper.NormalizedToDesktop(FakeMonitors.Primary, nx, ny));
    }

    [Fact]
    public void Monitor_with_negative_origin_maps_into_negative_desktop_space()
    {
        var m = FakeMonitors.Left;
        Assert.Equal((-1280, -200), CoordinateMapper.NormalizedToDesktop(m, 0, 0));
        Assert.Equal((-1, 823), CoordinateMapper.NormalizedToDesktop(m, 1, 1));
    }

    [Fact]
    public void Absolute_round_trip_lands_on_the_same_pixel_across_the_virtual_desktop()
    {
        var screen = VirtualScreen.FromMonitors([FakeMonitors.Primary, FakeMonitors.Left]);
        Assert.Equal(new VirtualScreen(-1280, -200, 3200, 1280), screen);
        foreach (var (x, y) in new[] { (-1280, -200), (-1, 823), (0, 0), (1919, 1079), (960, 540), (-640, 300) })
        {
            var (ax, ay) = CoordinateMapper.DesktopToAbsolute(screen, x, y);
            Assert.InRange(ax, 0, 65535);
            Assert.InRange(ay, 0, 65535);
            var (bx, by) = CoordinateMapper.AbsoluteToDesktop(screen, ax, ay);
            Assert.True(Math.Abs(bx - x) <= 1 && Math.Abs(by - y) <= 1, $"({x},{y}) → ({ax},{ay}) → ({bx},{by})");
        }
        Assert.Equal((0, 0), CoordinateMapper.DesktopToAbsolute(screen, -1280, -200));
        Assert.Equal((65535, 65535), CoordinateMapper.DesktopToAbsolute(screen, 1919, 1079));
    }

    [Fact]
    public void Out_of_range_and_non_finite_inputs_are_clamped()
    {
        Assert.Equal((0, 0), CoordinateMapper.NormalizedToDesktop(FakeMonitors.Primary, double.NaN, -5));
        Assert.Equal((1919, 1079), CoordinateMapper.NormalizedToDesktop(FakeMonitors.Primary, 9, double.PositiveInfinity));
    }

    [Fact]
    public void Scaled_frame_pixel_maps_back_to_physical_pixels_regardless_of_dpi_scale()
    {
        // The stream is 1280x720 of a 1920x1080 @150% monitor. Pixel (640,360) of the frame is the centre.
        var (x, y) = CoordinateMapper.FramePixelToDesktop(FakeMonitors.Primary, 1280, 720, 639.5, 359.5);
        Assert.Equal(960, x);
        Assert.Equal(540, y);
    }
}

public sealed class InputControllerTests
{
    private readonly RecordingInjector _inj = new();
    private readonly FakeTimeProvider _time = new();
    private MonitorInfo _monitor = FakeMonitors.Primary;
    private InputController NewController(int rate = 400, int burst = 800) => new(_inj, () => _monitor, _time, rate, burst);

    [Fact]
    public void Click_moves_then_presses_and_releases()
    {
        var c = NewController();
        Assert.Equal(InputStatus.Ok, c.Handle(new InputEvent { T = "click", B = "left", N = 1, X = 0.5, Y = 0.5 }).Status);
        Assert.Equal(["move 960,540", "left down", "left up"], _inj.Snapshot());
    }

    [Fact]
    public void Double_click_sends_two_clicks_at_one_point()
    {
        NewController().Handle(new InputEvent { T = "click", B = "left", N = 2, X = 0, Y = 0 });
        Assert.Equal(["move 0,0", "left down", "left up", "left down", "left up"], _inj.Snapshot());
    }

    [Fact]
    public void Coordinates_follow_the_selected_monitor()
    {
        var c = NewController();
        _monitor = FakeMonitors.Left;
        c.Handle(new InputEvent { T = "mm", X = 0, Y = 0 });
        Assert.Equal(["move -1280,-200"], _inj.Snapshot());
    }

    [Theory]
    [InlineData("mm", null, 0.5)]
    [InlineData("mm", 1.5, 0.5)]
    [InlineData("click", 0.5, null)]
    [InlineData("md", -0.2, 0.1)]
    public void Invalid_coordinates_are_rejected(string type, double? x, double? y)
    {
        var r = NewController().Handle(new InputEvent { T = type, B = "left", X = x, Y = y });
        Assert.Equal(InputStatus.Invalid, r.Status);
        Assert.Empty(_inj.Snapshot());
    }

    [Fact]
    public void Unknown_type_button_and_key_are_rejected()
    {
        var c = NewController();
        Assert.Equal(InputStatus.Invalid, c.Handle(new InputEvent { T = "explode" }).Status);
        Assert.Equal(InputStatus.Invalid, c.Handle(new InputEvent { T = "click", B = "fourth" }).Status);
        Assert.Equal(InputStatus.Invalid, c.Handle(new InputEvent { T = "key", K = "NotAKey" }).Status);
        Assert.Equal(InputStatus.Invalid, c.Handle(null).Status);
        Assert.Empty(_inj.Snapshot());
    }

    [Fact]
    public void Text_is_unicode_and_newlines_become_enter()
    {
        NewController().Handle(new InputEvent { T = "text", S = "Hi ü😀\nok" });
        Assert.Equal(["text Hi ü😀", "key 0x0D down", "key 0x0D up", "text ok"], _inj.Snapshot());
    }

    [Fact]
    public void Text_limits_are_enforced()
    {
        var c = NewController();
        Assert.Equal(InputStatus.Invalid, c.Handle(new InputEvent { T = "text", S = new string('a', InputController.MaxTextLength + 1) }).Status);
        Assert.Equal(InputStatus.Invalid, c.Handle(new InputEvent { T = "text", S = "bad\u0007bell" }).Status);
    }

    [Fact]
    public void Shortcuts_press_modifiers_first_and_release_in_reverse()
    {
        NewController().Handle(new InputEvent { T = "combo", Keys = ["Control", "C"] });
        Assert.Equal(["key 0xA2 down", "key 0x43 down", "key 0x43 up", "key 0xA2 up"], _inj.Snapshot());
    }

    [Fact]
    public void Alt_tab_and_windows_key_work()
    {
        var c = NewController();
        Assert.Equal(InputStatus.Ok, c.Handle(new InputEvent { T = "combo", Keys = ["Alt", "Tab"] }).Status);
        Assert.Equal(InputStatus.Ok, c.Handle(new InputEvent { T = "key", K = "Meta", A = "press" }).Status);
        Assert.Contains("key 0x5B down", _inj.Snapshot());
    }

    [Fact]
    public void Ctrl_alt_delete_is_blocked()
    {
        var r = NewController().Handle(new InputEvent { T = "combo", Keys = ["Ctrl", "Alt", "Del"] });
        Assert.Equal(InputStatus.Blocked, r.Status);
        Assert.Empty(_inj.Snapshot());
    }

    [Fact]
    public void Release_all_lets_go_of_held_buttons_and_keys()
    {
        var c = NewController();
        c.Handle(new InputEvent { T = "md", B = "left", X = 0.1, Y = 0.1 });
        c.Handle(new InputEvent { T = "key", K = "Shift", A = "down" });
        c.Handle(new InputEvent { T = "key", K = "Control", A = "down" });
        Assert.Equal(2, c.HeldKeys.Count);
        c.ReleaseAll();
        var calls = _inj.Snapshot();
        Assert.Contains("left up", calls);
        Assert.Contains("key 0xA0 up", calls);
        Assert.Contains("key 0xA2 up", calls);
        Assert.Empty(c.HeldButtons);
        Assert.Empty(c.HeldKeys);
    }

    [Fact]
    public void Wheel_converts_notches_to_wheel_delta()
    {
        NewController().Handle(new InputEvent { T = "wheel", Dy = -1.5, Dx = 0 });
        Assert.Equal(["wheel 0,-180"], _inj.Snapshot());
    }

    [Fact]
    public void Rate_limit_drops_floods_but_still_releases()
    {
        var c = NewController(rate: 10, burst: 5);
        var results = Enumerable.Range(0, 20).Select(_ => c.Handle(new InputEvent { T = "mm", X = 0.5, Y = 0.5 }).Status).ToList();
        Assert.Equal(5, results.Count(r => r == InputStatus.Ok));
        Assert.Contains(InputStatus.RateLimited, results);
        Assert.Equal(InputStatus.Ok, c.Handle(new InputEvent { T = "release-all" }).Status);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(InputStatus.Ok, c.Handle(new InputEvent { T = "mm", X = 0.5, Y = 0.5 }).Status);
    }
}
