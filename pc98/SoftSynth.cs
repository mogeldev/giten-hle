using MeltySynth;

namespace Pc98;

// MIDI synth for systems without one (Linux): renders the MPU's MIDI with a SoundFont and mixes it into the FM output.
public sealed class SoftSynth
{
    readonly Synthesizer synth;
    float[] l = new float[1024], r = new float[1024];

    public SoftSynth(string sf2) { synth = new Synthesizer(sf2, Opn.Rate); }

    // A .sf2 next to the game wins, then the bundled SC-55 one, then the usual distro locations (fluid-soundfont-gm...).
    public static string Find(string root)
    {
        var own = Directory.EnumerateFiles(root, "*.sf2").FirstOrDefault();
        if (own != null) return own;
        var shipped = Path.Combine(AppContext.BaseDirectory, "soundfonts", "Roland.SC-55.sf2"); // bundled with Linux builds
        if (File.Exists(shipped)) return shipped;
        var dirs = new[] { "/usr/share/soundfonts", "/usr/share/sounds/sf2", "/usr/share/sounds/sf3", "/usr/local/share/soundfonts" };
        var files = dirs.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.sf2")).ToList();
        return files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("FluidR3_GM", StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
    }

    public void Short(int st, int a, int b) => synth.ProcessMidiMessage(st & 0x0F, st & 0xF0, a, b);

    public void Mix(float[] buf, int n)
    {
        if (l.Length < n) { l = new float[n]; r = new float[n]; }
        synth.Render(l.AsSpan(0, n), r.AsSpan(0, n));
        for (int i = 0; i < n; i++) { buf[i * 2] += l[i]; buf[i * 2 + 1] += r[i]; }
    }
}
