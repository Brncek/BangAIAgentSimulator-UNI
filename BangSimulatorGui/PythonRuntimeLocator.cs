using System.IO;

namespace BangSimulatorGui;

internal static class PythonRuntimeLocator
{
    public static string Resolve()
    {
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (directory.Length == 0 || directory.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
            string candidate = Path.Combine(directory, "python.exe");
            if (File.Exists(candidate)) return candidate;
        }

        foreach (string variable in new[] { "VIRTUAL_ENV", "CONDA_PREFIX" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } environment)
                foreach (string relative in new[] { "Scripts/python.exe", "python.exe" })
                    if (File.Exists(Path.Combine(environment, relative))) return Path.Combine(environment, relative);

        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
        foreach (string root in new[] { Path.Combine(local, "Python"), Path.Combine(local, "Programs", "Python") })
        {
            if (!Directory.Exists(root)) continue;
            foreach (string directory in Directory.EnumerateDirectories(root).OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
                if (File.Exists(Path.Combine(directory, "python.exe"))) return Path.Combine(directory, "python.exe");
        }
        // Same command used by the main simulator, including system-wide installations.
        return "python";
    }
}
