namespace Sy11a.Lint.Tests;

public static class TestDirectories
{
    public static void Create(params string[] directories)
    {
        foreach (string directory in directories)
        {
            _ = Directory.CreateDirectory(directory);
        }
    }

    public static void Copy(string source, string destination)
    {
        _ = Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (string directory in Directory.GetDirectories(source))
        {
            Copy(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
