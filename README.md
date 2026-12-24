# System.Windows.Extensions.Native

[![NuGet](https://img.shields.io/nuget/v/EQXMedia.System.Windows.Extensions.Native.svg)](https://www.nuget.org/packages/EQXMedia.System.Windows.Extensions.Native) [![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/eqxmedia/System.Windows.Extensions.Native/blob/master/LICENSE)
[![.NET (master)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml?query=branch%3Amaster) [![.NET (dev)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml/badge.svg?branch=dev)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml?query=branch%3Adev) [![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=eqxmedianl_System.Windows.Extensions.Native&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=eqxmedianl_System.Windows.Extensions.Native) [![NuGet Version](https://img.shields.io/nuget/v/EQXMedia.System.Windows.Extensions.Native.svg)](https://www.nuget.org/packages/EQXMedia.System.Windows.Extensions.Native/) [![NuGet Downloads](https://img.shields.io/nuget/dt/EQXMedia.System.Windows.Extensions.Native.svg)](https://www.nuget.org/packages/EQXMedia.System.Windows.Extensions.Native/) [![License](https://img.shields.io/github/license/eqxmedia/System.Windows.Extensions.Native.svg)](https://github.com/eqxmedia/System.Windows.Extensions.Native/blob/master/LICENSE)

| Branch | CI | Quality Gate | Coverage |
| --- | --- | --- | --- |
| **`master`** | [![CI (master)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml?query=branch%3Amaster) | [![Quality Gate (master)](https://sonarcloud.io/api/project_badges/measure?project=eqxmedianl_System.Windows.Extensions.Native&branch=master&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=eqxmedianl_System.Windows.Extensions.Native&branch=master) | [![Coverage (master)](https://sonarcloud.io/api/project_badges/measure?project=eqxmedianl_System.Windows.Extensions.Native&branch=master&metric=coverage)](https://sonarcloud.io/summary/new_code?id=eqxmedianl_System.Windows.Extensions.Native&branch=master) |
| **`dev`** | [![CI (dev)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml/badge.svg?branch=dev)](https://github.com/eqxmedia/System.Windows.Extensions.Native/actions/workflows/ci.yml?query=branch%3Adev) | [![Quality Gate (dev)](https://sonarcloud.io/api/project_badges/measure?project=eqxmedianl_System.Windows.Extensions.Native&branch=dev&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=eqxmedianl_System.Windows.Extensions.Native&branch=dev) | [![Coverage (dev)](https://sonarcloud.io/api/project_badges/measure?project=eqxmedianl_System.Windows.Extensions.Native&branch=dev&metric=coverage)](https://sonarcloud.io/summary/new_code?id=eqxmedianl_System.Windows.Extensions.Native&branch=dev) |

`EQXMedia.System.Windows.Extensions.Native` is a cross-platform, binary-compatible drop-in replacement for Microsoft's `System.Windows.Extensions` (`System.Media`) package.

Starting with .NET 6, `System.Windows.Extensions` throws `PlatformNotSupportedException` outside Windows. `System.Windows.Extensions.Native` implements the same `System.Media` types and signatures directly on top of each operating system's native audio stack, with zero third-party NuGet dependencies, zero reflection, and full NativeAOT and IL trimming compatibility.

## Why Use It

- **Zero-rewrite migration:** Keeps the exact `System.Media` namespace, base types (`Component`, `ISerializable`), and member signatures. Swap one package reference and keep existing `SoundPlayer` and `SystemSounds` code unchanged.
- **No external runtime dependencies:** Talks directly to native OS audio libraries (`winmm.dll`, `libpulse-simple`, `libasound`, `libc` OSS, `AudioToolbox`, `libaaudio.so`, and Web Audio). No SDL2, OpenAL, FFmpeg, or UI framework dependencies to ship or license.
- **NativeAOT and trimming ready:** Compiled with `<IsAotCompatible>true</IsAotCompatible>` and zero reflection across `.NET 8`, `.NET 9`, `.NET 10`, and `.NET 11`. Consumers need no `ILLink.Descriptors.xml` or trimming workarounds.
- **Thread-safe:** Designed for concurrent multithreaded playback, loading, property access, and disposal, including games and multi-window desktop apps playing overlapping audio.
- **Built-in software audio mixer:** All native backends share a 48 kHz stereo software mixer that resamples and mixes overlapping `Play`, `PlayLooping`, `PlaySync`, and synthesized `SystemSounds` calls onto a single output stream per backend, while the browser backend mixes natively via Web Audio's shared `AudioContext`.
- **Verified quality:** Backed by a dedicated unit test suite (`System.Windows.Extensions.Native.Tests`) with 96 tests, including mixer, multithreaded concurrency, and C-ABI native backend tests.

## Supported Platforms & Backends

| Platform | Native Audio Backend | Target Frameworks |
| --- | --- | --- |
| **Windows** | WinMM (`winmm.dll`) via shared WASAPI mixer | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| **Linux** | PulseAudio / PipeWire (`libpulse-simple`) -> ALSA (`libasound`) -> OSS (`/dev/dsp`) | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| **FreeBSD** | PulseAudio / PipeWire (`libpulse-simple`) -> OSS (`/dev/dsp`) | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| **macOS / iOS** | CoreAudio AudioQueue (`AudioToolbox`) | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| **Android / Android TV** | Android NDK AAudio (`libaaudio.so`) | `net8.0`, `net9.0`, `net10.0`, `net11.0` |
| **Browser / WebAssembly** | Web Audio API (`AudioContext`) | `net8.0-browser`, `net9.0-browser`, `net10.0-browser`, `net11.0-browser` |

On Linux and FreeBSD, optional sound servers are probed at runtime via `NativeLibrary.TryLoad`. If a PulseAudio or `pipewire-pulse` daemon is not running, the library automatically falls back to ALSA (Linux) or OSS (`/dev/dsp`), and finally to a safe no-op backend on headless machines without audio hardware.

## Included APIs & WAV Format Support

### Public API Surface (`System.Media`)

- **`SoundPlayer`** (`Component`, `ISerializable`):
  - `SoundLocation` (local file path, `file://` URI, or HTTP/HTTPS URL), `Stream`, `LoadTimeout`, `IsLoadCompleted`, `Tag`
  - `Load()`, `LoadAsync()`, `Play()`, `PlayLooping()`, `PlaySync()`, `Stop()`
  - `LoadCompleted`, `SoundLocationChanged`, `StreamChanged` events
- **`SystemSound`** and **`SystemSounds`**:
  - `SystemSounds.Asterisk`, `SystemSounds.Beep`, `SystemSounds.Exclamation`, `SystemSounds.Hand`, `SystemSounds.Question`

### Supported WAV Formats

- Uncompressed PCM: **8-bit, 16-bit, 24-bit, and 32-bit** (mono and multi-channel)
- IEEE Floating Point: **32-bit float**
- `WAVE_FORMAT_EXTENSIBLE` (`0xFFFE`) containers and non-standard/padded chunks (such as `JUNK` or `LIST`)
- Automatic on-the-fly resampling (48 kHz stereo), mono-to-stereo expansion, and Float32 / PCM16 output conversion via the built-in software mixer (`AudioMixer`) across all native backends

## Getting Started

### 1. Install the Package

Replace `System.Windows.Extensions` with `EQXMedia.System.Windows.Extensions.Native`:

```bash
dotnet remove package System.Windows.Extensions
dotnet add package EQXMedia.System.Windows.Extensions.Native
```

### 2. Play System Sounds and WAV Files

```csharp
using System.Media;

// Play an OS notification sound
SystemSounds.Beep.Play();

// Play a WAV file asynchronously
using var player = new SoundPlayer("assets/notification.wav");
player.Load();
player.Play();
```

### 3. Play From an In-Memory Stream or Loop Background Audio

```csharp
using System.Media;

byte[] wavBytes = File.ReadAllBytes("assets/music.wav");
using var stream = new MemoryStream(wavBytes, writable: false);
using var musicPlayer = new SoundPlayer(stream);

musicPlayer.LoadCompleted += (_, e) =>
{
    if (e.Error is null && !e.Cancelled)
    {
        musicPlayer.PlayLooping();
    }
};

musicPlayer.LoadAsync();

// Later:
musicPlayer.Stop();
```

## In-Process Software Mixer & Multi-Process Mixing

All native backends share a built-in 48 kHz stereo software mixer (`AudioMixer` / `AudioMixerVoice`) that mixes overlapping `Play`, `PlayLooping`, `PlaySync`, and synthesized `PlaySystemSound` calls onto a single native output stream per backend, while each backend also integrates with the host OS's shared audio pipeline for multi-process mixing:

- **Windows (`WinMM`):** Mixes concurrent playbacks onto a single triple-buffered PCM16 `waveOut` handle routed through Windows' shared WASAPI mixer, allowing multiple processes to mix concurrently.
- **Linux (`PulseAudio` / `PipeWire`, `ALSA`, `OSS`):** PulseAudio and `pipewire-pulse` receive a single Float32LE mixed stream with full multi-process mixing, per-application volume control, and Bluetooth/USB sink routing. The backend automatically reports the host app's `AssemblyProductAttribute` (falling back to entry assembly or process name) and sets `application.icon_name` via native `PULSE_PROP` so desktop mixers display the right app name and icon. ALSA (`"default"`) and OSS (`/dev/dsp`) fallbacks mix concurrent in-process sounds onto a single PCM16 stream; multi-process mixing works when `dmix` (ALSA) or kernel `vchans` (OSS) are enabled.
- **FreeBSD (`PulseAudio` / `PipeWire`, `OSS`):** Prefers PulseAudio/PipeWire (Float32LE mixer stream) when a desktop sound server is running and falls back to FreeBSD's kernel OSS (`/dev/dsp`, PCM16 mixer stream), whose built-in `vchans` support concurrent multi-process mixing.
- **macOS & iOS (`AudioQueue`):** Pulls mixed Float32 audio into a single shared CoreAudio `AudioQueue` per backend. CoreAudio mixes multiple apps concurrently on macOS; on iOS, the backend activates `AVAudioSessionCategoryPlayback` (standard iOS behavior).
- **Android & Android TV (`AAudio`):** Opens a single shared Float32 output stream with `AAUDIO_SHARING_MODE_SHARED`, mixing concurrent in-process playbacks through the built-in software mixer while allowing Android's `AudioFlinger` to mix audio across concurrent apps without blocking.
- **Browser / WebAssembly (`Web Audio API`):** Uses a single shared `AudioContext` per tab, natively mixing unlimited concurrent `AudioBufferSourceNode` and `OscillatorNode` playbacks on the browser's audio rendering thread. Note that `PlaySync()` dispatches asynchronously in the browser since the browser main thread cannot block synchronously on Web Audio.

## Engineering Guarantees

- **NativeAOT & Trimming:** `<IsAotCompatible>true</IsAotCompatible>` is enforced in the build with `-warnaserror`. All native calls use `NativeLibrary.TryLoad` with `delegate* unmanaged[Cdecl]` function pointers, `[DllImport]`, or `[JSImport]` (under `#if BROWSER`).
- **Thread Safety:** Mutable state in `SoundPlayer` and every playback handle is synchronized with locks, `Volatile`, and `Interlocked` operations. Concurrent `Load()` calls serialize `Stream` reads, `Dispose()` is atomic and idempotent, superseded playbacks are stopped and cleaned up with zero handle leaks, and worker thread sequence IDs use `ulong`.
- **Coding Standards:** Follows Microsoft's .NET Coding Conventions (`EnforceCodeStyleInBuild=true`, `.editorconfig`, full XML documentation included in the NuGet package).

## Building & Testing From Source

```bash
# Build the library
dotnet build src/System.Windows.Extensions.Native/System.Windows.Extensions.Native.csproj -c Release

# Run the unit test suite
dotnet test tests/System.Windows.Extensions.Native.Tests/System.Windows.Extensions.Native.Tests.csproj

# Run tests with code coverage
dotnet test tests/System.Windows.Extensions.Native.Tests/System.Windows.Extensions.Native.Tests.csproj --collect:"XPlat Code Coverage"
```

## Changelog

See [CHANGELOG.md](https://github.com/eqxmedia/System.Windows.Extensions.Native/blob/master/CHANGELOG.md) for the full release history.

## License

MIT License. See [LICENSE](https://github.com/eqxmedia/System.Windows.Extensions.Native/blob/master/LICENSE) for details. Copyright (c) 2026 EQX Media B.V.
