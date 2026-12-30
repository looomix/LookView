using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using LookView.Core;

namespace LookView.Imaging;

/// <summary>Minimal, dependency-free EXIF reader for JPEG files (IFD0 + Exif sub-IFD, common camera fields).</summary>
public static class ExifReader
{
    public static IReadOnlyList<ExifEntry> Read(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".jpe" or ".jfif")) return Array.Empty<ExifEntry>();
            var head = ReadHead(path, 512 * 1024);
            return ParseJpeg(head);
        }
        catch
        {
            return Array.Empty<ExifEntry>();
        }
    }

    private static byte[] ReadHead(string path, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        int len = (int)Math.Min(fs.Length, maxBytes);
        var buf = new byte[len];
        fs.ReadExactly(buf, 0, len);
        return buf;
    }

    private static IReadOnlyList<ExifEntry> ParseJpeg(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return Array.Empty<ExifEntry>();

        int pos = 2;
        while (pos + 2 <= data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos + 2 < data.Length && data[pos + 1] == 0xFF) pos++; // legal fill 0xFF bytes before a marker
            if (pos + 4 > data.Length) break;
            byte marker = data[pos + 1];
            if (marker is 0xD9 or 0xDA) break; // EOI / SOS
            if (marker is 0xD8 or 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                pos += 2; // standalone markers without a length field
                continue;
            }
            int len = (data[pos + 2] << 8) | data[pos + 3];
            if (len < 2 || pos + 2 + len > data.Length) break;
            if (marker == 0xE1 && len >= 8 &&
                data[pos + 4] == 'E' && data[pos + 5] == 'x' && data[pos + 6] == 'i' && data[pos + 7] == 'f' &&
                data[pos + 8] == 0 && data[pos + 9] == 0)
            {
                return new TiffParser(data, pos + 10, pos + 2 + len).Parse();
            }
            pos += 2 + len;
        }
        return Array.Empty<ExifEntry>();
    }

    private sealed class TiffParser
    {
        private readonly byte[] _d;
        private readonly int _tiff;
        private readonly int _end;
        private bool _little;

        public TiffParser(byte[] data, int tiff, int end)
        {
            _d = data;
            _tiff = tiff;
            _end = end;
        }

        private ushort U16(int abs) => _little
            ? BinaryPrimitives.ReadUInt16LittleEndian(_d.AsSpan(abs, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(_d.AsSpan(abs, 2));

        private uint U32(int abs) => _little
            ? BinaryPrimitives.ReadUInt32LittleEndian(_d.AsSpan(abs, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(_d.AsSpan(abs, 4));

        private int I32(int abs) => unchecked((int)U32(abs));

        private bool Fits(int abs, long len) => abs >= _tiff && len >= 0 && abs + len <= _end;

        public IReadOnlyList<ExifEntry> Parse()
        {
            if (_tiff + 8 > _end) return Array.Empty<ExifEntry>();
            if (_d[_tiff] == 'I' && _d[_tiff + 1] == 'I') _little = true;
            else if (_d[_tiff] == 'M' && _d[_tiff + 1] == 'M') _little = false;
            else return Array.Empty<ExifEntry>();
            if (U16(_tiff + 2) != 42) return Array.Empty<ExifEntry>();
            uint ifd0Offset = U32(_tiff + 4);
            var raw = ReadIfd(ifd0Offset);
            var exif = new Dictionary<int, string>();
            if (raw.TryGetValue(0x8769, out var ptrStr) && long.TryParse(ptrStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var exifPtr))
            {
                exif = ReadIfd((uint)exifPtr);
            }

            var list = new List<ExifEntry>();
            void Add(Dictionary<int, string> src, int tag, string label, Func<string, string>? fmt = null)
            {
                if (src.TryGetValue(tag, out var v) && !string.IsNullOrWhiteSpace(v))
                    list.Add(new ExifEntry(label, fmt is null ? v : fmt(v)));
            }

            Add(raw, 0x010F, Loc.T("exif.camera_brand"));
            Add(raw, 0x0110, Loc.T("exif.camera_model"));
            Add(exif, 0xA434, Loc.T("exif.lens"));
            Add(exif, 0x829A, Loc.T("exif.shutter"), v => TryNumber(v, out var t) ? (t > 0 && t < 1 ? $"1/{Math.Round(1 / t)} s" : $"{t:0.##} s") : v);
            Add(exif, 0x829D, Loc.T("exif.aperture"), v => TryNumber(v, out var n) ? $"f/{n:0.#}" : v);
            Add(exif, 0x8827, "ISO", v => v.StartsWith("ISO", StringComparison.OrdinalIgnoreCase) ? v : "ISO " + v);
            Add(exif, 0x920A, Loc.T("exif.focal"), v => TryNumber(v, out var f) ? $"{f:0.#} mm" : v);
            Add(exif, 0x9003, Loc.T("exif.taken"));
            Add(raw, 0x0132, Loc.T("exif.file_time"));
            Add(raw, 0x0131, Loc.T("exif.software"));
            Add(exif, 0xA001, Loc.T("exif.color_space"), v => v == "1" ? "sRGB" : v == "65535" ? Loc.T("exif.unmarked") : v);
            return list;
        }

        private Dictionary<int, string> ReadIfd(uint offset)
        {
            var output = new Dictionary<int, string>();
            long ifdAbsLong = _tiff + (long)offset;
            if (ifdAbsLong < 0 || ifdAbsLong + 2 > _end) return output;
            int ifd = (int)ifdAbsLong;
            int count = U16(ifd);
            if (count > 300) return output;
            int p = ifd + 2;
            for (int i = 0; i < count; i++, p += 12)
            {
                if (p + 12 > _end) break;
                ushort tag = U16(p);
                ushort type = U16(p + 2);
                uint cnt = U32(p + 4);
                if (cnt == 0 || cnt > 2_000_000) continue;
                int typeSize = type switch
                {
                    1 or 2 or 7 => 1,
                    3 or 8 => 2,
                    4 or 9 or 11 => 4,
                    5 or 10 or 12 => 8,
                    _ => 0,
                };
                if (typeSize == 0) continue;
                long total = (long)typeSize * cnt;
                int valueAbs;
                if (total <= 4)
                {
                    valueAbs = p + 8;
                }
                else
                {
                    long off = _tiff + (long)U32(p + 8);
                    if (off < 0 || off > int.MaxValue) continue;
                    valueAbs = (int)off;
                }
                if (!Fits(valueAbs, total)) continue;
                var s = DecodeValue(valueAbs, type, cnt);
                if (s is not null) output[tag] = s;
            }
            return output;
        }

        private string? DecodeValue(int pos, ushort type, uint count)
        {
            switch (type)
            {
                case 2: // ASCII
                {
                    int n = (int)Math.Min(count, 2048u);
                    var bytes = _d.AsSpan(pos, n);
                    int zero = bytes.IndexOf((byte)0);
                    if (zero >= 0) bytes = bytes[..zero];
                    return Encoding.UTF8.GetString(bytes).Trim();
                }
                case 3: // SHORT
                case 8: // SSHORT
                {
                    uint n = Math.Min(count, 4u);
                    var parts = new List<string>();
                    for (uint i = 0; i < n; i++)
                    {
                        ushort v = U16(pos + (int)i * 2);
                        parts.Add(type == 8 ? ((short)v).ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture));
                    }
                    return string.Join(", ", parts);
                }
                case 4: // LONG
                case 9: // SLONG
                {
                    uint n = Math.Min(count, 4u);
                    var parts = new List<string>();
                    for (uint i = 0; i < n; i++)
                    {
                        uint v = U32(pos + (int)i * 4);
                        parts.Add(type == 9 ? ((int)v).ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture));
                    }
                    return string.Join(", ", parts);
                }
                case 5: // RATIONAL
                case 10: // SRATIONAL
                {
                    if (count < 1) return null;
                    double num = type == 5 ? U32(pos) : I32(pos);
                    double den = type == 5 ? U32(pos + 4) : I32(pos + 4);
                    return den == 0 ? "0" : (num / den).ToString("0.######", CultureInfo.InvariantCulture);
                }
                case 1:
                case 7:
                {
                    int n = (int)Math.Min(count, 32u);
                    return Convert.ToHexString(_d.AsSpan(pos, n));
                }
                default:
                    return null;
            }
        }

        private static bool TryNumber(string s, out double value)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
