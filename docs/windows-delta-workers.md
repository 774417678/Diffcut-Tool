# Windows RPG Maker MV/MZ differential image loading

The bridge uses Node `worker_threads` when the game's NW.js supports them, without changing the asset or index formats. Asynchronous image loads and whole-file reads use the CPU pool. Synchronous file reads retain the original path. Unsupported runtimes or worker infrastructure failures fall back to the original loader; damaged image data still reports an error.

- In the Windows launcher, open **Settings → Performance → Differential image Worker pool** to choose a maximum of `0`–`4` workers (default `2`). `0` disables the pool. The launcher passes the choice as `DCTOOL_DELTA_WORKERS` when starting an MV/MZ differential build, including through its quick-launch shortcut. For a standalone launch, set that environment variable directly. Workers are created on demand and released after 30 seconds idle.
- `DCTOOL_DELTA_PROFILE=1` enables additive stage timings in `window.CgtDelta.stats.stageMs`. Timings are elapsed milliseconds per job, may overlap, and do not include Chromium's final image decode. File read timings include waiting for the JS callback, so in single-threaded mode they can be inflated by reconstruction on that thread. Snapshot before and after a sample to isolate its totals. `peakWorkers` and `workerFallbacks` help verify which path ran.
- **RGBA 直传（实验性，仅 MV）** defaults off. On supported MV 1.6 runtimes it sends verified RGBA directly to a Bitmap source, skipping PNG encoding and Chromium PNG decode. Images with other color metadata and plugins that request file bytes still take the PNG route. Turn it off if a plugin expects an HTMLImageElement or memory usage is too high.
- Windows x64 portable builds automatically use the packaged C++ PNG codec (Windows Imaging Component via Node-API); there is no UI toggle. Missing or incompatible addons use JavaScript. Native base pixels must match the existing expected digest, otherwise JavaScript decodes the base. `nativeDecode`, `nativeEncode`, `nativeFallback`, and `window.CgtDirect` expose which paths ran.
- Existing standalone or shared-runtime games with a previously embedded `cgt-delta.js` keep that copy until their loader is updated or the game is rebuilt. DCTool-dependent exports use the installed bridge. No game files are changed by loading images.

## Building and verifying the native codec

`python build.py` requires an x64 MinGW-w64 C++ compiler on `PATH` (`g++`), or set `DCTOOL_CXX` to its executable. The build fails if the codec cannot be built. It writes `app/rpg/cgt-png/cgt-png-native.node`, which is included in the portable package as `rpg/cgt-png/cgt-png-native.node`; standalone embedded builds can copy it to the directory containing their loader. WIC is part of Windows, so no separate codec DLL, Node SDK, or Node-specific import library is required.

Run `node tests/native-png.test.js` after building. The Windows v2.5.5 updater can install the v2.6.1 full archive because the addon is under its existing `rpg/cgt-png/` allowance. The v2.5.5 incremental installer does not allow that new file; use the full archive for this upgrade.

Run the Worker regression with `node tests/delta-workers.test.js` or through the Python test suite.
