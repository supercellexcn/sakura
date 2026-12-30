using System;
using System.Security.Cryptography;
using System.Text;

namespace Sakura.Platform
{
    /// <summary>DPAPI（当前用户）保护/还原机密字符串；结果以 Base64 存入 JSON 配置。</summary>
    public static class SecretProtector
    {
        private const string Prefix = "dpapi:";

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("sakura.config.v1");

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(plainText);
                byte[] encrypted = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
                return Prefix + Convert.ToBase64String(encrypted);
            }
            catch
            {
                return "";
            }
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored; // 兼容手工写入的明文
            try
            {
                byte[] encrypted = Convert.FromBase64String(stored.Substring(Prefix.Length));
                byte[] data = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch
            {
                return "";
            }
        }
    }
}
