using SDL;
using static SDL.SDL3;

namespace Pc98;

// Plays 16-bit stereo PCM through an SDL3 audio stream. The emulation thread pushes samples as it produces them.
public sealed unsafe class Audio : IDisposable
{
    readonly SDL_AudioStream* stream;
    readonly short[] tmp = new short[4096];

    public Audio()
    {
        var spec = new SDL_AudioSpec { format = SDL_AUDIO_S16, channels = 2, freq = Opn.Rate };
        stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, IntPtr.Zero);
        if (stream != null) SDL_ResumeAudioStreamDevice(stream);
    }

    public void Push(float[] s, int n)
    {
        if (stream == null) return;
        if (SDL_GetAudioStreamQueued(stream) > Opn.Rate * 4 / 5) return; // over 200 ms queued: drop to keep latency bounded
        for (int i = 0; i < n * 2; i++) tmp[i] = (short)(Math.Clamp(s[i], -1f, 1f) * 32000);
        fixed (short* p = tmp) SDL_PutAudioStreamData(stream, (IntPtr)p, n * 4);
    }

    public void Dispose() { if (stream != null) SDL_DestroyAudioStream(stream); }

    public static void WriteWav(string path, List<short> s)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + s.Count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(Opn.Rate); w.Write(Opn.Rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(s.Count * 2);
        foreach (var v in s) w.Write(v);
    }
}
