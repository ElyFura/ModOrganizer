using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ModOrganizer.App.Services;

/// <summary>
/// Persists the Postgres login (user + password) DPAPI-encrypted under the current Windows
/// user, for "Angemeldet bleiben". Only this Windows account on this PC can decrypt it.
/// </summary>
public sealed class TokenStore
{
    // Format marker. Files from the Supabase era held "access\nrefresh" and must not be
    // mistaken for a user name and password.
    private const string Marker = "pg1";

    private readonly string _path;

    public TokenStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FFXIVModOrganizer", "token.dat");
    }

    public void Save(string user, string password)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var bytes = Encoding.UTF8.GetBytes($"{Marker}\n{user}\n{password}");
        var protect = ProtectedData.Protect(bytes, optionalEntropy: null, scope: DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_path, protect);
    }

    public (string? User, string? Password) TryLoad()
    {
        if (!File.Exists(_path)) return (null, null);
        try
        {
            var protect = File.ReadAllBytes(_path);
            var bytes = ProtectedData.Unprotect(protect, optionalEntropy: null, scope: DataProtectionScope.CurrentUser);
            var parts = Encoding.UTF8.GetString(bytes).Split('\n', 3);
            if (parts.Length != 3 || parts[0] != Marker)
            {
                Clear();
                return (null, null);
            }
            return (parts[1], parts[2]);
        }
        catch
        {
            Clear();
            return (null, null);
        }
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }
}
