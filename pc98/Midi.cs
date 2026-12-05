using System.Runtime.InteropServices;

namespace Pc98;

// MIDI out through winmm (the MIDI mapper, normally the Microsoft GS Wavetable Synth).
public sealed class Midi : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct MidiHdr { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags; public IntPtr Next, Reserved; public int Offset; public IntPtr R0, R1, R2, R3; }
    [DllImport("winmm")] static extern int midiOutOpen(out IntPtr h, int dev, IntPtr cb, IntPtr inst, int flags);
    [DllImport("winmm")] static extern int midiOutShortMsg(IntPtr h, int msg);
    [DllImport("winmm")] static extern int midiOutLongMsg(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int midiOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int midiOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int midiOutReset(IntPtr h);
    [DllImport("winmm")] static extern int midiOutClose(IntPtr h);

    readonly IntPtr h;
    Midi(IntPtr h) { this.h = h; }

    public static Midi Open() => midiOutOpen(out var h, -1, IntPtr.Zero, IntPtr.Zero, 0) == 0 ? new Midi(h) : null;

    public void Short(int st, int a, int b) => midiOutShortMsg(h, st | (a << 8) | (b << 16));

    public void Long(byte[] msg)
    {
        int hs = Marshal.SizeOf<MidiHdr>();
        IntPtr data = Marshal.AllocHGlobal(msg.Length), hdr = Marshal.AllocHGlobal(hs);
        Marshal.Copy(msg, 0, data, msg.Length);
        Marshal.StructureToPtr(new MidiHdr { Data = data, Length = msg.Length, Recorded = msg.Length }, hdr, false);
        if (midiOutPrepareHeader(h, hdr, hs) == 0)
        {
            midiOutLongMsg(h, hdr, hs);
            for (int i = 0; i < 100 && midiOutUnprepareHeader(h, hdr, hs) != 0; i++) Thread.Sleep(1); // 65 = still playing
        }
        Marshal.FreeHGlobal(hdr); Marshal.FreeHGlobal(data);
    }

    public void Dispose() { midiOutReset(h); midiOutClose(h); }
}
