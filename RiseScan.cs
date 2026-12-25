// Rise's weakness reveal skips Almighty. The panel has no Almighty column and the game waits forever for it (0x140098680).
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;
using System.Runtime.InteropServices;

namespace p4g64.nightmare;

static unsafe class RiseScan
{
    [Function(CallingConventions.Microsoft)] public delegate nint RevealFn(nint ctx);
    static IAsmHook? _hook;
    static IHook<RevealFn>? _reveal;
    static ushort* _skill;      // skill the reveal checks now (0 = normal attack)
    static int _basic = -1;
    static readonly Dictionary<(int id, int el), int> _weak = new();   // variants found weak in this reveal

    // The reveal is running: affinity reads use Sub.
    public static bool Active;
    public static int Sub => *_skill == 0 ? _basic : SubAffinity.SubOfSkill(*_skill);

    public static void Start()
    {
        _skill = (ushort*)Marshal.AllocHGlobal(8);
        *_skill = 0;
        var asm = new List<string> { "use64", "push rax", $"mov rax, {(nint)_skill}", "mov [rax], bx", "pop rax" };
        if (Mod.Cfg.RiseNoAlmightyReveal) asm.AddRange(new[] { "cmp ax, 5", "jne @f", "mov ax, -1", "@@:" });
        Mod.Scan("E8 ?? ?? ?? ?? 44 0F BF F8 45 8B E7 41 83 FF 07 0F 87", "RiseReveal element (almighty)", a =>
            _hook = Mod.Hooks.CreateAsmHook(asm.ToArray(), a + 5, AsmHookBehaviour.ExecuteFirst).Activate());
        Mod.Scan("40 53 55 56 48 81 EC 10 06 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 E0 05 00 00 48 8B F1 48 89 4C 24 38 48 8D 0D ?? ?? ?? ?? E8", "RiseReveal (sub)", a =>
            _reveal = Mod.Hooks.CreateHook<RevealFn>(Reveal, a).Activate());
    }

    static nint Reveal(nint ctx)
    {
        if (_hook == null) return _reveal!.OriginalFunction(ctx);
        bool hidden = false;
        try
        {
            nint unit = *(nint*)(ctx + 0x38);
            _basic = unit == 0 ? -1 : SubAffinity.BasicSub(*(nint*)(unit + 0xCF0));
            *_skill = 0; _weak.Clear();
            hidden = SubKnowledge.HidePartlyKnown();
            Active = true;
        }
        catch (Exception e) { Mod.Error("rise reveal: " + e.Message); }
        nint r;
        try
        {
            r = _reveal!.OriginalFunction(ctx);
            Active = false;
            // a game bit set now (before the hidden ones come back) is the element Rise picked
            if (r != 0)
            {
                nint unit = *(nint*)(r + 0x38), stats = *(nint*)(unit + 0xCF0);
                int foe = *(ushort*)(unit + 0xA4);
                foreach (var ((id, el), bits) in _weak)
                    if (id == *(ushort*)(stats + 4) && SubKnowledge.GameKnows(foe, el)) { SubKnowledge.MarkRevealed(foe, bits); Mod.Debug($"rise reveal: enemy {foe} el {el} variants 0x{bits:X2}"); }
            }
        }
        finally { Active = false; if (hidden) SubKnowledge.Unhide(); }
        return r;
    }

    // Affinity word of a target for the skill being checked; 0 (= nothing to tell) when that variant is known.
    public static uint Note(nint stats, int el, uint word)
    {
        int bit = SubKnowledge.VariantBit(el, Sub);
        if (bit == 0 || stats == 0) return word;
        int id = *(ushort*)(stats + 4);
        if (SubKnowledge.Hidden(id, el, bit)) return 0;
        if ((word & 0x08000000) != 0) _weak[(id, el)] = _weak.GetValueOrDefault((id, el)) | bit;
        return word;
    }
}
