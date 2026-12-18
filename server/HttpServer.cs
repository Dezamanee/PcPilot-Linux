using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PcPilot.Server;

internal sealed class HttpServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly TcpListener _listener;
    private readonly PhonePresence _presence;
    private readonly AudioController _audio;
    private readonly NvidiaController _gpu;
    private readonly SystemController _system;
    private readonly MouseController _mouse;
    private readonly ScreenHub _screen;
    private readonly VirtualCamBridge _vcam;
    private readonly WallpaperController _wallpaper;
    private readonly PcScreenController _pcscreen = new();
    private readonly CancellationTokenSource _cts = new();

    private const string ScreenPageHtml =
        "<!doctype html><html><head><meta charset=\"utf-8\"><style>" +
        "html,body{margin:0;padding:0;background:#000;width:100%;height:100%;overflow:hidden}" +
        "img{position:absolute;left:0;top:0;width:100%;height:100%;object-fit:contain;display:none}" +
        "#msg{position:absolute;left:0;top:0;width:100%;height:100%;display:flex;align-items:center;" +
        "justify-content:center;color:#7fa6c7;font:600 44px 'Segoe UI',Arial,sans-serif;text-align:center}" +
        "</style></head><body><img id=\"f\" alt=\"\">" +
        "<div id=\"msg\">Ожидание экрана телефона…</div><script>" +
        "var f=document.getElementById('f'),msg=document.getElementById('msg'),lastOk=0,seq=-1,url=null;" +
        "f.onload=function(){f.style.display='block';msg.style.display='none';lastOk=Date.now();};" +
        "f.onerror=function(){};" +
        "setInterval(function(){if(Date.now()-lastOk>2500){f.style.display='none';msg.style.display='flex';}},200);" +
        "(function loop(){fetch('/api/screen/frame?after='+seq+'&wait=800',{cache:'no-store'}).then(function(r){" +
        "if(r.status===200){var s=parseInt(r.headers.get('X-Screen-Seq')||'-1',10);if(!isNaN(s)&&s>=0)seq=s;" +
        "return r.blob().then(function(b){var u=URL.createObjectURL(b);var old=url;url=u;f.src=u;" +
        "if(old)setTimeout(function(){try{URL.revokeObjectURL(old);}catch(e){}},1500);setTimeout(loop,0);});}" +
        "setTimeout(loop,r.status===404?250:10);}).catch(function(){setTimeout(loop,500);});})();" +
        "</script></body></html>";

    public int Port { get; }

    public HttpServer(int port, PhonePresence presence, AudioController audio, NvidiaController gpu,
        SystemController system, MouseController mouse, ScreenHub screen, VirtualCamBridge vcam,
        WallpaperController wallpaper)
    {
        Port = port;
        _presence = presence;
        _audio = audio;
        _gpu = gpu;
        _system = system;
        _mouse = mouse;
        _screen = screen;
        _vcam = vcam;
        _wallpaper = wallpaper;
        _listener = new TcpListener(IPAddress.Any, port);
    }

    private static int QueryInt(Dictionary<string, string> query, string key, int def = 0)
    {
        return (query.TryGetValue(key, out var value) && int.TryParse(value, out var parsed)) ? parsed : def;
    }

    private static bool IsLocalClient(TcpClient client)
    {
        try
        {
            var remote = client.Client.RemoteEndPoint as System.Net.IPEndPoint;
            if (remote == null) return false;
            var addr = remote.Address;
            if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
            if (System.Net.IPAddress.IsLoopback(addr)) return true;
            byte[] b = addr.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
                return false;
            }
            if (addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal) return true;
            return (b[0] & 0xFE) == 0xFC;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAuthorized(Dictionary<string, string> query)
    {
        if (query.TryGetValue("token", out var token) && AuthToken.Check(token)) return true;
        if (query.TryGetValue("key", out var key) && AuthToken.Check(key)) return true;
        return false;
    }

    private object GpuObject()
    {
        var s = _gpu.GetState();
        return new
        {
            available = s.Available,
            running = s.Running,
            temperature = s.Temperature,
            load = s.Load,
            clock = s.Clock,
            memClock = s.MemClock,
            voltage = s.Voltage,
            fanRpm = s.FanRpm,
            fanPercent = s.FanPercent
        };
    }

    private object AudioObject()
    {
        var s = _audio.GetState();
        return new
        {
            available = s.Volume.HasValue || s.Muted.HasValue || s.Mic.HasValue || s.MicMuted.HasValue,
            volume = s.Volume,
            muted = s.Muted,
            mic = s.Mic,
            micMuted = s.MicMuted
        };
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                try { client.NoDelay = true; } catch { }
                using var stream = client.GetStream();
                while (!_cts.IsCancellationRequested)
                {
                var request = await ReadRequestAsync(stream);
                if (request == null) break;
                var (method, path, query, requestBody, closeRequested) = request.Value;

                if (method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, null, Array.Empty<byte>(), null, !closeRequested);
                    if (closeRequested) break;
                    continue;
                }

                byte[] body = Array.Empty<byte>();
                int status = 200;
                bool responseSent = false;
                bool closeAfter = closeRequested;
                if (!IsLocalClient(client) && path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                    && !IsAuthorized(query))
                {
                    body = JsonSerializer.SerializeToUtf8Bytes(new { error = "unauthorized" }, JsonOpts);
                    await WriteResponseAsync(stream, 401, "application/json; charset=utf-8", body, null, !closeRequested);
                    if (closeRequested) break;
                    continue;
                }
                object phoneState = new
                {
                    online = _presence.Online,
                    name = _presence.Name,
                    version = _presence.AppVersion
                };

                switch (path)
                {
                    case "/api/info":
                        if (query.TryGetValue("client", out var clientKind)
                            && clientKind.Equals("phone", StringComparison.OrdinalIgnoreCase))
                        {
                            query.TryGetValue("device", out var device);
                            query.TryGetValue("ver", out var appVer);
                            _presence.Seen(device, appVer);
                            phoneState = new
                            {
                                online = _presence.Online,
                                name = _presence.Name,
                                version = _presence.AppVersion
                            };
                        }
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            service = "pcpilot",
                            name = Environment.MachineName,
                            version = Program.Version,
                            port = Port,
                            os = RuntimeInformation.OSDescription,
                            addresses = NetInfo.AllAddresses(),
                            phone = phoneState,
                            local = IsLocalClient(client),
                            token = IsLocalClient(client) ? AuthToken.Token : null
                        }, JsonOpts);
                        break;
                    case "/api/state":
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            service = "pcpilot",
                            name = Environment.MachineName,
                            version = Program.Version,
                            phone = phoneState
                        }, JsonOpts);
                        break;
                    case "/api/disconnect":
                        if (query.TryGetValue("client", out var dc)
                            && dc.Equals("phone", StringComparison.OrdinalIgnoreCase))
                        {
                            _presence.Offline();
                        }
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            ok = true,
                            phone = new { online = _presence.Online, name = _presence.Name }
                        }, JsonOpts);
                        break;
                    case "/api/audio":
                        body = JsonSerializer.SerializeToUtf8Bytes(AudioObject(), JsonOpts);
                        break;
                    case "/api/volume":
                        if (query.TryGetValue("value", out var volStr) && int.TryParse(volStr, out var volVal))
                            _audio.SetMasterVolume(volVal);
                        body = JsonSerializer.SerializeToUtf8Bytes(AudioObject(), JsonOpts);
                        break;
                    case "/api/mute":
                        if (query.TryGetValue("value", out var muteStr))
                            _audio.SetMasterMute(muteStr == "1" || muteStr.Equals("true", StringComparison.OrdinalIgnoreCase));
                        body = JsonSerializer.SerializeToUtf8Bytes(AudioObject(), JsonOpts);
                        break;
                    case "/api/mic":
                        if (query.TryGetValue("value", out var micStr) && int.TryParse(micStr, out var micVal))
                            _audio.SetMicVolume(micVal);
                        body = JsonSerializer.SerializeToUtf8Bytes(AudioObject(), JsonOpts);
                        break;
                    case "/api/micmute":
                        if (query.TryGetValue("value", out var mmStr))
                            _audio.SetMicMute(mmStr == "1" || mmStr.Equals("true", StringComparison.OrdinalIgnoreCase));
                        body = JsonSerializer.SerializeToUtf8Bytes(AudioObject(), JsonOpts);
                        break;
                    case "/api/amd":
                        body = JsonSerializer.SerializeToUtf8Bytes(GpuObject(), JsonOpts);
                        break;
                    case "/api/amd/settings":
                        body = JsonSerializer.SerializeToUtf8Bytes(_gpu.GetSettings(), JsonOpts);
                        break;
                    case "/api/amd/set":
                    {
                        if (query.TryGetValue("key", out var key) && query.TryGetValue("value", out var valStr)
                            && int.TryParse(valStr, out var val))
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(_gpu.SetSetting(key, val), JsonOpts);
                        }
                        else
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(new
                            {
                                ok = false,
                                error = "Нужны параметры key и value (целое число)"
                            }, JsonOpts);
                        }
                        break;
                    }
                    case "/api/system":
                        body = JsonSerializer.SerializeToUtf8Bytes(_system.GetSnapshot(), JsonOpts);
                        break;
                    case "/api/process/icon":
                    {
                        query.TryGetValue("key", out var iconKey);
                        byte[]? iconPng = _system.GetIcon(iconKey ?? "");
                        if (iconPng == null || iconPng.Length == 0)
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(new { error = "no icon" }, JsonOpts);
                            status = 404;
                            break;
                        }
                        await WriteResponseAsync(stream, 200, "image/png", iconPng, null, !closeRequested);
                        responseSent = true;
                        break;
                    }
                    case "/api/process/kill":
                    {
                        int killPid = QueryInt(query, "pid");
                        var (killOk, killErr) = _system.KillProcess(killPid);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = killOk, error = killErr }, JsonOpts);
                        break;
                    }
                    case "/api/power":
                    {
                        query.TryGetValue("action", out var powerAction);
                        var (powerOk, powerErr) = PowerController.Execute(powerAction);
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            ok = powerOk,
                            action = powerAction ?? "",
                            error = powerErr
                        }, JsonOpts);
                        break;
                    }
                    case "/api/mouse/move":
                    {
                        _mouse.Move(QueryInt(query, "dx"), QueryInt(query, "dy"));
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, JsonOpts);
                        break;
                    }
                    case "/api/mouse/click":
                    {
                        query.TryGetValue("button", out var button);
                        bool ok = _mouse.Click(button);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok }, JsonOpts);
                        break;
                    }
                    case "/api/mouse/button":
                    {
                        query.TryGetValue("button", out var button);
                        bool down = query.TryGetValue("down", out var downStr)
                            && (downStr == "1" || downStr.Equals("true", StringComparison.OrdinalIgnoreCase));
                        bool ok = _mouse.Button(button, down);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok }, JsonOpts);
                        break;
                    }
                    case "/api/mouse/scroll":
                    {
                        bool ok = _mouse.Scroll(QueryInt(query, "delta"));
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok }, JsonOpts);
                        break;
                    }
                    case "/api/mouse/moveabs":
                    {
                        bool ok = false;
                        if (query.TryGetValue("nx", out var nxStr) && query.TryGetValue("ny", out var nyStr)
                            && double.TryParse(nxStr, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var nx)
                            && double.TryParse(nyStr, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var ny))
                        {
                            ok = _mouse.MoveToNormalized(nx, ny);
                        }
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok }, JsonOpts);
                        break;
                    }
                    case "/api/pcscreen/frame":
                    {
                        int maxW = QueryInt(query, "w", 1100);
                        int q = QueryInt(query, "q", 60);
                        var (jpeg, pw, ph) = _pcscreen.Capture(Math.Clamp(maxW, 320, 1920), Math.Clamp(q, 30, 90));
                        if (jpeg == null || jpeg.Length == 0)
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(new { error = "no frame" }, JsonOpts);
                            status = 404;
                            break;
                        }
                        var (_, _, vw, vh) = _pcscreen.Metrics();
                        await WriteResponseAsync(stream, 200, "image/jpeg", jpeg,
                            "X-PcScreen-Width: " + pw + "\r\nX-PcScreen-Height: " + ph
                            + "\r\nX-PcScreen-Screen: " + vw + "x" + vh, !closeRequested);
                        responseSent = true;
                        break;
                    }
                    case "/api/amd/launch":
                    {
                        bool launched = _gpu.Launch();
                        var s = _gpu.GetState();
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            ok = launched,
                            running = s.Running,
                            available = s.Available
                        }, JsonOpts);
                        break;
                    }
                    case "/api/screen/frame":
                    {
                        if (method == "POST")
                        {
                            if (requestBody.Length > 0) _screen.Push(requestBody);
                            body = JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, JsonOpts);
                            break;
                        }
                        long afterSeq = -1;
                        if (query.TryGetValue("after", out var afterStr)
                            && long.TryParse(afterStr, out var parsedAfter))
                        {
                            afterSeq = parsedAfter;
                        }
                        int waitMs = 0;
                        if (afterSeq >= 0)
                        {
                            waitMs = 600;
                            if (query.TryGetValue("wait", out var waitStr)
                                && int.TryParse(waitStr, out var parsedWait))
                            {
                                waitMs = Math.Clamp(parsedWait, 0, 1500);
                            }
                        }
                        var frame = _screen.WaitForFrame(afterSeq, waitMs);
                        byte[]? jpeg = frame.Jpeg;
                        int age = frame.AgeMs;
                        if (jpeg == null || jpeg.Length == 0 || age < 0 || age > 3000)
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(new { error = "no frame" }, JsonOpts);
                            status = 404;
                            break;
                        }
                        if (!frame.HasNew)
                        {
                            status = 204;
                            body = Array.Empty<byte>();
                            break;
                        }
                        await WriteResponseAsync(stream, 200, "image/jpeg", jpeg,
                            "X-Screen-Seq: " + frame.Seq, !closeRequested);
                        responseSent = true;
                        break;
                    }
                    case "/api/screen/info":
                    {
                        var (_, age) = _screen.GetLatest();
                        var (report, reportAge) = _screen.GetReport();
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            receiving = age >= 0 && age < 2500,
                            ageMs = age,
                            cameraOn = _vcam.CameraOn,
                            report,
                            reportAgeMs = reportAge,
                            phoneVersion = _presence.AppVersion
                        }, JsonOpts);
                        break;
                    }
                    case "/api/screen/report":
                        if (query.TryGetValue("msg", out var reportMsg))
                            _screen.Report(reportMsg);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, JsonOpts);
                        break;
                    case "/api/screen/ping":
                        _screen.KeepAlive();
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, JsonOpts);
                        break;
                    case "/api/screen/stop":
                        _screen.Clear();
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, JsonOpts);
                        break;
                    case "/screen":
                        await WriteResponseAsync(stream, 200, "text/html; charset=utf-8",
                            Encoding.UTF8.GetBytes(ScreenPageHtml), null, !closeRequested);
                        responseSent = true;
                        break;
                    case "/api/screen/stream":
                        await StreamScreenAsync(stream, _cts.Token);
                        responseSent = true;
                        closeAfter = true;
                        break;
                    case "/api/vcam/status":
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            cameraOn = _vcam.CameraOn,
                            lastError = _vcam.LastError
                        }, JsonOpts);
                        break;
                    case "/api/vcam/start":
                    {
                        bool ok = await _vcam.EnsureCameraAsync();
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            ok = ok,
                            cameraOn = _vcam.CameraOn,
                            lastError = _vcam.LastError
                        }, JsonOpts);
                        break;
                    }
                    case "/api/vcam/stop":
                    {
                        await _vcam.StopCameraAsync();
                        body = JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            ok = true,
                            cameraOn = _vcam.CameraOn
                        }, JsonOpts);
                        break;
                    }
                    case "/api/wallpaper/list":
                        body = JsonSerializer.SerializeToUtf8Bytes(_wallpaper.List(), JsonOpts);
                        break;
                    case "/api/wallpaper/status":
                        body = JsonSerializer.SerializeToUtf8Bytes(_wallpaper.Status(), JsonOpts);
                        break;
                    case "/api/wallpaper/thumb":
                    {
                        query.TryGetValue("name", out var thumbName);
                        byte[]? thumb = _wallpaper.GetThumb(thumbName ?? "");
                        if (thumb == null || thumb.Length == 0)
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(new { error = "no thumb" }, JsonOpts);
                            status = 404;
                            break;
                        }
                        await WriteResponseAsync(stream, 200, "image/jpeg", thumb, null, !closeRequested);
                        responseSent = true;
                        break;
                    }
                    case "/api/wallpaper/set":
                    {
                        query.TryGetValue("name", out var wallName);
                        var (wallOk, wallErr) = _wallpaper.SetStatic(wallName ?? "", QueryInt(query, "fit", 4));
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = wallOk, error = wallErr }, JsonOpts);
                        break;
                    }
                    case "/api/wallpaper/live":
                    {
                        query.TryGetValue("name", out var liveName);
                        bool wallMute = !query.TryGetValue("mute", out var wallMuteStr)
                            || wallMuteStr == "1"
                            || wallMuteStr.Equals("true", StringComparison.OrdinalIgnoreCase);
                        var (liveOk, liveErr) = _wallpaper.SetLive(liveName ?? "", QueryInt(query, "fit", 4), wallMute);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = liveOk, error = liveErr }, JsonOpts);
                        break;
                    }
                    case "/api/wallpaper/stop":
                        body = JsonSerializer.SerializeToUtf8Bytes(_wallpaper.StopLive(), JsonOpts);
                        break;
                    case "/api/wallpaper/upload":
                    {
                        query.TryGetValue("name", out var upName);
                        var (upOk, upErr) = _wallpaper.Upload(upName, requestBody);
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = upOk, error = upErr }, JsonOpts);
                        break;
                    }
                    case "/api/wallpaper/delete":
                    {
                        query.TryGetValue("name", out var delName);
                        var (delOk, delErr) = _wallpaper.Delete(delName ?? "");
                        body = JsonSerializer.SerializeToUtf8Bytes(new { ok = delOk, error = delErr }, JsonOpts);
                        break;
                    }
                    default:
                        status = 404;
                        body = JsonSerializer.SerializeToUtf8Bytes(new { error = "not found" }, JsonOpts);
                        break;
                }

                if (!responseSent)
                    await WriteResponseAsync(stream, status, "application/json; charset=utf-8", body, null, !closeRequested);
                if (closeAfter) break;
                }
            }
            catch
            {
            }
        }
    }

    private static async Task<(string method, string path, Dictionary<string, string> query, byte[] body, bool closeRequested)?> ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[16384];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(buffer, 0, buffer.Length);
            if (read <= 0) return null;
            ms.Write(buffer, 0, read);
            if (ms.Length > 131072) return null;
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        byte[] all = ms.ToArray();
        string head = Encoding.ASCII.GetString(all, 0, headerEnd);
        string[] lines = head.Split("\r\n");
        string[] first = lines.Length > 0 ? lines[0].Split(' ') : Array.Empty<string>();
        if (first.Length < 2) return null;

        int contentLength = 0;
        bool closeRequested = !(first.Length >= 3 && first[2].Equals("HTTP/1.1", StringComparison.OrdinalIgnoreCase));
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string name = line.Substring(0, colon).Trim();
            string value = line.Substring(colon + 1).Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(value, out contentLength);
            }
            else if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Contains("close", StringComparison.OrdinalIgnoreCase)) closeRequested = true;
                else if (value.Contains("keep-alive", StringComparison.OrdinalIgnoreCase)) closeRequested = false;
            }
        }
        if (contentLength < 0) contentLength = 0;
        if (contentLength > 150_000_000) return null;

        int bodyStart = headerEnd + 4;
        int have = all.Length - bodyStart;
        var body = new byte[contentLength];
        int copy = Math.Min(have, contentLength);
        if (copy > 0) Buffer.BlockCopy(all, bodyStart, body, 0, copy);
        int got = copy;
        while (got < contentLength)
        {
            int read = await stream.ReadAsync(body, got, contentLength - got);
            if (read <= 0) break;
            got += read;
        }
        if (got < contentLength) Array.Resize(ref body, got);

        string method = first[0].ToUpperInvariant();
        string target = first[1];
        int q = target.IndexOf('?');
        string path = q >= 0 ? target.Substring(0, q) : target;
        string queryString = q >= 0 ? target.Substring(q + 1) : "";
        return (method, path, ParseQuery(queryString), body, closeRequested);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return dict;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair.Substring(0, eq) : pair;
            string val = eq >= 0 ? pair.Substring(eq + 1) : "";
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                val = Uri.UnescapeDataString(val.Replace('+', ' '));
            }
            catch
            {
            }
            dict[key] = val;
        }
        return dict;
    }

    private async Task StreamScreenAsync(NetworkStream stream, CancellationToken ct)
    {
        string header = "HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary=frame\r\n" +
                        "Cache-Control: no-store\r\nPragma: no-cache\r\nConnection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(hb, 0, hb.Length, ct);

        byte[]? last = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var (jpeg, _) = _screen.GetLatest();
                if (jpeg != null && !ReferenceEquals(jpeg, last))
                {
                    last = jpeg;
                    byte[] ph = Encoding.ASCII.GetBytes(
                        "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: " + jpeg.Length + "\r\n\r\n");
                    await stream.WriteAsync(ph, 0, ph.Length, ct);
                    await stream.WriteAsync(jpeg, 0, jpeg.Length, ct);
                    byte[] end = Encoding.ASCII.GetBytes("\r\n");
                    await stream.WriteAsync(end, 0, end.Length, ct);
                    await stream.FlushAsync(ct);
                }
                else
                {
                    await Task.Delay(25, ct);
                }
            }
        }
        catch
        {
        }
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i + 3 < length; i++)
        {
            if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string? contentType, byte[] body,
        string? extraHeaders = null, bool keepAlive = false)
    {
        string reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            404 => "Not Found",
            _ => "Error"
        };

        var header = new StringBuilder();
        header.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        if (contentType != null && status != 204) header.Append("Content-Type: ").Append(contentType).Append("\r\n");
        header.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        header.Append("Access-Control-Allow-Origin: *\r\n");
        header.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
        header.Append("Access-Control-Allow-Headers: Content-Type\r\n");
        header.Append("Access-Control-Expose-Headers: X-Screen-Seq\r\n");
        header.Append("Cache-Control: no-store\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) header.Append(extraHeaders).Append("\r\n");
        header.Append(keepAlive ? "Connection: keep-alive\r\n\r\n" : "Connection: close\r\n\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
        if (body.Length > 0) await stream.WriteAsync(body, 0, body.Length);
        await stream.FlushAsync();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
