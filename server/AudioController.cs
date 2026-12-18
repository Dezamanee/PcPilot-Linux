using System.Text.RegularExpressions;

namespace PcPilot.Server;

internal sealed class AudioState
{
    public int? Volume { get; set; }
    public bool? Muted { get; set; }
    public int? Mic { get; set; }
    public bool? MicMuted { get; set; }
}

internal sealed class AudioController
{
    private static readonly Regex PercentRegex = new(@"(\d+)%", RegexOptions.Compiled);

    private static bool HasPactl => Shell.Exists("pactl");

    public AudioState GetState()
    {
        var state = new AudioState();
        if (!HasPactl) return state;

        var sink = Shell.Run("pactl", 2000, "get-sink-volume", "@DEFAULT_SINK@");
        if (sink.Code == 0)
        {
            var m = PercentRegex.Match(sink.StdOut);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int vol)) state.Volume = Math.Clamp(vol, 0, 150);
        }
        var sinkMute = Shell.Run("pactl", 2000, "get-sink-mute", "@DEFAULT_SINK@");
        if (sinkMute.Code == 0) state.Muted = ParseMute(sinkMute.StdOut);

        var source = Shell.Run("pactl", 2000, "get-source-volume", "@DEFAULT_SOURCE@");
        if (source.Code == 0)
        {
            var m = PercentRegex.Match(source.StdOut);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int mic)) state.Mic = Math.Clamp(mic, 0, 150);
        }
        var sourceMute = Shell.Run("pactl", 2000, "get-source-mute", "@DEFAULT_SOURCE@");
        if (sourceMute.Code == 0) state.MicMuted = ParseMute(sourceMute.StdOut);

        return state;
    }

    private static bool? ParseMute(string text)
    {
        if (text.Contains("yes", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Contains("no", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    public void SetMasterVolume(int percent)
    {
        if (!HasPactl) return;
        int v = Math.Clamp(percent, 0, 150);
        Shell.Run("pactl", 2000, "set-sink-volume", "@DEFAULT_SINK@", v + "%");
    }

    public void SetMasterMute(bool mute)
    {
        if (!HasPactl) return;
        Shell.Run("pactl", 2000, "set-sink-mute", "@DEFAULT_SINK@", mute ? "1" : "0");
    }

    public void SetMicVolume(int percent)
    {
        if (!HasPactl) return;
        int v = Math.Clamp(percent, 0, 150);
        Shell.Run("pactl", 2000, "set-source-volume", "@DEFAULT_SOURCE@", v + "%");
    }

    public void SetMicMute(bool mute)
    {
        if (!HasPactl) return;
        Shell.Run("pactl", 2000, "set-source-mute", "@DEFAULT_SOURCE@", mute ? "1" : "0");
    }
}
