using System.Security.Cryptography;
using System.Text;

namespace Pharmacy.Data.Security;

public static class SecretProtector
{
    private const string Prefix = "DPAPI:";

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;

        if (!OperatingSystem.IsWindows())
            return plaintext;

        var data = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(protectedBytes);
    }

    public static string Unprotect(string storedValue)
    {
        if (string.IsNullOrEmpty(storedValue))
            return string.Empty;

        if (!storedValue.StartsWith(Prefix, StringComparison.Ordinal))
            return storedValue;

        if (!OperatingSystem.IsWindows())
            return string.Empty;

        try
        {
            var bytes = Convert.FromBase64String(storedValue[Prefix.Length..]);
            var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }
}
