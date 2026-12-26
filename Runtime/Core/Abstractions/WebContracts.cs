using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 8. WEB / CDN / CLOUDFLARE CONTENT
    // ===========================
    public struct WebRequestOptions
    {
        public float TimeoutSeconds;
        public int MaxRetries;
        public bool UseDiskCache;
        public double CacheTtlSeconds;
        public bool AllowStaleCacheOnError;
        public Dictionary<string, string> Headers;

        public static WebRequestOptions Default => new()
        {
            TimeoutSeconds = 15f,
            MaxRetries = 2,
            UseDiskCache = false,
            CacheTtlSeconds = 0,
            AllowStaleCacheOnError = true
        };

        public static WebRequestOptions Cached(double ttlSeconds = 3600) => new()
        {
            TimeoutSeconds = 15f,
            MaxRetries = 2,
            UseDiskCache = true,
            CacheTtlSeconds = ttlSeconds,
            AllowStaleCacheOnError = true
        };
    }

    public interface IWebService : IDisposable
    {
        void SetDefaultHeader(string name, string value);
        void RemoveDefaultHeader(string name);

        UniTask<byte[]> GetBytesAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<string> GetTextAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<T> GetJsonAsync<T>(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        /// <summary>
        /// POSTs JSON. Sent once unless <paramref name="options"/> asks for retries: a lost response does not mean the server
        /// did nothing, so only set MaxRetries on endpoints that are safe to call twice.
        /// </summary>
        UniTask<TResponse> PostJsonAsync<TRequest, TResponse>(string url, TRequest payload, WebRequestOptions? options = null, CancellationToken ct = default);

        UniTask<AssetHandle<Texture2D>> LoadTextureAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<AssetHandle<Sprite>> LoadSpriteAsync(string url, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<Texture2D> LoadTextureAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default);
        UniTask<Sprite> LoadSpriteAsync(string url, IAssetScope scope, WebRequestOptions? options = null, CancellationToken ct = default);

        /// <summary>Downloads to disk. TimeoutSeconds is the longest wait without receiving data, not the time for the whole file.</summary>
        UniTask<bool> DownloadFileAsync(string url, string destinationPath, IProgress<float> progress = null, WebRequestOptions? options = null, CancellationToken ct = default);
        void ClearDiskCache();
    }
}
