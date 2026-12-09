---
name: gamecore-release-check
description: Comprehensive pre-release verification checklist for mobile builds (Prod BuildProfile, GAMECORE_DEBUG stripped, Security/Obfuz/GCSB audit, Performance tiers, depgraph, and full test suite).
---

# GameCore Pre-Release Verification Checklist

Run this skill before cutting any Staging/Production APK, AAB, or iOS build.

## 1. Architecture & Clean Code Gate
- [ ] Run `python tools/depgraph.py --root . --check` → **0 Errors, 0 Warnings**.
- [ ] Unity Editor Console → **0 compile errors, 0 warnings**.
- [ ] All EditMode unit tests across all installed packages PASS (`run_tests`).

## 2. Build Profile & Define Gate
- [ ] Open `GameCore -> Dashboard (Hub) -> Build & Release` and select the **Prod** `GameCoreBuildProfileSO`.
- [ ] Confirm `GAMECORE_DEBUG` is **STRIPPED** (`ForbidDefines` verified).
- [ ] Confirm `DevelopmentBuild == false`, `ScriptingBackend == IL2CPP`, `BuildAppBundle == true` (for Google Play), and Custom Keystore is configured.
- [ ] Confirm QA Webhook config (`GameCoreDebugWebhookConfig.asset`) is disabled or excluded from Prod builds.

## 3. Security Gate (when `com.gamecore.security` is installed)
- [ ] Run `SecurityPreBuildAuditor.RunAudit(forReleaseBuild: true)` → **0 Errors**.
- [ ] Verify `ObfuzBootstrap.cs` has `[ObfuzIgnore]` + `[Preserve]`.
- [ ] Verify `EncryptedAssetBundleProvider` is preserved in Obfuz rules and `Assets/link.xml`.
- [ ] Verify `GameCoreSecurityKeyVault` is NOT name-locked and zero plaintext keys exist in scenes/Resources.
- [ ] Verify `symbol-mapping.xml` is backed up to `ReleaseSymbols/` for stacktrace de-obfuscation.

## 4. Data & Performance Gate
- [ ] Bake & validate all `DataTableBaseSO` assets (`Data Tables & Baker` tab) → **0 bake errors**.
- [ ] Verify `PerformanceProfileSO` presets (`Low / Medium / High / Ultra`) and `OverrideTierInEditor == false`.
- [ ] Run `UIAnimationMenuItems.AuditScenePerformance()` → **0 Layout-Rebuild warnings**.

## 5. Build & Smoke Test
- [ ] Execute local or CI build via `GameCoreBuildRunner.Build(prodProfile)` or `GameCoreBuildCLI.BuildFromCommandLine`.
- [ ] Smoke-test cold boot, save/load, main gameplay loop, and popup open/close on a physical target device.
