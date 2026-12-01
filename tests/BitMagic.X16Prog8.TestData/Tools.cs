using BitMagic.X16Prog8.Build;

namespace BitMagic.X16Prog8.TestData;

/// <summary>Finds Java, 64tass and the pinned Prog8, downloading Prog8 from GitHub the first time.</summary>
internal static class Tools
{
    public static Prog8Tools Find()
    {
        var java = ToolLocator.FindJava() ?? throw new ToolException("Java 17 or later is needed to run Prog8: set JAVA_HOME or put java on the PATH.");
        var tass = ToolLocator.FindTass64() ?? throw new ToolException("64tass is needed to assemble Prog8's output: set TASS64 or put 64tass on the PATH.");
        var prog8c = ToolLocator.FindProg8c() ?? Download();
        return new Prog8Tools(prog8c, java, tass);
    }

    private static string Download()
    {
        if (Environment.GetEnvironmentVariable("PROG8C") is { Length: > 0 } set)
            throw new ToolException($"PROG8C is set to '{set}', which doesn't exist.");

        var version = ToolLocator.Prog8Version;
        var cache = ToolLocator.CacheFolder();
        var jar = Path.Combine(cache, ToolLocator.JarName());
        var url = $"https://github.com/irmen/prog8/releases/download/v{version}/{ToolLocator.JarName()}";
        Console.WriteLine($"Downloading Prog8 {version} into {cache}");

        Directory.CreateDirectory(cache);
        var temp = jar + ".download";
        using (var http = new HttpClient())
        using (var stream = http.GetStreamAsync(url).GetAwaiter().GetResult())
        using (var file = File.Create(temp))
            stream.CopyTo(file);
        File.Move(temp, jar, overwrite: true);
        return jar;
    }
}

internal sealed class ToolException(string message) : Exception(message);
