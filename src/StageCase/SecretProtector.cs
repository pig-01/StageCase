using System.Security.Cryptography;

namespace StageCase;

/// <summary>
/// 本機密碼保護：AES-256-GCM 加密，隨機金鑰存放在資料目錄旁的受限檔案。
/// 這是 at-rest 本機保護（避免 SQLite 檔案被直接讀出明文），不是保險箱：
/// 能讀取金鑰檔的人仍可解密，請妥善保護資料目錄。
/// </summary>
public sealed class SecretProtector
{
    private readonly byte[] _key;
    public string KeyPath { get; }

    public SecretProtector(string keyPath)
    {
        KeyPath = keyPath;
        Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
        if (File.Exists(keyPath))
        {
            try { _key = Convert.FromBase64String(File.ReadAllText(keyPath).Trim()); }
            catch { throw new InvalidOperationException($"StageCase 金鑰檔損毀，無法解密已儲存的密碼：{keyPath}。請還原金鑰檔，或刪除金鑰檔後重新輸入所有帳號密碼。"); }
            if (_key.Length != 32)
                throw new InvalidOperationException($"StageCase 金鑰檔格式不正確，無法解密已儲存的密碼：{keyPath}。請還原金鑰檔，或刪除金鑰檔後重新輸入所有帳號密碼。");
        }
        else
        {
            _key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(keyPath, Convert.ToBase64String(_key));
            try
            {
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(keyPath, FileAttributes.Hidden);
                else
                    File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { /* 權限設定失敗不阻擋使用，README 已提醒保護資料目錄 */ }
        }
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = System.Text.Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var blob = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, blob, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, blob, nonce.Length + tag.Length, cipher.Length);
        return "v1:" + Convert.ToBase64String(blob);
    }

    public string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        try
        {
            if (!stored.StartsWith("v1:")) throw new FormatException("unknown format");
            var blob = Convert.FromBase64String(stored[3..]);
            var nonce = blob[..12];
            var tag = blob[12..28];
            var cipher = blob[28..];
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return System.Text.Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"無法解密已儲存的密碼（金鑰檔可能遺失或不相符：{KeyPath}）。請還原金鑰檔，或到 Spaces 重新輸入該帳號密碼。", ex);
        }
    }
}
