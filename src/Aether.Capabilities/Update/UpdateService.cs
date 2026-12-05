using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Crypto;
using Aether.Capabilities.Http;
using Aether.Foundation;

namespace Aether.Capabilities.Update
{
    /// <summary>
    /// 联网更新：查清单 → 比对版本 → 下载 → 校验（docs/11 §6）。
    ///
    /// 三件事刻意分开：
    ///   1. 查清单与下载走 <see cref="HttpService"/>，镜像降级（GitHub → ghfast.top 等）
    ///      由它内部的 <see cref="MirrorService"/> 完成，这里不再重写一遍降级逻辑。
    ///   2. 版本比对是纯函数（<see cref="Compare"/>），不碰网络 —— 自测直接调它，
    ///      CI 里不需要连外网。
    ///   3. 校验（sha256 + size）也只读本地文件（<see cref="VerifyPackage"/>），
    ///      下载器与更新流程共用同一份判定。
    ///
    /// 下载 ≠ 安装。真正替换目录的是 <see cref="PackageInstaller"/> 生成的 update.cmd，
    /// 因为正在运行的 exe 无法覆盖自己。
    /// </summary>
    public sealed class UpdateService : IDisposable
    {
        /// <summary>清单地址：仓库根的 raw 文件，可被 update.source 或调用方覆盖。</summary>
        public const string DefaultManifestUrl =
            "https://raw.githubusercontent.com/shenqidehu/aether-workshop/main/updates.json";

        private readonly ILogSink _log;
        private readonly HttpService _http;
        private readonly CryptoService _crypto;

        public UpdateService(ILogSink log = null, HttpService http = null,
                             MirrorService mirror = null, CryptoService crypto = null)
        {
            _log = log ?? NullLogSink.Instance;
            _crypto = crypto ?? new CryptoService(_log);
            _http = http ?? new HttpService(_log, mirror, _crypto);
        }

        public HttpService Http => _http;
        public MirrorService Mirror => _http.Mirror;
        public CryptoService Crypto => _crypto;

        /// <summary>
        /// 当前本体版本。取入口程序集版本（SWToolbox.exe 的 0.4.2.0 → "0.4.2"）。
        /// Core 的 HostInfo 在 Core 层，Capabilities 不能反向引用它，所以这里独立解析；
        /// 调用方如果已经知道版本（例如 Shell 读自己的常量），可以显式传进 CheckAsync。
        /// </summary>
        public static string CurrentShellVersion
        {
            get
            {
                try
                {
                    var v = Assembly.GetEntryAssembly()?.GetName().Version;
                    if (v != null) return v.ToString(3);
                }
                catch { }
                return "0.0.0";
            }
        }

        // ---------------------------------------------------------------- 清单

        /// <summary>拉 updates.json。所有镜像都不通时返回 null，不抛异常。</summary>
        public async Task<UpdateManifest> FetchManifestAsync(
            string url = null, string mirrorMode = MirrorService.ModeAuto, CancellationToken ct = default)
        {
            var target = string.IsNullOrWhiteSpace(url) ? DefaultManifestUrl : url;

            var text = await _http.GetStringAsync(target, mirrorMode, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text))
            {
                _log.Warn($"更新清单获取失败（所有源都不通）：{target}");
                return null;
            }

            var manifest = ParseManifest(text);
            if (manifest == null || (manifest.Shell == null && manifest.Protocols.Count == 0))
            {
                _log.Warn($"更新清单内容为空或结构不对：{target}");
                return null;
            }

            _log.Info($"更新清单已就绪：本体 {manifest.Shell?.Latest ?? "(无)"}，" +
                      $"{manifest.Protocols.Count} 个协议条目");
            return manifest;
        }

        /// <summary>解析清单文本。JSON 里允许 // 注释与尾逗号（Json.Options 已开）。</summary>
        public static UpdateManifest ParseManifest(string json)
        {
            try
            {
                return UpdateManifest.Parse(json);
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- 比对

        /// <summary>拉清单（或复用已拉到的清单）并比对版本。</summary>
        public async Task<UpdateCheckResult> CheckAsync(
            UpdateManifest manifest = null, string currentShellVersion = null,
            Func<string, string> moduleVersionReader = null, CancellationToken ct = default)
        {
            if (manifest == null)
            {
                manifest = await FetchManifestAsync(null, MirrorService.ModeAuto, ct).ConfigureAwait(false);
            }

            if (manifest == null)
            {
                return new UpdateCheckResult
                {
                    Ok = false,
                    Message = "拿不到更新清单（网络或镜像不可用）",
                    CurrentShell = currentShellVersion ?? CurrentShellVersion
                };
            }

            var result = Compare(
                manifest,
                string.IsNullOrWhiteSpace(currentShellVersion) ? CurrentShellVersion : currentShellVersion,
                moduleVersionReader ?? ReadModuleVersion);

            foreach (var p in result.Protocols)
            {
                if (p.HasUpdate)
                    _log.Info($"协议有更新：{p.Id} {p.Current} → {p.Latest}");
            }
            if (result.HasShellUpdate)
                _log.Info($"本体有更新：{result.CurrentShell} → {result.LatestShell}");

            return result;
        }

        /// <summary>
        /// 纯函数比对：清单 vs 当前版本。
        /// moduleVersionReader 默认读 modules\&lt;id&gt;\protocol.json 的 version；
        /// 自测里传一个字典查询即可完全离线。
        /// </summary>
        public static UpdateCheckResult Compare(
            UpdateManifest manifest, string currentShellVersion,
            Func<string, string> moduleVersionReader = null)
        {
            var result = new UpdateCheckResult
            {
                CurrentShell = currentShellVersion ?? string.Empty
            };

            if (manifest == null)
            {
                result.Ok = false;
                result.Message = "清单为空";
                return result;
            }

            var reader = moduleVersionReader ?? ReadModuleVersion;

            // ---- 本体 ----
            if (manifest.Shell != null)
            {
                result.LatestShell = manifest.Shell.Latest ?? string.Empty;
                result.HasShellUpdate = UpdateVersions.IsNewer(manifest.Shell.Latest, currentShellVersion);

                // 目标机是 Win7 SP1（6.1）。清单里的 minOs 比当前系统高就别提示更新，
                // 否则用户点了只会下载到一个跑不起来的包。
                var requiredOs = UpdateVersions.Parse(manifest.Shell.MinOs);
                if (result.HasShellUpdate && requiredOs != null && Env.OSVersion < requiredOs)
                {
                    result.HasShellUpdate = false;
                    result.Message = $"最新版 {manifest.Shell.Latest} 需要 Windows " +
                                     $"{manifest.Shell.MinOs} 或更高，本机不提示";
                }

                if (result.HasShellUpdate) result.ShellPackage = manifest.Shell;
            }

            // ---- 协议 ----
            foreach (var entry in manifest.Protocols ?? new List<ProtocolUpdateEntry>())
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) continue;

                var current = reader(entry.Id);

                // 本地根本没有这个模块时不算「更新」，算「未安装可用最新版」——
                // 对用户是同一个动作（下载装上），界面按 Current 是否为空分工管显示。
                var hasUpdate = string.IsNullOrWhiteSpace(current)
                                || UpdateVersions.IsNewer(entry.Latest, current);

                result.Protocols.Add(new ProtocolUpdateStatus
                {
                    Id = entry.Id,
                    Current = current ?? string.Empty,
                    Latest = entry.Latest,
                    Url = entry.Url,
                    Sha256 = entry.Sha256,
                    Size = entry.Size,
                    HasUpdate = hasUpdate
                });
            }

            if (string.IsNullOrEmpty(result.Message))
            {
                result.Message = result.HasAnyUpdate
                    ? "有可用更新"
                    : "已是最新";
            }
            return result;
        }

        /// <summary>读 modules\&lt;id&gt;\protocol.json 的 version。模块不存在返回空串。</summary>
        public static string ReadModuleVersion(string moduleId)
        {
            if (string.IsNullOrWhiteSpace(moduleId)) return string.Empty;

            var path = Path.Combine(AppPaths.Modules, moduleId, "protocol.json");
            try
            {
                if (!File.Exists(path)) return string.Empty;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("version", out var v) &&
                    v.ValueKind == JsonValueKind.String)
                {
                    return v.GetString() ?? string.Empty;
                }
            }
            catch { }
            return string.Empty;
        }

        // ---------------------------------------------------------------- 下载与校验

        /// <summary>
        /// 下载包并校验。落盘路径由调用方给（约定 data\update\staging\&lt;ver&gt;\pkg.zip）。
        /// 校验不过会删掉文件，避免半成品被后续流程当成有效包。
        /// </summary>
        public async Task<VerifyResult> DownloadPackageAsync(
            string url, string toPath,
            string expectedSha256 = null, long expectedSize = 0,
            IProgress<DownloadProgress> progress = null,
            string mirrorMode = MirrorService.ModeAuto,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(url))
                return new VerifyResult { Ok = false, Message = "下载地址为空" };

            var opts = new DownloadOptions
            {
                MirrorMode = mirrorMode,
                // 下载器内部也会校验一次 sha256，失败会换源重下；
                // 这里传进去等于把「换源」和「校验」两步合起来，省一次全文件读。
                ExpectedSha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim()
            };

            var dl = await _http.DownloadAsync(url, toPath, opts, progress, ct).ConfigureAwait(false);
            if (!dl.Ok)
            {
                return new VerifyResult
                {
                    Ok = false,
                    Message = "下载失败：" + dl.Message,
                    ExpectedSha256 = expectedSha256,
                    ExpectedSize = expectedSize
                };
            }

            var verify = VerifyPackage(toPath, expectedSha256, expectedSize);
            if (!verify.Ok)
            {
                _log.Warn($"包校验未通过，已删除：{Path.GetFileName(toPath)} — {verify.Message}");
                try { if (File.Exists(toPath)) File.Delete(toPath); } catch { }
            }

            return verify;
        }

        /// <summary>
        /// 本地校验：size + sha256。expected 为空表示「跳过这一项」（清单还没填时）。
        /// sha256 缺失时照样返回 Ok，但在 Message 里留一句告警，界面可以显示。
        /// </summary>
        public VerifyResult VerifyPackage(string path, string expectedSha256, long expectedSize)
        {
            var result = new VerifyResult
            {
                ExpectedSha256 = expectedSha256,
                ExpectedSize = expectedSize
            };

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                result.Message = "文件不存在";
                return result;
            }

            var info = new FileInfo(path);
            result.ActualSize = info.Length;

            if (expectedSize > 0 && info.Length != expectedSize)
            {
                result.Message = $"大小不符：清单 {expectedSize} 字节，实际 {info.Length} 字节";
                return result;
            }

            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                result.Ok = true;
                result.Message = $"清单未提供 sha256，跳过校验（{info.Length} 字节）";
                return result;
            }

            result.ActualSha256 = _crypto.Sha256File(path);
            if (string.IsNullOrEmpty(result.ActualSha256))
            {
                result.Message = "无法计算 sha256";
                return result;
            }

            if (!string.Equals(result.ActualSha256, expectedSha256.Trim(),
                               StringComparison.OrdinalIgnoreCase))
            {
                result.Message = $"sha256 不符：清单 {Short(expectedSha256)}，实际 {Short(result.ActualSha256)}";
                return result;
            }

            result.Ok = true;
            result.Message = $"校验通过（{info.Length} 字节，sha256 {Short(result.ActualSha256)}）";
            return result;
        }

        private static string Short(string hash)
            => string.IsNullOrEmpty(hash) ? "(空)"
               : (hash.Length > 12 ? hash.Substring(0, 12) + "…" : hash);

        public void Dispose()
        {
            try { _http?.Dispose(); } catch { }
        }
    }
}
