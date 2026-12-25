using Chats.BE.Services.Configs;

namespace Chats.BE.Services.Sessions;

public class JwtKeyManager(SystemSecretProvider secretProvider)
{
    public string GetOrCreateSecretKey() => secretProvider.GetRequiredSecret(DBConfigKey.JwtSecretKey);
}
