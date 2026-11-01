using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitMesh.Edge.Security;

/// <summary>
/// The key pair an Edge proves itself with. The private key is created on first start and never leaves this folder (file
/// <c>edge-key.pem</c>, readable by the service account only); the Server is given the public half when the Edge is approved.
/// There is no shared secret anywhere: what the Server holds cannot be used to pose as this Edge.
/// </summary>
public sealed class EdgeIdentityKey : IDisposable
{
    private const string FileName = "edge-key.pem";

    private readonly RSA rsa;

    private EdgeIdentityKey(RSA rsa)
    {
        this.rsa = rsa;
        var parameters = rsa.ExportParameters(false);
        KeyId = Base64Url.EncodeToString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];
        PublicJwk = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["alg"] = "RS256",
            ["kid"] = KeyId,
            ["n"] = Base64Url.EncodeToString(parameters.Modulus!),
            ["e"] = Base64Url.EncodeToString(parameters.Exponent!)
        });
    }

    public string KeyId { get; }

    /// <summary>The public key as a JSON Web Key: what an enrollment request carries and the Server records.</summary>
    public string PublicJwk { get; }

    public static EdgeIdentityKey GetOrCreate(string directory)
    {
        var path = Path.Combine(directory, FileName);
        var rsa = RSA.Create(2048);
        if (File.Exists(path))
        {
            rsa.ImportFromPem(File.ReadAllText(path));
        }
        else
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(path, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(rsa.ExportPkcs8PrivateKeyPem());
            }
        }
        return new EdgeIdentityKey(rsa);
    }

    /// <summary>A client assertion (RFC 7523): a short JWT, signed with the private key, that says "I am <paramref name="clientId"/>"
    /// to the authorization server named by <paramref name="audience"/>. Valid for two minutes.</summary>
    public string CreateClientAssertion(string clientId, string audience)
    {
        var now = DateTimeOffset.UtcNow;
        var header = JsonSerializer.Serialize(new Dictionary<string, string> { ["alg"] = "RS256", ["typ"] = "client-authentication+jwt", ["kid"] = KeyId });
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["aud"] = audience,
            ["jti"] = Guid.NewGuid().ToString(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(2).ToUnixTimeSeconds()
        });
        var signingInput = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header)) + "." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload));
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signingInput + "." + Base64Url.EncodeToString(signature);
    }

    public void Dispose() => rsa.Dispose();
}
