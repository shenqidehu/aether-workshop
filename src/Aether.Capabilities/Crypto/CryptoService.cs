using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Aether.Foundation;

namespace Aether.Capabilities.Crypto
{
    /// <summary>
    /// 文件/字符串校验。下载器和资源同步用来确认内容没被改坏。
    ///
    /// v0.5.0 起从 static 改成实例：协议通过 IContext.Crypto 使用。
    /// </summary>
    public sealed class CryptoService
    {
        private readonly ILogSink _log;

        public CryptoService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        public string Sha256File(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var sha = SHA256.Create();
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var hash = sha.ComputeHash(fs);
                return ToHex(hash);
            }
            catch (Exception ex)
            {
                _log.Debug($"计算哈希失败 {Path.GetFileName(path)}: {ex.Message}");
                return null;
            }
        }

        public string Sha256String(string text)
        {
            try
            {
                using var sha = SHA256.Create();
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                return ToHex(hash);
            }
            catch { return null; }
        }

        /// <summary>校验文件哈希。expected 为 null 或空时视为通过。</summary>
        public bool VerifyFile(string path, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(expectedSha256)) return true;
            var actual = Sha256File(path);
            if (actual == null) return false;
            return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
