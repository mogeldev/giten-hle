using System.IO.Compression;
using SDL;
using static SDL.SDL3;

namespace Pc98;

// Start screen, drawn in the game window with the PC-98 font: pick the game image (first run only), language,
// music, speed and display, then Play. A translation is patched on first use. Choices go to launcher.ini.
sealed unsafe class Launcher
{
    public string Music = "MIDI", Filter = "sharp"; public bool Fullscreen, Exclusive, Wide; // Filter: sharp, smooth or crt
    public int Mips = 20; // emulated million instructions per second: 8 ~ 286, 20 ~ 486
    public string Lang;   // null = Japanese original, else a folder under translations/
    static readonly (int mips, string name)[] Speeds = { (8, "Slow (8 MIPS)"), (20, "Normal (20 MIPS)") };
    static readonly (string code, string name)[] Langs = { (null, "Japanese"), ("en", "English (DeepSeek v4.1)"), ("en-haiku", "English (Haiku 5.5)"), ("de", "Deutsch") };
    static readonly (string id, string name)[] Filters = { ("sharp", "Sharp"), ("smooth", "Smooth (Scale3x)"), ("crt", "CRT") };
    // The manual's keyboard controls: numeric keypad for walking in 3D areas (manual p. 13). Everything else is the mouse.
    static readonly (string id, string name, int scan, char pad)[] Actions = {
        ("forward", "Move forward", 0x43, '8'), ("back", "Move back", 0x4B, '2'), ("left", "Strafe left", 0x46, '4'),
        ("right", "Strafe right", 0x48, '6'), ("turnleft", "Turn left", 0x42, '7'), ("turnright", "Turn right", 0x44, '9'),
        ("around", "Turn around", 0x47, '5') };
    readonly SDL_Scancode[] binds = new SDL_Scancode[Actions.Length]; // UNKNOWN = not bound; the numpad always works
    public Dictionary<SDL_Scancode, int> KeyMap() =>
        Enumerable.Range(0, Actions.Length).Where(i => binds[i] != SDL_Scancode.SDL_SCANCODE_UNKNOWN).ToDictionary(i => binds[i], i => Actions[i].scan);
    static readonly string manual = Path.Combine(AppContext.BaseDirectory, "manual", "Giten Megami Tensei - English Manual.pdf");
    readonly Window win; readonly string root, ini, midiName; readonly bool midiOk;
    readonly int[] fb = new int[640 * 400];
    readonly Font font = new();
    int mx, my, waiting = -1; string status, hdi; bool keys; // keys = the Controls screen; waiting = action awaiting a key
    volatile string patchStep; volatile bool patchDone; string patchError;

    // Style: 0 centred text, 1 left-aligned (dropdown entry), 2 dropdown head (left-aligned, arrow on the right)
    record Button(int X, int Y, int W, string Text, bool On, bool Enabled, Action Click, int Style = 0);
    record Drop(string Id, int Y, string Value, bool Enabled, (string text, bool on, bool ok, Action pick)[] Items, int X = 152, int W = 216);

    public Launcher(Window win, string root, bool midiOk, string midiName)
    {
        this.win = win; this.root = root; this.midiOk = midiOk; this.midiName = midiName;
        ini = Path.Combine(root, "launcher.ini");
        if (File.Exists(ini))
            foreach (var l in File.ReadAllLines(ini))
            {
                var kv = l.Split('=', 2);
                if (kv.Length < 2) continue;
                if (kv[0] == "music" && kv[1] is "MIDI" or "FM" or "Off") Music = kv[1];
                if (kv[0] == "fullscreen") { Fullscreen = kv[1] is "1" or "exclusive"; Exclusive = kv[1] == "exclusive"; }
                if (kv[0] == "filter" && kv[1] is "sharp" or "smooth" or "crt") Filter = kv[1];
                if (kv[0] == "aspect") Wide = kv[1] == "16:9";
                if (kv[0] == "cpu" && int.TryParse(kv[1], out int c) && Speeds.Any(sp => sp.mips == c)) Mips = c;
                if (kv[0] == "lang" && Langs.Any(x => x.code == kv[1])) Lang = kv[1];
                if (kv[0] == "hdi") hdi = kv[1];
                int a = Array.FindIndex(Actions, x => "key_" + x.id == kv[0]);
                if (a >= 0) binds[a] = SDL_GetScancodeFromName(kv[1]);
            }
        if (!midiOk && Music == "MIDI") Music = "FM";
        if (Filter == "crt" && !win.CrtAvailable) Filter = "sharp";
    }

    // The picker is offered only while no game is unpacked: re-extracting over an existing C\ would wipe its saves.
    static bool HasGame(string root) =>
        File.Exists(Path.Combine(root, "C", "DDS98", "DDS98.EXE")) || Directory.EnumerateFiles(root, "*.hdi", SearchOption.AllDirectories).Any();

    // true = Play, false = Quit
    public bool Run()
    {
        bool hasGame = HasGame(root), picking = false, patching = false, play = false, quit = false;
        string open = null, pickFor = null; // open: the dropdown showing its list; pickFor: hdi, export or import
        win.Exclusive = Exclusive;
        if (Fullscreen) win.SetFullscreen(true);
        void Pick(string what)
        {
            picking = true; pickFor = what; status = "Waiting for the file dialog...";
            if (what == "hdi") win.PickFile("PC-98 hard disk image", "hdi");
            else win.PickFile("Save games", "zip", what == "export" ? Path.Combine(root, $"giten-saves-{Lang ?? "ja"}-{DateTime.Now:yyyyMMdd}.zip") : null);
        }
        if (Environment.GetEnvironmentVariable("PC98_AUTOPLAY") != null && hasGame) Play(); // testing: skip the launcher
        void Play()
        {
            string dir = Path.Combine(root, "C-" + Lang);
            if (Lang == null || Patch.Patcher.IsCurrent(dir)) { play = true; return; }
            var image = hdi != null && File.Exists(hdi) ? hdi : Program.FindHdi(root);
            if (image == null) { status = "The translation needs your .hdi file: put it into the game folder."; return; }
            patching = true; patchDone = false; patchError = null;
            var langDir = Path.Combine(AppContext.BaseDirectory, "translations", Lang);
            Task.Run(() =>
            {
                try { Patch.Patcher.Run(image, langDir, dir, s => patchStep = s); }
                catch (Exception e) { patchError = e.Message; }
                patchDone = true;
            });
        }
        SDL_Event e;
        while (!play && !quit)
        {
            bool idle = !picking && !patching;
            var buttons = new List<Button>(); var overlay = new List<Button>(); // overlay: the open dropdown's entries
            if (keys)
            {
                for (int i = 0; i < Actions.Length; i++)
                {
                    int a = i; var b = binds[a];
                    buttons.Add(new(304, 92 + a * 36, 200, waiting == a ? "press a key..." : b == SDL_Scancode.SDL_SCANCODE_UNKNOWN ? "-" : SDL_GetScancodeName(b), waiting == a, true, () => waiting = a));
                }
                buttons.Add(new(544, 364, 64, "Done", false, true, () => { keys = false; waiting = -1; }));
            }
            else
            {
                if (!hasGame) buttons.Add(new(176, 64, 280, "Choose game image (.hdi)...", false, idle, () => Pick("hdi")));
                string midi = midiOk ? $"MIDI ({midiName})" : "MIDI (no synth)";
                Drop[] drops =
                {
                    new("lang", 116, Langs.First(l => l.code == Lang).name, idle, Langs.Select(l => (l.name, Lang == l.code, true, (Action)(() => Lang = l.code))).ToArray()),
                    new("music", 150, Music == "MIDI" ? midi : Music, true, new (string, bool, bool, Action)[] { (midi, Music == "MIDI", midiOk, () => Music = "MIDI"), ("FM", Music == "FM", true, () => Music = "FM"), ("Off", Music == "Off", true, () => Music = "Off") }),
                    new("cpu", 184, Speeds.First(s => s.mips == Mips).name, true, Speeds.Select(s => (s.name, Mips == s.mips, true, (Action)(() => Mips = s.mips))).ToArray()),
                    new("filter", 218, Filters.First(f => f.id == Filter).name, true, Filters.Select(f => (f.name, Filter == f.id, f.id != "crt" || win.CrtAvailable, (Action)(() => Filter = f.id))).ToArray()),
                    new("aspect", 252, Wide ? "16:9 (widescreen)" : "4:3", true, new (string, bool, bool, Action)[] { ("4:3", !Wide, true, () => Wide = false), ("16:9 (widescreen)", Wide, true, () => Wide = true) }),
                    new("display", 252, !Fullscreen ? "Windowed" : Exclusive ? "Fullscreen (exclusive)" : "Fullscreen (borderless)", true, new (string, bool, bool, Action)[] {
                        ("Windowed", !Fullscreen, true, () => SetDisplay(false, Exclusive)),
                        ("Fullscreen (borderless)", Fullscreen && !Exclusive, true, () => SetDisplay(true, false)),
                        ("Fullscreen (exclusive)", Fullscreen && Exclusive, true, () => SetDisplay(true, true)) }, 384, 232),
                };
                foreach (var d in drops) { var id = d.Id; buttons.Add(new(d.X, d.Y, d.W, d.Value, open == id, d.Enabled, () => open = open == id ? null : id, 2)); }
                if (drops.FirstOrDefault(d => d.Id == open) is { } od)
                {
                    int n = od.Items.Length, y0 = od.Y + 28 + n * 28 <= 400 ? od.Y + 28 : od.Y - n * 28; // open upwards near the bottom
                    for (int i = 0; i < n; i++) { var it = od.Items[i]; overlay.Add(new(od.X, y0 + i * 28, od.W, it.text, it.on, it.ok, () => { it.pick(); open = null; }, 1)); }
                }
                buttons.Add(new(152, 290, 104, "Export...", false, idle && Saves(SaveDir).Count > 0, () => Pick("export")));
                buttons.Add(new(264, 290, 104, "Import...", false, idle && Directory.Exists(SaveDir), () => Pick("import")));
                buttons.Add(new(40, 364, 120, "Remap keys...", false, idle, () => keys = true));
                buttons.Add(new(168, 364, 72, "Manual", false, File.Exists(manual), () => SDL_OpenURL(new Uri(manual).AbsoluteUri)));
                buttons.Add(new(472, 364, 64, "Play", false, hasGame && idle, Play));
                buttons.Add(new(544, 364, 64, "Quit", false, !patching, () => quit = true));
            }
            if (!idle && open == "lang") open = null; // no language change while a patch or dialog runs

            while (SDL_PollEvent(&e))
            {
                switch ((SDL_EventType)e.type)
                {
                    case SDL_EventType.SDL_EVENT_QUIT: if (!patching) quit = true; break;
                    case SDL_EventType.SDL_EVENT_MOUSE_MOTION: (mx, my) = win.Mouse(&e); break;
                    case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                        (mx, my) = win.Mouse(&e);
                        if (e.button.button != 1) break;
                        if (open == null) buttons.FirstOrDefault(b => b.Enabled && Hit(b))?.Click();
                        else if (overlay.FirstOrDefault(Hit) is { } it) { if (it.Enabled) it.Click(); }
                        else open = null; // a click outside the list closes it
                        break;
                    case SDL_EventType.SDL_EVENT_KEY_DOWN:
                        if (Window.IsAltEnter(&e)) { Fullscreen = !Fullscreen; win.SetFullscreen(Fullscreen); }
                        else if (open != null) { if (e.key.scancode is SDL_Scancode.SDL_SCANCODE_ESCAPE or SDL_Scancode.SDL_SCANCODE_RETURN) open = null; }
                        else if (keys && waiting >= 0)
                        {
                            var sc = e.key.scancode; // Esc clears; a key bound elsewhere moves here
                            for (int i = 0; i < binds.Length; i++) if (binds[i] == sc) binds[i] = SDL_Scancode.SDL_SCANCODE_UNKNOWN;
                            binds[waiting] = sc == SDL_Scancode.SDL_SCANCODE_ESCAPE ? SDL_Scancode.SDL_SCANCODE_UNKNOWN : sc;
                            waiting = -1;
                        }
                        else if (keys) { if (e.key.scancode is SDL_Scancode.SDL_SCANCODE_ESCAPE or SDL_Scancode.SDL_SCANCODE_RETURN) keys = false; }
                        else if (e.key.scancode is SDL_Scancode.SDL_SCANCODE_RETURN or SDL_Scancode.SDL_SCANCODE_KP_ENTER && hasGame && !picking && !patching) Play();
                        else if (e.key.scancode == SDL_Scancode.SDL_SCANCODE_ESCAPE && !patching) quit = true;
                        break;
                }
            }

            if (picking && Window.PickDone)
            {
                picking = false; status = null; var f = Window.Picked;
                if (f == null) status = pickFor == "hdi" ? $"No file dialog is available. Put your .hdi file into {root} and start again." : "No file dialog is available on this system.";
                else if (f == "") { }
                else if (pickFor == "export") status = ExportSaves(f);
                else if (pickFor == "import") status = ImportSaves(f);
                else { status = "Unpacking the game..."; Draw(buttons, overlay); hasGame = Unpack(f); if (hasGame) hdi = f; }
            }
            if (patching)
            {
                status = "Translating the game (first time only): " + patchStep + "...";
                if (patchDone)
                {
                    patching = false;
                    if (patchError == null) { status = null; play = true; }
                    else status = "Translation failed: " + patchError;
                }
            }
            Draw(buttons, overlay);
        }
        if (play)
            File.WriteAllText(ini, $"music={Music}\nfullscreen={(!Fullscreen ? "0" : Exclusive ? "exclusive" : "1")}\ncpu={Mips}\nfilter={Filter}\naspect={(Wide ? "16:9" : "4:3")}\n"
                                   + (Lang != null ? $"lang={Lang}\n" : "") + (hdi != null ? $"hdi={hdi}\n" : "")
                                   + string.Concat(Actions.Select((x, i) => binds[i] != SDL_Scancode.SDL_SCANCODE_UNKNOWN ? $"key_{x.id}={SDL_GetScancodeName(binds[i])}\n" : "")));
        return play;
    }

    void SetDisplay(bool full, bool exclusive) { Fullscreen = full; Exclusive = win.Exclusive = exclusive; win.SetFullscreen(full); }

    bool Unpack(string image)
    {
        string cdir = Path.Combine(root, "C"); bool existed = Directory.Exists(cdir);
        try
        {
            DiskImage.ExtractHdi(image, cdir);
            if (!File.Exists(Path.Combine(cdir, "DDS98", "DDS98.EXE"))) throw new Exception("this image does not contain Giten Megami Tensei (DDS98/DDS98.EXE).");
            status = null;
            return true;
        }
        catch (Exception ex)
        {
            if (!existed && Directory.Exists(cdir)) Directory.Delete(cdir, true);
            status = "Could not read the image: " + ex.Message;
            return false;
        }
    }

    // The game writes save%.4x.dds into its DDS98 folder; each language plays from its own copy, with its own saves
    string SaveDir => Path.Combine(root, Lang == null ? "C" : "C-" + Lang, "DDS98");
    static readonly System.Text.RegularExpressions.Regex SaveName = new(@"^save[0-9a-f]{4}\.dds$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static List<string> Saves(string dir) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir).Where(f => SaveName.IsMatch(Path.GetFileName(f))).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() : new();

    static void Zip(string path, List<string> files)
    {
        var tmp = path + ".tmp"; // a failed write leaves no half zip under the real name
        File.Delete(tmp);
        using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
            foreach (var f in files) z.CreateEntryFromFile(f, Path.GetFileName(f));
        File.Move(tmp, path, true);
    }

    string ExportSaves(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) path += ".zip";
        var s = Saves(SaveDir);
        try { Zip(path, s); return $"Exported {s.Count} save{(s.Count == 1 ? "" : "s")} to {Path.GetFileName(path)}"; }
        catch (Exception e) { return "Export failed: " + e.Message; }
    }

    // Copies the zip's save files (file names only, any folder inside the zip) into this language's copy. The saves it
    // replaces go to a backup zip in the game folder first, so an import can always be undone.
    string ImportSaves(string path)
    {
        string dir = SaveDir;
        try
        {
            using var z = ZipFile.OpenRead(path);
            var entries = z.Entries.Where(e => SaveName.IsMatch(e.Name) && e.Length <= 1 << 20).ToList(); // a save is ~12 KB
            if (entries.Count == 0) return $"No save files (SAVExxxx.DDS) in {Path.GetFileName(path)}";
            var old = Saves(dir); string backup = null;
            if (old.Count > 0) Zip(backup = Path.Combine(root, $"save-backup-{Lang ?? "ja"}-{DateTime.Now:yyyyMMdd-HHmmss}.zip"), old);
            foreach (var e in entries)
            {
                foreach (var f in old.Where(f => Path.GetFileName(f).Equals(e.Name, StringComparison.OrdinalIgnoreCase))) File.Delete(f);
                e.ExtractToFile(Path.Combine(dir, e.Name.ToUpperInvariant()), true); // DOS names, as the game writes them
            }
            return $"Imported {entries.Count} save{(entries.Count == 1 ? "" : "s")}" + (backup != null ? $". The saves it replaced are in {Path.GetFileName(backup)} in the game folder" : "");
        }
        catch (Exception ex) { return "Import failed: " + ex.Message; }
    }

    bool Hit(Button b) => mx >= b.X && mx < b.X + b.W && my >= b.Y && my < b.Y + 28;

    void Draw(List<Button> buttons, List<Button> overlay)
    {
        Array.Fill(fb, 0x101830);
        if (keys)
        {
            Text(40, 24, "Controls", 0xFFFFFF, 2);
            Text(40, 64, "Keys for walking in 3D areas. The mouse does the rest.", 0xAAAAAA);
            for (int i = 0; i < Actions.Length; i++)
            {
                Text(40, 98 + i * 36, Actions[i].name, 0xFFFFFF);
                Text(168, 98 + i * 36, $"Numpad {Actions[i].pad}  or", 0x778899);
            }
            Text(40, 348, "Click a key, then press the new one. Esc clears it.", 0x778899);
        }
        else
        {
            Text(40, 24, "Giten Megami Tensei", 0xFFFFFF, 2);
            if (buttons.Any(b => b.Text.StartsWith("Choose"))) Text(40, 70, "Game not found:", 0xFFCC66);
            else Text(40, 70, "Game found.", 0x88CC88);
            foreach (var (y, label) in new[] { (116, "Language"), (150, "Music"), (184, "CPU speed"), (218, "Filter"), (252, "Aspect"), (290, "Saves") })
                Text(40, y + 6, label, 0xAAAAAA);
            Text(384, 122, Lang == null ? "The original game" : Lang == "de" ? "AI translation of the English" : "Fan translation + AI gap fills", 0x778899);
            int n = Saves(SaveDir).Count;
            Text(384, 296, !Directory.Exists(SaveDir) ? "Play this language first" : n == 0 ? "No saves yet" : $"{n} save{(n == 1 ? "" : "s")}", 0x778899);
        }
        foreach (var b in buttons) DrawButton(b, overlay.Count == 0);
        if (overlay.Count > 0)
        {
            var (x0, y0) = (overlay[0].X, overlay[0].Y);
            Rect(x0 - 1, y0 - 1, overlay[0].W + 2, overlay.Count * 28 + 2, 0x8899BB);
            foreach (var b in overlay) DrawButton(b, true);
        }
        if (status != null)
            for (int i = 0, y = 326; i < status.Length && y < 358; i += 72, y += 16) Text(40, y, status.Substring(i, Math.Min(72, status.Length - i)), 0xFFCC66);
        win.Present(fb);
    }

    void DrawButton(Button b, bool hover)
    {
        int fill = b.On ? 0x3355AA : b.Enabled && hover && Hit(b) ? 0x2A3A60 : 0x1C2640;
        Rect(b.X, b.Y, b.W, 28, b.Enabled ? 0x8899BB : 0x444C60);
        Rect(b.X + 1, b.Y + 1, b.W - 2, 26, fill);
        int c = b.Enabled ? 0xFFFFFF : 0x666C80;
        string t = b.Style == 0 ? b.Text : b.Text[..Math.Min(b.Text.Length, (b.W - 32) / 8)];
        Text(b.Style == 0 ? b.X + (b.W - t.Length * 8) / 2 : b.X + 8, b.Y + 6, t, c);
        if (b.Style == 2) Text(b.X + b.W - 16, b.Y + 6, "v", c);
    }

    void Rect(int x, int y, int w, int h, int c) { for (int j = y; j < y + h; j++) Array.Fill(fb, c, j * 640 + x, w); }

    void Text(int x, int y, string s, int c, int scale = 1)
    {
        foreach (char ch in s)
        {
            var g = font.Ank(ch < 0x80 ? ch : '?');
            for (int r = 0; r < 16 * scale; r++)
                for (int b = 0; b < 8 * scale; b++)
                    if ((g[r / scale] & (0x80 >> (b / scale))) != 0 && x + b < 640 && y + r < 400) fb[(y + r) * 640 + x + b] = c;
            x += 8 * scale;
        }
    }
}
