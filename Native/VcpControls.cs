namespace MonitorDeck.Native;

/// <summary>MCCS / VCP control names and friendly value descriptions.</summary>
public static class VcpControls
{
    public static readonly byte[] CommonCodes =
    {
        0x02, 0x0B, 0x0C, 0x10, 0x12, 0x14, 0x16, 0x18, 0x1A,
        0x52, 0x60, 0x62, 0x63, 0x64, 0x65, 0x66,
        0x6C, 0x6E, 0x70, 0x86, 0x87, 0x8A, 0x8D,
        0xAA, 0xAC, 0xAE, 0xB2, 0xB6, 0xC0, 0xC8, 0xCA, 0xCC,
        0xD6, 0xDC, 0xDF
    };

    private static readonly Dictionary<byte, string> Names = new()
    {
        [0x02] = "New control value",
        [0x04] = "Restore factory defaults",
        [0x05] = "Restore brightness / contrast",
        [0x06] = "Restore geometry",
        [0x08] = "Restore color defaults",
        [0x0A] = "Restore TV defaults",
        [0x0B] = "Color temperature increment",
        [0x0C] = "Color temperature request",
        [0x0E] = "Clock",
        [0x10] = "Brightness",
        [0x11] = "Flicker",
        [0x12] = "Contrast",
        [0x13] = "Backlight control",
        [0x14] = "Color saturation",
        [0x16] = "Hue",
        [0x18] = "Red gain",
        [0x1A] = "Green gain",
        [0x1C] = "Blue gain",
        [0x1E] = "Auto setup",
        [0x20] = "Horizontal position",
        [0x22] = "Horizontal size",
        [0x30] = "Vertical position",
        [0x32] = "Vertical size",
        [0x3E] = "Clock",
        [0x40] = "Clock phase",
        [0x52] = "Active control",
        [0x60] = "Input source",
        [0x62] = "Audio volume",
        [0x63] = "Speaker select",
        [0x64] = "Audio treble",
        [0x65] = "Audio bass",
        [0x66] = "Audio balance",
        [0x6C] = "Red black level",
        [0x6E] = "Green black level",
        [0x70] = "Blue black level",
        [0x86] = "Display scaling",
        [0x87] = "Sharpness",
        [0x8A] = "TV saturation",
        [0x8D] = "TV sharpness",
        [0x90] = "TV contrast",
        [0xAA] = "Screen orientation",
        [0xAC] = "Horizontal frequency",
        [0xAE] = "Vertical frequency",
        [0xB2] = "Sub-pixel layout",
        [0xB6] = "Display technology",
        [0xC0] = "Display usage time",
        [0xC8] = "Display controller",
        [0xCA] = "OSD / button control",
        [0xCC] = "OSD language",
        [0xD6] = "Power mode",
        [0xDC] = "Display application",
        [0xDF] = "VCP version"
    };

    private static readonly string[] ColorTemperatureLabels =
    {
        "4000 K", "5000 K", "6500 K", "7500 K", "8200 K",
        "9300 K", "10 000 K", "11 500 K", "sRGB"
    };

    public static string NameFor(byte code) =>
        Names.TryGetValue(code, out string? name) ? name : $"VCP 0x{code:X2}";

    public static string InputLabel(uint value) => value switch
    {
        1 => "VGA / Analog",
        2 => "Analog 2",
        3 => "DVI",
        4 => "Digital 4",
        5 => "HDMI",
        6 => "HDMI 2",
        7 => "MDDI",
        15 => "DisplayPort 1",
        16 => "DisplayPort 2",
        17 => "DisplayPort 3",
        18 => "HDMI 3",
        27 => "USB-C",
        _ => $"Input {value}"
    };

    public static string TemperatureLabel(uint value) =>
        value is >= 1 and <= 9 ? ColorTemperatureLabels[value - 1] : $"Temperature {value}";

    public static string Describe(byte code, uint value) => code switch
    {
        0x60 => InputLabel(value),
        0x0C => TemperatureLabel(value),
        0xD6 => value switch
        {
            1 => "On",
            2 => "Standby",
            3 => "Suspend",
            4 => "Off",
            5 => "Off (hard)",
            _ => $"Power {value}"
        },
        0xB6 => value switch
        {
            1 => "CRT",
            2 => "LCD (active matrix)",
            3 => "LED",
            4 => "Plasma",
            5 => "OLED",
            _ => $"Technology {value}"
        },
        0xB2 => value switch
        {
            0 => "Unknown",
            1 => "RGB vertical stripe",
            2 => "RGB horizontal stripe",
            3 => "BGR vertical stripe",
            4 => "BGR horizontal stripe",
            5 => "RGB quad",
            _ => $"Layout {value}"
        },
        0xDF => $"MCCS {value >> 4}.{value & 0x0F}",
        _ => string.Empty
    };
}
