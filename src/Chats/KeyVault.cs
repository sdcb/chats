using System.Security.Cryptography;
using System.Text;

namespace Chats;

sealed class KeyVault
{
    public const string FileName = "workspace.key";
    readonly byte[] master;
    readonly bool external;
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(master));

    public KeyVault(string? folder = null, bool required = false)
    {
        var value = Environment.GetEnvironmentVariable("CHATS_MASTER_KEY");
        external = !string.IsNullOrEmpty(value);
        if (external) master = Convert.FromBase64String(value!);
        else if (folder != null && File.Exists(Path.Combine(folder, FileName)))
            master = File.ReadAllBytes(Path.Combine(folder, FileName));
        else if (required) throw new InvalidDataException("Restore workspace.key or supply CHATS_MASTER_KEY.");
        else master = RandomNumberGenerator.GetBytes(32);
        if (master.Length != 32) throw new InvalidDataException("Expected a 32-byte master key.");
    }

    public void Save(string folder)
    {
        if (external) return;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(Path.Combine(folder, FileName), options);
        file.Write(master);
        file.Flush(true);
    }

    public string Protect(string secret, long user, string digest)
    {
        byte[] plain = Encoding.UTF8.GetBytes(secret);
        var data = new byte[28 + plain.Length];
        RandomNumberGenerator.Fill(data.AsSpan(0, 12));
        using var aes = new AesGcm(master, 16);
        aes.Encrypt(data.AsSpan(0, 12), plain, data.AsSpan(28), data.AsSpan(12, 16), Binding(user, digest));
        return Convert.ToBase64String(data);
    }

    public string Reveal(string encrypted, long user, string digest)
    {
        byte[] data = Convert.FromBase64String(encrypted);
        var result = new byte[data.Length - 28];
        using var aes = new AesGcm(master, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), result, Binding(user, digest));
        return Encoding.UTF8.GetString(result);
    }

    static byte[] Binding(long user, string digest) => Encoding.UTF8.GetBytes(FormattableString.Invariant($"chats-key-v1/{user}/{digest}"));
}
