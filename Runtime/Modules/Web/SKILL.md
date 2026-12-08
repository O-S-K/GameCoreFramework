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
// 1. Tải JSON LiveOps / Config từ Cloudflare R2 hoặc CDN (có Disk Cache + Offline Fallback!)
var cfg = await Core.Web.GetJsonAsync<LiveEventConfig>(
    "https://cdn.mygame.com/configs/events.json",
    WebRequestOptions.Cached(ttlSeconds: 600),
    ct);

// 2. Gọi Cloudflare Workers / REST API (POST JSON + Auth Header + Exponential Retry)
Core.Web.SetDefaultHeader("Authorization", $"Bearer {token}");
var res = await Core.Web.PostJsonAsync<ClaimReq, ClaimRes>("https://api.mygame.com/claim", req, ct: ct);

// 3. Tải Banner / Avatar PNG/JPG từ URL — tự xả VRAM khi đóng UI/Scene bằng IAssetScope!
using var scope = Core.Assets.CreateScope();
Sprite banner = await Core.Web.LoadSpriteAsync("https://cdn.mygame.com/banners/season1.png", scope, WebRequestOptions.Cached(86400), ct);
bannerImage.sprite = banner;

// Hoặc dùng AssetHandle trực tiếp (nhớ Dispose!)
using var texHandle = await Core.Web.LoadTextureAsync(avatarUrl, WebRequestOptions.Cached(3600), ct);

// 4. Tải file lớn xuống đĩa (ghi file .tmp rồi move nguyên tử, có báo tiến độ)
bool ok = await Core.Web.DownloadFileAsync("https://cdn.mygame.com/patch/data.bin", localPath, progress, ct: ct);

// 5. Xóa disk cache khi cần
Core.Web.ClearDiskCache();
```

## Key Guarantees
- **Single-Flight**: 20 ô bảng xếp hạng cùng load 1 URL avatar chỉ gửi đúng 1 HTTP request.
- **Ref-Counted VRAM**: Cùng 1 URL ảnh dùng chung 1 `Texture2D` trong RAM, tự `Destroy` khi mọi handle / `IAssetScope` kết thúc.
- **Offline Fallback**: Khi mất mạng (`AllowStaleCacheOnError = true`), tự trả về bản cache cũ trên ổ đĩa thay vì làm trắng UI.
- **Addressables trên Cloudflare R2**: Dùng `await Core.Assets.UpdateCatalogsAsync(ct)` lúc boot để cập nhật nóng catalog.
