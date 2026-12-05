using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Aether.Foundation;

namespace Aether.Capabilities.Archive
{
    /// <summary>
    /// ZIP 解压与打包。用于从 GitHub 拉整仓压缩包后取需要的文件，
    /// 以及诊断中心导出一键报告包。
    ///
    /// v0.5.0 起从 static 改成实例：协议通过 IContext.Archive 使用，
    /// 日志出口统一由容器注入，不再每次传 ILogSink。
    /// </summary>
    public sealed class ArchiveService
    {
        private readonly ILogSink _log;

        public ArchiveService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        /// <summary>
        /// 解压 zip。filter 是相对路径的正则，只解匹配项（大小写不敏感）。
        /// 自动剥掉 GitHub 压缩包自带的顶层目录（repo-branch/）。
        /// 返回解出的文件数。
        /// </summary>
        public int ExtractZip(string zipPath, string destDir,
                              string filter = null, bool stripTopLevel = true)
        {
            int n = 0;

            try
            {
                if (!File.Exists(zipPath))
                {
                    _log.Warn($"压缩包不存在：{zipPath}");
                    return 0;
                }

                Directory.CreateDirectory(destDir);

                System.Text.RegularExpressions.Regex re = null;
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    re = new System.Text.RegularExpressions.Regex(
                        filter, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }

                using var archive = ZipFile.OpenRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项

                    var rel = entry.FullName.Replace('\\', '/');

                    if (stripTopLevel)
                    {
                        int slash = rel.IndexOf('/');
                        if (slash > 0) rel = rel.Substring(slash + 1);
                    }

                    if (re != null && !re.IsMatch(rel)) continue;

                    var target = Path.Combine(destDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    entry.ExtractToFile(target, true);
                    n++;
                }

                _log.Info($"解压完成：{Path.GetFileName(zipPath)} → {n} 个文件");
            }
            catch (Exception ex)
            {
                _log.Error($"解压失败 {zipPath}: {ex.Message}", ex);
            }

            return n;
        }

        public List<string> ListEntries(string zipPath, string filter = null)
        {
            var list = new List<string>();
            try
            {
                if (!File.Exists(zipPath)) return list;

                System.Text.RegularExpressions.Regex re = null;
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    re = new System.Text.RegularExpressions.Regex(
                        filter, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }

                using var archive = ZipFile.OpenRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var rel = entry.FullName.Replace('\\', '/');
                    if (re != null && !re.IsMatch(rel)) continue;
                    list.Add(rel);
                }
            }
            catch { }
            return list;
        }

        /// <summary>打一个 zip 包（诊断报告用）。</summary>
        public bool CreateZip(string zipPath, string sourceDir, string filter = null)
        {
            try
            {
                if (!Directory.Exists(sourceDir)) return false;

                var dir = Path.GetDirectoryName(zipPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(zipPath)) File.Delete(zipPath);

                System.Text.RegularExpressions.Regex re = null;
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    re = new System.Text.RegularExpressions.Regex(
                        filter, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }

                using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
                foreach (var f in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(sourceDir, f).Replace('\\', '/');
                    if (re != null && !re.IsMatch(rel)) continue;
                    zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
                }
                return true;
            }
            catch (Exception ex)
            {
                _log.Error($"打包失败 {zipPath}: {ex.Message}", ex);
                return false;
            }
        }
    }
}
