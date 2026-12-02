using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DeskRAG.Api.Data;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DeskRAG.Api.Auth;

public sealed record IssuedToken(string AccessToken, DateTimeOffset ExpiresAt, Caller Caller);

/// <summary>
/// Signing key for locally issued tokens: the configured <c>Auth:SigningKey</c>, or a random key generated once
/// and kept next to the database so sessions survive restarts.
/// </summary>
public sealed class SigningKeyProvider
{
    public SigningKeyProvider(IOptions<AuthOptions> options, SqliteConnectionFactory database, ILogger<SigningKeyProvider> logger)
    {
        var configured = options.Value.SigningKey;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (configured.Length < 32)
                throw new InvalidOperationException("Auth:SigningKey must be at least 32 characters.");
            Key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configured));
            return;
        }

        var path = Path.Combine(Path.GetDirectoryName(database.DatabasePath)!, "deskrag-signing.key");
        byte[] bytes;
        if (File.Exists(path) && TryRead(path, out var existing))
        {
            bytes = existing;
        }
        else
        {
            bytes = RandomNumberGenerator.GetBytes(64);
            File.WriteAllText(path, Convert.ToBase64String(bytes));
            logger.LogInformation("Generated a token signing key at {Path}. Set Auth:SigningKey to share one across instances.", path);
        }
        Key = new SymmetricSecurityKey(bytes);
    }

    public SymmetricSecurityKey Key { get; }

    private static bool TryRead(string path, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromBase64String(File.ReadAllText(path).Trim());
            return bytes.Length >= 32;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }
}

public sealed class TokenService(SigningKeyProvider keys, IOptions<AuthOptions> options, TimeProvider clock)
{
    public IssuedToken Issue(string subject, string displayName, string role)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(Math.Clamp(o.TokenLifetimeMinutes, 5, 7 * 24 * 60));
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", subject),
                new Claim("name", displayName),
                new Claim(o.RoleClaim, role),
            ]),
            SigningCredentials = new SigningCredentials(keys.Key, SecurityAlgorithms.HmacSha256),
        });
        return new IssuedToken(token, expires, new Caller(subject, displayName, role, true));
    }
}
