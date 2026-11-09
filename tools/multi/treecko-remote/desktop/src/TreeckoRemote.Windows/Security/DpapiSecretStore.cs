using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Windows.Security;

/// <summary>
/// Secrets encrypted with DPAPI for the current Windows user, in one file. Another user, or
/// the same file copied to another PC, cannot decrypt it.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TreeckoRemote.Secrets.v1");
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, string> _values;

    public DpapiSecretStore(string path)
    {
        _path = path;
        _values = Load();
    }

    public string? Get(string name) { lock (_gate) return _values.GetValueOrDefault(name); }

    public bool Has(string name) { lock (_gate) return _values.ContainsKey(name); }

    public void Set(string name, string? value)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(value)) _values.Remove(name);
            else _values[name] = value;
            Save();
        }
    }

    private Dictionary<string, string> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new();
        }
        catch (CryptographicException)
        {
            // Unreadable (different user or corrupted). Start empty rather than crash; keys must be re-entered.
            return new();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var cipher = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_values), Entropy, DataProtectionScope.CurrentUser);
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, cipher);
        File.Move(tmp, _path, overwrite: true);
    }
}
