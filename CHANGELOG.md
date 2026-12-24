# Changelog

All notable changes to `EQXMedia.System.Windows.Extensions.Native` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.2.1] - 2026-12-24

### Fixed
- Updated the GitHub Actions release workflow (`.github/workflows/release.yml`) to pack and publish both `.nupkg` and `.snupkg` (from `System.Windows.Extensions.Native.symbols.nuspec`) from the same build so NuGet.org symbol validation matches the published DLLs' PDB GUIDs.
- Synchronized `<version>` in `System.Windows.Extensions.Native.symbols.nuspec` with `System.Windows.Extensions.Native.nuspec`.

## [1.2.0] - 2026-12-24

### Added
- GitHub Actions CI workflow (`.github/workflows/ci.yml`) with multi-OS builds (`.NET 8–11`, portable & `-browser`), `dotnet format --verify-no-changes`, `-warnaserror`, and SonarQube Cloud integration (`>80%` overall and new-code coverage, 0 open issues).
- GitHub Actions release workflow (`.github/workflows/release.yml`) with passwordless NuGet.org OIDC Trusted Publishing (`NuGet/login`).
- Injectable, zero-reflection, AOT-clean native API hooks and cross-platform unit tests for `WindowsAudioBackend`, `IosAudioBackend`, and `MacOsAudioQueueBackend` (96 tests total).
- `[Serializable]` attribute on `SoundPlayer` for full parity with `System.Windows.Extensions.SoundPlayer`.

### Changed
- Refined synthesized system sounds (`Asterisk`, `Beep`, `Exclamation`) in `SystemSoundSynthesizer`.
- Upgraded internal lock fields to `System.Threading.Lock` on `.NET 9+` (with `object` fallback on `.NET 8`) and migrated `WindowsAudioBackend` / `IosAudioBackend` P/Invokes to `[LibraryImport]`.
- Renamed package icon to `eqxmedia_logo.png`, expanded NuGet `<tags>`, and updated `README.md` badges and absolute links.

## [1.1.0] - 2026-12-23

### Added
- Shared 48 kHz stereo software audio mixer (`AudioMixer` and `AudioMixerVoice`) with linear resampling, mono-to-stereo expansion, clamping, deferred drain completion, and Float32-to-PCM16 conversion.
- Software mixing across all native audio backends so concurrent `Play`, `PlayLooping`, `PlaySync`, and synthesized `PlaySystemSound` calls share a single output stream per backend:
  - **Windows (`WindowsAudioBackend`):** Single triple-buffered WinMM `waveOut` PCM16 stream.
  - **Linux (`PulseAudioBackend`, `AlsaAudioBackend`, `OssAudioBackend`):** Single PulseAudio/PipeWire Float32LE stream, single ALSA PCM16 stream with underrun recovery, and single OSS `/dev/dsp` PCM16 stream.
  - **FreeBSD (`PulseAudioBackend`, `OssAudioBackend`):** Single PulseAudio/PipeWire Float32LE or OSS PCM16 stream.
  - **macOS & iOS (`AppleAudioQueuePlayer`, `MacOsAudioQueueBackend`, `IosAudioBackend`):** Single pull-based CoreAudio `AudioQueue` Float32 stream per backend.
  - **Android (`AndroidAudioBackend`):** Single shared AAudio Float32 stream (replacing the per-sound worker pool).
- Dedicated symbols package manifest (`System.Windows.Extensions.Native.Symbols.nuspec`) for generating clean `.snupkg` symbol packages.
- Expanded unit test suite to 91 tests with dedicated `AudioMixerTests`, `AudioMixerVoiceTests`, and concurrent multi-playback tests across all backends.

### Changed
- Removed `.pdb` files from `System.Windows.Extensions.Native.nuspec` so the main `.nupkg` contains only assemblies, XML documentation, icon, README, and license, while portable PDBs are shipped exclusively in the `.snupkg` symbol package.
- Added NuGet package tags for audio mixing, resampling, polyphonic playback, and native audio APIs (`AudioMixer`, `Mixer`, `Mixing`, `Resampling`, `Polyphonic`, `PCM`, `WinMM`, `CoreAudio`, `AudioQueue`, `WebAudio`).
- Updated `README.md` and `AGENTS.md` to document the shared software mixer architecture and split main/symbols NuGet packaging.

## [1.0.0] - 2026-12-22

### Added
- Initial cross-platform, binary-compatible, NativeAOT- and trimming-compatible drop-in replacement for `System.Windows.Extensions` (`System.Media`).
- Public `System.Media` API surface: `SoundPlayer` (`Component`, `ISerializable`), `SystemSound`, and `SystemSounds` (`Asterisk`, `Beep`, `Exclamation`, `Hand`, `Question`).
- Zero-dependency native OS backends with dynamic `NativeLibrary.TryLoad` detection and graceful fallback:
  - Windows (`winmm.dll` / `MessageBeep`)
  - Linux (`libpulse-simple` -> `libasound` -> `/dev/dsp` -> no-op)
  - FreeBSD (`libpulse-simple` -> `/dev/dsp` -> no-op)
  - macOS and iOS (`AudioToolbox` CoreAudio `AudioQueue` / `AVAudioSession`)
  - Android (`libaaudio.so` NDK AAudio)
  - Browser / WebAssembly (`[JSImport]` Web Audio API `AudioContext`)
- WAV parser (`WavParser`) supporting 8/16/24/32-bit PCM, 32-bit IEEE float, `WAVE_FORMAT_EXTENSIBLE`, and non-standard chunks, plus built-in synthesized system tones (`SystemSoundSynthesizer`).
- Multi-targeting for `.NET 8`, `.NET 9`, `.NET 10`, and `.NET 11` (portable and `-browser` TFMs) with full XML documentation and unit test coverage.
