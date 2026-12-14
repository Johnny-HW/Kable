using System.IO;
using Common.Testing.IO;

namespace Kable.ProtocolPack.Tests.Support;

internal static class PackTestFolder
{
    public static string FixturesRoot => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string MassHunter => Get("MassHunter-7700");

    public static string AbbTalys => Get("ABB-TALYS");

    public static string LinePlc => Get("Line-PLC");

    public static string Get(string name) => Path.Combine(FixturesRoot, name);

    public static TempPackScope CloneScoped(string fixtureName)
    {
        var scope = new TempDirectoryScope("kable-pp");
        var destination = scope.GetPath(fixtureName);
        CopyDirectory(Get(fixtureName), destination);
        return new TempPackScope(scope, destination);
    }

    internal sealed class TempPackScope : IDisposable
    {
        private readonly TempDirectoryScope _scope;
        public string Folder { get; }

        public TempPackScope(TempDirectoryScope scope, string folder)
        {
            _scope = scope;
            Folder = folder;
        }

        public void Dispose() => _scope.Dispose();
    }

    public static void WriteAllText(string folder, string relativePath, string contents)
    {
        var path = Path.Combine(folder, relativePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, contents);
    }

    public static void ReplaceInFile(string folder, string relativePath, string oldValue, string newValue)
    {
        var path = Path.Combine(folder, relativePath);
        var yaml = File.ReadAllText(path);
        File.WriteAllText(path, yaml.Replace(oldValue, newValue));
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
