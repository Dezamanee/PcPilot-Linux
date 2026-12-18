using System.Diagnostics;

namespace PcPilot.Server;

internal sealed class GpuState
{
    public bool Available { get; set; }
    public bool Running { get; set; }
    public int? Temperature { get; set; }
    public int? Load { get; set; }
    public int? Clock { get; set; }
    public int? MemClock { get; set; }
    public int? Voltage { get; set; }
    public int? FanRpm { get; set; }
    public int? FanPercent { get; set; }
}

internal sealed class NvidiaLimitInfo
{
    public int Value { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
    public int Step { get; set; } = 1;
    public int MaxTemp { get; set; }
    public int MaxTempMin { get; set; }
    public int MaxTempMax { get; set; }
}

internal sealed class NvidiaFanInfo
{
    public int Rpm { get; set; }
    public int Percent { get; set; }
    public int Value { get; set; }
    public int TargetTemp { get; set; }
    public int TargetTempMin { get; set; }
    public int TargetTempMax { get; set; }
    public int Min { get; set; }
    public int Max { get; set; } = 100;
    public int Step { get; set; } = 1;
    public int Default { get; set; }
    public bool Manual { get; set; }
}

internal sealed class NvidiaClockInfo
{
    public int MaxClock { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
    public int Step { get; set; } = 15;
    public int Acoustic { get; set; }
    public int AcousticMin { get; set; }
    public int AcousticMax { get; set; }
    public int AcousticStep { get; set; } = 15;
    public List<object> Levels { get; set; } = new();
}

internal sealed class NvidiaFreeSyncInfo
{
    public bool Available { get; set; }
    public bool GpuSupported { get; set; }
    public bool DisplaySupported { get; set; }
    public bool Supported => GpuSupported && DisplaySupported;
    public bool Enabled { get; set; }
    public int DisplayIndex { get; set; } = -1;
    public int MinHz { get; set; }
    public int MaxHz { get; set; }
}

internal sealed class NvidiaSettings
{
    public bool Ok => Error == null;
    public string? Error { get; set; }
    public bool Available { get; set; }
    public int Adapter { get; set; }
    public NvidiaLimitInfo Power { get; set; } = new();
    public NvidiaFanInfo Fan { get; set; } = new();
    public NvidiaClockInfo Gpu { get; set; } = new();
    public NvidiaClockInfo Mem { get; set; } = new();
    public NvidiaFreeSyncInfo FreeSync { get; set; } = new();
}

internal sealed class NvidiaController
{
    private const string QueryStateFields =
        "name,temperature.gpu,utilization.gpu,clocks.current.graphics,clocks.current.memory,fan.speed";

    private const string QueryLimitsFields =
        "power.limit,power.default_limit,power.min_limit,power.max_limit,clocks.max.graphics,clocks.max.memory";

    private readonly object _lock = new();
    private (DateTime At, GpuState State)? _cache;
    private (DateTime At, LimitsInfo Info)? _settingsCache;

    private readonly record struct LimitsInfo(string? Name, double? PowerLimit, double? PowerDefault,
        double? PowerMin, double? PowerMax, int? MaxClock, int? MaxMemClock, int? TempLimit);

    private static bool HasSmi => Shell.Exists("nvidia-smi");

    public bool Available => GetState().Available;

    public string StateSummary()
    {
        var s = GetState();
        if (!s.Available) return "недоступна";
        return $"{s.Temperature?.ToString() ?? "—"} °C, загрузка {s.Load?.ToString() ?? "—"}%, "
               + $"частота {s.Clock?.ToString() ?? "—"} МГц";
    }

    public GpuState GetState()
    {
        lock (_lock)
        {
            DateTime now = DateTime.UtcNow;
            if (_cache.HasValue && (now - _cache.Value.At).TotalMilliseconds < 400) return _cache.Value.State;
            var state = QueryState();
            _cache = (now, state);
            return state;
        }
    }

    private static GpuState QueryState()
    {
        var state = new GpuState();
        if (!HasSmi) return state;
        var r = Shell.Run("nvidia-smi", 2500, "--query-gpu=" + QueryStateFields,
            "--format=csv,noheader,nounits");
        if (r.Code != 0 || string.IsNullOrWhiteSpace(r.StdOut)) return state;
        string line = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        if (line.Length == 0) return state;
        string[] p = line.Split(',').Select(x => x.Trim()).ToArray();
        state.Available = true;
        state.Temperature = ParseInt(p, 1);
        state.Load = ParseInt(p, 2);
        state.Clock = ParseInt(p, 3);
        state.MemClock = ParseInt(p, 4);
        state.FanPercent = ParseInt(p, 5);
        state.Voltage = null;
        state.FanRpm = null;
        try
        {
            state.Running = Process.GetProcessesByName("nvidia-settings").Length > 0;
        }
        catch
        {
            state.Running = false;
        }
        return state;
    }

    private static int? ParseInt(string[] parts, int index)
    {
        if (parts.Length <= index) return null;
        string s = parts[index].Trim();
        if (s.Length == 0 || s.Contains("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d))
            return (int)Math.Round(d);
        return null;
    }

    private static double? ParseDouble(string[] parts, int index)
    {
        if (parts.Length <= index) return null;
        string s = parts[index].Trim();
        if (s.Length == 0 || s.Contains("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d)) return d;
        return null;
    }

    private LimitsInfo? QueryLimits()
    {
        lock (_lock)
        {
            DateTime now = DateTime.UtcNow;
            if (_settingsCache.HasValue && (now - _settingsCache.Value.At).TotalMilliseconds < 1000)
                return _settingsCache.Value.Info;
            if (!HasSmi)
            {
                _settingsCache = null;
                return null;
            }
            var r = Shell.Run("nvidia-smi", 2500, "--query-gpu=" + QueryLimitsFields,
                "--format=csv,noheader,nounits");
            if (r.Code != 0 || string.IsNullOrWhiteSpace(r.StdOut))
            {
                _settingsCache = null;
                return null;
            }
            string line = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            if (line.Length == 0)
            {
                _settingsCache = null;
                return null;
            }
            string[] p = line.Split(',').Select(x => x.Trim()).ToArray();
            var stateRun = Shell.Run("nvidia-smi", 2500, "--query-gpu=name", "--format=csv,noheader");
            string? name = stateRun.Code == 0 ? stateRun.StdOut.Trim() : null;
            int? tempLimit = null;
            var tl = Shell.Run("nvidia-smi", 2500, "--query-gpu=temperature.gpu.tlimit",
                "--format=csv,noheader,nounits");
            if (tl.Code == 0)
            {
                string tlText = tl.StdOut.Trim();
                if (int.TryParse(tlText, out int tval) && tval > 0) tempLimit = tval;
            }
            var info = new LimitsInfo(name, ParseDouble(p, 0), ParseDouble(p, 1), ParseDouble(p, 2),
                ParseDouble(p, 3), ParseInt(p, 4), ParseInt(p, 5), tempLimit);
            _settingsCache = (now, info);
            return info;
        }
    }

    private static int PercentFromWatts(double watts, double defaultW)
    {
        if (defaultW <= 0) return 0;
        return (int)Math.Round((watts - defaultW) / defaultW * 100.0);
    }

    public NvidiaSettings GetSettings()
    {
        var s = new NvidiaSettings();
        var lim = QueryLimits();
        if (lim == null)
        {
            s.Available = false;
            s.Error = "nvidia-smi не найден или видеокарта NVIDIA не обнаружена";
            return s;
        }
        var state = GetState();
        s.Available = true;
        s.Adapter = 0;

        double def = lim.Value.PowerDefault ?? 0;
        double minW = lim.Value.PowerMin ?? def;
        double maxW = lim.Value.PowerMax ?? def;
        double curW = lim.Value.PowerLimit ?? def;
        s.Power = new NvidiaLimitInfo
        {
            Value = PercentFromWatts(curW, def),
            Min = PercentFromWatts(minW, def),
            Max = PercentFromWatts(maxW, def),
            Step = 1,
            MaxTemp = lim.Value.TempLimit ?? 83,
            MaxTempMin = 60,
            MaxTempMax = 95
        };

        int fanPct = state.FanPercent ?? 0;
        s.Fan = new NvidiaFanInfo
        {
            Rpm = state.FanRpm ?? 0,
            Percent = fanPct,
            Value = fanPct,
            Min = 0,
            Max = 100,
            Step = 1,
            Default = fanPct,
            Manual = false,
            TargetTemp = 75,
            TargetTempMin = 35,
            TargetTempMax = 85
        };

        int maxClock = lim.Value.MaxClock ?? (state.Clock ?? 0);
        int maxMem = lim.Value.MaxMemClock ?? (state.MemClock ?? 0);
        s.Gpu = new NvidiaClockInfo
        {
            MaxClock = maxClock,
            Min = Math.Min(300, maxClock),
            Max = maxClock,
            Step = 15,
            Acoustic = maxClock,
            AcousticMin = Math.Min(300, maxClock),
            AcousticMax = maxClock,
            AcousticStep = 15
        };
        s.Mem = new NvidiaClockInfo
        {
            MaxClock = maxMem,
            Min = 0,
            Max = maxMem,
            Step = 5,
            Acoustic = maxMem,
            AcousticMin = 0,
            AcousticMax = maxMem,
            AcousticStep = 5
        };
        s.FreeSync = new NvidiaFreeSyncInfo
        {
            Available = false,
            GpuSupported = false,
            DisplaySupported = false,
            Enabled = false,
            DisplayIndex = -1,
            MinHz = 0,
            MaxHz = 0
        };
        return s;
    }

    private static bool HasNvidiaSettings => Shell.Exists("nvidia-settings");

    public NvidiaSettings SetSetting(string key, int value)
    {
        string k = (key ?? "").Trim().ToLowerInvariant();
        string? error = null;
        switch (k)
        {
            case "power":
            {
                var lim = QueryLimits();
                if (lim == null)
                {
                    error = "Видеокарта NVIDIA не найдена";
                    break;
                }
                double def = lim.Value.PowerDefault ?? 0;
                double minW = lim.Value.PowerMin ?? def;
                double maxW = lim.Value.PowerMax ?? def;
                if (def <= 0)
                {
                    error = "Лимит мощности недоступен";
                    break;
                }
                double watts = Math.Clamp(def * (1.0 + value / 100.0), minW, maxW);
                var r = Shell.Run("nvidia-smi", 4000, "-i", "0", "-pl", watts.ToString(
                    "0", System.Globalization.CultureInfo.InvariantCulture));
                if (r.Code != 0)
                {
                    string msg = (r.StdErr + " " + r.StdOut).Trim();
                    error = msg.Contains("permission", StringComparison.OrdinalIgnoreCase)
                        || msg.Contains("Insufficient", StringComparison.OrdinalIgnoreCase)
                            ? "Недостаточно прав: запустите PcPilot Server от root (или настройте sudoers для nvidia-smi -pl)"
                            : "nvidia-smi вернул ошибку: " + (msg.Length > 0 ? msg : r.Code.ToString());
                }
                break;
            }
            case "fanspeed":
            {
                if (!HasNvidiaSettings)
                {
                    error = "Управление вентилятором NVIDIA недоступно: нужен nvidia-settings и X-сессия";
                    break;
                }
                int pct = Math.Clamp(value, 0, 100);
                var r = Shell.Run("nvidia-settings", 4000, "-a", "GPUFanControlState=1",
                    "-a", "GPUTargetFanSpeed=" + pct);
                if (r.Code != 0)
                    error = "Не удалось задать скорость вентилятора (нужны права и X-сессия): "
                            + (r.StdErr + " " + r.StdOut).Trim();
                break;
            }
            case "fanauto":
            {
                if (!HasNvidiaSettings)
                {
                    error = "Управление вентилятором NVIDIA недоступно: нужен nvidia-settings и X-сессия";
                    break;
                }
                var r = Shell.Run("nvidia-settings", 4000, "-a", "GPUFanControlState=0");
                if (r.Code != 0)
                    error = "Не удалось вернуть авторежим вентилятора: " + (r.StdErr + " " + r.StdOut).Trim();
                break;
            }
            case "maxtemp":
            case "fantemp":
            case "acoustic":
            case "gpuclock":
            case "memclock":
            case "freesync":
                error = "Настройка «" + k + "» для NVIDIA на Linux не поддерживается";
                break;
            default:
                error = "Неизвестная настройка: " + k;
                break;
        }

        var settings = GetSettings();
        if (error != null) settings.Error = error;
        return settings;
    }

    public bool Launch()
    {
        if (!HasNvidiaSettings) return false;
        try
        {
            Shell.RunDetached("nvidia-settings");
            return true;
        }
        catch
        {
            return false;
        }
    }
}
