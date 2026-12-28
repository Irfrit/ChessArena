namespace ChessArena.Api;

using System.Security.Cryptography;
using System.Text;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.Identity;

// PBKDF2 password hashing and stateless HMAC-SHA256 bearer tokens.
public sealed class AuthService
{
    private readonly PasswordHasher<PlayerEntity> _hasher = new();
    private readonly byte[] _secret;

    public AuthService(IConfiguration config, IHostEnvironment environment)
    {
        string? secret = config["Auth:Secret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    "Auth:Secret must be configured outside the Development environment."
                );
            }
            secret = "chessarena-dev-secret-change-in-prod-32bytes!";
        }
        _secret = Encoding.UTF8.GetBytes(secret);
    }

    public string HashPassword(PlayerEntity player, string password)
    {
        return _hasher.HashPassword(player, password);
    }

    public bool VerifyPassword(PlayerEntity player, string password)
    {
        if (player.PasswordHash is null)
        {
            return false;
        }
        if (
            _hasher.VerifyHashedPassword(player, player.PasswordHash, password)
            == PasswordVerificationResult.Failed
        )
        {
            return false;
        }
        return true;
    }

    public string CreateToken(Guid playerId, string name)
    {
        long exp = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{playerId}|{name}|{exp}"));
        string sig = Convert.ToBase64String(
            HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(payload))
        );
        return $"{payload}.{sig}";
    }

    public (Guid PlayerId, string Name)? ValidateToken(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2)
        {
            throw new UnauthorizedAccessException("Invalid token format.");
        }
        var payload = parts[0];
        var sig = parts[1];

        byte[] expectedBytes = HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(payload));
        byte[] actualBytes;
        try
        {
            actualBytes = Convert.FromBase64String(sig);
        }
        catch (FormatException)
        {
            throw new UnauthorizedAccessException("Invalid token signature.");
        }

        // Constant-time compare prevents timing attacks on the HMAC signature.
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new UnauthorizedAccessException("Invalid token signature.");
        }
        var payloadParts = Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Split('|');
        if (payloadParts.Length != 3)
            throw new UnauthorizedAccessException("Invalid token payload.");

        var playerId = Guid.Parse(payloadParts[0]);
        var name = payloadParts[1];
        var exp = long.Parse(payloadParts[2]);
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp)
            throw new UnauthorizedAccessException("Token expired.");

        return (playerId, name);
    }
}
