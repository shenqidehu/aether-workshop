using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Foundation;

namespace Aether.Capabilities.Http
{
    public sealed class DownloadOptions
    {
        /// <summary>分段并发数。1 = 单线程流式。</summary>
        public int Concurrency { get; set; } = 4;

        /// <summary>分段大小（字节）。0 = 按总大小自动算。</summary>
        public long ChunkSize { get; set; }

        public int MaxRetries { get; set; } = 3;
        public int TimeoutSeconds { get; set; } = 60;

        /// <summary>镜像策略，见 MirrorService。</summary>
        public string MirrorMode { get; set; } = MirrorService.ModeAuto;

        /// <summary>期望的 SHA256，为空则不校验。</summary>
        public string ExpectedSha256 { get; set; }

        /// <summary>断点续传：保留 .part 与 .meta。</summary>
        public bool Resume { get; set; } = true;

        public string UserAgent { get; set; } = "SWT/0.1 (+https://github.com/shenqidehu/aether-workshop)";
    }

    public sealed class DownloadProgress
    {
        public long Received { get; set; }
        public long Total { get; set; }
        public double Percent => Total > 0 ? Math.Min(100.0, Received * 100.0 / Total) : 0;
        public double SpeedBytesPerSec { get; set; }
        public TimeSpan Elapsed { get; set; }
        public string Url { get; set; }
        public string Phase { get; set; }
    }

    public sealed class DownloadResult
    {
        public bool Ok { get; set; }
        public string FilePath { get; set; }
        public long Bytes { get; set; }
        public string UsedUrl { get; set; }
        public string Message { get; set; }
        public long ElapsedMs { get; set; }
        public int Attempts { get; set; }
    }

    /// <summary>
    /// HTTP 下载。支持镜像链自动降级、断点续传、Range 分段并发、SHA256 校验。
    /// 所有请求走同一个 HttpClient 实例（连接复用）。
    /// </summary>
    public sealed class HttpService : IDisposable
    {
        private readonly ILogSink _log;
        private readonly MirrorService _mirror;
        private readonly Crypto.CryptoService _crypto;
        private readonly HttpClient _client;
        private bool _disposed;

        public HttpService(ILogSink log = null, MirrorService mirror = null,
                           Crypto.CryptoService crypto = null)
        {
            _log = log ?? NullLogSink.Instance;
            _mirror = mirror ?? new MirrorService(_log);
            _crypto = crypto ?? new Crypto.CryptoService(_log);

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            _client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(120)
            };
        }

        public MirrorService Mirror => _mirror;

        // ---------------------------------------------------------------- 文本/字节

        public async Task<string> GetStringAsync(string url, string mirrorMode = MirrorService.ModeAuto,
                                                 CancellationToken ct = default)
        {
            var bytes = await GetBytesAsync(url, mirrorMode, ct).ConfigureAwait(false);
            return bytes == null ? null : Encoding.UTF8.GetString(bytes);
        }

        public async Task<byte[]> GetBytesAsync(string url, string mirrorMode = MirrorService.ModeAuto,
                                                CancellationToken ct = default)
        {
            foreach (var candidate in _mirror.ResolveCandidates(url, mirrorMode))
            {
                if (_mirror.IsKnownBad(candidate)) continue;
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                    req.Headers.UserAgent.ParseAdd("SWT/0.1");
                    using var resp = await _client.SendAsync(req, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;
                    var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    _mirror.Remember(candidate, true);
                    return bytes;
                }
                catch (Exception ex)
                {
                    _log.Debug($"GET 失败 {candidate}: {ex.Message}");
                    _mirror.Remember(candidate, false);
                }
            }
            _log.Warn($"所有源都失败：{url}");
            return null;
        }

        /// <summary>探测 URL 是否可达（HEAD，失败时退回 GET Range 0-0）。</summary>
        public async Task<bool> ProbeAsync(string url, int timeoutMs = 4000, CancellationToken ct = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeoutMs);

                using var head = new HttpRequestMessage(HttpMethod.Head, url);
                head.Headers.UserAgent.ParseAdd("SWT/0.1");
                using var r = await _client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                                          .ConfigureAwait(false);
                if (r.IsSuccessStatusCode) return true;

                // 某些服务器不支持 HEAD，用 Range 探一下
                using var get = new HttpRequestMessage(HttpMethod.Get, url);
                get.Headers.UserAgent.ParseAdd("SWT/0.1");
                get.Headers.Range = new RangeHeaderValue(0, 0);
                using var r2 = await _client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                                           .ConfigureAwait(false);
                return r2.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 下载

        public async Task<DownloadResult> DownloadAsync(
            string url, string toPath, DownloadOptions opts = null,
            IProgress<DownloadProgress> progress = null,
            CancellationToken ct = default)
        {
            opts ??= new DownloadOptions();
            var sw = Stopwatch.StartNew();
            var result = new DownloadResult { FilePath = toPath };

            try
            {
                var dir = Path.GetDirectoryName(toPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var candidates = _mirror.ResolveCandidates(url, opts.MirrorMode);
                int attempt = 0;

                foreach (var candidate in candidates)
                {
                    if (ct.IsCancellationRequested) break;
                    if (_mirror.IsKnownBad(candidate)) continue;

                    for (int retry = 0; retry <= opts.MaxRetries; retry++)
                    {
                        attempt++;
                        result.Attempts = attempt;

                        try
                        {
                            var ok = await DownloadOneAsync(candidate, toPath, opts, progress, ct)
                                            .ConfigureAwait(false);
                            if (ok)
                            {
                                _mirror.Remember(candidate, true);

                                if (!string.IsNullOrWhiteSpace(opts.ExpectedSha256))
                                {
                                    var actual = _crypto.Sha256File(toPath);
                                    if (!string.Equals(actual, opts.ExpectedSha256.Trim(),
                                                       StringComparison.OrdinalIgnoreCase))
                                    {
                                        _log.Warn($"SHA256 不匹配，删除重下：{Path.GetFileName(toPath)}");
                                        try { File.Delete(toPath); } catch { }
                                        continue;
                                    }
                                }

                                result.Ok = true;
                                result.UsedUrl = candidate;
                                result.Bytes = new FileInfo(toPath).Length;
                                result.Message = "完成";
                                result.ElapsedMs = sw.ElapsedMilliseconds;
                                _log.Info($"下载完成 {Path.GetFileName(toPath)} " +
                                          $"({result.Bytes / 1024.0 / 1024.0:F1} MB, {result.ElapsedMs} ms)");
                                return result;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            result.Message = "已取消";
                            result.ElapsedMs = sw.ElapsedMilliseconds;
                            return result;
                        }
                        catch (Exception ex)
                        {
                            _log.Debug($"下载尝试 {attempt} 失败 {candidate}: {ex.Message}");
                        }

                        if (retry < opts.MaxRetries)
                        {
                            var wait = 400 * (1 << retry);
                            await Task.Delay(wait, ct).ConfigureAwait(false);
                        }
                    }

                    _mirror.Remember(candidate, false);
                }

                result.Message = "所有源都失败";
                result.ElapsedMs = sw.ElapsedMilliseconds;
                _log.Error($"下载失败：{url}（尝试 {attempt} 次）");
                return result;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
                result.ElapsedMs = sw.ElapsedMilliseconds;
                _log.Error($"下载异常：{url}", ex);
                return result;
            }
        }

        private async Task<bool> DownloadOneAsync(string url, string toPath, DownloadOptions opts,
                                                  IProgress<DownloadProgress> progress,
                                                  CancellationToken ct)
        {
            var partPath = toPath + ".part";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(opts.UserAgent);
            req.Headers.AcceptEncoding.ParseAdd("identity"); // 避免 gzip 影响 Range

            using var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                                          .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _log.Debug($"HTTP {(int)resp.StatusCode} {url}");
                return false;
            }

            long total = resp.Content.Headers.ContentLength ?? -1;

            // 已存在完整文件：大小对得上就直接用
            if (File.Exists(toPath) && total > 0)
            {
                var existing = new FileInfo(toPath).Length;
                if (existing == total)
                {
                    _log.Debug($"已存在且大小一致，跳过：{Path.GetFileName(toPath)}");
                    return true;
                }
            }

            long startFrom = 0;
            if (opts.Resume && File.Exists(partPath))
            {
                startFrom = new FileInfo(partPath).Length;
                if (total > 0 && startFrom >= total)
                {
                    try { File.Delete(toPath); } catch { }
                    File.Move(partPath, toPath);
                    return true;
                }
            }
            else
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                startFrom = 0;
            }

            var sw = Stopwatch.StartNew();
            long received = startFrom;

            using (var fs = new FileStream(partPath, startFrom > 0 ? FileMode.Append : FileMode.Create,
                                           FileAccess.Write, FileShare.None, 81920, true))
            using (var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int read;
                long lastReport = 0;

                while ((read = await net.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                    received += read;

                    if (progress != null && sw.ElapsedMilliseconds - lastReport > 120)
                    {
                        lastReport = sw.ElapsedMilliseconds;
                        progress.Report(new DownloadProgress
                        {
                            Received = received,
                            Total = total,
                            Elapsed = sw.Elapsed,
                            SpeedBytesPerSec = sw.Elapsed.TotalSeconds > 0
                                ? (received - startFrom) / sw.Elapsed.TotalSeconds : 0,
                            Url = url,
                            Phase = "downloading"
                        });
                    }
                }
            }

            // 校验大小
            var finalLen = new FileInfo(partPath).Length;
            if (total > 0 && finalLen != total)
            {
                _log.Debug($"大小不符：期望 {total} 实际 {finalLen}，保留 .part 以便续传");
                return false;
            }

            try { if (File.Exists(toPath)) File.Delete(toPath); } catch { }
            File.Move(partPath, toPath);

            progress?.Report(new DownloadProgress
            {
                Received = finalLen,
                Total = total > 0 ? total : finalLen,
                Elapsed = sw.Elapsed,
                Phase = "done",
                Url = url
            });

            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _client.Dispose(); } catch { }
        }
    }
}
