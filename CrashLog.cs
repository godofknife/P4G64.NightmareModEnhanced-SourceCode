// Writes crashes to Nightmare-trace.txt. The game's own filter (0x1405C8000) just closes the process.
// The handler is a small native stub that only calls into C# if the fault is inside P4G.exe. .NET uses access violations
// itself, and handling those from managed code kills the game.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace p4g64.nightmare;

static unsafe class CrashLog
{
    [DllImport("kernel32.dll")] static extern nint AddVectoredExceptionHandler(uint first, nint handler);
    static int _count;
    static nint _lo, _hi;
    static readonly List<(string Name, nint Lo, nint Hi)> _mods = new();

    public static void Start()
    {
        if (!Mod.Cfg.CrashLog) return;
        using (var p = Process.GetCurrentProcess())
            foreach (ProcessModule m in p.Modules)
            {
                _mods.Add((m.ModuleName, m.BaseAddress, m.BaseAddress + m.ModuleMemorySize));
                if (m.BaseAddress == Mod.Base) { _lo = m.BaseAddress; _hi = m.BaseAddress + m.ModuleMemorySize; }
            }
        if (_lo == 0) { Mod.Error("crash log: P4G.exe module not found, off"); return; }
        AddVectoredExceptionHandler(1, Stub((nint)(delegate* unmanaged<nint, int>)&Handler));
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is not (NullReferenceException or AccessViolationException or DivideByZeroException)) return;
            if (Interlocked.Increment(ref _count) > 20) return;
            try { Mod.Trace($"MANAGED FAULT {e.Exception.GetType().Name}: {e.Exception.Message}\n{Environment.StackTrace}"); } catch { }
        };
        Mod.Info("crash log: exception handler on (reports go to Nightmare-trace.txt)");
    }

    [DllImport("kernel32.dll")] static extern nint VirtualAlloc(nint addr, nuint size, uint type, uint protect);

    // Native handler: jump to managed only when rip is inside P4G.exe, else EXCEPTION_CONTINUE_SEARCH.
    static nint Stub(nint managed)
    {
        byte[] code =
        {
            0x48, 0x8B, 0x41, 0x08,                         // mov rax, [rcx+8]        CONTEXT*
            0x48, 0x8B, 0x80, 0xF8, 0x00, 0x00, 0x00,       // mov rax, [rax+0xF8]     rip
            0x49, 0xBA, 0, 0, 0, 0, 0, 0, 0, 0,             // mov r10, lo             (+13)
            0x4C, 0x39, 0xD0,                               // cmp rax, r10
            0x72, 0x1C,                                     // jb skip
            0x49, 0xBA, 0, 0, 0, 0, 0, 0, 0, 0,             // mov r10, hi             (+28)
            0x4C, 0x39, 0xD0,                               // cmp rax, r10
            0x73, 0x0D,                                     // jae skip
            0x49, 0xBA, 0, 0, 0, 0, 0, 0, 0, 0,             // mov r10, managed        (+43)
            0x41, 0xFF, 0xE2,                               // jmp r10                 (rcx = info untouched)
            0x31, 0xC0,                                     // skip: xor eax, eax
            0xC3,                                           // ret
        };
        BitConverter.TryWriteBytes(code.AsSpan(13), (long)_lo);
        BitConverter.TryWriteBytes(code.AsSpan(28), (long)_hi);
        BitConverter.TryWriteBytes(code.AsSpan(43), (long)managed);
        nint mem = VirtualAlloc(0, (nuint)code.Length, 0x3000, 0x40);   // MEM_COMMIT|MEM_RESERVE, PAGE_EXECUTE_READWRITE
        Marshal.Copy(code, 0, mem, code.Length);
        return mem;
    }

    static string Where(nint a)
    {
        foreach (var m in _mods) if (a >= m.Lo && a < m.Hi) return $"{m.Name}+0x{a - m.Lo:X}";
        return $"0x{a:X}";
    }

    [UnmanagedCallersOnly]
    static int Handler(nint info)
    {
        try
        {
            nint rec = *(nint*)info, ctx = *(nint*)(info + 8);
            uint code = *(uint*)rec;
            if (code is not (0xC0000005 or 0xC000001D or 0xC0000094 or 0xC0000096 or 0xC0000409 or 0xC00000FD)) return 0;
            nint rip = *(nint*)(ctx + 0xF8);
            string w = Where(rip);
            if (w.StartsWith("ntdll", StringComparison.OrdinalIgnoreCase) || w.StartsWith("KERNELBASE", StringComparison.OrdinalIgnoreCase)
                || w.StartsWith("kernel32", StringComparison.OrdinalIgnoreCase) || w.StartsWith("coreclr", StringComparison.OrdinalIgnoreCase)) return 0;
            if (Interlocked.Increment(ref _count) > 20) return 0;
            var sb = new StringBuilder();
            sb.Append($"CRASH? code 0x{code:X8} at {w} (0x{rip:X})");
            if (code == 0xC0000005) sb.Append($" {(*(long*)(rec + 0x20) == 0 ? "read" : "write")} of 0x{*(nint*)(rec + 0x28):X}");
            string[] rn = { "rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15" };
            for (int i = 0; i < 16; i++) sb.Append($" {rn[i]}={*(nint*)(ctx + 0x78 + i * 8):X}");
            nint rsp = *(nint*)(ctx + 0x98);
            sb.Append(" | stack:");
            int found = 0;
            for (int i = 0; i < 512 && found < 16; i++)
            {
                nint v = *(nint*)(rsp + i * 8);
                if (v >= _lo && v < _hi) { sb.Append($" 0x{v:X}"); found++; }
            }
            Mod.Trace(sb.ToString());
        }
        catch { }
        return 0;   // EXCEPTION_CONTINUE_SEARCH: the game's own handling goes on unchanged
    }
}
