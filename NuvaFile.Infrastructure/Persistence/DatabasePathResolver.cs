namespace NuvaFile.Infrastructure.Persistence;

public static class DatabasePathResolver
{
    private const string CurrentFileName = "nuvafile-v3.db";

    public static string GetDatabasePath()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "nuvafile");
        Directory.CreateDirectory(root);
        return Path.Combine(root, CurrentFileName);
    }

    public static IReadOnlyList<string> GetLegacyDatabasePaths()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "nuvafile");

        return
        [
            Path.Combine(root, "nuvafile-v2.db"),
            Path.Combine(root, "nuvafile.db")
        ];
    }
}
