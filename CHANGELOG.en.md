# Changelog

> [Chinese](CHANGELOG.md)

All notable user-facing changes to Subline are documented here. Versions follow `major.minor.patch`.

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
