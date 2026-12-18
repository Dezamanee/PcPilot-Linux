using System.Security.Cryptography;
using System.Text;

namespace PcPilot.Server;

internal static class AuthToken
{
    private static readonly object Lock = new();
    private static string _token = "";
    private static string _filePath = "";

    public static string Token
    {
        get
        {
            lock (Lock)
            {
                EnsureLoaded();
                return _token;
            }
        }
    }

    private static void EnsureLoaded()
    {
        if (_token.Length > 0) return;
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcPilot");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "token.txt");
            if (File.Exists(_filePath))
            {
                string existing = File.ReadAllText(_filePath).Trim();
                if (existing.Length >= 8)
                {
                    _token = existing;
                    return;
                }
            }
            _token = Generate();
            File.WriteAllText(_filePath, _token);
        }
        catch
        {
            _token = Generate();
        }
    }

    private static string Generate()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(12);
        var sb = new StringBuilder(24);
        foreach (byte b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    public static string Regenerate()
    {
        lock (Lock)
        {
            EnsureLoaded();
            _token = Generate();
            try
            {
                if (_filePath.Length > 0) File.WriteAllText(_filePath, _token);
            }
            catch
            {
            }
            return _token;
        }
    }

    public static bool Check(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        string token = Token;
        if (token.Length == 0) return false;
        byte[] a = Encoding.UTF8.GetBytes(candidate);
        byte[] b = Encoding.UTF8.GetBytes(token);
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}
