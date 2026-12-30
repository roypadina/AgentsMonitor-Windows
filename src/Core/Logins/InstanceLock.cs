namespace AgentsMonitor;

/// <summary>One running copy per data folder, also between a desktop and an SSH session: two would renew the same own login and lose it. Held until disposed or the program ends.</summary>
public sealed class InstanceLock : IDisposable
{
    private readonly FileStream file;
    private InstanceLock(FileStream file) => this.file = file;

    /// <summary>null when another copy runs.</summary>
    public static InstanceLock? TryTake(AppHome home)
    {
        Directory.CreateDirectory(home.Data);
        var path = LockPath(home);
        FileStream? file = null;
        try
        {
            // Windows sharing excludes other writers, while the locked byte lets a read-only probe observe us.
            file = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, OperatingSystem.IsWindows() ? FileShare.Read : FileShare.None);
            if (OperatingSystem.IsWindows())
            {
                file.Lock(0, 1);
                if (file.Length == 0) { file.WriteByte(0); file.Flush(); }
            }
            return new(file);
        }
        catch (IOException) when (File.Exists(path))
        {
            file?.Dispose();
            return null;
        }
        catch
        {
            file?.Dispose();
            throw;
        }
    }

    /// <summary>True only when the app's lock is absent or can be read. Never creates or takes the Windows lock.</summary>
    public static bool IsFree(AppHome home)
    {
        try
        {
            using var probe = new FileStream(LockPath(home), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (OperatingSystem.IsWindows()) _ = probe.ReadByte();
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static string LockPath(AppHome home)
    {
        var path = home.File(CommandPlace.LockFileName);
        if (!AccountFile.SafeItem(path, directory: false, out _)) throw new IOException("Unsafe command lock path.");
        return path;
    }

    public void Dispose() => file.Dispose();
}
