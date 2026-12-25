// Shows points / next rank on the social stats page.
// Points: party record + 0x34 + stat * 2. Rank: 0x1401A0000.
using System.Runtime.InteropServices;
using System.Text;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class SocialPoints
{
    static readonly byte[] AxisStat = { 0, 2, 3, 4, 1 };
    // text centre from the chart centre, per axis (Courage, Diligence, Understanding, Expression, Knowledge)
    static readonly (float X, float Y)[] Place = { (0f, -135f), (176f, -2f), (104f, 182f), (-107f, 182f), (-176f, -2f) };
    const float CharW = 12.3f;   // rough glyph width (no measuring)
    static IAsmHook? _hook;
    static nint _party, _steps, _buf;
    static float _cx, _cy;
    static long _stamp;

    public static void Start()
    {
        if (!Mod.Cfg.SocialStatPoints) return;
        _buf = Marshal.AllocHGlobal(5 * 16);
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 C9 E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 48 0F BF D0 0F B7 54 51 34",
            "SocialStatLevel (points)", a => _party = Mod.RipTarget(a + 0x1A));
        Mod.Scan("0F BF F9 0F B7 EA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 F6 8B C7 C1 E0 02 8B DE 4C 63 F0",
            "SocialRankSteps", a => { if (*(ushort*)(a + 0x26) == 0x8B48) _steps = Mod.RipTarget(a + 0x29); });
        Mod.Scan("48 83 6D F8 01 48 89 55 D0 0F 85 ?? ?? ?? ?? 44 8B 7D B8 0F 57 FF 48 8B 75 B0", "SocialChartLoopEnd", a =>
        {
            nint cb = (nint)(delegate* unmanaged<nint, void>)&OnChart;
            _hook = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                "sub rsp, 0x88",
                "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
                "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
                "mov rcx, rbp",
                $"mov rax, {cb}", "call rax",
                "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
                "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
                "add rsp, 0x88",
                "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
            }, a + 0xF, AsmHookBehaviour.ExecuteFirst).Activate();
            Mod.Info("social points: status chart hooked");
        });
    }

    [UnmanagedCallersOnly]
    static void OnChart(nint rbp)
    {
        try
        {
            float* v = (float*)(rbp + 0x20);             // axis 0 points straight up, axis 1 is 18 degrees above the horizontal
            _cx = v[0] * 2;
            _cy = (v[3] + (v[2] - v[0]) * 0.325f) * 2;
            _stamp = Environment.TickCount64;
        }
        catch (Exception e) { Mod.Error("social points (chart): " + e.Message); }
    }

    // Points and points needed for the next rank (next = -1 at rank 5).
    static (int Pts, int Next) Of(int stat)
    {
        nint party = *(nint*)_party, steps = *(nint*)_steps;
        if (party == 0 || steps == 0) return (-1, -1);
        int pts = *(ushort*)(party + 0x34 + stat * 2), sum = 0;
        for (int k = 0; k < 5; k++)
        {
            sum += *(short*)(steps + 8 + (stat * 4 + k) * 2);
            if (sum > pts) return k >= 4 ? (pts, -1) : (pts, sum);
        }
        return (pts, -1);
    }

    // Frame end, right before the guide overlay draws.
    public static void Draw()
    {
        if (_party == 0 || _steps == 0 || _buf == 0 || Environment.TickCount64 - _stamp > 100) return;
        try
        {
            for (int i = 0; i < 5; i++)
            {
                var (pts, next) = Of(AxisStat[i]);
                if (pts < 0) return;
                string s = next < 0 ? $"{pts} MAX" : $"{pts}/{next}";
                nint p = _buf + i * 16;
                var b = Encoding.ASCII.GetBytes(s);
                Marshal.Copy(b, 0, p, Math.Min(b.Length, 15));
                *(byte*)(p + Math.Min(b.Length, 15)) = 0;
                float x = _cx + Place[i].X - b.Length * CharW / 2, y = _cy + Place[i].Y - 8f;
                TutorialOverlay.Text(x, y, 0x464646FF, 3, p);
            }
        }
        catch (Exception e) { Mod.Error("social points (draw): " + e.Message); }
    }
}
