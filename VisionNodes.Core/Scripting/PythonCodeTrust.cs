using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// Which Python code the user has approved to run: a list of SHA-256 hashes of the code, kept in a file of the user's
/// profile. Code that is not on the list does not run - the protection against a shared project (or template, or
/// clipboard content) that carries code the user never looked at, like macros in office documents.
/// </summary>
/// <remarks>
/// <para>
/// By HASH, not by node or project: any change of the code - one character - makes it unknown again, so a project
/// edited by somebody else after the approval needs a new one. Line endings are normalised first (a file saved on
/// another system is the same code).
/// </para>
/// <para>
/// A damaged list is treated as empty: nothing is trusted, the user is asked again - the safe direction. Writes go
/// to a temporary file first and replace the list in one step, so a crash never leaves half a list.
/// </para>
/// <para>Thread-safe: batch workers check trust in parallel.</para>
/// </remarks>
public sealed class PythonCodeTrust
{
    private readonly string _file;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _trusted;

    /// <param name="file">The list's file, e.g. %AppData%/VisionNodes/trusted-python-code.json.</param>
    public PythonCodeTrust(string file)
    {
        _file = file;
        _trusted = Load(file, out string? problem);
        LoadProblem = problem;
    }

    /// <summary>Why the stored list could not be read (it is then empty), or null.</summary>
    public string? LoadProblem { get; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _trusted.Count;
            }
        }
    }

    /// <summary>The identity of a piece of code: SHA-256 (hex) of its text with \n line endings.</summary>
    public static string Hash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code.ReplaceLineEndings("\n"))));

    public bool IsTrusted(string code)
    {
        string hash = Hash(code);
        lock (_gate)
        {
            return _trusted.ContainsKey(hash);
        }
    }

    /// <summary>The user approved this code (reviewed it, or typed it themselves). Saved at once.</summary>
    /// <exception cref="IOException">The list cannot be written.</exception>
    public void Trust(string code)
    {
        lock (_gate)
        {
            if (_trusted.TryAdd(Hash(code), DateTime.UtcNow))
            {
                Save();
            }
        }
    }

    /// <summary>The approval is withdrawn: the code will not run until approved again.</summary>
    public void Revoke(string code)
    {
        lock (_gate)
        {
            if (_trusted.Remove(Hash(code)))
            {
                Save();
            }
        }
    }

    /// <summary>Every approval is withdrawn: no Python code runs until it is approved again.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _trusted.Clear();
            Save();
        }
    }

    private sealed record StoredEntry(string Sha256, DateTime TrustedAt);

    private sealed record StoredList(int Version, List<StoredEntry> Trusted);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static Dictionary<string, DateTime> Load(string file, out string? problem)
    {
        problem = null;
        var trusted = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        if (!File.Exists(file))
        {
            return trusted;
        }
        try
        {
            StoredList? list = JsonSerializer.Deserialize<StoredList>(File.ReadAllText(file), Json);
            foreach (StoredEntry entry in list?.Trusted ?? [])
            {
                // Only well-formed hashes: a hand-edited or damaged entry never matches anything by accident.
                if (entry.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit))
                {
                    trusted[hash.ToLowerInvariant()] = entry.TrustedAt;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = $"The list of approved Python code ({file}) could not be read: {ex.Message}. Nothing is trusted until code is approved again.";
            trusted.Clear();
        }
        return trusted;
    }

    private void Save()
    {
        var list = new StoredList(1, _trusted.Select(p => new StoredEntry(p.Key, p.Value)).OrderBy(e => e.TrustedAt).ToList());
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        string temporary = _file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(list, Json));
        File.Move(temporary, _file, overwrite: true); // one step: the old list or the new one, never half
    }
}
