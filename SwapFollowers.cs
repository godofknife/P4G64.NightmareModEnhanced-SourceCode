// Fixes the field followers after a battle swap.
// BattleSwap changes the party node, but the follower slot kept the old member id (+0x788) and model (+0x58). The new member
// stayed dead after battle and the old one kept following.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SwapFollowers
{
    [Function(CallingConventions.Microsoft)] public delegate int LoadedFn();

    const int Size = 0x7C0, Node = 0x48, Model = 0x58, SceneObject = 0x60, Id = 0x788;
    static nint _slots;
    static IHook<LoadedFn>? _hook;
    static nint* _modelPath, _attachWeapon;       // game function pointers
    static delegate* unmanaged<int, int, nint> _create;
    static delegate* unmanaged<nint, int, void> _flags;
    static delegate* unmanaged<nint, void> _prepare;
    static delegate* unmanaged<byte*, int, nint> _load;
    static delegate* unmanaged<nint, int> _ready;
    static delegate* unmanaged<nint, int, void> _setSlot;
    static readonly bool[] _changed = new bool[4], _loading = new bool[4];

    public static void Start()
    {
        // follower reload 0x14031C65E; the slot table is loaded 0x62 bytes before it
        Mod.Scan("33 D2 49 8B C8 E8 ?? ?? ?? ?? 0F B7 95 28 07 00 00 4C 8D 44 24 30 8B CE FF 15 ?? ?? ?? ?? 0F B7 95 28 07 00 00 8B CE E8",
            "FollowerReload (swap)", a =>
            {
                if (*(ushort*)(a - 0x62) != 0x8D4C || *(ushort*)(a + 0xC0) != 0x15FF)
                { Mod.Error("swap followers: reload layout differs, off"); return; }
                _modelPath = (nint*)Mod.RipTarget(a + 0x1A);
                _create = (delegate* unmanaged<int, int, nint>)Mod.RipTarget(a + 0x28);
                _flags = (delegate* unmanaged<nint, int, void>)Mod.RipTarget(a + 0x38);
                _prepare = (delegate* unmanaged<nint, void>)Mod.RipTarget(a + 0x40);
                _load = (delegate* unmanaged<byte*, int, nint>)Mod.RipTarget(a + 0x56);
                _ready = (delegate* unmanaged<nint, int>)Mod.RipTarget(a + 0x62);
                _setSlot = (delegate* unmanaged<nint, int, void>)Mod.RipTarget(a + 0x71);
                _attachWeapon = (nint*)Mod.RipTarget(a + 0xC2);
                _slots = Mod.RipTarget(a - 0x5F);
            });
        Mod.Scan("40 53 57 41 54 41 55 48 83 EC 48 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 0F B7 01 66 83 E8 28",
            "FieldLoaded (swap)", a => _hook = Mod.Hooks.CreateHook<LoadedFn>(Loaded, a).Activate());
    }

    // A battle swap put another member on this party node.
    public static void Swapped(nint node, ushort id)
    {
        if (_slots == 0 || node == 0) return;
        for (int i = 1; i < 4; i++)
        {
            nint s = _slots + i * Size;
            if (*(nint*)(s + Node) != node) continue;
            Mod.Debug($"swap followers: slot {i} member {*(ushort*)(s + Id)} -> {id}");
            *(ushort*)(s + Id) = id;
            _changed[i] = true;
        }
    }

    static int Loaded()
    {
        try
        {
            bool wait = false;
            for (int i = 1; i < 4 && _slots != 0; i++)
            {
                nint s = _slots + i * Size;
                if (_changed[i]) { _changed[i] = false; _loading[i] = Replace(s, i); }
                if (!_loading[i]) continue;
                if (ModelReady(*(nint*)(s + Model))) { _loading[i] = false; Mod.Debug($"swap followers: slot {i} model ready"); }
                else wait = true;
            }
            if (wait) return 0;
        }
        catch (Exception e) { Mod.Error("swap followers: " + e.Message); }
        return _hook!.OriginalFunction();
    }

    static bool ModelReady(nint m)
    {
        if (m == 0) return true;
        if (_ready(m) == 0) return false;
        for (int k = 0; k < 5; k++)
        {
            nint child = *(nint*)(m + 0xEE8 + k * 24);
            if (child != 0 && _ready(child) == 0) return false;
        }
        return true;
    }

    static bool Replace(nint s, int slot)
    {
        nint old = *(nint*)(s + Model);
        ushort id = *(ushort*)(s + Id);
        // empty slot, follower registered (not the after-battle window), or swapped back to the same member
        if (*(nint*)(s + Node) == 0 || *(nint*)(s + SceneObject) != 0 || old == 0 || *(ushort*)(old + 0x406) == id) return false;
        byte* path = stackalloc byte[0x100];
        ((delegate* unmanaged<int, int, byte*, void>)*_modelPath)(1, id, path);
        nint m = _create(1, id);
        if (m == 0) return false;
        _flags(m, 0x20);
        _prepare(m);
        nint d = *(nint*)(m + 0xFC8);
        *(int*)(d + 0x64) = 1;
        *(nint*)(d + 0x58) = _load(path, 0);
        _ready(m);
        *(nint*)(s + Model) = m;
        BattleSwap.DropSceneObjects(old);
        BattleSwap.KeepVoiceChannel(old);
        _setSlot(m, slot);      // also frees the slot's old model and its weapons: never free it here (double free, random crash later)
        ((delegate* unmanaged<nint, void>)*_attachWeapon)(m);
        Mod.Debug($"swap followers: slot {slot} model of member {id} loading");
        return true;
    }
}
