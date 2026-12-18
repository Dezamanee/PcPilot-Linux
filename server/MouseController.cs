namespace PcPilot.Server;

internal sealed class MouseController
{
    private readonly object _gate = new();

    private static bool HasXdotool => Shell.Exists("xdotool");

    public void Move(int dx, int dy)
    {
        if (!HasXdotool || (dx == 0 && dy == 0)) return;
        dx = Math.Clamp(dx, -400, 400);
        dy = Math.Clamp(dy, -400, 400);
        lock (_gate)
        {
            Shell.Run("xdotool", 1500, "mousemove_relative", "--", dx.ToString(), dy.ToString());
        }
    }

    public bool MoveToNormalized(double nx, double ny)
    {
        if (!HasXdotool || double.IsNaN(nx) || double.IsNaN(ny)) return false;
        nx = Math.Clamp(nx, 0.0, 1.0);
        ny = Math.Clamp(ny, 0.0, 1.0);
        lock (_gate)
        {
            var geo = Shell.Run("xdotool", 1500, "getdisplaygeometry");
            if (geo.Code != 0) return false;
            string[] parts = geo.StdOut.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h)
                || w <= 0 || h <= 0) return false;
            int x = (int)Math.Round(nx * (w - 1));
            int y = (int)Math.Round(ny * (h - 1));
            return Shell.Run("xdotool", 1500, "mousemove", x.ToString(), y.ToString()).Code == 0;
        }
    }

    public bool Click(string? button)
    {
        if (!HasXdotool) return false;
        string b = (button ?? "").Trim().ToLowerInvariant() switch
        {
            "right" or "2" => "3",
            "middle" or "1" => "2",
            _ => "1"
        };
        lock (_gate)
        {
            return Shell.Run("xdotool", 1500, "click", b).Code == 0;
        }
    }

    public bool Button(string? button, bool down)
    {
        if (!HasXdotool) return false;
        string b = (button ?? "").Trim().ToLowerInvariant() switch
        {
            "right" or "2" => "3",
            "middle" or "1" => "2",
            _ => "1"
        };
        lock (_gate)
        {
            return Shell.Run("xdotool", 1500, down ? "mousedown" : "mouseup", b).Code == 0;
        }
    }

    public bool Scroll(int delta)
    {
        if (!HasXdotool) return false;
        delta = Math.Clamp(delta, -2400, 2400);
        if (delta == 0) return true;
        int clicks = Math.Max(1, Math.Abs(delta) / 120);
        string button = delta > 0 ? "4" : "5";
        bool ok = true;
        lock (_gate)
        {
            for (int i = 0; i < clicks; i++)
            {
                if (Shell.Run("xdotool", 1500, "click", button).Code != 0) ok = false;
            }
        }
        return ok;
    }
}
