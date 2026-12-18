using System.Text.Json;

namespace PcPilot.Server;

internal sealed class WallpaperController
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".wmv", ".mov", ".m4v", ".avi", ".mkv", ".webm" };
    private static readonly HashSet<string> GifExts = new(StringComparer.OrdinalIgnoreCase) { ".gif" };

    private readonly object _lock = new();
    private readonly string _configPath;
    private WallpaperConfig _config = new();

    private sealed class WallpaperConfig
    {
        public string Mode { get; set; } = "none";
        public string? File { get; set; }
        public int Fit { get; set; } = 4;
        public bool Mute { get; set; } = true;
    }

    public WallpaperController()
    {
        _configPath = Path.Combine(Program.ConfigDir(), "wallpaper.json");
        try
        {
            if (File.Exists(_configPath))
            {
                var loaded = JsonSerializer.Deserialize<WallpaperConfig>(
                    File.ReadAllText(_configPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded != null && !string.IsNullOrEmpty(loaded.Mode)) _config = loaded;
            }
        }
        catch
        {
        }
    }

    public string WallpapersDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "Wallpapers");

    private bool EnsureDir()
    {
        try
        {
            Directory.CreateDirectory(WallpapersDir);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string? Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string clean = Path.GetFileName(name);
        if (clean != name || clean == "." || clean == "..") return null;
        string full = Path.Combine(WallpapersDir, clean);
        return File.Exists(full) ? full : null;
    }

    private static string TypeOf(string name)
    {
        string ext = Path.GetExtension(name);
        if (ImageExts.Contains(ext)) return "image";
        if (GifExts.Contains(ext)) return "gif";
        if (VideoExts.Contains(ext)) return "video";
        return "other";
    }

    private void SaveConfig()
    {
        try
        {
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_config,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }

    public object List()
    {
        EnsureDir();
        var entries = new List<object>();
        try
        {
            foreach (string f in Directory.EnumerateFiles(WallpapersDir)
                         .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            {
                string name = Path.GetFileName(f);
                string type = TypeOf(name);
                if (type == "other") continue;
                long sizeKb = 0;
                try { sizeKb = new FileInfo(f).Length / 1024; } catch { }
                entries.Add(new { name, type, sizeKb });
            }
        }
        catch
        {
        }
        return new { dir = WallpapersDir, entries };
    }

    private static string CurrentStaticWallpaper()
    {
        try
        {
            if (Shell.Exists("gsettings"))
            {
                var r = Shell.Run("gsettings", 2000, "get", "org.gnome.desktop.background", "picture-uri");
                if (r.Code == 0)
                {
                    string s = r.StdOut.Trim().Trim('\'', '"');
                    if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        try { s = new Uri(s).LocalPath; } catch { }
                    }
                    if (s.Length > 0) return s;
                }
            }
        }
        catch
        {
        }
        return "";
    }

    public object Status()
    {
        string current = CurrentStaticWallpaper();
        return new
        {
            dir = WallpapersDir,
            mode = _config.Mode,
            file = _config.File ?? "",
            fit = _config.Fit,
            mute = _config.Mute,
            liveActive = false,
            liveFile = "",
            currentStatic = current,
            lastError = (string?)null
        };
    }

    public (bool ok, string? error) SetStatic(string name, int fit)
    {
        string? full = Resolve(name);
        if (full == null) return (false, "Файл не найден");
        string type = TypeOf(name);
        if (type != "image" && type != "gif")
            return (false, "Это не картинка (поддерживаются JPG, PNG, BMP, WebP, GIF)");

        var (ok, err) = ApplyDesktopWallpaper(full, fit);
        if (!ok) return (false, err);
        lock (_lock)
        {
            _config.Mode = "static";
            _config.File = name;
            _config.Fit = fit;
            SaveConfig();
        }
        return (true, null);
    }

    public (bool ok, string? error) SetLive(string name, int fit, bool mute)
    {
        string? full = Resolve(name);
        if (full == null) return (false, "Файл не найден");
        string type = TypeOf(name);
        if (type != "video" && type != "gif")
            return (false, "Это не живое видео (поддерживаются MP4, WMV, MOV, M4V, AVI, GIF)");
        return (false, "Живые обои на Linux-версии не поддерживаются");
    }

    public object StopLive()
    {
        lock (_lock)
        {
            _config.Mode = "static";
            _config.File = null;
            SaveConfig();
        }
        return new { ok = true, liveActive = false, mode = _config.Mode };
    }

    public (bool ok, string? error) Upload(string? name, byte[] data)
    {
        if (name == null || data == null || data.Length == 0)
            return (false, "Нет данных для загрузки");
        string clean = Path.GetFileName(name);
        if (clean != name || clean == "." || clean == "..")
            return (false, "Некорректное имя файла");
        string type = TypeOf(clean);
        if (type == "other")
            return (false, "Недопустимый тип файла (картинка или видео)");
        if (!EnsureDir()) return (false, "Не удалось создать папку обоев");
        try
        {
            string full = Path.Combine(WallpapersDir, clean);
            File.WriteAllBytes(full, data);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public (bool ok, string? error) Delete(string name)
    {
        string? full = Resolve(name);
        if (full == null) return (false, "Файл не найден");
        lock (_lock)
        {
            if (_config.Mode == "static" && string.Equals(_config.File, name, StringComparison.OrdinalIgnoreCase))
                return (false, "Это текущие обои — сначала установите другие");
        }
        try
        {
            File.Delete(full);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public byte[]? GetThumb(string name)
    {
        string? full = Resolve(name);
        if (full == null) return null;
        string type = TypeOf(name);
        if (type == "video") return null;
        try
        {
            return File.ReadAllBytes(full);
        }
        catch
        {
            return null;
        }
    }

    public void RestoreOnStart()
    {
    }

    private static string? FitOptionGnome(int fit)
    {
        switch (fit)
        {
            case 0: return "centered";
            case 1: return "wallpaper";
            case 2: return "stretched";
            case 3: return "scaled";
            case 5: return "spanned";
            case 4:
            default: return "zoom";
        }
    }

    private static string? FitOptionFeh(int fit)
    {
        switch (fit)
        {
            case 0: return "--bg-center";
            case 1: return "--bg-tile";
            case 2: return "--bg-scale";
            case 3: return "--bg-max";
            case 5: return "--bg-fill";
            case 4:
            default: return "--bg-fill";
        }
    }

    private static (bool ok, string? error) ApplyDesktopWallpaper(string full, int fit)
    {
        string uri;
        try
        {
            uri = new Uri(full).AbsoluteUri;
        }
        catch
        {
            uri = "file://" + full;
        }
        string? lastErr = null;
        string opt = FitOptionGnome(fit) ?? "zoom";

        if (Shell.Exists("gsettings"))
        {
            var r1 = Shell.Run("gsettings", 3000, "set", "org.gnome.desktop.background", "picture-uri", uri);
            var r2 = Shell.Run("gsettings", 3000, "set", "org.gnome.desktop.background", "picture-uri-dark", uri);
            var r3 = Shell.Run("gsettings", 3000, "set", "org.gnome.desktop.background", "picture-options", opt);
            if (r1.Code == 0 || r2.Code == 0 || r3.Code == 0)
                return (true, null);
            if (r1.StdErr.Length > 0) lastErr = r1.StdErr.Trim();
        }
        if (Shell.Exists("feh"))
        {
            var r = Shell.Run("feh", 4000, FitOptionFeh(fit) ?? "--bg-fill", full);
            if (r.Code == 0) return (true, null);
            if (r.StdErr.Length > 0) lastErr = r.StdErr.Trim();
        }
        if (Shell.Exists("swaybg"))
        {
            Shell.RunDetached("swaybg", "-i", full, "-m", "fill");
            return (true, null);
        }
        if (Shell.Exists("xwallpaper"))
        {
            var r = Shell.Run("xwallpaper", 4000, "--zoom", full);
            if (r.Code == 0) return (true, null);
            if (r.StdErr.Length > 0) lastErr = r.StdErr.Trim();
        }
        return (false, "Не удалось установить обои. Установите feh, xwallpaper или запустите в GNOME. "
                       + (lastErr ?? ""));
    }
}
