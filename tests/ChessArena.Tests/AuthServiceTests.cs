namespace ChessArena.Tests;

using System.Security.Cryptography;
using System.Text;
using ChessArena.Api;
using ChessArena.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

public class AuthServiceTests
{
    private const string Secret = "unit-test-secret-at-least-32-bytes-long!";

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "ChessArena.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static AuthService CreateAuth()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Secret"] = Secret })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(config);
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment());
        services.AddSingleton<AuthService>();
        return services.BuildServiceProvider().GetRequiredService<AuthService>();
    }

    [Fact]
    public void HashPassword_VerifyPassword_AcceptsCorrectAndRejectsWrong()
    {
        var auth = CreateAuth();
        var player = new PlayerEntity { Id = Guid.NewGuid(), Name = "Alice" };

        string hash = auth.HashPassword(player, "correct-horse");
        player.PasswordHash = hash;

        Assert.True(auth.VerifyPassword(player, "correct-horse"));
        Assert.False(auth.VerifyPassword(player, "wrong-password"));
        Assert.False(auth.VerifyPassword(new PlayerEntity { Id = Guid.NewGuid(), Name = "Bob" }, "correct-horse"));
    }

    [Fact]
    public void CreateToken_ValidateToken_RoundtripsAndRejectsTamperedOrMalformed()
    {
        var auth = CreateAuth();
        Guid id = Guid.NewGuid();

        string token = auth.CreateToken(id, "Alice");
        var validated = auth.ValidateToken(token);
        Assert.Equal((id, "Alice"), validated);

        string[] parts = token.Split('.');
        string tamperedPayload = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{id}|Mallory|{DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()}")
        );
        Assert.Throws<UnauthorizedAccessException>(() => auth.ValidateToken($"{tamperedPayload}.{parts[1]}"));
        Assert.Throws<UnauthorizedAccessException>(() => auth.ValidateToken("not-a-token"));
        Assert.Throws<UnauthorizedAccessException>(() => auth.ValidateToken($"{parts[0]}.not-base64!"));
    }

    [Fact]
    public void ValidateToken_ExpiredToken_IsRejected()
    {
        var auth = CreateAuth();
        Guid id = Guid.NewGuid();
        string payload = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{id}|Alice|{DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()}")
        );
        string sig = Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(payload))
        );

        Assert.Throws<UnauthorizedAccessException>(() => auth.ValidateToken($"{payload}.{sig}"));
    }
}
