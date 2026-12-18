using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace PcPilot.Server;

internal sealed class PcScreenController
{
    private static readonly Regex DimRegex = new(@"(\d+)x(\d+)\+", RegexOptions.Compiled);

    private readonly object _lock = new();
    private byte[]? _last;
    private long _lastAt;
    private int _width;
    private int _height;

    public (int x, int y, int w, int h) Metrics()
    {
        var (w, h) = DisplaySize();
        return (0, 0, w, h);
    }

    private static (int w, int h) DisplaySize()
    {
        if (Shell.Exists("xrandr"))
        {
            var r = Shell.Run("xrandr", 2000, "--current");
            if (r.Code == 0)
            {
                foreach (string line in r.StdOut.Split('\n'))
                {
                    if (!line.Contains('*')) continue;
                    var m = DimRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int w)
                        && int.TryParse(m.Groups[2].Value, out int h))
                        return (w, h);
                }
            }
        }
        if (Shell.Exists("xdotool"))
        {
            var g = Shell.Run("xdotool", 1500, "getdisplaygeometry");
            if (g.Code == 0)
            {
                string[] parts = g.StdOut.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                    return (w, h);
            }
        }
        return (0, 0);
    }

    private static byte[]? RunCapture(string file, params string[] args)
    {
        var r = Shell.RunBytes(file, 5000, args);
        return r.Code == 0 && r.Data.Length > 0 ? r.Data : null;
    }

    public (byte[]? jpeg, int width, int height) Capture(int maxWidth, int quality)
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            if (_last != null && now - _lastAt < 80) return (_last, _width, _height);
            int maxW = maxWidth <= 0 ? 1100 : maxWidth;
            int q = Math.Clamp(quality, 30, 95);
            byte[]? data = null;
            try
            {
                if (data == null && Shell.Exists("grim"))
                    data = RunCapture("grim", "-t", "jpeg", "-q", q.ToString(), "-");
                if (data == null && Shell.Exists("import"))
                    data = RunCapture("import", "-window", "root", "-resize", maxW + "x",
                        "-quality", q.ToString(), "jpeg:-");
                if (data == null && Shell.Exists("scrot"))
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "pcpilot-screen-" + Environment.ProcessId + ".jpg");
                    var r = Shell.Run("scrot", 5000, "--silent", "--quality", q.ToString(), tmp);
                    if (r.Code == 0 && File.Exists(tmp))
                    {
                        try
                        {
                            data = File.ReadAllBytes(tmp);
                            File.Delete(tmp);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
            if (data != null && data.Length > 0)
            {
                var (w, h) = JpegSize(data);
                if (w > 0 && h > 0)
                {
                    _width = w;
                    _height = h;
                }
                _last = data;
                _lastAt = now;
                return (_last, _width, _height);
            }
            return (_last, _width, _height);
        }
    }

    private static (int w, int h) JpegSize(byte[] data)
    {
        try
        {
            int i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                byte marker = data[i + 1];
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
                if (marker == 0xDA || marker == 0xD9) break;
                int len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2, 2));
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    int h = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 5, 2));
                    int w = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 7, 2));
                    return (w, h);
                }
                if (len < 2) break;
                i += 2 + len;
            }
        }
        catch
        {
        }
        return (0, 0);
    }
}
