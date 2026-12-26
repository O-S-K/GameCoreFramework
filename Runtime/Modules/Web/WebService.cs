using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Web
{
    /// <summary>
    /// Production-ready Web / CDN / Cloudflare (R2, Workers, REST) content loader featuring:
    /// - Single-flight deduplication (N concurrent callers for the same URL send only 1 HTTP request)
    /// - Persistent Disk Cache in Application.temporaryCachePath with TTL & offline stale-cache fallback
    /// - Timeout + Exponential Retry (retries network/5xx/429, skips 4xx)
    /// - Ref-counted Texture2D / Sprite VRAM cache with IAssetScope auto-release (0 VRAM leaks)
    /// - Atomic temp-file DownloadFileAsync with progress reporting
    /// </summary>
    public sealed class WebService : IWebService
    {
        private sealed class TextureCacheEntry
        {
            public string Url;
            public Texture2D Texture;
            public int RefCount;
        }

        /// <summary>Optional zero-overhead global hook for debug Network Monitor: (method, url, statusCode, latencyMs, bytes, fromCache).</summary>
        public static Action<string, string, long, float, long, bool> OnGlobalWebRequestCompleted;

        private readonly ILogService _log;
        private readonly string _cacheDir;
        private readonly Dictionary<string, string> _defaultHeaders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<UniTaskCompletionSource<byte[]>>> _inFlightBytes = new(16);
        private readonly Dictionary<string, TextureCacheEntry> _textureCache = new(32);
        private bool _disposed;

        public WebService(ILogService log = null, string cacheSubFolder = "GameCoreWebCache")
        {
            _log = log;
            _cacheDir = Path.Combine(Application.temporaryCachePath, string.IsNullOrEmpty(cacheSubFolder) ? "GameCoreWebCache" : cacheSubFolder);
        }

        public void SetDefaultHeader(string name, string value)
        {
            if (string.IsNullOrEmpty(name)) return;
            _defaultHeaders[name] = value ?? string.Empty;
        }

        public void RemoveDefaultHeader(string name)
        {
            if (!string.IsNullOrEmpty(name))
                _defaultHeaders.Remove(name);
        }

        public async UniTask<byte[]> GetBytesAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrEmpty(url)) return null;
            var opt = options ?? WebRequestOptions.Default;

            // 1. Fresh disk cache check
            string cachePath = opt.UseDiskCache ? GetCacheFilePath(url) : null;
            if (cachePath != null && TryReadDiskCache(cachePath, opt.CacheTtlSeconds, allowStale: false, out var freshBytes))
                return freshBytes;

            // 2. Single-flight deduplication across concurrent callers
            var waiter = new UniTaskCompletionSource<byte[]>();
            bool startRequest = false;
            if (!_inFlightBytes.TryGetValue(url, out var waiters))
            {
                waiters = new List<UniTaskCompletionSource<byte[]>>(2);
                _inFlightBytes[url] = waiters;
                startRequest = true;
            }
            waiters.Add(waiter);

            if (startRequest)
                FetchBytesAndNotifyAsync(url, cachePath, opt, waiters).Forget();

            return await waiter.Task.AttachExternalCancellation(ct);
        }

        public async UniTask<string> GetTextAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            var bytes = await GetBytesAsync(url, options, ct);
            return bytes != null && bytes.Length > 0 ? Encoding.UTF8.GetString(bytes) : null;
        }

        public async UniTask<T> GetJsonAsync<T>(string url, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            string json = await GetTextAsync(url, options, ct);
            if (string.IsNullOrEmpty(json)) return default;

            try
            {
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch (Exception ex)
            {
                _log?.Error($"JSON deserialize failed for '{url}' -> {typeof(T).Name}: {ex.Message}", "Web");
                return default;
            }
        }

        public async UniTask<TResponse> PostJsonAsync<TRequest, TResponse>(
            string url, TRequest payload, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrEmpty(url)) return default;
            var opt = options ?? WebRequestOptions.Default;
            if (!options.HasValue) opt.MaxRetries = 0;

            string bodyJson = payload != null ? JsonConvert.SerializeObject(payload) : "{}";
            byte[] bodyBytes = Encoding.UTF8.GetBytes(bodyJson);

            int maxAttempts = Math.Max(1, opt.MaxRetries + 1);
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                using var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST);
                req.uploadHandler = new UploadHandlerRaw(bodyBytes);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ApplyHeadersAndTimeout(req, opt);

                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    ct.ThrowIfCancellationRequested();
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }

                if (req.result == UnityWebRequest.Result.Success)
                {
                    string text = req.downloadHandler.text;
                    if (string.IsNullOrEmpty(text)) return default;
                    try
                    {
                        return JsonConvert.DeserializeObject<TResponse>(text);
                    }
                    catch (Exception ex)
                    {
                        _log?.Error($"POST JSON deserialize failed for '{url}': {ex.Message}", "Web");
                        return default;
                    }
                }

                if (!ShouldRetry(req, attempt, maxAttempts))
                {
                    _log?.Warn($"POST '{url}' failed ({req.responseCode}): {req.error}", "Web");
                    return default;
                }

                await UniTask.Delay(TimeSpan.FromSeconds(0.4f * (1 << attempt)), DelayType.UnscaledDeltaTime, cancellationToken: ct);
            }

            return default;
        }

        public async UniTask<AssetHandle<Texture2D>> LoadTextureAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrEmpty(url)) return default;

            if (_textureCache.TryGetValue(url, out var existing) && existing.Texture != null)
            {
                existing.RefCount++;
                return CreateTextureHandle(existing);
            }

            var opt = options ?? WebRequestOptions.Cached();
            byte[] bytes = await GetBytesAsync(url, opt, ct);
            if (_disposed || bytes == null || bytes.Length == 0)
                return default;

            // Check again in case another concurrent caller decoded the same texture while we awaited
            if (_textureCache.TryGetValue(url, out existing) && existing.Texture != null)
            {
                existing.RefCount++;
                return CreateTextureHandle(existing);
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
            tex.name = $"WebTex_{ComputeHash(url).Substring(0, 8)}";
            if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: true))
            {
                UnityEngine.Object.Destroy(tex);
                _log?.Warn($"Failed to decode image bytes from '{url}'.", "Web");
                return default;
            }

            var entry = new TextureCacheEntry
            {
                Url = url,
                Texture = tex,
                RefCount = 1
            };
            _textureCache[url] = entry;
            return CreateTextureHandle(entry);
        }

        public async UniTask<AssetHandle<Sprite>> LoadSpriteAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            var texHandle = await LoadTextureAsync(url, options, ct);
            if (!texHandle.IsValid) return default;

            var tex = texHandle.Asset;
            var sprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f);
            sprite.name = $"WebSpr_{tex.name}";

            int released = 0;
            return new AssetHandle<Sprite>(sprite, () =>
            {
                if (Interlocked.Exchange(ref released, 1) == 0)
                {
                    if (sprite != null) UnityEngine.Object.Destroy(sprite);
                    texHandle.Dispose();
                }
            });
        }

        public async UniTask<Texture2D> LoadTextureAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            var handle = await LoadTextureAsync(url, options, ct);
            if (!handle.IsValid) return null;

            if (scope != null)
                scope.Track(handle);
            else
                _log?.Warn($"LoadTextureAsync('{url}') called with null IAssetScope — texture handle won't be auto-released!", "Web");

            return handle.Asset;
        }

        public async UniTask<Sprite> LoadSpriteAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default)
        {
            var handle = await LoadSpriteAsync(url, options, ct);
            if (!handle.IsValid) return null;

            if (scope != null)
                scope.Track(handle);
            else
                _log?.Warn($"LoadSpriteAsync('{url}') called with null IAssetScope — sprite handle won't be auto-released!", "Web");

            return handle.Asset;
        }

        public async UniTask<bool> DownloadFileAsync(
            string url,
            string destinationPath,
            IProgress<float> progress = null,
            WebRequestOptions? options = null,
            CancellationToken ct = default)
        {
            if (_disposed || string.IsNullOrEmpty(url) || string.IsNullOrEmpty(destinationPath))
                return false;

            var opt = options ?? WebRequestOptions.Default;
            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string tempPath = destinationPath + ".download.tmp";
            int maxAttempts = Math.Max(1, opt.MaxRetries + 1);

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                using var req = UnityWebRequest.Get(url);
                req.downloadHandler = new DownloadHandlerFile(tempPath) { removeFileOnAbort = true };
                ApplyHeadersAndTimeout(req, opt);
                // UnityWebRequest.timeout covers the whole transfer, so big files need a "no data received" limit instead.
                float stallLimit = req.timeout;
                req.timeout = 0;
                float stalledFor = 0f;
                ulong lastBytes = 0;

                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    if (req.downloadedBytes != lastBytes)
                    {
                        lastBytes = req.downloadedBytes;
                        stalledFor = 0f;
                    }
                    else
                    {
                        stalledFor += Mathf.Min(Time.unscaledDeltaTime, 1f); // the first frame after an app pause can be minutes long
                        if (stalledFor > stallLimit)
                        {
                            req.Abort();
                            break;
                        }
                    }

                    if (ct.IsCancellationRequested)
                    {
                        req.Abort();
                        TryDeleteFile(tempPath);
                        ct.ThrowIfCancellationRequested();
                    }
                    progress?.Report(req.downloadProgress);
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }

                if (req.result == UnityWebRequest.Result.Success)
                {
                    if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                    File.Move(tempPath, destinationPath);
                    progress?.Report(1f);
                    return true;
                }

                TryDeleteFile(tempPath);
                if (!ShouldRetry(req, attempt, maxAttempts))
                {
                    _log?.Warn($"DownloadFile failed for '{url}' ({req.responseCode}): {req.error}", "Web");
                    return false;
                }

                await UniTask.Delay(TimeSpan.FromSeconds(0.4f * (1 << attempt)), DelayType.UnscaledDeltaTime, cancellationToken: ct);
            }

            return false;
        }

        public void ClearDiskCache()
        {
            try
            {
                if (Directory.Exists(_cacheDir))
                    Directory.Delete(_cacheDir, recursive: true);
            }
            catch (Exception ex)
            {
                _log?.Warn($"Failed to clear web disk cache: {ex.Message}", "Web");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var waiters in _inFlightBytes.Values)
            {
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(null);
            }
            _inFlightBytes.Clear();

            foreach (var entry in _textureCache.Values)
            {
                if (entry.Texture != null)
                    UnityEngine.Object.Destroy(entry.Texture);
            }
            _textureCache.Clear();
            _defaultHeaders.Clear();
        }

        // ===========================
        // INTERNAL HELPERS
        // ===========================
        private async UniTaskVoid FetchBytesAndNotifyAsync(
            string url,
            string cachePath,
            WebRequestOptions opt,
            List<UniTaskCompletionSource<byte[]>> waiters)
        {
            byte[] result = null;
            try
            {
                int maxAttempts = Math.Max(1, opt.MaxRetries + 1);
                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    if (_disposed) break;

                    float reqStart = Time.realtimeSinceStartup;
                    using var req = UnityWebRequest.Get(url);
                    ApplyHeadersAndTimeout(req, opt);

                    var op = req.SendWebRequest();
                    while (!op.isDone)
                    {
                        if (_disposed)
                        {
                            req.Abort();
                            break;
                        }
                        await UniTask.Yield(PlayerLoopTiming.Update);
                    }

                    if (_disposed) break;

                    float elapsedMs = (Time.realtimeSinceStartup - reqStart) * 1000f;
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        result = req.downloadHandler.data;
                        OnGlobalWebRequestCompleted?.Invoke("GET", url, req.responseCode, elapsedMs, result != null ? result.Length : 0L, false);
                        if (cachePath != null && result != null && result.Length > 0)
                            TryWriteDiskCache(cachePath, result);
                        break;
                    }

                    OnGlobalWebRequestCompleted?.Invoke("GET", url, req.responseCode, elapsedMs, 0L, false);

                    if (!ShouldRetry(req, attempt, maxAttempts))
                    {
                        _log?.Warn($"GET '{url}' failed ({req.responseCode}): {req.error}", "Web");
                        break;
                    }

                    await UniTask.Delay(TimeSpan.FromSeconds(0.4f * (1 << attempt)), DelayType.UnscaledDeltaTime);
                }

                // Offline / error stale-cache fallback
                if (result == null && cachePath != null && opt.AllowStaleCacheOnError)
                {
                    if (TryReadDiskCache(cachePath, ttlSeconds: 0, allowStale: true, out var staleBytes))
                    {
                        _log?.Warn($"Using stale disk cache fallback for '{url}'.", "Web");
                        result = staleBytes;
                    }
                }
            }
            catch (Exception ex)
            {
                _log?.Error($"Web GET exception for '{url}': {ex.Message}", "Web");
            }
            finally
            {
                _inFlightBytes.Remove(url);
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(result);
                waiters.Clear();
            }
        }

        private AssetHandle<Texture2D> CreateTextureHandle(TextureCacheEntry entry)
        {
            int released = 0;
            return new AssetHandle<Texture2D>(entry.Texture, () =>
            {
                if (Interlocked.Exchange(ref released, 1) == 0)
                    ReleaseTextureEntry(entry);
            });
        }

        private void ReleaseTextureEntry(TextureCacheEntry entry)
        {
            entry.RefCount--;
            if (entry.RefCount > 0) return;

            _textureCache.Remove(entry.Url);
            if (entry.Texture != null)
            {
                UnityEngine.Object.Destroy(entry.Texture);
                entry.Texture = null;
            }
        }

        private void ApplyHeadersAndTimeout(UnityWebRequest req, WebRequestOptions opt)
        {
            req.timeout = Mathf.Max(1, Mathf.CeilToInt(opt.TimeoutSeconds > 0f ? opt.TimeoutSeconds : 15f));

            foreach (var kv in _defaultHeaders)
                req.SetRequestHeader(kv.Key, kv.Value);

            if (opt.Headers != null)
            {
                foreach (var kv in opt.Headers)
                    req.SetRequestHeader(kv.Key, kv.Value);
            }
        }

        private static bool ShouldRetry(UnityWebRequest req, int attempt, int maxAttempts)
        {
            if (attempt + 1 >= maxAttempts) return false;
            if (req.result == UnityWebRequest.Result.ConnectionError) return true;
            long code = req.responseCode;
            return code == 0 || code == 429 || code >= 500;
        }

        private string GetCacheFilePath(string url) => Path.Combine(_cacheDir, ComputeHash(url) + ".cache");

        private static string ComputeHash(string input)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool TryReadDiskCache(string path, double ttlSeconds, bool allowStale, out byte[] bytes)
        {
            bytes = null;
            try
            {
                if (!File.Exists(path)) return false;
                if (!allowStale && ttlSeconds > 0)
                {
                    var age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds;
                    if (age > ttlSeconds) return false;
                }
                bytes = File.ReadAllBytes(path);
                return bytes != null && bytes.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private void TryWriteDiskCache(string path, byte[] data)
        {
            try
            {
                if (!Directory.Exists(_cacheDir))
                    Directory.CreateDirectory(_cacheDir);
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, data);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                _log?.Warn($"Failed to write web cache '{path}': {ex.Message}", "Web");
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }
}
