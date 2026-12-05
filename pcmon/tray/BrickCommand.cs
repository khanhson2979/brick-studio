// Requests from Brick Studio to the display on the Brick that are not part of a theme: "show this screen now".
//
// The request is one token written to a small file beside sensors.txt. The agent adds it to the lines it sends
// for a few seconds (it forwards only the exact token it expects, nothing else from the file), and is woken up
// so that the next line goes out at once instead of at the next full second. The Brick acts on a request once:
// the number in front changes with every request.
using System;
using System.IO;
using System.Threading;

static class BrickCommand
{
    public static readonly string RequestFile = Path.Combine(Paths.ConfigDir, "brick-command.txt");
    public const string NudgeName = "BrickStudio.AgentNudge";       // the agent waits on this between two lines
    static EventWaitHandle nudge;

    // index: position among the screens the Brick shows (switched-off screens do not count), 0..7
    public static void GoToScreen(int index)
    {
        if (index < 0 || index > 7) return;
        long seq = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % 1000000000L;
        Directory.CreateDirectory(Paths.ConfigDir);
        File.WriteAllText(RequestFile, "go=" + seq + ":" + index);
        try
        {
            if (nudge == null) nudge = new EventWaitHandle(false, EventResetMode.AutoReset, NudgeName);
            nudge.Set();
        }
        catch { }                                                   // without the wake-up the request goes out with the next line
    }
}
