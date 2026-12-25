using Chats.BE.Services.Configs;

namespace Chats.BE.Services.UrlEncryption;

public class UrlEncryptionFactory(SystemSecretProvider secretProvider)
{
    public IUrlEncryptionService Create()
    {
        string key = secretProvider.GetRequiredSecret(DBConfigKey.UrlEncryptionKey);
        return new UrlEncryptionService(key);
    }
}
