---
name: gamecore-web
description: How to load remote JSON configs, banners, avatars, files, and REST/Cloudflare Workers APIs via Core.Web (IWebService) with single-flight deduplication, disk cache TTL, offline fallback, retry, and VRAM-safe IAssetScope cleanup.
---

# GameCore.Web Skill

## Setup
Enabled automatically on `GameCoreRoot` (`_enableWeb = true`), or install manually:
```csharp
container.Install(new WebModuleInstaller(cacheSubFolder: "GameCoreWebCache"));
```

## Common Usage
```csharp
// 1. Load LiveOps / config JSON from Cloudflare R2 or a CDN (with Disk Cache + Offline Fallback!)
var cfg = await Core.Web.GetJsonAsync<LiveEventConfig>(
    "https://cdn.mygame.com/configs/events.json",
    WebRequestOptions.Cached(ttlSeconds: 600),
    ct);

// 2. Call Cloudflare Workers / REST API (POST JSON + Auth Header). Sent once: a lost response does not mean the server did nothing.
//    Only for endpoints that are safe to call twice, ask for retries: new WebRequestOptions { MaxRetries = 2 }
Core.Web.SetDefaultHeader("Authorization", $"Bearer {token}");
var res = await Core.Web.PostJsonAsync<ClaimReq, ClaimRes>("https://api.mygame.com/claim", req, ct: ct);

// 3. Load a PNG/JPG banner / avatar from a URL — IAssetScope frees VRAM when the UI/scene closes!
using var scope = Core.Assets.CreateScope();
Sprite banner = await Core.Web.LoadSpriteAsync("https://cdn.mygame.com/banners/season1.png", scope, WebRequestOptions.Cached(86400), ct);
bannerImage.sprite = banner;

// Or use an AssetHandle directly (remember to Dispose!)
using var texHandle = await Core.Web.LoadTextureAsync(avatarUrl, WebRequestOptions.Cached(3600), ct);

// 4. Download a large file to disk (writes a .tmp file, then moves it atomically; reports progress). TimeoutSeconds = longest wait without data, not the total time
bool ok = await Core.Web.DownloadFileAsync("https://cdn.mygame.com/patch/data.bin", localPath, progress, ct: ct);

// 5. Clear the disk cache when needed
Core.Web.ClearDiskCache();
```

## Key Guarantees
- **Single-Flight**: 20 leaderboard cells loading the same avatar URL send exactly 1 HTTP request.
- **Ref-Counted VRAM**: The same image URL shares one `Texture2D` in memory, destroyed automatically once every handle / `IAssetScope` has ended.
- **Offline Fallback**: When the network is down (`AllowStaleCacheOnError = true`), returns the old cached copy from disk instead of leaving the UI blank.
- **Addressables on Cloudflare R2**: call `await Core.Assets.UpdateCatalogsAsync(ct)` at boot to hot-update the catalog.
