namespace TailSend.Core;

public static class TailscaleLocator
{
    public static string? FindExecutable()
    {
        var explicitPath = Environment.GetEnvironmentVariable("TAILSEND_TAILSCALE_PATH");
        if (IsUsableFile(explicitPath))
        {
            return Path.GetFullPath(explicitPath!);
        }

        var candidates = new List<string>();

        AddCandidate(candidates, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Tailscale", "tailscale.exe");
        AddCandidate(candidates, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Tailscale", "tailscale.exe");
        AddCandidate(candidates, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tailscale", "tailscale.exe");

        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (var rawDirectory in pathVariable.Split(Path.PathSeparator,
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var directory = rawDirectory.Trim('"');
                if (directory.Length > 0)
                {
                    candidates.Add(Path.Combine(directory, "tailscale.exe"));
                }
            }
        }

        foreach (var candidate in candidates)
        {
            if (IsUsableFile(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static bool IsUsableFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    private static void AddCandidate(List<string> candidates, string baseDirectory, params string[] parts)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            candidates.Add(Path.Combine(new[] { baseDirectory }.Concat(parts).ToArray()));
        }
    }
}
