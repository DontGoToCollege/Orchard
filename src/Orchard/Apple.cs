using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orchard;

/// <summary>
/// The owner's paid Apple developer account, reached through an App Store Connect API key: Apple's official way in for tools.
/// With it the cloud Mac signs the iPhone app itself, so installing needs no Apple ID sign-in on this PC.
/// </summary>
public sealed class Apple
{
    public string IssuerId { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string TeamId { get; set; } = "";
    // The .p8 key, encrypted for this Windows user only.
    public string Key { get; set; } = "";

    static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Orchard", "apple.json");
    static readonly HttpClient http = new() { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };

    // Never saved: only the encrypted Key is.
    [System.Text.Json.Serialization.JsonIgnore]
    public string P8 => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Key), null, DataProtectionScope.CurrentUser));

    public static Apple? Load() => File.Exists(File_) ? JsonSerializer.Deserialize<Apple>(File.ReadAllText(File_)) : null;

    public static void Forget() => File.Delete(File_);

    /// <summary>Checks the key with Apple before keeping it. Returns null when it works, else what Apple said.</summary>
    public static async Task<string?> Save(string issuer, string keyId, string team, string p8)
    {
        var a = new Apple
        {
            IssuerId = issuer, KeyId = keyId, TeamId = team,
            Key = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(p8), null, DataProtectionScope.CurrentUser)),
        };
        using var r = await a.Send(HttpMethod.Get, "devices?limit=1");
        if (!r.IsSuccessStatusCode) return $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}";
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, JsonSerializer.Serialize(a));
        return null;
    }

    /// <summary>The short-lived signed pass (a JWT) that Apple's API asks for, made from the key.</summary>
    public static string Token(string issuer, string keyId, string p8)
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var ec = ECDsa.Create();
        ec.ImportFromPem(p8);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var head = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", kid = keyId, typ = "JWT" }));
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, iat = now, exp = now + 600, aud = "appstoreconnect-v1" }));
        // .NET signs in the fixed-size form JWT wants.
        return $"{head}.{body}.{B64(ec.SignData(Encoding.ASCII.GetBytes($"{head}.{body}"), HashAlgorithmName.SHA256))}";
    }

    Task<HttpResponseMessage> Send(HttpMethod method, string path, object? json = null)
    {
        var m = new HttpRequestMessage(method, path);
        m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(IssuerId, KeyId, P8));
        if (json != null) m.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        return http.SendAsync(m);
    }

    /// <summary>Adds the iPhone to the account's devices. True when it's new (the next build's profile is the first to include it).</summary>
    public async Task<bool> Register(string udid, string name)
    {
        using var r = await Send(HttpMethod.Post, "devices", new { data = new { type = "devices", attributes = new { name, platform = "IOS", udid } } });
        if (r.StatusCode == HttpStatusCode.Conflict) return false;
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Apple didn't register the iPhone ({(int)r.StatusCode}): {await r.Content.ReadAsStringAsync()}");
        return true;
    }

    /// <summary>Gives the app's GitHub page the key as secrets, which only its cloud builds can read.</summary>
    public async Task SetSecrets(string dir)
    {
        foreach (var (name, value) in new[] { ("ASC_KEY", P8), ("ASC_KEY_ID", KeyId), ("ASC_ISSUER_ID", IssuerId), ("TEAM_ID", TeamId) })
        {
            // Sent through gh's input, never on a command line.
            var psi = new System.Diagnostics.ProcessStartInfo("gh", $"secret set {name}")
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            await p.StandardInput.WriteAsync(value);
            p.StandardInput.Close();
            var err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new InvalidOperationException($"GitHub didn't take the {name} secret: {err.Trim()}");
        }
    }
}
