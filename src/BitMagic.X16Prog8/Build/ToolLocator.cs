namespace BitMagic.X16Prog8.Build;

/// <summary>Finds the tools a Prog8 build needs, from environment variables, then usual places, then the PATH.</summary>
public static class ToolLocator
{
    /// <summary>The Prog8 release the debugger is made and tested with.</summary>
    public const string Prog8Version = "12.3.5";

    public static string JarName(string version = Prog8Version) => $"prog8c-{version}-all.jar";

    /// <summary>Where a downloaded compiler is kept: <c>%LOCALAPPDATA%\BitMagic\Prog8\&lt;version&gt;</c>.</summary>
    public static string CacheFolder(string version = Prog8Version) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BitMagic", "Prog8", version);

    /// <summary><c>PROG8C</c> if set, else the pinned jar in the cache; null if neither.</summary>
    public static string? FindProg8c(string version = Prog8Version)
    {
        if (Environment.GetEnvironmentVariable("PROG8C") is { Length: > 0 } fromEnvironment)
            return File.Exists(fromEnvironment) ? fromEnvironment : null;
        var jar = Path.Combine(CacheFolder(version), JarName(version));
        return File.Exists(jar) ? jar : null;
    }

    /// <summary><c>JAVA_HOME</c>'s java, else java on the PATH, else a JDK in the usual Windows folders.</summary>
    public static string? FindJava()
    {
        var exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home && File.Exists(Path.Combine(home, "bin", exe)))
            return Path.Combine(home, "bin", exe);
        if (OnPath(exe) is { } onPath)
            return onPath;
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var vendor in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu" })
            {
                var folder = Path.Combine(programFiles, vendor);
                if (!Directory.Exists(folder))
                    continue;
                var java = Directory.GetDirectories(folder)
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, "bin", exe))
                    .FirstOrDefault(File.Exists);
                if (java is not null)
                    return java;
            }
        }
        return null;
    }

    /// <summary><c>TASS64</c> if set, else 64tass on the PATH, else <c>%LOCALAPPDATA%\Programs\64tass</c>.</summary>
    public static string? FindTass64()
    {
        var exe = OperatingSystem.IsWindows() ? "64tass.exe" : "64tass";
        if (Environment.GetEnvironmentVariable("TASS64") is { Length: > 0 } fromEnvironment)
            return File.Exists(fromEnvironment) ? fromEnvironment : null;
        if (OnPath(exe) is { } onPath)
            return onPath;
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "64tass", exe);
        return File.Exists(local) ? local : null;
    }

    private static string? OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder =>
            {
                try { return Path.Combine(folder.Trim('"'), exe); }
                catch (ArgumentException) { return null; }
            })
            .FirstOrDefault(p => p is not null && File.Exists(p));
}
