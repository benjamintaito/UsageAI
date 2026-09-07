using System.Management;

namespace UsageAI.Interop;

/// <summary>
/// .NET's <see cref="System.Diagnostics.Process"/> does not expose a
/// process's command-line arguments, so this reads them from WMI instead —
/// the Windows equivalent of the original's <c>ps -Ao pid,command</c>.
/// </summary>
public static class ProcessCommandLines
{
    public sealed record ProcessCommandLine(int ProcessId, string CommandLine);

    /// <summary>
    /// Every running process's id and full command line. Can be a few hundred
    /// rows; only called on a polling timer, not per frame.
    /// </summary>
    public static IReadOnlyList<ProcessCommandLine> All()
    {
        var results = new List<ProcessCommandLine>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE CommandLine IS NOT NULL");
            using var collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    var pid = Convert.ToInt32(item["ProcessId"]);
                    var commandLine = item["CommandLine"] as string;
                    if (!string.IsNullOrEmpty(commandLine))
                    {
                        results.Add(new ProcessCommandLine(pid, commandLine));
                    }
                }
            }
        }
        catch
        {
            // WMI can be disabled or slow to respond in locked-down
            // environments. Antigravity's local bridge is a bonus reading,
            // not something worth surfacing an error for — the caller falls
            // back to Google's endpoint or the activity count.
        }
        return results;
    }
}
