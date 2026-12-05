using SDL;
using static SDL.SDL3;

namespace Pc98;

// CRT look for LCD/OLED screens: a GLSL shader drawn with raw OpenGL into SDL's "opengl" renderer
// (SDL_FlushRenderer runs SDL's queued work and makes SDL re-send its GL state afterwards, so the two can mix).
// The shader works in linear light. Each scanline is a gaussian beam that gets wider as it gets brighter
// (dark areas show scanline gaps, bright areas fill them), its light is integrated over each screen pixel's
// height (even scanlines at any non-integer scale, no moire), and its total light equals the pixel's (no
// dimming). The phosphor mask is drawn in the screen's own pixels and normalised to keep brightness; a little
// halation (glow from the glass) comes from the frame's mipmaps.
sealed unsafe class CrtShader
{
    const string Vertex = """
        #version 130
        in vec2 pos;
        void main() { gl_Position = vec4(pos, 0.0, 1.0); }
        """;

    const string Fragment = """
        #version 130
        uniform sampler2D src;  // the game frame: sRGB texture with mipmaps (texelFetch returns linear light)
        uniform vec2 size;      // source size in pixels
        uniform vec4 dst;       // picture rectangle in framebuffer pixels: x, y (bottom-left), w, h
        uniform int mask;       // phosphor mask period in screen pixels: 2 = magenta/green, 3 = RGB stripes
        out vec4 color;

        const float BeamX = 0.40;             // horizontal beam spread, gaussian sigma in source pixels
        const vec2 BeamY = vec2(0.20, 0.42);  // vertical beam sigma for black and for white, in scanlines
        const float MaskStrength = 0.35;
        const float Halation = 0.03;

        vec3 px(int x, int y) { return texelFetch(src, ivec2(clamp(x, 0, int(size.x) - 1), y), 0).rgb; }

        // one scanline at source position x: the beam sweeps continuously, so neighbouring pixels blend
        vec3 scan(float x, int y) {
            float fx = x - 0.5, x0 = floor(fx), f = fx - x0, sum = 0.0;
            vec3 c = vec3(0.0);
            for (int k = -1; k <= 2; k++) {
                float d = float(k) - f, w = exp(-0.5 * d * d / (BeamX * BeamX));
                c += w * px(int(x0) + k, y);
                sum += w;
            }
            return c / sum;
        }

        vec3 erf(vec3 x) {  // Winitzki's approximation
            vec3 x2 = x * x;
            return sign(x) * sqrt(1.0 - exp(-x2 * (1.2732395 + 0.147 * x2) / (1.0 + 0.147 * x2)));
        }

        void main() {
            vec2 uv = (gl_FragCoord.xy - dst.xy) / dst.zw;
            vec2 p = vec2(uv.x, 1.0 - uv.y) * size;  // source position, y down
            float h = 0.5 * size.y / dst.w;          // half a screen pixel, in scanlines
            float ly = p.y - 0.5;
            int n = int(floor(ly + 0.5));
            vec3 c = vec3(0.0);
            for (int y = n - 1; y <= n + 1; y++) {
                if (y < 0 || y >= int(size.y)) continue;
                vec3 v = scan(p.x, y);
                // area under the beam's gaussian across this screen pixel, per colour gun
                vec3 s = (BeamY.x + (BeamY.y - BeamY.x) * sqrt(v)) * 1.4142136;
                float d = ly - float(y);
                c += v * (erf((d + h) / s) - erf((d - h) / s)) / (4.0 * h);
            }
            int mx = int(gl_FragCoord.x);
            if (mask == 2)
                c *= (mx % 2 == 0 ? vec3(1.0, 1.0 - MaskStrength, 1.0) : vec3(1.0 - MaskStrength, 1.0, 1.0 - MaskStrength)) / (1.0 - MaskStrength / 2.0);
            else {
                int k = mx % 3;
                c *= (vec3(k == 0, k == 1, k == 2) * MaskStrength + 1.0 - MaskStrength) / (1.0 - 2.0 * MaskStrength / 3.0);
            }
            // halation: a wide, faint glow (on black it shows a lot once gamma-encoded): gaussian taps one texel apart
            // over the 1/8 mipmap, on top of its own bilinear filtering, so no box shapes show
            vec2 t = vec2(uv.x, 1.0 - uv.y), o = 8.0 / size;
            vec3 g = vec3(0.0);
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    g += textureLod(src, t + vec2(i, j) * o, 3.0).rgb * float((2 - abs(i)) * (2 - abs(j)));
            g /= 16.0;
            c += Halation * g * g; // squared: glows mostly around bright things and fades out smoothly on black
            color = vec4(pow(clamp(c, 0.0, 1.0), vec3(1.0 / 2.2)), 1.0);
        }
        """;

    const uint TEXTURE_2D = 0x0DE1, TEXTURE0 = 0x84C0, TRIANGLES = 4, FLOAT = 0x1406, UNSIGNED_BYTE = 0x1401, BGRA = 0x80E1,
        SRGB8_ALPHA8 = 0x8C43, MIN_FILTER = 0x2801, MAG_FILTER = 0x2800, LINEAR = 0x2601, LINEAR_MIPMAP_LINEAR = 0x2703,
        WRAP_S = 0x2802, WRAP_T = 0x2803, CLAMP_TO_EDGE = 0x812F, BLEND = 0x0BE2, SCISSOR_TEST = 0x0C11, DEPTH_TEST = 0x0B71,
        CULL_FACE = 0x0B44, UNPACK_ROW_LENGTH = 0x0CF2, UNPACK_ALIGNMENT = 0x0CF5, VERTEX_SHADER = 0x8B31,
        FRAGMENT_SHADER = 0x8B30, COMPILE_STATUS = 0x8B81, LINK_STATUS = 0x8B82, CLIENT_ALL_ATTRIB_BITS = 0xFFFFFFFF,
        VERTEX_ARRAY = 0x8074, COLOR_ARRAY = 0x8076, TEXTURE_COORD_ARRAY = 0x8078, ARRAY_BUFFER = 0x8892;

    readonly delegate* unmanaged<uint, void> glDisable, glActiveTexture, glGenerateMipmap, glUseProgram, glPushClientAttrib,
        glDisableClientState, glEnableVertexAttribArray, glCompileShader, glLinkProgram;
    readonly delegate* unmanaged<void> glPopClientAttrib;
    readonly delegate* unmanaged<int, int, int, int, void> glViewport;
    readonly delegate* unmanaged<uint, int, int, void> glDrawArrays;
    readonly delegate* unmanaged<int, uint*, void> glGenTextures;
    readonly delegate* unmanaged<uint, uint, void> glBindTexture, glAttachShader, glBindBuffer;
    readonly delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> glTexImage2D, glTexSubImage2D;
    readonly delegate* unmanaged<uint, uint, int, void> glTexParameteri;
    readonly delegate* unmanaged<uint, int, void> glPixelStorei;
    readonly delegate* unmanaged<uint, int, uint, byte, int, void*, void> glVertexAttribPointer;
    readonly delegate* unmanaged<uint, uint> glCreateShader;
    readonly delegate* unmanaged<uint> glCreateProgram;
    readonly delegate* unmanaged<uint, int, byte**, int*, void> glShaderSource;
    readonly delegate* unmanaged<uint, uint, int*, void> glGetShaderiv, glGetProgramiv;
    readonly delegate* unmanaged<uint, int, int*, byte*, void> glGetShaderInfoLog, glGetProgramInfoLog;
    readonly delegate* unmanaged<uint, uint, byte*, void> glBindAttribLocation;
    readonly delegate* unmanaged<uint, byte*, int> glGetUniformLocation;
    readonly delegate* unmanaged<int, int, void> glUniform1i;
    readonly delegate* unmanaged<int, float, float, void> glUniform2f;
    readonly delegate* unmanaged<int, float, float, float, float, void> glUniform4f;
    readonly delegate* unmanaged<int, int, int, int, uint, uint, void*, void> glReadPixels;

    readonly uint program, tex;
    readonly int uSize, uDst, uMask;
    int texW;
    static readonly float[] Triangle = { -1, -1, 3, -1, -1, 3 }; // one triangle covering the viewport

    // null when the renderer is not OpenGL or the shader does not build (the reason goes to the console)
    public static CrtShader TryCreate(SDL_Renderer* ren)
    {
        if (SDL_GetRendererName(ren) != "opengl") return null;
        try { return new CrtShader(); }
        catch (Exception e) { Console.Error.WriteLine("CRT filter unavailable: " + e.Message); return null; }
    }

    static nint F(string name) { nint p = SDL_GL_GetProcAddress(name); return p != 0 ? p : throw new Exception("no " + name); }

    CrtShader()
    {
        glDisable = (delegate* unmanaged<uint, void>)F("glDisable");
        glActiveTexture = (delegate* unmanaged<uint, void>)F("glActiveTexture");
        glGenerateMipmap = (delegate* unmanaged<uint, void>)F("glGenerateMipmap");
        glUseProgram = (delegate* unmanaged<uint, void>)F("glUseProgram");
        glPushClientAttrib = (delegate* unmanaged<uint, void>)F("glPushClientAttrib");
        glDisableClientState = (delegate* unmanaged<uint, void>)F("glDisableClientState");
        glEnableVertexAttribArray = (delegate* unmanaged<uint, void>)F("glEnableVertexAttribArray");
        glCompileShader = (delegate* unmanaged<uint, void>)F("glCompileShader");
        glLinkProgram = (delegate* unmanaged<uint, void>)F("glLinkProgram");
        glPopClientAttrib = (delegate* unmanaged<void>)F("glPopClientAttrib");
        glViewport = (delegate* unmanaged<int, int, int, int, void>)F("glViewport");
        glDrawArrays = (delegate* unmanaged<uint, int, int, void>)F("glDrawArrays");
        glGenTextures = (delegate* unmanaged<int, uint*, void>)F("glGenTextures");
        glBindTexture = (delegate* unmanaged<uint, uint, void>)F("glBindTexture");
        glAttachShader = (delegate* unmanaged<uint, uint, void>)F("glAttachShader");
        glBindBuffer = (delegate* unmanaged<uint, uint, void>)F("glBindBuffer");
        glTexImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)F("glTexImage2D");
        glTexSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)F("glTexSubImage2D");
        glTexParameteri = (delegate* unmanaged<uint, uint, int, void>)F("glTexParameteri");
        glPixelStorei = (delegate* unmanaged<uint, int, void>)F("glPixelStorei");
        glVertexAttribPointer = (delegate* unmanaged<uint, int, uint, byte, int, void*, void>)F("glVertexAttribPointer");
        glCreateShader = (delegate* unmanaged<uint, uint>)F("glCreateShader");
        glCreateProgram = (delegate* unmanaged<uint>)F("glCreateProgram");
        glShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)F("glShaderSource");
        glGetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)F("glGetShaderiv");
        glGetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)F("glGetProgramiv");
        glGetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)F("glGetShaderInfoLog");
        glGetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)F("glGetProgramInfoLog");
        glBindAttribLocation = (delegate* unmanaged<uint, uint, byte*, void>)F("glBindAttribLocation");
        glGetUniformLocation = (delegate* unmanaged<uint, byte*, int>)F("glGetUniformLocation");
        glUniform1i = (delegate* unmanaged<int, int, void>)F("glUniform1i");
        glUniform2f = (delegate* unmanaged<int, float, float, void>)F("glUniform2f");
        glUniform4f = (delegate* unmanaged<int, float, float, float, float, void>)F("glUniform4f");
        glReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)F("glReadPixels");

        program = glCreateProgram();
        glAttachShader(program, Compile(VERTEX_SHADER, Vertex));
        glAttachShader(program, Compile(FRAGMENT_SHADER, Fragment));
        fixed (byte* n = "pos\0"u8) glBindAttribLocation(program, 0, n);
        glLinkProgram(program);
        int ok; glGetProgramiv(program, LINK_STATUS, &ok);
        if (ok == 0) throw new Exception("shader link: " + Log(glGetProgramInfoLog, program));
        int U(string name) { fixed (byte* n = System.Text.Encoding.ASCII.GetBytes(name + "\0")) return glGetUniformLocation(program, n); }
        uSize = U("size"); uDst = U("dst"); uMask = U("mask");
        glUseProgram(program);
        glUniform1i(U("src"), 0);
        glUseProgram(0);
        uint t; glGenTextures(1, &t); tex = t;
    }

    uint Compile(uint type, string code)
    {
        uint s = glCreateShader(type);
        var bytes = System.Text.Encoding.ASCII.GetBytes(code);
        fixed (byte* p = bytes) { int len = bytes.Length; glShaderSource(s, 1, &p, &len); }
        glCompileShader(s);
        int ok; glGetShaderiv(s, COMPILE_STATUS, &ok);
        if (ok == 0) throw new Exception("shader compile: " + Log(glGetShaderInfoLog, s));
        return s;
    }

    static string Log(delegate* unmanaged<uint, int, int*, byte*, void> get, uint obj)
    {
        var buf = new byte[4096]; int n;
        fixed (byte* p = buf) get(obj, buf.Length, &n, p);
        return System.Text.Encoding.ASCII.GetString(buf, 0, n);
    }

    // Draws src (w x 400) into rect (screen pixels, top-left origin) of a framebuffer outH pixels high. Call between
    // SDL_FlushRenderer and SDL_RenderPresent. shot != null also reads the whole framebuffer back (bottom-up rows).
    public void Draw(int[] src, int w, int x, int y, int rw, int rh, int outW, int outH, int[] shot = null)
    {
        glPushClientAttrib(CLIENT_ALL_ATTRIB_BITS); // vertex arrays, buffer binding and pixel-store state stay SDL's
        glActiveTexture(TEXTURE0);
        glBindTexture(TEXTURE_2D, tex);
        glPixelStorei(UNPACK_ROW_LENGTH, 0); glPixelStorei(UNPACK_ALIGNMENT, 4);
        if (texW != w)
        {
            texW = w;
            glTexImage2D(TEXTURE_2D, 0, (int)SRGB8_ALPHA8, w, 400, 0, BGRA, UNSIGNED_BYTE, null);
            glTexParameteri(TEXTURE_2D, MIN_FILTER, (int)LINEAR_MIPMAP_LINEAR); glTexParameteri(TEXTURE_2D, MAG_FILTER, (int)LINEAR);
            glTexParameteri(TEXTURE_2D, WRAP_S, (int)CLAMP_TO_EDGE); glTexParameteri(TEXTURE_2D, WRAP_T, (int)CLAMP_TO_EDGE);
        }
        fixed (int* p = src) glTexSubImage2D(TEXTURE_2D, 0, 0, 0, w, 400, BGRA, UNSIGNED_BYTE, p);
        glGenerateMipmap(TEXTURE_2D);
        glDisable(BLEND); glDisable(SCISSOR_TEST); glDisable(DEPTH_TEST); glDisable(CULL_FACE);
        int gy = outH - y - rh;
        glViewport(x, gy, rw, rh);
        glUseProgram(program);
        glUniform2f(uSize, w, 400);
        glUniform4f(uDst, x, gy, rw, rh);
        glUniform1i(uMask, rh >= 1300 ? 3 : 2); // 3-pixel RGB stripes need about 3 screen pixels per source pixel
        glDisableClientState(VERTEX_ARRAY); glDisableClientState(COLOR_ARRAY); glDisableClientState(TEXTURE_COORD_ARRAY);
        glBindBuffer(ARRAY_BUFFER, 0);
        fixed (float* v = Triangle)
        {
            glVertexAttribPointer(0, 2, FLOAT, 0, 0, v);
            glEnableVertexAttribArray(0);
            glDrawArrays(TRIANGLES, 0, 3);
        }
        if (shot != null) fixed (int* p = shot) glReadPixels(0, 0, outW, outH, BGRA, UNSIGNED_BYTE, p);
        glUseProgram(0);
        glPopClientAttrib();
    }
}
