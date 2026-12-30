using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ModOrganizer.App.Services;

public sealed class AppConfig
{
    public PostgresConfig Postgres { get; set; } = new();
    public UiConfig Ui { get; set; } = new();
    public AuthConfig Auth { get; set; } = new();
    public UpdateConfig Update { get; set; } = new();

    public sealed class UpdateConfig
    {
        /// <summary>Set to false to stop the app looking for new releases at all.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>"owner/name" on GitHub. Overridable so a fork can point elsewhere.</summary>
        public string Repository { get; set; } = "ElyFura/ModOrganizer";

        /// <summary>Off by default: a prerelease is published to be tested, not rolled out.</summary>
        public bool IncludePrereleases { get; set; }
    }

    public sealed class AuthConfig
    {
        /// <summary>
        /// Last successfully used Postgres user name, so the login only asks for the
        /// password. Not a secret: the password never lands here.
        /// </summary>
        public string LastUser { get; set; } = "";

        /// <summary>
        /// When false (the default) the password is not kept and the login appears on
        /// every start with the user name prefilled. Ticking "Angemeldet bleiben" stores the
        /// password DPAPI-encrypted (token.dat) and skips the dialog next time.
        /// </summary>
        public bool StaySignedIn { get; set; }
    }

    public sealed class PostgresConfig
    {
        /// <summary>
        /// Server and database, normally without Username/Password: those come from the
        /// login. A string that does carry a password skips the login (admin, single user).
        /// </summary>
        public string ConnectionString { get; set; } = "";
    }

    public sealed class UiConfig
    {
        public int ThumbnailSize { get; set; } = 240;
    }

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Postgres.ConnectionString);

    public static string DefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FFXIVModOrganizer",
            "appsettings.json");

    /// <summary>
    /// Name of the embedded build configuration (appsettings.build.json, see the csproj).
    /// </summary>
    internal const string BuildResourceName = "ModOrganizer.appsettings.build.json";

    /// <summary>True when this exe carries an embedded build configuration.</summary>
    [JsonIgnore]
    public bool HasBuildDefaults { get; private set; }

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonDocumentOptions DocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Reads the local file and lays the embedded build configuration over it.
    ///
    /// Whatever the build file names wins: that is the point of it. A new release that
    /// points at a new server must not be outvoted by the old address still sitting in
    /// %LOCALAPPDATA% - otherwise every update means editing a JSON file on every PC.
    /// Everything the build file leaves out (login name, "Angemeldet bleiben", UI) stays
    /// local.
    /// </summary>
    public static AppConfig Load(string? path = null)
    {
        path ??= DefaultPath();

        var root = new JsonObject();
        if (File.Exists(path))
        {
            try { root = JsonNode.Parse(File.ReadAllText(path), documentOptions: DocOptions) as JsonObject ?? new(); }
            catch { root = new JsonObject(); }
        }

        var build = ReadBuildDefaults();
        if (build is not null) Merge(root, build);

        AppConfig cfg;
        try { cfg = root.Deserialize<AppConfig>(ReadOptions) ?? new AppConfig(); }
        catch { cfg = new AppConfig(); }

        cfg.HasBuildDefaults = build is not null;
        return cfg;
    }

    private static JsonObject? ReadBuildDefaults()
    {
        try
        {
            using var stream = typeof(AppConfig).Assembly.GetManifestResourceStream(BuildResourceName);
            if (stream is null) return null;

            if (JsonNode.Parse(stream, documentOptions: DocOptions) is not JsonObject build) return null;

            // Personal state never comes from the build, even if someone put it there.
            RemoveIgnoreCase(build, nameof(Auth));

            // The csproj refuses to embed a password; this is the second line. The exe is
            // downloadable by anyone, so a password in it would be public.
            if (GetIgnoreCase(build, nameof(Postgres)) is JsonObject pg
                && GetIgnoreCase(pg, nameof(PostgresConfig.ConnectionString)) is JsonValue v
                && v.TryGetValue<string>(out var cs))
            {
                var b = new Npgsql.NpgsqlConnectionStringBuilder(cs);
                if (!string.IsNullOrEmpty(b.Password))
                {
                    b.Remove("Password");
                    SetIgnoreCase(pg, nameof(PostgresConfig.ConnectionString), b.ConnectionString);
                }
            }

            return build;
        }
        catch
        {
            // A broken embedded file must not keep the app from starting with the local one.
            return null;
        }
    }

    /// <summary>Copies every value of <paramref name="source"/> into <paramref name="target"/>, recursing into objects.</summary>
    private static void Merge(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source.ToList())
        {
            if (value is JsonObject sourceChild && GetIgnoreCase(target, key) is JsonObject targetChild)
                Merge(targetChild, sourceChild);
            else
                SetIgnoreCase(target, key, value?.DeepClone());
        }
    }

    // Keys are matched without regard to case: the local file is written as "Postgres",
    // a hand-written build file may say "postgres", and two spellings side by side would
    // leave it to the deserializer which one wins.
    private static string? FindKey(JsonObject obj, string key) =>
        obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static JsonNode? GetIgnoreCase(JsonObject obj, string key) =>
        FindKey(obj, key) is { } k ? obj[k] : null;

    private static void SetIgnoreCase(JsonObject obj, string key, JsonNode? value)
    {
        if (FindKey(obj, key) is { } existing) obj.Remove(existing);
        obj[key] = value;
    }

    private static void RemoveIgnoreCase(JsonObject obj, string key)
    {
        if (FindKey(obj, key) is { } existing) obj.Remove(existing);
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(path, json);
    }
}
