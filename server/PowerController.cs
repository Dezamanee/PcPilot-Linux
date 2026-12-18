namespace PcPilot.Server;

internal static class PowerController
{
    public static (bool ok, string? error) Execute(string? action)
    {
        string a = (action ?? "").Trim().ToLowerInvariant();
        try
        {
            switch (a)
            {
                case "shutdown":
                    RunLater("systemctl", "poweroff");
                    return (true, null);
                case "restart":
                    RunLater("systemctl", "reboot");
                    return (true, null);
                case "sleep":
                    RunLater("systemctl", "suspend");
                    return (true, null);
                case "hibernate":
                    RunLater("systemctl", "hibernate");
                    return (true, null);
                case "lock":
                    return LockScreen();
                case "logoff":
                {
                    string user = Environment.UserName;
                    RunLater("loginctl", "terminate-user", user);
                    return (true, null);
                }
                case "cancel":
                    return (true, null);
                default:
                    return (false, "Неизвестное действие");
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void RunLater(string exe, params string[] args)
    {
        Task.Run(async () =>
        {
            await Task.Delay(700);
            try
            {
                Shell.Run(exe, 8000, args);
            }
            catch
            {
            }
        });
    }

    private static (bool ok, string? error) LockScreen()
    {
        if (Shell.Exists("loginctl"))
        {
            var r = Shell.Run("loginctl", 4000, "lock-session");
            if (r.Code == 0) return (true, null);
        }
        if (Shell.Exists("xdg-screensaver"))
        {
            var r = Shell.Run("xdg-screensaver", 4000, "lock");
            if (r.Code == 0) return (true, null);
        }
        if (Shell.Exists("gnome-screensaver-command"))
        {
            var r = Shell.Run("gnome-screensaver-command", 4000, "-l");
            if (r.Code == 0) return (true, null);
        }
        if (Shell.Exists("swaylock"))
        {
            Shell.RunDetached("swaylock");
            return (true, null);
        }
        return (false, "Не удалось заблокировать экран");
    }
}
