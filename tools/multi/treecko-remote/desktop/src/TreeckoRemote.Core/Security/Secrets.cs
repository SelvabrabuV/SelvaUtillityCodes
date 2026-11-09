using System.Security.Cryptography;

namespace TreeckoRemote.Core.Security;

/// <summary>
/// Stores secrets such as LLM API keys and the Treecko shared secret.
/// The Windows implementation encrypts with DPAPI (current user scope).
/// Secrets are write-only from the API: callers can set or clear them and ask whether
/// one exists, but no endpoint returns a secret value.
/// </summary>
public interface ISecretStore
{
    string? Get(string name);
    void Set(string name, string? value);
    bool Has(string name);
}

public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string? Get(string name) { lock (_gate) return _values.GetValueOrDefault(name); }

    public void Set(string name, string? value)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(value)) _values.Remove(name);
            else _values[name] = value;
        }
    }

    public bool Has(string name) { lock (_gate) return _values.ContainsKey(name); }
}

public static class SecretNames
{
    public const string OpenAiKey = "ai.openai.apiKey";
    public const string AnthropicKey = "ai.anthropic.apiKey";
    public const string GeminiKey = "ai.gemini.apiKey";
    public const string TreeckoPlannerToken = "ai.treecko.token";
    public const string TreeckoSharedSecret = "treecko.sharedSecret";

    public static string ForProvider(string provider) => provider switch
    {
        "openai" => OpenAiKey,
        "anthropic" => AnthropicKey,
        "gemini" => GeminiKey,
        "treecko" => TreeckoPlannerToken,
        _ => throw new ArgumentException("Unknown provider.", nameof(provider)),
    };
}

public static class RandomIds
{
    /// <summary>URL-safe random identifier with the given number of random bytes.</summary>
    public static string New(int bytes = 16) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Base64Url(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string s)
    {
        string b = s.Replace('-', '+').Replace('_', '/');
        b = b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=');
        return Convert.FromBase64String(b);
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
