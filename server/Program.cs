namespace PcPilot.Server;

internal static class Program
{
    public const string Version = "1.0";
    public const int HttpPort = 8081;
    public const int DiscoveryPort = 8082;

    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, "PcPilot.Server.Linux.SingleInstance", out bool isNew);
        if (!isNew)
        {
            Console.WriteLine("PcPilot Server уже запущен.");
            return;
        }

        int httpPort = HttpPort;
        int udpPort = DiscoveryPort;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int hp)) httpPort = hp;
            if (args[i] == "--udp" && i + 1 < args.Length && int.TryParse(args[i + 1], out int up)) udpPort = up;
        }

        var presence = new PhonePresence();
        presence.Start();

        var audio = new AudioController();
        var gpu = new NvidiaController();
        var system = new SystemController(gpu);
        var mouse = new MouseController();
        var screen = new ScreenHub();
        var vcam = new VirtualCamBridge();
        var wallpaper = new WallpaperController();
        var http = new HttpServer(httpPort, presence, audio, gpu, system, mouse, screen, vcam, wallpaper);
        http.Start();

        var discovery = new DiscoveryResponder(udpPort, httpPort);
        discovery.Start();

        Console.WriteLine($"PcPilot Server {Version} (Linux, NVIDIA)");
        Console.WriteLine($"HTTP: http://{NetInfo.LocalAddress}:{httpPort}  UDP-поиск: {udpPort}");
        Console.WriteLine($"Токен: {AuthToken.Token} ({AuthTokenPath()})");
        Console.WriteLine($"NVIDIA: {(gpu.Available ? gpu.StateSummary() : "видеокарта/драйвер не найдены")}");
        Console.WriteLine("Нажмите Ctrl+C для выхода.");

        using var wait = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            wait.Set();
        };
        AppDomain.CurrentDomain.ProcessExit += (s, e) => wait.Set();
        wait.Wait();

        try { discovery.Dispose(); } catch { }
        try { http.Dispose(); } catch { }
        presence.Dispose();
    }

    public static string ConfigDir()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcPilot");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string AuthTokenPath() => Path.Combine(ConfigDir(), "token.txt");
}
