using System.Diagnostics;

namespace PcPilot.Server;

internal static class Shell
{
    public static bool Exists(string file)
    {
        try
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
            foreach (string dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return true;
            }
        }
        catch
        {
        }
        return false;
    }

    public static (int Code, string StdOut, string StdErr) Run(string file, int timeoutMs, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "start failed");
            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-2, "", "timeout");
            }
            string so = outTask.GetAwaiter().GetResult();
            string se = errTask.GetAwaiter().GetResult();
            return (p.ExitCode, so, se);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    public static (int Code, byte[] Data, string StdErr) RunBytes(string file, int timeoutMs, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, Array.Empty<byte>(), "start failed");
            using var ms = new MemoryStream();
            Task copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-2, Array.Empty<byte>(), "timeout");
            }
            copy.GetAwaiter().GetResult();
            string se = errTask.GetAwaiter().GetResult();
            return (p.ExitCode, ms.ToArray(), se);
        }
        catch (Exception ex)
        {
            return (-1, Array.Empty<byte>(), ex.Message);
        }
    }

    public static void RunDetached(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }
        catch
        {
        }
    }
}
