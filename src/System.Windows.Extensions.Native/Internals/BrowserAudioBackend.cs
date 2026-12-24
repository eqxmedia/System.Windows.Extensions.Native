#if BROWSER
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;

namespace System.Media.Internals;

[SupportedOSPlatform("browser")]
internal sealed partial class BrowserAudioBackend : IAudioBackend
{
    private const string ModuleName = "system-windows-extensions-native-audio";

    // Self-contained Web Audio API ES module imported via data URI so consumers need zero manual JS files.
    private const string WebAudioModuleJs = """
        let ctx = null;
        let nextId = 1;
        const active = new Map();

        function getCtx() {
            if (!ctx) {
                const AudioCtx = globalThis.AudioContext || globalThis.webkitAudioContext;
                if (!AudioCtx) return null;
                ctx = new AudioCtx();
            }
            if (ctx.state === 'suspended') {
                ctx.resume().catch(() => {});
            }
            return ctx;
        }

        export function playWav(wavBytes, loop) {
            const audioCtx = getCtx();
            if (!audioCtx) return 0;

            const id = nextId++;
            const entry = { cancelled: false, source: null };
            active.set(id, entry);

            const copy = wavBytes.slice().buffer;
            audioCtx.decodeAudioData(copy).then(audioBuffer => {
                if (entry.cancelled) {
                    active.delete(id);
                    return;
                }
                const src = audioCtx.createBufferSource();
                src.buffer = audioBuffer;
                src.loop = !!loop;
                src.connect(audioCtx.destination);
                src.onended = () => {
                    if (active.get(id) === entry) {
                        active.delete(id);
                    }
                };
                entry.source = src;
                src.start(0);
            }).catch(() => {
                active.delete(id);
            });

            return id;
        }

        export function stopPlayback(id) {
            const entry = active.get(id);
            if (!entry) return;
            entry.cancelled = true;
            active.delete(id);
            if (entry.source) {
                try { entry.source.stop(0); } catch {}
                try { entry.source.disconnect(); } catch {}
            }
        }

        export function playSystemTone(kind) {
            const audioCtx = getCtx();
            if (!audioCtx) return;

            const presets = [
                [800, 800, 0.14],
                [880, 1174.66, 0.16],
                [660, 523.25, 0.22],
                [330, 220, 0.26],
                [587.33, 880, 0.17],
            ];
            const [f1, f2, dur] = presets[kind] || presets[0];
            const now = audioCtx.currentTime;
            const osc = audioCtx.createOscillator();
            const gain = audioCtx.createGain();
            osc.type = 'sine';
            osc.frequency.setValueAtTime(f1, now);
            osc.frequency.setValueAtTime(f2, now + dur * 0.5);
            gain.gain.setValueAtTime(0.001, now);
            gain.gain.exponentialRampToValueAtTime(0.18, now + 0.015);
            gain.gain.exponentialRampToValueAtTime(0.001, now + dur);
            osc.connect(gain);
            gain.connect(audioCtx.destination);
            osc.start(now);
            osc.stop(now + dur + 0.02);
        }
        """;

#if NET9_0_OR_GREATER
    private static readonly Lock s_loadSync = new();
#else
    private static readonly object s_loadSync = new();
#endif
    private static volatile Task? s_moduleLoadTask;

    public BrowserAudioBackend()
    {
        EnsureModuleLoaded();
    }

    public IAudioPlayback Play(WavAudioData wav, bool loop)
    {
        var playback = new BrowserAudioPlayback();
        if (s_moduleLoadTask is { IsCompletedSuccessfully: true })
        {
            playback.SetPlaybackId(JsPlayWav(wav.RawWavBytes, loop));
            return playback;
        }

        _ = PlayAfterLoadAsync(wav, loop, playback);
        return playback;
    }

    public void PlaySync(WavAudioData wav)
    {
        // Browser main thread cannot block synchronously on Web Audio; fire playback asynchronously.
        Play(wav, loop: false);
    }

    public void PlaySystemSound(SystemSoundKind kind)
    {
        if (s_moduleLoadTask is { IsCompletedSuccessfully: true })
        {
            JsPlaySystemTone((int)kind);
            return;
        }

        _ = PlaySystemToneAfterLoadAsync((int)kind);
    }

    private static Task EnsureModuleLoaded()
    {
        Task? existing = s_moduleLoadTask;
        if (existing is not null)
        {
            return existing;
        }

        lock (s_loadSync)
        {
            if (s_moduleLoadTask is null)
            {
                string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(WebAudioModuleJs));
                s_moduleLoadTask = JSHost.ImportAsync(ModuleName, $"data:text/javascript;base64,{base64}");
            }

            return s_moduleLoadTask;
        }
    }

    private static async Task PlayAfterLoadAsync(WavAudioData wav, bool loop, BrowserAudioPlayback playback)
    {
        try
        {
            await EnsureModuleLoaded().ConfigureAwait(false);
            if (!playback.IsStopped)
            {
                playback.SetPlaybackId(JsPlayWav(wav.RawWavBytes, loop));
            }
        }
        catch
        {
            // Ignore JS interop failures when AudioContext is unavailable.
        }
    }

    private static async Task PlaySystemToneAfterLoadAsync(int kind)
    {
        try
        {
            await EnsureModuleLoaded().ConfigureAwait(false);
            JsPlaySystemTone(kind);
        }
        catch
        {
            // Ignore JS interop failures.
        }
    }

    [JSImport("playWav", ModuleName)]
    private static partial int JsPlayWav(byte[] wavBytes, bool loop);

    [JSImport("stopPlayback", ModuleName)]
    private static partial void JsStopPlayback(int id);

    [JSImport("playSystemTone", ModuleName)]
    private static partial void JsPlaySystemTone(int kind);

    private sealed class BrowserAudioPlayback : IAudioPlayback
    {
#if NET9_0_OR_GREATER
        private readonly Lock _sync = new();
#else
        private readonly object _sync = new();
#endif
        private int _playbackId;
        private volatile bool _stopped;

        public bool IsStopped => _stopped;

        public void SetPlaybackId(int id)
        {
            bool stopNow = false;
            lock (_sync)
            {
                if (_stopped)
                {
                    stopNow = id > 0;
                }
                else
                {
                    _playbackId = id;
                }
            }

            if (stopNow)
            {
                try
                {
                    JsStopPlayback(id);
                }
                catch
                {
                    // Ignore JS interop errors during shutdown.
                }
            }
        }

        public void Stop()
        {
            int id;
            lock (_sync)
            {
                _stopped = true;
                id = _playbackId;
                _playbackId = 0;
            }

            if (id > 0)
            {
                try
                {
                    JsStopPlayback(id);
                }
                catch
                {
                    // Ignore JS interop errors during shutdown.
                }
            }
        }

        public void Dispose() => Stop();
    }
}
#endif
