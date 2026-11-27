namespace Skod.Cli;

/// <summary>Credentials and session cache for the command-line tool.</summary>
static class CliConfig
{
    public static readonly string SessionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "skod", "cookies.json");

    public static TrybeSession LoadSession() =>
        TrybeSession.Deserialize(File.Exists(SessionFile) ? File.ReadAllText(SessionFile) : null);

    public static void SaveSession(TrybeSession session)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionFile)!);
            File.WriteAllText(SessionFile, session.Serialize());
        }
        catch (IOException)
        {
            // Not fatal; the next run logs in again.
        }
    }

    public static void DeleteSession()
    {
        if (File.Exists(SessionFile)) File.Delete(SessionFile);
    }

    /// <summary>
    /// Reads TRYBE_EMAIL / TRYBE_PASSWORD from the environment, falling back to the first .env file
    /// found walking up from the current directory or from the executable's directory.
    /// </summary>
    public static Credentials LoadCredentials()
    {
        var file = FindDotEnv();
        var values = file is null ? new Dictionary<string, string>() : ParseDotEnv(file);

        string? Get(string key) =>
            Environment.GetEnvironmentVariable(key) is { Length: > 0 } v ? v : values.GetValueOrDefault(key);

        var email = Get("TRYBE_EMAIL");
        var password = Get("TRYBE_PASSWORD");
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            throw new TrybeException("Missing credentials: set TRYBE_EMAIL and TRYBE_PASSWORD (environment or a .env file).");
        return new Credentials(email, password);
    }

    static string? FindDotEnv()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, ".env");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    static Dictionary<string, string> ParseDotEnv(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ")) line = line[7..];
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
                value = value[1..^1];
            result[line[..eq].Trim()] = value;
        }
        return result;
    }
}
