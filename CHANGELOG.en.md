# Changelog

> [Chinese](CHANGELOG.md)

All notable user-facing changes to Subline are documented here. Versions follow `major.minor.patch`.

## [0.1.3] - 2026-12-21

### Fixed

- Fixed dubbing failures when the reference audio is not WAV (such as mp3): non-WAV or incompatible reference audio is now converted to the engine's target WAV before the service starts (qwen3-tts also resamples to 24 kHz mono 16-bit) and cached, with a clear prompt when ffmpeg is not configured.

## [0.1.2] - 2026-12-14

### Changed

- Release packages now bundle only the GTCRN speech enhancement model; SenseVoice and the punctuation model are downloaded in the app on first use.
- Upgraded Avalonia to 12.2.1 and Microsoft.Extensions.DependencyInjection to 10.0.16.
- Updated README screenshots and trimmed the documentation index.

### Fixed

- Fixed the China edition's "Check for updates" always failing because `update.json` could not be parsed.
- Fixed the International edition's update download link possibly selecting the China edition installer.

## [0.1.1] - 2026-12-14

### Added

- Added Cohere Transcribe 2 and Cohere Transcribe 2 Nano speech recognition models (14 languages); the previous-generation Cohere Transcribe is kept only for existing installs.
- Local model cards show concrete supported languages, truncated after four with a tooltip for the full list.
- Engine cards prompt for an upgrade when the installed version is older than the manifest: the International edition can update in one click, while the China edition links to the Netdisk download page.
- Importing offline engine packages now accepts official release archives (zip / tar.gz / tgz).

### Changed

- Updated the crispasr, audio.cpp and llama.cpp engine manifests to newer versions with size metadata.
- Removed the bulk "Remove selected" toolbar button in the file explorer; each file row now has its own delete button (the Delete shortcut is unchanged).

## [0.1.0] - 2026-12-10

First public release.

### Added

- Local subtitle workflow: speech recognition, punctuation restoration, translation, dubbing, subtitle burn-in and audio/video merging.
- Batch task queue: grouped by file type, per-item retry, rerun failed items only, and a shortcut to the output directory when a task finishes.
- Runtime management: crispasr / audio.cpp / llama.cpp engines, platform variant selection, and offline runtime package import/export.
- Model management: automatic installation of bundled models, model package import/export, and browsing by purpose.
- Preflight checks for runtimes and models before a task starts, listing missing items with download entries.
- Three UI languages (Simplified Chinese / English / Japanese) with instant switching.
- Preferences: default subtitle style, translation parameters, dubbing parameters, proxy, appearance and window state memory.
- Tray residency: closing the window keeps the app in the tray, and tasks keep running in the background.

### Changed

- Model and output directories are fixed to the user data directory; custom paths were removed and old directories are migrated on startup.
- The release package now bundles three models (SenseVoice Small Q4, ct-transformer punctuation and GTCRN) and no longer bundles engines.
- China edition installers and offline model/runtime packages are distributed through Quark and Baidu Netdisk; the International edition uses GitHub Releases.
- In-app GitHub downloads use a mirror by default in the China edition; the International edition connects directly.

### Fixed

- Fixed engines and ffmpeg being unwritable when Linux installs to a read-only directory.
- Fixed Linux rpm packaging failing because of relative paths.
- Fixed the Windows release pipeline failing on script encoding during model download.
