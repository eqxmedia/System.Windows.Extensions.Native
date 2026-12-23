# System.Windows.Extensions.Native Repository Rules

## File & Namespace Organization
- **One Item Per File**: Every top-level type (`class`, `struct`, `enum`, `interface`, delegate/`EventHandler`, etc.) must live in its own separate `.cs` file whose file name matches the type name.
- **Internal Sub-Namespaces**: Place internal top-level classes and helper types in `.Internals` sub-namespaces (e.g., `System.Media.Internals`).
- **File-Scoped Namespaces & `using` Directives**: Use file-scoped `namespace` declarations (`namespace System.Media;`). Place all `using` directives outside the namespace at the top of the file, sorted alphabetically with `System.*` namespaces first, and remove unused `using` directives.

## Microsoft .NET Coding Standard & Documentation
Follow Microsoft's official C# Coding Conventions, `dotnet/runtime` C# coding style, and `.editorconfig` across all source files:
- **Formatting & Allman Braces**:
  - Use 4 spaces per indentation level (never tabs), UTF-8 encoding, no trailing whitespace, and a final newline.
  - Place opening and closing braces (`{` and `}`) on their own lines (Allman style).
  - Always use braces `{ ... }` for every control-flow body (`if`, `else`, `for`, `foreach`, `while`, `do`, `lock`, `fixed`), even when the body is a single statement.
- **Naming Conventions**:
  - `PascalCase` for namespaces, types (`class`, `struct`, `record`, `enum`, `delegate`), enum members, methods, properties, events, and all `const` fields/locals.
  - `IPascalCase` (prefixed with `I`) for interfaces; `T` or `TPascalCase` for generic type parameters.
  - `camelCase` for method/constructor/indexer parameters and local variables.
  - `_camelCase` for `private` (and `private protected`) instance fields.
  - `s_camelCase` for `private` and `internal` `static` (non-`const`, non-`[ThreadStatic]`) fields.
  - `t_camelCase` for `[ThreadStatic]` fields.
  - *Compatibility Precedence*: Never rename `public` or `protected` types, members, or public parameter names when doing so would diverge from `System.Windows.Extensions`.
- **Modifiers, Types & Expressions**:
  - Always specify explicit accessibility modifiers (`public`, `protected`, `internal`, `private`, etc.) on every type and non-interface member, following standard .NET modifier ordering (`accessibility` -> `static` -> `virtual`/`abstract`/`sealed`/`override` -> `readonly`/`volatile` -> `unsafe` -> `async`).
  - Mark fields `readonly` whenever they are not reassigned after construction.
  - Use C# predefined type keywords (`int`, `float`, `double`, `byte`, `bool`, `string`, `object`) instead of BCL type names (`Int32`, `String`, `Boolean`, etc.).
  - Omit unnecessary `this.` qualifications unless required to disambiguate an identifier.
  - Use `var` only when the type is clearly apparent from the right-hand side; prefer explicit types for built-in numeric primitives or non-obvious return types.
  - Prefer `nameof(...)` over string literals for parameter/member names and `is null` / `is not null` for null checks.
- **Build Enforcement & XML Documentation**:
  - Keep `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>`, `<GenerateDocumentationFile>true</GenerateDocumentationFile>`, and `<IsAotCompatible>true</IsAotCompatible>` enabled.
  - Document all `public` and `protected` types and members with XML doc comments (`CS1591` must stay at zero warnings).
  - All changes must pass `dotnet format --verify-no-changes` and build with `-warnaserror` (zero warnings, zero errors, including all `IL2xxx`/`IL3xxx` trimming and AOT analyzer diagnostics).

## Binary Compatibility with `System.Windows.Extensions`
- **Full Binary Compatibility**: Every public/protected class, struct, enum, interface, and delegate must remain 100% binary compatible with Microsoft's `System.Windows.Extensions` (`System.Media`):
  - Match exact namespace (`System.Media`), type name, accessibility, `sealed`/`abstract`/`static` modifiers, base class hierarchy (`Component`, etc.), and implemented interfaces (`ISerializable`, `IDisposable`, etc.).
  - Match exact public/protected constructor, method, property, and event signatures (parameter types, parameter names, return types, modifiers, and virtual/override declarations).

## Zero-Dependency Native OS Backend Architecture
- **Zero External Dependencies**: Keep this library dependency-free (no third-party NuGet packages and no UI framework references such as Avalonia).
- **Isolated Backends & Shared Mixer**: Keep each native audio backend in its own internal class implementing `IAudioBackend` / `IAudioPlayback` (`WindowsAudioBackend`, `PulseAudioBackend`, `AlsaAudioBackend`, `OssAudioBackend`, `MacOsAudioQueueBackend`, `IosAudioBackend`, `AppleAudioQueuePlayer`, `AndroidAudioBackend`, `BrowserAudioBackend`). All native (`#if !BROWSER`) backends must route playback through the shared `AudioMixer` / `AudioMixerVoice` (48 kHz stereo) so concurrent `Play`, `PlayLooping`, `PlaySync`, and synthesized `PlaySystemSound` calls mix onto a single output stream per backend, while `BrowserAudioBackend` mixes natively via Web Audio's shared `AudioContext`.
- **Platform-Independent Naming**: Name backends after the audio stack rather than a single OS when they apply across multiple OSes (e.g., `PulseAudioBackend`, `AlsaAudioBackend`, `OssAudioBackend`).
- **Dynamic Loading & Graceful Fallback**: Load optional native libraries dynamically (`NativeLibrary.TryLoad` + unmanaged function pointers) and probe server availability before selecting a backend so missing sound daemons never throw:
  - **Linux**: `PulseAudioBackend` (PulseAudio / PipeWire) -> `AlsaAudioBackend` -> `OssAudioBackend` -> `NullAudioBackend`.
  - **FreeBSD**: `PulseAudioBackend` (PulseAudio / PipeWire) -> `OssAudioBackend` -> `NullAudioBackend`.
  - **Android**: Native NDK `libaaudio.so` (`AAudio`) with zero managed reflection or JNI wrappers.
- **OS ABI & Browser Guards**: Account for OS-specific native ABI differences (such as FreeBSD vs. Linux `ioctl` request flags and `libc` sonames), and keep WebAssembly `[JSImport]` code gated behind `#if BROWSER`.

## NativeAOT & Trimming Compatibility
- **100% AOT & Trim Clean**: `<IsAotCompatible>true</IsAotCompatible>` must remain enabled and every target framework must compile with **zero** trimming (`IL2xxx`) and AOT (`IL3xxx`) warnings under `-warnaserror`.
- **No Unbounded Reflection or Dynamic Code Generation**: Never use `Assembly.GetType`, `Type.GetMethod`, `Activator.CreateInstance`, `Reflection.Emit`, or unannotated reflection. Prefer direct native C API interop (`NativeLibrary.TryLoad` + `delegate* unmanaged[Cdecl]` or `[DllImport]`/`[JSImport]`) so consumers need no linker descriptors (`ILLink.Descriptors.xml`) or `[UnconditionalSuppressMessage]` workarounds.

## Thread Safety & Multithreading
- **Full Thread Safety**: All public and internal classes must be safe under concurrent multithreaded calls (`Play`, `PlayLooping`, `PlaySync`, `Stop`, `Load`, `LoadAsync`, property getters/setters, `SystemSounds.*.Play`, and `Dispose`).
- **Synchronization & Memory Visibility**:
  - Protect shared mutable state with locks, `Volatile`, or `Interlocked` operations (including native driver-mutated flags such as WinMM `WaveHdr.Flags`).
  - Serialize `Stream` reads during loading so concurrent loads cannot corrupt stream positions.
  - Make `Dispose()` atomic and idempotent (`Interlocked.Exchange`), and ensure superseded or post-dispose playbacks are immediately stopped and disposed with zero native handle leaks.
  - Never dispose a `CancellationTokenSource`, wait handle, or native handle while a worker or native callback thread may still access it.

## Unit Testing Conventions
- **Matching Test Assembly**: Place unit test classes inside a dedicated test assembly named `[AssemblyName].Tests` matching the assembly under test (i.e., `System.Windows.Extensions.Native.Tests` under `tests/System.Windows.Extensions.Native.Tests/`).
- **One Test Class Per Subject Type**: Place unit tests for each subject class in a dedicated test class named `[ClassName]Tests` (e.g., `SoundPlayerTests`, `SystemSoundTests`, `SystemSoundsTests`, `WavParserTests`, `SystemSoundSynthesizerTests`).
- **Matching Separate File**: Each `[ClassName]Tests` class must live in its own separate `.cs` file whose file name matches the test class name (`[ClassName]Tests.cs`).
- **Minimum >80% Coverage (Overall & New Code)**: Maintain **>80% line coverage** (and SonarQube Cloud coverage) on both **overall code** and **new code** as measured by SonarQube Cloud on Linux CI (`ubuntu-latest`). Design OS-specific native backends with injectable internal native API hooks (zero reflection, AOT-clean) so all playback, mixing, and error paths are unit-tested cross-platform rather than skipped on non-native OSes.

## Multi-Targeting & NuGet Packaging
- **Naming**: Assembly name is `System.Windows.Extensions.Native`, NuGet package ID is `EQXMedia.System.Windows.Extensions.Native`, and `<RootNamespace>` is `System.Media`.
- **Supported Targets & Separate Symbols Nuspec**: Keep the library building cleanly across `.NET 8`, `.NET 9`, `.NET 10`, and `.NET 11` (both portable and `-browser` TFMs). Keep `<Version>` in `System.Windows.Extensions.Native.csproj`, `CHANGELOG.md`, `System.Windows.Extensions.Native.nuspec` (DLL + XML docs + `eqxmedia_logo.png`/`README.md`/`LICENSE`, **no** `.pdb` files), and `System.Windows.Extensions.Native.Symbols.nuspec` (`SymbolsPackage`, portable `.pdb` files only for `.snupkg`) synchronized for every release.
