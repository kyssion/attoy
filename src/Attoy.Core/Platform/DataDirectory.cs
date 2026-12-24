using System.Runtime.InteropServices;

namespace Attoy.Core.Platform;

/// <summary>Where the application keeps its data and why.</summary>
public readonly record struct DataLocation(string? Dir, bool Portable)
{
    public bool HasExplicitDirectory => !string.IsNullOrEmpty(Dir) && !Portable;
}

/// <summary>
/// Decides where the application keeps what it saves:
/// 1) the directory named by ATTOY_DATA_DIR; 2) an "attoy-data" folder beside the
/// executable when it is a writable portable copy; 3) the platform's usual place.
/// </summary>
public static class DataDirectory
{
    public const string Variable = "ATTOY_DATA_DIR";
    public const string AppName = "attoy";
    public const string PortableName = "attoy-data";

    public static DataLocation Resolve(string? explicitDir, string? executablePath)
    {
        if (!string.IsNullOrEmpty(explicitDir)) return new DataLocation(explicitDir, false);
        if (string.IsNullOrEmpty(executablePath)) return new DataLocation(null, false);

        var resolved = executablePath;
        try
        {
            var target = File.ResolveLinkTarget(executablePath, returnFinalTarget: true);
            if (target is not null) resolved = target.FullName;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var dir = Path.Combine(Path.GetDirectoryName(resolved) ?? ".", PortableName);
        if (!Directory.Exists(dir) || !IsWritableDirectory(dir)) return new DataLocation(null, false);
        return new DataLocation(dir, true);
    }

    /// <summary>Resolves for the current process.</summary>
    public static DataLocation Current()
    {
        var explicitDir = Environment.GetEnvironmentVariable(Variable);
        if (!string.IsNullOrEmpty(explicitDir)) return new DataLocation(explicitDir, false);
        return Resolve(null, Environment.ProcessPath);
    }

    /// <summary>
    /// The effective data directory: explicit/portable location, or the platform default.
    /// </summary>
    public static string EffectiveDirectory(DataLocation location) =>
        location.Dir ?? DefaultDirectory();

    /// <summary>Platform default data directory.</summary>
    public static string DefaultDirectory()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", AppName);
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, AppName);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", AppName);
    }

    private static bool IsWritableDirectory(string dir)
    {
        var probe = Path.Combine(dir, $".write-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            if (File.Exists(probe)) File.Delete(probe);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
