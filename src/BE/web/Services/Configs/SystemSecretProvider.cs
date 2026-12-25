using Chats.DB;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace Chats.BE.Services.Configs;

/// <summary>
/// Loads system secrets (URL encryption key, JWT signing key) from the database Config table once at startup,
/// generating high-entropy random values on first run and reusing them across restarts.
/// </summary>
public sealed class SystemSecretProvider(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<SystemSecretProvider> logger)
{
    public const string LegacyPlaceholderEncryptionPassword = "this is used for encrypt auto increment int id, please set as a random string.";

    private const string SecretDescription = "Auto-generated system secret";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await GetOrCreateAsync(DBConfigKey.UrlEncryptionKey, GetLegacyEncryptionPassword, cancellationToken);
        await GetOrCreateAsync(DBConfigKey.JwtSecretKey, GetLegacyJwtSecret, cancellationToken);
    }

    public string GetRequiredSecret(string key)
    {
        if (_secrets.TryGetValue(key, out string? value))
        {
            return value;
        }

        throw new InvalidOperationException($"System secret '{key}' is not initialized. Call {nameof(InitializeAsync)} during startup.");
    }

    private async Task<string> GetOrCreateAsync(string key, Func<string?> legacySeedResolver, CancellationToken cancellationToken)
    {
        if (_secrets.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_secrets.TryGetValue(key, out cached))
            {
                return cached;
            }

            using IServiceScope scope = scopeFactory.CreateScope();
            ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();
            Config? config = await db.Configs.SingleOrDefaultAsync(x => x.Key == key, cancellationToken);
            if (config != null && !string.IsNullOrWhiteSpace(config.Value))
            {
                _secrets[key] = config.Value;
                return config.Value;
            }

            string? legacySeed = legacySeedResolver();
            string value = !string.IsNullOrWhiteSpace(legacySeed) ? legacySeed : GenerateSecret();

            if (config == null)
            {
                db.Configs.Add(new Config
                {
                    Key = key,
                    Value = value,
                    Description = SecretDescription,
                });
            }
            else
            {
                config.Value = value;
                config.Description ??= SecretDescription;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another instance won the first-run insert race on the unique Config key: use its value.
                db.ChangeTracker.Clear();
                string? existing = await db.Configs.AsNoTracking()
                    .Where(x => x.Key == key)
                    .Select(x => x.Value)
                    .SingleOrDefaultAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(existing))
                {
                    throw;
                }

                logger.LogInformation("Loaded system secret {SecretKey} created concurrently by another instance.", key);
                _secrets[key] = existing;
                return existing;
            }

            logger.LogInformation("Stored new system secret {SecretKey} in database.", key);
            _secrets[key] = value;
            return value;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? GetLegacyEncryptionPassword()
    {
        string? legacy = configuration["ENCRYPTION_PASSWORD"];
        if (string.IsNullOrWhiteSpace(legacy))
        {
            return null;
        }

        if (string.Equals(legacy.Trim(), LegacyPlaceholderEncryptionPassword, StringComparison.Ordinal))
        {
            logger.LogWarning("Ignoring legacy placeholder ENCRYPTION_PASSWORD; generating a random encryption key stored in the database.");
            return null;
        }

        logger.LogInformation("Seeding database encryption key from legacy ENCRYPTION_PASSWORD configuration.");
        return legacy;
    }

    private string? GetLegacyJwtSecret()
    {
        string? legacy = configuration["JwtSecretKey"];
        if (string.IsNullOrWhiteSpace(legacy))
        {
            return null;
        }

        logger.LogInformation("Seeding database JWT secret from legacy JwtSecretKey configuration.");
        return legacy;
    }

    private static string GenerateSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
