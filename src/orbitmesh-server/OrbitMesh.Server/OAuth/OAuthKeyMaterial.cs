using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace OrbitMesh.Server.OAuth;

/// <summary>
/// The keys the authorization server signs and encrypts its tokens with. They live in <c>data/</c>, the folder that is
/// neither backed up nor part of an update: losing them only makes every token invalid, and every client simply asks
/// for a new one (an Edge signs a fresh assertion with its own key; a person signs in again).
/// </summary>
public sealed class OAuthKeyMaterial
{
    private OAuthKeyMaterial(string dataDirectory, RsaSecurityKey signingKey, SymmetricSecurityKey encryptionKey)
    {
        DataDirectory = dataDirectory;
        SigningKey = signingKey;
        EncryptionKey = encryptionKey;
    }

    public string DataDirectory { get; }

    public RsaSecurityKey SigningKey { get; }

    public SymmetricSecurityKey EncryptionKey { get; }

    public static OAuthKeyMaterial Load(string contentRoot)
    {
        var directory = Path.Combine(contentRoot, "data");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var rsa = RSA.Create(2048);
        var signingPath = Path.Combine(directory, "signing.pem");
        if (File.Exists(signingPath))
        {
            rsa.ImportFromPem(File.ReadAllText(signingPath));
        }
        else
        {
            WritePrivate(signingPath, rsa.ExportPkcs8PrivateKeyPem());
        }

        var encryptionPath = Path.Combine(directory, "encryption.key");
        byte[] encryption;
        if (File.Exists(encryptionPath))
        {
            encryption = Convert.FromBase64String(File.ReadAllText(encryptionPath).Trim());
        }
        else
        {
            encryption = RandomNumberGenerator.GetBytes(32);
            WritePrivate(encryptionPath, Convert.ToBase64String(encryption));
        }

        var thumbprint = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];
        return new OAuthKeyMaterial(directory, new RsaSecurityKey(rsa) { KeyId = thumbprint }, new SymmetricSecurityKey(encryption));
    }

    // Created readable by the service account only (mode 600) - the permission is set when the file is created, so there is
    // no moment when it is readable by anyone else.
    private static void WritePrivate(string path, string content)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }
}
