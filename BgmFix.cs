// Stops BGME music from stuttering or cutting out during skills.
// Ryo streams the .hca from disk on player 0 at low voice priority, so skill sounds steal its voice.
// We load the file into memory, raise the priority and use criAtomExPlayer_SetData instead.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BgmFix
{
    [Function(CallingConventions.Microsoft)] public delegate void SetFileFn(nint playerHn, nint binderHn, nint path);
    [Function(CallingConventions.Microsoft)] public delegate void SetDataFn(nint playerHn, nint buffer, int size);
    [Function(CallingConventions.Microsoft)] public delegate void SetPriorityFn(nint playerHn, int priority);

    const int MaxSlots = 3, MaxBytes = 64 * 1024 * 1024;
    static readonly object _lock = new();
    static readonly (string Path, nint Buf, int Size)[] _ring = new (string, nint, int)[MaxSlots];
    static int _nextSlot;

    static IHook<SetFileFn>? _setFile;
    static SetDataFn? _setData;
    static SetPriorityFn? _setPriority;

    public static void Start()
    {
        if (!Mod.Cfg.BgmStutterFix) return;
        Mod.Scan("48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 48 89 78 20 41 54 41 56 41 57 48 81 EC 80 00 00 00 45 8B F0 4C",
            "CriAtomExPlayer_SetData (bgmfix)",
            a => _setData = Mod.Hooks.CreateWrapper<SetDataFn>(a, out _));
        Mod.Scan("48 85 C9 75 10 44 8D 41 FE 48 8D 15 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 8B 89 C0 01 00 00 B8 FF 00 00 00 3B D0 41 B8 01 FF FF",
            "CriAtomExPlayer_SetVoicePriority (bgmfix)",
            a => _setPriority = Mod.Hooks.CreateWrapper<SetPriorityFn>(a, out _));
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 49 8B F0 48 8B EA 48 8B F9 48 85 C9",
            "CriAtomExPlayer_SetFile (bgmfix)",
            a =>
            {
                _setFile = Mod.Hooks.CreateHook<SetFileFn>(SetFileHook, a).Activate();
                Mod.Info("bgm fix: BGME .hca tracks play from RAM at max voice priority");
            });
    }

    static void SetFileHook(nint playerHn, nint binderHn, nint pathPtr)
    {
        try
        {
            if (binderHn == 0 && pathPtr != 0 && _setData != null)
            {
                string? file = Marshal.PtrToStringAnsi(pathPtr);
                if (!string.IsNullOrEmpty(file) && file.EndsWith(".hca", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                {
                    if (TryGetBuffer(file, out nint buf, out int size))
                    {
                        _setPriority?.Invoke(playerHn, 255);
                        _setData(playerHn, buf, size);
                        return;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Mod.Error("bgm fix: " + e.Message);
        }
        _setFile!.OriginalFunction(playerHn, binderHn, pathPtr);
    }

    static bool TryGetBuffer(string file, out nint buf, out int size)
    {
        lock (_lock)
        {
            for (int i = 0; i < MaxSlots; i++)
            {
                if (_ring[i].Buf != 0 && string.Equals(_ring[i].Path, file, StringComparison.OrdinalIgnoreCase))
                {
                    buf = _ring[i].Buf; size = _ring[i].Size;
                    return true;
                }
            }
        }

        var fi = new FileInfo(file);
        if (fi.Length <= 0 || fi.Length > MaxBytes) { buf = 0; size = 0; return false; }
        byte[] data = File.ReadAllBytes(file);
        nint mem = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, mem, data.Length);

        lock (_lock)
        {
            int slot = _nextSlot;
            _nextSlot = (_nextSlot + 1) % MaxSlots;
            if (_ring[slot].Buf != 0) Marshal.FreeHGlobal(_ring[slot].Buf);
            _ring[slot] = (file, mem, data.Length);
        }
        buf = mem; size = data.Length;
        return true;
    }
}
