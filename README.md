# System.Windows.Extensions.Native

`EQXMedia.System.Windows.Extensions.Native` is a cross-platform, binary-compatible drop-in replacement for Microsoft's `System.Windows.Extensions` (`System.Media`) package.

Starting with .NET 6, `System.Windows.Extensions` throws `PlatformNotSupportedException` outside Windows. `System.Windows.Extensions.Native` implements the same `System.Media` types and signatures directly on top of each operating system's native audio stack, with zero third-party NuGet dependencies, zero reflection, and full NativeAOT and IL trimming compatibility.

## Why Use It

- **Zero-rewrite migration:** Keeps the exact `System.Media` namespace, base types (`Component`, `ISerializable`), and member signatures. Swap one package reference and keep existing `SoundPlayer` and `SystemSounds` code unchanged.
- **No external runtime dependencies:** Talks directly to native OS audio libraries (`winmm.dll`, `libpulse-simple`, `libasound`, `libc` OSS, `AudioToolbox`, `libaaudio.so`, and Web Audio). No SDL2, OpenAL, FFmpeg, or UI framework dependencies to ship or license.
- **NativeAOT and trimming ready:** Compiled with `<IsAotCompatible>true</IsAotCompatible>` and zero reflection across `.NET 8`, `.NET 9`, `.NET 10`, and `.NET 11`. Consumers need no `ILLink.Descriptors.xml` or trimming workarounds.
- **Thread-safe:** Designed for concurrent multithreaded playback, loading, property access, and disposal, including games and multi-window desktop apps playing overlapping audio.
- **Verified quality:** Backed by a dedicated unit test suite (`System.Windows.Extensions.Native.Tests`) with 69 tests and >82% line coverage, including multithreaded concurrency stress tests and C-ABI native backend tests.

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
- Automatic on-the-fly PCM16 conversion where a platform backend requires it (such as 32-bit float on OSS or 8/24/32-bit integer PCM on Android AAudio)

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

## OS Audio Layer & Multi-Process Mixing

Each backend uses the host OS's shared audio pipeline so multiple applications using `System.Windows.Extensions.Native` can run and play audio simultaneously:

- **Windows (`WinMM`):** Routes through Windows' shared WASAPI mixer, allowing multiple processes to mix concurrently.
- **Linux (`PulseAudio` / `PipeWire`, `ALSA`, `OSS`):** PulseAudio and `pipewire-pulse` provide full multi-process mixing, per-application volume control, and Bluetooth/USB sink routing. The backend automatically reports the host app's `AssemblyProductAttribute` (falling back to entry assembly or process name) and sets `application.icon_name` via native `PULSE_PROP` so desktop mixers display the right app name and icon. On minimal systems without PulseAudio/PipeWire that fall back to ALSA `"default"`, concurrent mixing works when `dmix` is configured; raw hardware ALSA devices without `dmix` may return `EBUSY` to a second process.
- **FreeBSD (`PulseAudio` / `PipeWire`, `OSS`):** Prefers PulseAudio/PipeWire when a desktop sound server is running and falls back to FreeBSD's kernel OSS (`/dev/dsp`), whose built-in `vchans` support concurrent multi-process mixing.
- **macOS & iOS (`AudioQueue`):** CoreAudio mixes multiple apps concurrently on macOS. On iOS, the backend activates `AVAudioSessionCategoryPlayback` (without `MixWithOthers`, starting playback pauses background music apps, which is standard iOS behavior).
- **Android & Android TV (`AAudio`):** Opens output streams with `AAUDIO_SHARING_MODE_SHARED`, allowing Android's `AudioFlinger` to mix audio across concurrent apps without blocking, backed by a bounded background worker pool.
- **Browser / WebAssembly (`Web Audio API`):** Each browser tab uses its own isolated `AudioContext`, and the browser mixes audio across tabs automatically. Note that `PlaySync()` dispatches asynchronously in the browser since the browser main thread cannot block synchronously on Web Audio.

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

## License

MIT License. See [LICENSE](LICENSE) for details. Copyright (c) 2026 EQX Media B.V.
