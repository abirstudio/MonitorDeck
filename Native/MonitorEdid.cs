using System.Globalization;
using System.Text;

namespace MonitorDeck.Native;

/// <summary>Parsed EDID 1.x base block plus CTA-861 extensions.</summary>
public sealed class MonitorEdid
{
    private static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SAM"] = "Samsung",
        ["DEL"] = "Dell",
        ["HWP"] = "HP",
        ["ACR"] = "Acer",
        ["AUS"] = "ASUS",
        ["BNQ"] = "BenQ",
        ["LEN"] = "Lenovo",
        ["GSM"] = "LG",
        ["PHL"] = "Philips",
        ["VSC"] = "ViewSonic",
        ["MSI"] = "MSI",
        ["IVM"] = "Iiyama",
        ["EIZ"] = "Eizo",
        ["AOC"] = "AOC",
        ["GIG"] = "Gigabyte",
        ["XVX"] = "Xiaomi",
        ["HKC"] = "HKC",
        ["NEC"] = "NEC",
        ["SNY"] = "Sony",
        ["APP"] = "Apple"
    };

    public string ManufacturerCode { get; private set; } = "—";
    public string ManufacturerName { get; private set; } = "—";
    public ushort ProductCode { get; private set; }
    public string ProductCodeText => ProductCode == 0 ? "—" : $"0x{ProductCode:X4}";
    public string SerialNumber { get; private set; } = "—";
    public int Week { get; private set; }
    public int Year { get; private set; }
    public string ManufactureDate { get; private set; } = "—";
    public string VersionText { get; private set; } = "—";
    public bool Digital { get; private set; }
    public string DigitalInterface { get; private set; } = "Not reported";
    public string ColorDepth { get; private set; } = "Not reported";
    public string ColorFormat { get; private set; } = "Not reported";
    public bool Srgb { get; private set; }
    public double Gamma { get; private set; }
    public string GammaText => Gamma > 0 ? Gamma.ToString("0.00", CultureInfo.InvariantCulture) : "—";
    public double WidthCm { get; private set; }
    public double HeightCm { get; private set; }
    public string SizeText { get; private set; } = "—";
    public string NativeMode { get; private set; } = "—";
    public double MinVerticalHz { get; private set; }
    public double MaxVerticalHz { get; private set; }
    public string RefreshRange { get; private set; } = "—";
    public double MaxPixelClockMHz { get; private set; }
    public string MonitorName { get; private set; } = "—";
    public string SerialDescriptor { get; private set; } = "—";
    public bool BasicAudio { get; private set; }
    public bool AudioBlock { get; private set; }
    public bool SpeakerAllocation { get; private set; }
    public string AudioFormat { get; private set; } = "Not reported";
    public bool FreeSync { get; private set; }
    public string FreeSyncRange { get; private set; } = "—";
    public bool Hdr10 { get; private set; }
    public bool Hlg { get; private set; }
    public bool Bt2020 { get; private set; }
    public string HdrText => Hdr10 || Hlg ? (Hdr10 && Hlg ? "HDR10 + HLG" : Hdr10 ? "HDR10" : "HLG") : "Not reported";
    public double? HdmiLatencyMs { get; private set; }
    public string LatencyText => HdmiLatencyMs is double value
        ? $"{value:0.#} ms (HDMI EDID)"
        : "Not reported";

    public string Identity
    {
        get
        {
            string serial = SerialDescriptor != "—" ? SerialDescriptor : SerialNumber;
            return $"{ManufacturerCode}:{ProductCode:X4}:{serial}";
        }
    }

    public static MonitorEdid? Parse(byte[]? data)
    {
        if (data is null || data.Length < 128)
        {
            return null;
        }

        if (data[0] != 0x00 || data[1] != 0xFF || data[2] != 0xFF || data[3] != 0xFF ||
            data[4] != 0xFF || data[5] != 0xFF || data[6] != 0xFF || data[7] != 0x00)
        {
            return null;
        }

        var edid = new MonitorEdid();

        ushort vendor = (ushort)((data[8] << 8) | data[9]);
        edid.ManufacturerCode = new string(new[]
        {
            (char)(((vendor >> 10) & 0x1F) + 'A' - 1),
            (char)(((vendor >> 5) & 0x1F) + 'A' - 1),
            (char)((vendor & 0x1F) + 'A' - 1)
        });
        edid.ManufacturerName = Vendors.TryGetValue(edid.ManufacturerCode, out string? vendorName)
            ? vendorName
            : edid.ManufacturerCode;

        edid.ProductCode = (ushort)(data[10] | (data[11] << 8));
        uint serial = (uint)(data[12] | (data[13] << 8) | (data[14] << 16) | (data[15] << 24));
        edid.SerialNumber = serial == 0 ? "—" : serial.ToString(CultureInfo.InvariantCulture);
        edid.Week = data[16];
        edid.Year = data[17] + 1990;
        edid.ManufactureDate = edid.Year < 1990
            ? "—"
            : edid.Week is >= 1 and <= 53
                ? $"{edid.Year} · week {edid.Week}"
                : $"{edid.Year}";

        int major = data[18];
        int minor = data[19];
        edid.VersionText = $"{major}.{minor}";

        byte videoInput = data[20];
        edid.Digital = (videoInput & 0x80) != 0;
        if (edid.Digital)
        {
            int depth = (videoInput >> 4) & 0x07;
            edid.ColorDepth = depth switch
            {
                1 => "6-bit",
                2 => "8-bit",
                3 => "10-bit",
                4 => "12-bit",
                5 => "14-bit",
                6 => "16-bit",
                _ => "Not reported"
            };

            int iface = videoInput & 0x0F;
            edid.DigitalInterface = iface switch
            {
                1 => "DVI",
                2 => "HDMI-a",
                3 => "HDMI-b",
                4 => "MDDI",
                5 => "DisplayPort",
                _ => "Not reported"
            };
        }

        int width = data[21];
        int height = data[22];
        if (width > 0 && height > 0)
        {
            edid.WidthCm = width;
            edid.HeightCm = height;
            double diagonal = Math.Sqrt(width * width + height * height) / 2.54;
            edid.SizeText = $"{width} × {height} cm · {diagonal:0.#}\"";
        }
        else
        {
            edid.SizeText = "Not reported";
        }

        edid.Gamma = data[23] == 0xFF ? 0 : (data[23] + 100) / 100.0;

        byte features = data[24];
        edid.Srgb = (features & 0x04) != 0;
        if (edid.Digital)
        {
            edid.ColorFormat = ((features >> 3) & 0x03) switch
            {
                0 => "RGB 4:4:4",
                1 => "RGB 4:4:4 + YCbCr 4:4:4",
                2 => "RGB 4:4:4 + YCbCr 4:2:2",
                _ => "RGB 4:4:4 + YCbCr 4:4:4/4:2:2"
            };
        }

        edid.ParseDescriptors(data);
        edid.ParseExtensions(data);
        return edid;
    }

    private void ParseDescriptors(byte[] data)
    {
        bool firstTiming = true;
        for (int index = 0; index < 4; index++)
        {
            int offset = 54 + index * 18;
            ushort pixelClock = (ushort)(data[offset] | (data[offset + 1] << 8));

            if (pixelClock != 0)
            {
                if (!firstTiming)
                {
                    continue;
                }

                firstTiming = false;
                int hActive = data[offset + 2] | ((data[offset + 4] & 0xF0) << 4);
                int hBlank = data[offset + 3] | ((data[offset + 4] & 0x0F) << 8);
                int vActive = data[offset + 5] | ((data[offset + 7] & 0xF0) << 4);
                int vBlank = data[offset + 6] | ((data[offset + 7] & 0x0F) << 8);
                bool interlaced = (data[offset + 17] & 0x80) != 0;
                double hTotal = hActive + hBlank;
                double vTotal = vActive + vBlank;
                if (hTotal > 0 && vTotal > 0)
                {
                    double refresh = pixelClock * 10000.0 / (hTotal * vTotal);
                    if (interlaced)
                    {
                        refresh *= 2;
                    }

                    NativeMode = $"{hActive} × {vActive} @ {refresh:0.#} Hz";
                }

                continue;
            }

            byte tag = data[offset + 3];
            switch (tag)
            {
                case 0xFC:
                    MonitorName = ReadText(data, offset + 5, 13);
                    break;
                case 0xFF:
                    SerialDescriptor = ReadText(data, offset + 5, 13);
                    break;
                case 0xFD:
                    MinVerticalHz = data[offset + 5];
                    MaxVerticalHz = data[offset + 6];
                    MaxPixelClockMHz = data[offset + 9] * 10;
                    if (MaxVerticalHz > 0)
                    {
                        RefreshRange = $"{MinVerticalHz:0}–{MaxVerticalHz:0} Hz";
                    }
                    break;
            }
        }
    }

    private static string ReadText(byte[] data, int offset, int length)
    {
        var builder = new StringBuilder(length);
        for (int i = 0; i < length && offset + i < data.Length; i++)
        {
            byte value = data[offset + i];
            if (value == 0x0A || value == 0x00)
            {
                break;
            }

            builder.Append((char)value);
        }

        string text = builder.ToString().Trim();
        return string.IsNullOrWhiteSpace(text) ? "—" : text;
    }

    private void ParseExtensions(byte[] data)
    {
        int blockCount = Math.Min(data[126], (data.Length - 128) / 128);
        for (int block = 0; block < blockCount; block++)
        {
            int start = 128 * (block + 1);
            if (start + 128 > data.Length)
            {
                break;
            }

            byte revisionTag = data[start];
            if (revisionTag == 0x02)
            {
                ParseCtaBlock(data, start);
            }
        }
    }

    private void ParseCtaBlock(byte[] data, int start)
    {
        byte flags = data[start + 3];
        BasicAudio |= (flags & 0x40) != 0;
        int dtdOffset = data[start + 2];
        int limit = dtdOffset >= 4 && dtdOffset < 128 ? dtdOffset : 127;
        int position = 4;

        while (position < limit)
        {
            byte header = data[start + position];
            int tag = (header >> 5) & 0x07;
            int length = header & 0x1F;
            int payload = position + 1;
            if (length == 0 || payload + length > 128)
            {
                break;
            }

            if (tag == 1)
            {
                AudioBlock = true;
                AudioFormat = DescribeAudio(data, start + payload, length);
            }
            else if (tag == 4)
            {
                SpeakerAllocation = true;
            }
            else if (tag == 3 && length >= 5)
            {
                byte oui0 = data[start + payload];
                byte oui1 = data[start + payload + 1];
                byte oui2 = data[start + payload + 2];

                // AMD FreeSync vendor block: 00-00-1A.
                if (oui0 == 0x1A && oui1 == 0x00 && oui2 == 0x00 && length >= 8)
                {
                    FreeSync = true;
                    byte min = data[start + payload + 5];
                    byte max = data[start + payload + 6];
                    if (min > 0 && max > min)
                    {
                        FreeSyncRange = $"{min}–{max} Hz";
                    }
                }
            }
            else if (tag == 7 && length >= 1)
            {
                byte extendedTag = data[start + payload];
                if (extendedTag == 0x05 && length >= 2)
                {
                    byte colorimetry = data[start + payload + 1];
                    Bt2020 = (colorimetry & 0xE0) != 0;
                }
                else if (extendedTag == 0x06 && length >= 2)
                {
                    byte eotf = data[start + payload + 1];
                    Hdr10 = (eotf & 0x04) != 0;
                    Hlg = (eotf & 0x08) != 0;
                }
            }

            position = payload + length;
        }

        // A basic-audio flag without an audio data block means the sink accepts
        // HDMI audio but does not advertise its own speakers.
        if (AudioBlock && string.Equals(AudioFormat, "Not reported", StringComparison.Ordinal))
        {
            AudioFormat = "Audio data block";
        }
    }

    private static string DescribeAudio(byte[] data, int offset, int length)
    {
        if (length < 3)
        {
            return "Audio data block";
        }

        byte format = (byte)((data[offset] >> 3) & 0x0F);
        int channels = (data[offset] & 0x07) + 1;
        string name = format switch
        {
            1 => "PCM",
            2 => "AC-3",
            3 => "MPEG",
            4 => "MP3",
            5 => "MPEG2",
            6 => "AAC",
            7 => "DTS",
            8 => "ATRAC",
            15 => "WMA",
            _ => "Audio"
        };

        return $"{name} · {channels} ch";
    }
}
