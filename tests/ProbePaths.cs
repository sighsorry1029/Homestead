using System;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;

// Linked into the three probes only. A flag alone cannot enable a fixture in a normal game.
internal static class ProbePaths
{
    internal static string Log { get; private set; }
    internal static string Save { get; private set; }
    internal static string Capture { get; private set; }

    internal static bool Start(string scenario)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-homestead-session");
        int s = Array.IndexOf(args, "-savedir");
        if (i < 0 || i + 1 >= args.Length || s < 0 || s + 1 >= args.Length) return false;
        string id = args[i + 1];
        if (!Regex.IsMatch(id, @"\A[0-9]{8}-[0-9]{6}-[0-9a-fA-F]{10}\z")) return false;
        var host = new DirectoryInfo(Paths.GameRootPath);
        var gt = host.Parent?.Parent;
        if (gt?.Name != "GameTest" || host.Parent.Name != "runtime" ||
            (host.Name != "Client" && host.Name != "Server") ||
            !File.Exists(Path.Combine(gt.FullName, "test-info.json"))) return false;
        string save = Path.Combine(gt.FullName, "saves", id, host.Name);
        string log = Path.Combine(gt.FullName, "logs", id, host.Name);
        string capture = Path.Combine(gt.FullName, "captures", id, host.Name);
        if (!string.Equals(Path.GetFullPath(args[s + 1]), save, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string path in new[] { host.FullName, save, log, capture })
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            {
                if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                if (dir.FullName == gt.FullName) break;
            }
        string marker = Path.Combine(log, "homestead-probe.enabled");
        if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != scenario) return false;
        Save = save;
        Log = log;
        Capture = capture;
        Utils.SetSaveDataPath(save);
        return true;
    }

    internal static bool InSave(string path) => Path.GetFullPath(path).StartsWith(
        Save + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
