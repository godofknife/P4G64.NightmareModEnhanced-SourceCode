// Social Link points always get the matching arcana bonus.
// 0x1401AEDE0 compares the arcana of each Persona (ecx) with the link (esi). Loading esi into ecx makes the first one match.
// The hook also overwrites the cmp, so it's repeated in the stub.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static class ArcanaBonus
{
    static IAsmHook? _hook;

    public static void Start()
    {
        if (!Mod.Cfg.HangoutArcanaBonus) return;
        // movzx eax,[rax+2]; imul rcx,rax,0E; mov rax,[rip+x]; movzx ecx,[rcx+rax+2] (hooked); cmp ecx,esi; je
        Mod.Scan("0F B7 40 02 48 6B C8 0E 48 8B 05 ?? ?? ?? ?? 0F B6 4C 01 02 3B CE 0F 84", "SocialPointArcana", a =>
        {
            _hook = Mod.Hooks.CreateAsmHook(new[] { "use64", "mov ecx, esi", "cmp ecx, esi" }, a + 15, AsmHookBehaviour.DoNotExecuteOriginal).Activate();
            Mod.Info("social points: arcana bonus always on");
        });
    }
}
