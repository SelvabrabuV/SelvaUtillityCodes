namespace TreeckoRemote.Core.Contracts;

/// <summary>
/// One remote input event as sent by the mobile client over the WebRTC data channel
/// (or the WebSocket relay). Short property names keep messages small.
/// See docs/protocol.md for the full table.
/// </summary>
public sealed class InputEvent
{
    /// <summary>Event type: mm, mr, md, mu, click, wheel, text, key, combo, release-all.</summary>
    public string T { get; set; } = "";

    /// <summary>Normalized X within the selected monitor (0..1) for mm/md/mu/click.</summary>
    public double? X { get; set; }

    /// <summary>Normalized Y within the selected monitor (0..1).</summary>
    public double? Y { get; set; }

    /// <summary>Relative movement in desktop pixels (mr) or wheel delta in notches (wheel).</summary>
    public double? Dx { get; set; }

    public double? Dy { get; set; }

    /// <summary>Mouse button: left, right, middle.</summary>
    public string? B { get; set; }

    /// <summary>Click count for click events (1 or 2).</summary>
    public int? N { get; set; }

    /// <summary>Text for text events.</summary>
    public string? S { get; set; }

    /// <summary>Key name for key events (see KeyMap).</summary>
    public string? K { get; set; }

    /// <summary>Key action: down, up, press.</summary>
    public string? A { get; set; }

    /// <summary>Key names for combo events, modifiers first.</summary>
    public string[]? Keys { get; set; }
}

public static class InputEventTypes
{
    public const string MoveAbsolute = "mm";
    public const string MoveRelative = "mr";
    public const string MouseDown = "md";
    public const string MouseUp = "mu";
    public const string Click = "click";
    public const string Wheel = "wheel";
    public const string Text = "text";
    public const string Key = "key";
    public const string Combo = "combo";
    public const string ReleaseAll = "release-all";
}
