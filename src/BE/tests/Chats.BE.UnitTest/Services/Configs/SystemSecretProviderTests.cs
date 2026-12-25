using Chats.BE.Services.Configs;
using Chats.BE.Services.Sessions;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Chats.BE.UnitTest.Services.Configs;

public sealed class SystemSecretProviderTests
{
    private sealed record Harness(IServiceScopeFactory ScopeFactory, ServiceProvider Provider)
    {
        public SystemSecretProvider CreateProvider(Dictionary<string, string?>? config = null)
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(config ?? [])
                .Build();
            return new SystemSecretProvider(ScopeFactory, configuration, NullLogger<SystemSecretProvider>.Instance);
        }
    }

    private static Harness CreateHarness()
    {
        string dbName = Guid.NewGuid().ToString("N");
        ServiceCollection services = new();
        services.AddDbContext<ChatsDB>(o => o.UseInMemoryDatabase(dbName));
        ServiceProvider sp = services.BuildServiceProvider();
        return new Harness(sp.GetRequiredService<IServiceScopeFactory>(), sp);
    }

    private static async Task<Config[]> GetConfigsAsync(Harness harness)
    {
        using IServiceScope scope = harness.ScopeFactory.CreateScope();
        ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();
        return await db.Configs.AsNoTracking().OrderBy(x => x.Key).ToArrayAsync();
    }

    [Fact]
    public async Task InitializeAsync_GeneratesAndPersistsSecrets_ReusedAcrossRestart()
    {
        Harness harness = CreateHarness();
        SystemSecretProvider first = harness.CreateProvider();

        await first.InitializeAsync();

        string encryptionKey = first.GetRequiredSecret(DBConfigKey.UrlEncryptionKey);
        string jwtSecret = first.GetRequiredSecret(DBConfigKey.JwtSecretKey);
        Assert.Equal(64, encryptionKey.Length);
        Assert.Equal(64, jwtSecret.Length);
        Assert.NotEqual(encryptionKey, jwtSecret);

        Config[] rows = await GetConfigsAsync(harness);
        Assert.Equal(2, rows.Length);
        Assert.Contains(rows, x => x.Key == DBConfigKey.UrlEncryptionKey && x.Value == encryptionKey);
        Assert.Contains(rows, x => x.Key == DBConfigKey.JwtSecretKey && x.Value == jwtSecret);

        // A new process / provider instance with the same database must reuse the stored secrets.
        SystemSecretProvider restarted = harness.CreateProvider();
        await restarted.InitializeAsync();
        Assert.Equal(encryptionKey, restarted.GetRequiredSecret(DBConfigKey.UrlEncryptionKey));
        Assert.Equal(jwtSecret, restarted.GetRequiredSecret(DBConfigKey.JwtSecretKey));
    }

    [Fact]
    public async Task InitializeAsync_SeedsSecretsFromLegacyConfiguration()
    {
        Harness harness = CreateHarness();
        SystemSecretProvider provider = harness.CreateProvider(new Dictionary<string, string?>
        {
            ["ENCRYPTION_PASSWORD"] = "legacy-custom-encryption-password",
            ["JwtSecretKey"] = "legacy-jwt-secret",
        });

        await provider.InitializeAsync();

        Assert.Equal("legacy-custom-encryption-password", provider.GetRequiredSecret(DBConfigKey.UrlEncryptionKey));
        Assert.Equal("legacy-jwt-secret", provider.GetRequiredSecret(DBConfigKey.JwtSecretKey));
    }

    [Fact]
    public async Task InitializeAsync_IgnoresLegacyPlaceholderEncryptionPassword()
    {
        Harness harness = CreateHarness();
        SystemSecretProvider provider = harness.CreateProvider(new Dictionary<string, string?>
        {
            ["ENCRYPTION_PASSWORD"] = SystemSecretProvider.LegacyPlaceholderEncryptionPassword,
        });

        await provider.InitializeAsync();

        string encryptionKey = provider.GetRequiredSecret(DBConfigKey.UrlEncryptionKey);
        Assert.NotEqual(SystemSecretProvider.LegacyPlaceholderEncryptionPassword, encryptionKey);
        Assert.Equal(64, encryptionKey.Length);
    }

    [Fact]
    public async Task InitializeAsync_PrefersStoredSecretOverLegacyConfiguration()
    {
        Harness harness = CreateHarness();
        using (IServiceScope scope = harness.ScopeFactory.CreateScope())
        {
            ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();
            db.Configs.Add(new Config { Key = DBConfigKey.UrlEncryptionKey, Value = "stored-secret" });
            await db.SaveChangesAsync();
        }

        SystemSecretProvider provider = harness.CreateProvider(new Dictionary<string, string?>
        {
            ["ENCRYPTION_PASSWORD"] = "legacy-secret",
        });

        await provider.InitializeAsync();

        Assert.Equal("stored-secret", provider.GetRequiredSecret(DBConfigKey.UrlEncryptionKey));
    }

    [Fact]
    public async Task UrlEncryptionFactory_AndJwtKeyManager_UseStoredSecrets()
    {
        Harness harness = CreateHarness();
        SystemSecretProvider provider = harness.CreateProvider();
        await provider.InitializeAsync();

        UrlEncryptionFactory factory = new(provider);
        IUrlEncryptionService encryption = factory.Create();
        string encrypted = encryption.Encrypt(42, EncryptionPurpose.FileId);
        Assert.Equal(42, encryption.DecryptAsInt32(encrypted, EncryptionPurpose.FileId));

        JwtKeyManager jwtKeyManager = new(provider);
        Assert.Equal(provider.GetRequiredSecret(DBConfigKey.JwtSecretKey), jwtKeyManager.GetOrCreateSecretKey());
    }

    [Fact]
    public void GetRequiredSecret_ThrowsBeforeInitialization()
    {
        SystemSecretProvider provider = CreateHarness().CreateProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredSecret(DBConfigKey.UrlEncryptionKey));
    }

    [Fact]
    public void ReservedConfigKeys_CannotBeManagedAsGlobalConfigs()
    {
        Assert.True(DBConfigKey.IsReserved(DBConfigKey.UrlEncryptionKey));
        Assert.True(DBConfigKey.IsReserved(DBConfigKey.JwtSecretKey));
        Assert.True(DBConfigKey.IsReserved(DBConfigKey.JwtSecretKey.ToUpperInvariant()));
        Assert.False(DBConfigKey.IsReserved(DBConfigKey.SiteInfo));
        Assert.False(DBConfigKey.IsReserved(null));
    }
}
