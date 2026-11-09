namespace TreeckoRemote.Core.Input;

/// <summary>A Windows virtual-key code plus whether it needs KEYEVENTF_EXTENDEDKEY.</summary>
public readonly record struct VirtualKey(ushort Code, bool Extended, bool IsModifier = false);

/// <summary>
/// Maps key names (close to the browser's KeyboardEvent.key values) to virtual keys.
/// Letters and digits map to their VK codes, so Ctrl+C works on any layout.
/// Punctuation uses the US-layout OEM codes; text typing uses Unicode input instead,
/// so non-US layouts are only relevant for shortcuts that use punctuation.
/// </summary>
public static class KeyMap
{
    private static readonly Dictionary<string, VirtualKey> Map = Build();

    public static bool TryGet(string? name, out VirtualKey key)
    {
        key = default;
        if (string.IsNullOrEmpty(name) || name.Length > 32) return false;
        if (Map.TryGetValue(name, out key)) return true;
        if (name.Length == 1)
        {
            char c = name[0];
            if (c is >= 'a' and <= 'z') { key = new VirtualKey((ushort)char.ToUpperInvariant(c), false); return true; }
            if (c is >= 'A' and <= 'Z') { key = new VirtualKey(c, false); return true; }
            if (c is >= '0' and <= '9') { key = new VirtualKey(c, false); return true; }
        }
        return false;
    }

    public static bool IsKnown(string? name) => TryGet(name, out _);

    public static IEnumerable<string> Names => Map.Keys;

    private static Dictionary<string, VirtualKey> Build()
    {
        var m = new Dictionary<string, VirtualKey>(StringComparer.OrdinalIgnoreCase);
        void Add(VirtualKey k, params string[] names) { foreach (var n in names) m[n] = k; }

        Add(new(0x08, false), "Backspace", "Back");
        Add(new(0x09, false), "Tab");
        Add(new(0x0D, false), "Enter", "Return");
        Add(new(0x13, false), "Pause");
        Add(new(0x14, false), "CapsLock");
        Add(new(0x1B, false), "Escape", "Esc");
        Add(new(0x20, false), "Space", "Spacebar", " ");
        Add(new(0x21, true), "PageUp", "PgUp");
        Add(new(0x22, true), "PageDown", "PgDn");
        Add(new(0x23, true), "End");
        Add(new(0x24, true), "Home");
        Add(new(0x25, true), "ArrowLeft", "Left");
        Add(new(0x26, true), "ArrowUp", "Up");
        Add(new(0x27, true), "ArrowRight", "Right");
        Add(new(0x28, true), "ArrowDown", "Down");
        Add(new(0x2C, true), "PrintScreen", "PrtSc");
        Add(new(0x2D, true), "Insert", "Ins");
        Add(new(0x2E, true), "Delete", "Del");
        Add(new(0x5D, true), "ContextMenu", "Apps", "Menu");

        // Modifiers use the left-hand variants so key-up always matches key-down.
        Add(new(0xA2, false, true), "Control", "Ctrl");
        Add(new(0xA0, false, true), "Shift");
        Add(new(0xA4, false, true), "Alt");
        Add(new(0x5B, true, true), "Meta", "Win", "Windows", "OS", "Super");

        for (int i = 1; i <= 24; i++) Add(new((ushort)(0x70 + i - 1), false), "F" + i);

        Add(new(0xAD, true), "AudioVolumeMute", "VolumeMute");
        Add(new(0xAE, true), "AudioVolumeDown", "VolumeDown");
        Add(new(0xAF, true), "AudioVolumeUp", "VolumeUp");
        Add(new(0xB0, true), "MediaTrackNext");
        Add(new(0xB1, true), "MediaTrackPrevious");
        Add(new(0xB3, true), "MediaPlayPause");

        Add(new(0xBA, false), ";");
        Add(new(0xBB, false), "=", "Plus");
        Add(new(0xBC, false), ",");
        Add(new(0xBD, false), "-", "Minus");
        Add(new(0xBE, false), ".");
        Add(new(0xBF, false), "/");
        Add(new(0xC0, false), "`");
        Add(new(0xDB, false), "[");
        Add(new(0xDC, false), "\\");
        Add(new(0xDD, false), "]");
        Add(new(0xDE, false), "'");
        return m;
    }

    /// <summary>Normalizes a combo for comparison: canonical names, modifiers first, sorted.</summary>
    public static string Canonical(IEnumerable<string> keys)
    {
        static string Norm(string k) => k.ToLowerInvariant() switch
        {
            "control" or "ctrl" => "ctrl",
            "meta" or "win" or "windows" or "os" or "super" => "win",
            "esc" or "escape" => "escape",
            "del" or "delete" => "delete",
            "return" or "enter" => "enter",
            var other => other,
        };
        var order = new[] { "ctrl", "alt", "shift", "win" };
        var list = keys.Select(Norm).Distinct().ToList();
        var mods = order.Where(list.Contains).ToList();
        var rest = list.Where(k => !order.Contains(k)).OrderBy(k => k, StringComparer.Ordinal);
        return string.Join("+", mods.Concat(rest));
    }
}
