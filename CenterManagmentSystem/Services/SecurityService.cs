using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace CenterManagmentSystem.Services;

public interface ISecurityService
{
    string Encrypt(string plainText);
    string Decrypt(string cipherText);
    string Normalize(string text);
    bool IsEncrypted(string text);
    /// <summary>يولد مفتاح تشفير 256-بت فريد وآمن ومحمي بواسطة DPAPI ومربوط بالجهاز لتشفير قاعدة بيانات SQLite (SQLCipher)</summary>
    string GetLocalDatabaseKey();
}

public class SecurityService : ISecurityService
{
    private byte[]? _key;
    private byte[]? _iv;
    
    // Legacy key for backward compatibility
    private const string LEGACY_KEY_STRING = "CenterMgmtSystem_2026_SecureKey!"; 
    private readonly byte[] _legacyKey;
    private readonly byte[] _legacyIv;

    private readonly string _keyFilePath;

    public SecurityService()
    {
        _legacyKey = Encoding.UTF8.GetBytes(LEGACY_KEY_STRING.Substring(0, 32));
        _legacyIv = Encoding.UTF8.GetBytes(LEGACY_KEY_STRING.Substring(0, 16));

        var folder = Environment.SpecialFolder.LocalApplicationData;
        var path = Path.Combine(Environment.GetFolderPath(folder), "AlBayanTrainingSystem");
        Directory.CreateDirectory(path);
        _keyFilePath = Path.Combine(path, "system.key");

        InitializeKey();
    }

    private void InitializeKey()
    {
        try
        {
            if (File.Exists(_keyFilePath))
            {
                var protectedData = File.ReadAllBytes(_keyFilePath);
                byte[]? raw = null;
                
                // Strategy 1: Try with MachineName entropy (Current stable version)
                try
                {
                    var entropy = Encoding.UTF8.GetBytes(Environment.MachineName);
                    raw = ProtectedData.Unprotect(protectedData, entropy, DataProtectionScope.LocalMachine);
                }
                catch
                {
                    // Strategy 2: Try without entropy (Older versions or machine rename)
                    try 
                    {
                        raw = ProtectedData.Unprotect(protectedData, null, DataProtectionScope.LocalMachine);
                    }
                    catch { /* Both failed */ }
                }

                if (raw != null && raw.Length >= 48)
                {
                    _key = new byte[32];
                    _iv = new byte[16];
                    Buffer.BlockCopy(raw, 0, _key, 0, 32);
                    Buffer.BlockCopy(raw, 32, _iv, 0, 16);
                    return;
                }
            }
            
            // If file doesn't exist or unprotect failed, generate or fallback
            if (!File.Exists(_keyFilePath))
            {
                GenerateNewKey();
            }
            else
            {
                Log.Warning("SecurityService: Could not unprotect existing key file. Falling back to legacy key.");
                _key = _legacyKey;
                _iv = _legacyIv;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SecurityService: Global initialization failure.");
            _key = _legacyKey;
            _iv = _legacyIv;
        }
    }

    private void GenerateNewKey()
    {
        _key = new byte[32];
        _iv = new byte[16];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(_key);
            rng.GetBytes(_iv);
        }

        var raw = new byte[48];
        Buffer.BlockCopy(_key, 0, raw, 0, 32);
        Buffer.BlockCopy(_iv, 0, raw, 32, 16);

        // Save without entropy for maximum stability across machine changes (rely on LocalMachine scope only)
        var protectedData = ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine);
        File.WriteAllBytes(_keyFilePath, protectedData);
        Log.Information("SecurityService: Generated new stable unique machine key.");
    }

    public string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return plainText;
        var trimmed = plainText.Trim(); // Professional trimming to avoid leading/trailing garbage

        try
        {
            using var aes = Aes.Create();
            aes.Key = _key!;
            aes.IV = _iv!;

            var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);

            using var ms = new MemoryStream();
            using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
            {
                using (var sw = new StreamWriter(cs))
                {
                    sw.Write(trimmed);
                }
            }

            return Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Encryption failed");
            return trimmed;
        }
    }

    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText)) return string.Empty;
        
        var trimmed = cipherText.Trim(); // CRITICAL: DB might have padded spaces breaking Base64
        if (!IsBase64String(trimmed)) return trimmed;

        // Strategy: First try the current machine key
        try
        {
            return InternalDecrypt(trimmed, _key!, _iv!);
        }
        catch
        {
            // If failed, try the legacy hardcoded key for backward compatibility
            try
            {
                var decrypted = InternalDecrypt(trimmed, _legacyKey, _legacyIv);
                
                // BACKWARD COMPATIBILITY: If we successfully decrypted using legacy, 
                // we'll return it, but on next save it should be updated to the new key.
                return decrypted;
            }
            catch
            {
                // If decryption fails, return the original text instead of garbage or markers.
                // This handles cases where data might not be encrypted or key is missing.
                return trimmed;
            }
        }
    }

    private string InternalDecrypt(string cipherText, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;

        var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);

        using var ms = new MemoryStream(Convert.FromBase64String(cipherText));
        using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
        using var sr = new StreamReader(cs);

        return sr.ReadToEnd();
    }

    public string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        // Arabic Normalization Logic
        string n = text.Trim();
        string[] diacritics = { "\u064B", "\u064C", "\u064D", "\u064E", "\u064F", "\u0650", "\u0651", "\u0652", "\u0640" };
        foreach (var d in diacritics) n = n.Replace(d, "");

        return n.Replace("أ", "ا")
                .Replace("إ", "ا")
                .Replace("آ", "ا")
                .Replace("ة", "ه")
                .Replace("ى", "ي")
                .Replace(" ", ""); 
    }

    public bool IsEncrypted(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length < 16) return false;
        if (!IsBase64String(text)) return false;

        try
        {
            // Try current key
            InternalDecrypt(text, _key!, _iv!);
            return true;
        }
        catch
        {
            try
            {
                // Try legacy key
                InternalDecrypt(text, _legacyKey, _legacyIv);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private bool IsBase64String(string base64)
    {
        if (string.IsNullOrEmpty(base64) || base64.Length < 10 || base64.Length % 4 != 0)
            return false;

        // Base64 valid characters check (lenient regarding whitespace since we trimmed)
        foreach (char c in base64)
        {
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '='))
                return false;
        }

        try
        {
            Convert.FromBase64String(base64);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// يولد مفتاح تشفير 256-بت فريد وآمن ومحمي بواسطة DPAPI ومربوط بالجهاز لتشفير قاعدة بيانات SQLite (SQLCipher).
    /// 
    /// FUTURE SQLCIPHER INTEGRATION GUIDE:
    /// 1. Install Nuget Package: Microsoft.Data.Sqlite.Core (if not already present)
    /// 2. Install Nuget Package: SQLitePCLRaw.bundle_e_sqlite3 (or SQLitePCLRaw.bundle_e_sqlcipher)
    /// 3. In LocalDbContext.cs & AppDbContext.CreateSqliteContext():
    ///    Modify connection string to include the key parameter or execute a PRAGMA command right after opening connection:
    ///    
    ///    Example connection string setup:
    ///    <code>
    ///    var connString = $"Data Source={DbPath};Password={_securityService.GetLocalDatabaseKey()};Cache=Shared;";
    ///    optionsBuilder.UseSqlite(connString);
    ///    </code>
    ///    
    ///    Or execute PRAGMA key programmatically:
    ///    <code>
    ///    using var connection = new SqliteConnection(connectionString);
    ///    connection.Open();
    ///    using var command = connection.CreateCommand();
    ///    command.CommandText = $"PRAGMA key = '{_securityService.GetLocalDatabaseKey()}';";
    ///    command.ExecuteNonQuery();
    ///    </code>
    /// </summary>
    public string GetLocalDatabaseKey()
    {
        try
        {
            // نستخدم المفتاح الرئيسي المستقر الفريد للجهاز _key كبذرة لإنشاء مفتاح تشفير قاعدة البيانات الفرعي
            // هذا المفتاح مخزن بشكل آمن ومحمي بـ DPAPI
            if (_key != null && _key.Length > 0)
            {
                using var hmac = new HMACSHA256(_key);
                var dbKeyBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes("SQLite_Offline_Cache_Salt_2026"));
                // نرجع المفتاح كـ Hex string بطول 64 حرف (256-bit) جاهز للاستخدام مع SQLCipher
                return BitConverter.ToString(dbKeyBytes).Replace("-", "").ToLowerInvariant();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SecurityService: Failed to generate local database key.");
        }

        // Fallback: مفتاح احتياطي مستمد من مفتاح Legacy لو فشل الـ DPAPI
        using var fallbackHmac = new HMACSHA256(_legacyKey);
        var fallbackBytes = fallbackHmac.ComputeHash(Encoding.UTF8.GetBytes("SQLite_Offline_Cache_Salt_2026"));
        return BitConverter.ToString(fallbackBytes).Replace("-", "").ToLowerInvariant();
    }
}
