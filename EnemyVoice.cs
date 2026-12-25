// Fixes wrong enemy voices with 4 or more enemy types in battle.
// The game has 3 voice channels for enemies (6-8) and reuses the oldest one. When they're full we use 10-12 if the party
// doesn't need them. With a full party nothing is free, so a line that would come out in the wrong voice is muted.
// Allocator: 0x140530E70.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class EnemyVoice
{
    [Function(CallingConventions.Microsoft)] public delegate int Alloc(ushort kind, ushort id);

    static IHook<Alloc>? _hook;
    static IAsmHook? _muteHook;
    static readonly HashSet<ushort> _mutedLogged = new();
    static nint _table, _models, _slots, _party;
    // Party voice allocator table (4 x {u32 stamp, u16 kind, u16 id}, channel 9 + index), 0 if not found.
    internal static nint PartyTable => _party;
    // 12 first: the party-side twin allocator (kind 1, 0x140530D60) hands out 9 + index = channels 9-11
    // (only the MC, id 1, on 9). 10 / 11 are skipped while it holds them for a live model.
    static readonly int[] Channels = { 12, 11, 10 };
    static readonly uint[] Extra = new uint[3];   // kind << 16 | id, 0 = never used

    public static void Start()
    {
        if (!Mod.Cfg.EnemyVoiceChannels) return;
        // play-by-slot 0x1404FDDA0: "imul rcx, rdi, 0x78; lea rbp, [image base]; mov edx, esi; lea rbx, [rbp + slots]"
        Mod.Scan("48 6B CF 78 48 8D 2D ?? ?? ?? ?? 8B D6 48 8D 9D", "VoiceSlots", p =>
        {
            _slots = Mod.RipTarget(p + 7) + *(int*)(p + 16);
            HookMute(p - 0x27);
        });
        // two twin allocators (kind 1 0x140530D60, kind 2 0x140530E70, 0x110 apart); the enemy one returns index + 6
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 0F B7 F9 0F B7 DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 45 33 C9 4C 8D 1D ?? ?? ?? ?? 45 0F B7 C1 48 8D 15 ?? ?? ?? ?? 41 BA FF FF FF FF",
            "VoiceAlloc", a =>
            {
                nint f = IsEnemyAlloc(a) ? a : IsEnemyAlloc(a + 0x110) ? a + 0x110 : 0;
                if (f != 0 && Ret(f - 0x110, 9)) _party = Mod.RipTarget(f - 0x110 + 0x22);
                if (f == 0 || _party == 0) { Mod.Warn("Enemy voice: channel allocator not recognised, not patched."); return; }
                _table = Mod.RipTarget(f + 0x22);
                _models = Mod.RipTarget(f + 0x2D);
                _hook = Mod.Hooks.CreateHook<Alloc>(Hook, f).Activate();
                Mod.Info("Enemy voice: channels 10-12 for a 4th-6th enemy model");
            });
    }

    // play-by-slot entry: "mov [rsp+8], rbx; mov [rsp+0x10], rbp; mov [rsp+0x18], rsi; push rdi; sub rsp, 0x20"
    static void HookMute(nint f)
    {
        if (*(uint*)f != 0x245C8948 || *(byte*)(f + 4) != 0x08 || *(uint*)(f + 5) != 0x246C8948 || *(byte*)(f + 0xF) != 0x57)
        { Mod.Warn("Enemy voice: play-by-slot layout differs, wrong-voice mute off."); return; }
        nint cb = (nint)(delegate* unmanaged<int, int, nint, int>)&Mute;
        _muteHook = Mod.Hooks.CreateAsmHook(new[]
        {
            "use64",
            "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",   // 48 B
            "sub rsp, 0x28",                       // entry rsp = 8 mod 16; +48 +0x28 -> 0 mod 16 at the call
            "lea r8, [rsp + 0x58]",                // entry rsp (0x28 + 48)
            $"mov rax, {cb}",
            "call rax",
            "add rsp, 0x28",
            "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx",
            "test eax, eax",
            "jz evmute_play",
            "xor eax, eax",
            "ret",                                 // skip the cue: return 0 to the caller
            "evmute_play:",
        }, f, AsmHookBehaviour.ExecuteFirst).Activate();
        Mod.Info("Enemy voice: wrong-voice mute hooked");
    }

    [UnmanagedCallersOnly]
    static int Mute(int slot, int cue, nint rsp)
    {
        try
        {
            int ch = (short)slot;
            nint chans = BattleSwap.Channels;
            if (ch < 6 || ch > 8 || chans == 0 || _models == 0) return 0;
            nint loaded = *(nint*)(chans + ch * 0x238 + 0x210);
            // first stack qword that is an enemy model (or its sound object) on this channel = speaker (+0x38)
            for (int o = 0; o < 0x100; o += 8)
            {
                nint v = *(nint*)(rsp + o);
                if (v == 0) continue;
                nint m = *(nint*)(_models + 2 * 8);
                for (int n = 0; m != 0 && n < 64; n++, m = *(nint*)(m + 0xFC0))
                {
                    nint snd = *(nint*)(m + 0xEA0);
                    if (snd == 0 || (v != m && v != snd) || *(int*)(snd + 0x14) != ch) continue;
                    if (*(nint*)snd == loaded) return 0;
                    ushort id = *(ushort*)(m + 0x406);
                    if (_mutedLogged.Add(id)) Mod.Debug($"enemy voice: model 0x{id:X} muted, channel {ch} holds another model's voice");
                    return 1;
                }
            }
        }
        catch (Exception ex) { Mod.Error("enemy voice mute: " + ex.Message); }
        return 0;
    }

    // same prologue as the allocator, ends with "lea eax, [rdx + 6]" at +0xFC
    static bool IsEnemyAlloc(nint f) => Ret(f, 6);
    static bool Ret(nint f, byte add) =>
        *(uint*)f == 0x245C8948 && *(byte*)(f + 0xFC) == 0x8D && *(byte*)(f + 0xFD) == 0x42 && *(byte*)(f + 0xFE) == add;

    // Channels 9-12 are party entries 0-3. The party goes first, with four members there's nothing left for us.
    // TODO: at battle start the party can still take a channel we just used (0x140530D60).
    static bool PartyHolds(int ch)
    {
        if (ch < 9 || ch > 12) return false;
        nint e = _party + (ch - 9) * 8;
        ushort k = *(ushort*)(e + 4);
        return k != 0 && Alive(k, *(ushort*)(e + 6));
    }

    static bool Alive(ushort kind, ushort id)
    {
        if (kind >= 0xC) return true;   // the game treats these as always busy
        nint p = *(nint*)(_models + kind * 8);
        for (int n = 0; p != 0 && n < 64; n++, p = *(nint*)(p + 0xFC0))
            if (*(ushort*)(p + 0x406) == id) return true;
        return false;
    }

    static int Hook(ushort kind, ushort id)
    {
        try
        {
            if (_slots != 0)
            {
                // the game's own 3 entries first: same model, or a free entry -> vanilla behaviour
                for (int i = 0; i < 3; i++)
                {
                    ushort k = *(ushort*)(_table + i * 8 + 4), d = *(ushort*)(_table + i * 8 + 6);
                    if ((k == kind && d == id) || (k < 0xC && !Alive(k, d))) return _hook!.OriginalFunction(kind, id);
                }
                uint key = (uint)kind << 16 | id;
                for (int j = 0; j < 3; j++) if (Extra[j] == key) return Use(j, kind, id);
                for (int j = 0; j < 3; j++)
                    if (!PartyHolds(Channels[j]) && (Extra[j] == 0 || !Alive((ushort)(Extra[j] >> 16), (ushort)Extra[j])) ) { Extra[j] = key; return Use(j, kind, id); }
            }
        }
        catch (Exception ex) { Mod.Error("enemy voice: " + ex.Message); }
        return _hook!.OriginalFunction(kind, id);   // all 6 busy: vanilla eviction
    }

    static int Use(int j, ushort kind, ushort id)
    {
        int ch = Channels[j];
        nint s = _slots + ch * 0x78;
        if (*(int*)s != ch)
        {
            Buffer.MemoryCopy((void*)(_slots + 8 * 0x78), (void*)s, 0x78, 0x78);
            *(int*)s = ch;
        }
        Mod.Debug($"enemy voice: model kind {kind} id 0x{id:X} -> channel {ch}");
        return ch;
    }
}
