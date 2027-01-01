// Near-jump relay for CreateAsmHook under Wine / Proton.
// If Reloaded.Hooks allocates a stub more than 2 GB away and writes a 14-byte jump, this replaces it with a
// 5-byte relative jump through a cave within +-2 GB and restores the overwritten bytes.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Hooks.Definitions.X86;
using Reloaded.Hooks.ReloadedII.Interfaces;

namespace p4g64.nightmare;

sealed unsafe class SafeHooks : Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks
{
    readonly Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks _inner;
    static readonly object _lock = new();
    static nint _cave, _caveEnd;
    static int _relayed;

    public SafeHooks(Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks inner) => _inner = inner;

    [DllImport("kernel32.dll")] static extern nint VirtualAlloc(nint addr, nuint size, uint type, uint prot);
    [DllImport("kernel32.dll")] static extern bool VirtualProtect(nint addr, nuint size, uint prot, out uint oldProt);
    [DllImport("kernel32.dll")] static extern bool FlushInstructionCache(nint proc, nint addr, nuint size);
    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();

    static nint AllocRelay(nint site)
    {
        lock (_lock)
        {
            if (_cave == 0 || _cave + 16 > _caveEnd || !InRel32(site, _cave))
                AllocCave(site);
            if (_cave == 0 || _cave + 16 > _caveEnd || !InRel32(site, _cave))
                return 0;
            nint slot = _cave;
            _cave += 16;
            return slot;
        }
    }

    static bool InRel32(nint from, nint to)
    {
        long d = (long)to - ((long)from + 5);
        return d >= int.MinValue + 0x1000 && d <= int.MaxValue - 0x1000;
    }

    static void AllocCave(nint site)
    {
        const uint MemCommitReserve = 0x3000, PageRwx = 0x40;
        const nuint Size = 0x10000;
        // Try above P4G.exe (+0x38000000..+0x7E000000) and below (-0x01000000..-0x7E000000) in 1 MB steps.
        long b = (long)Mod.Base;
        for (long off = 0x38000000; off <= 0x7E000000; off += 0x100000)
        {
            nint p = VirtualAlloc((nint)(b + off), Size, MemCommitReserve, PageRwx);
            if (p != 0 && InRel32(site, p)) { _cave = p; _caveEnd = p + (nint)Size; return; }
        }
        for (long off = 0x01000000; off <= 0x7E000000; off += 0x100000)
        {
            long cand = b - off;
            if (cand < 0x10000000) break;
            nint p = VirtualAlloc((nint)cand, Size, MemCommitReserve, PageRwx);
            if (p != 0 && InRel32(site, p)) { _cave = p; _caveEnd = p + (nint)Size; return; }
        }
        // Fallback: unused zero-padding slack at end of .shared (Base + 0x886600, 0xA00 bytes = 160 slots).
        nint slack = Mod.Base + 0x886600;
        if (InRel32(site, slack) && VirtualProtect(slack, 0xA00, PageRwx, out _))
        {
            bool zero = true;
            for (int i = 0; i < 64; i++) if (((byte*)slack)[i] != 0) { zero = false; break; }
            if (zero) { _cave = slack; _caveEnd = slack + 0xA00; }
        }
    }

    sealed class SafeAsmHook : IAsmHook
    {
        readonly IAsmHook _hook;
        readonly nint _addr;
        readonly byte[] _orig = new byte[16];
        nint _relay;
        bool _patched;

        public SafeAsmHook(IAsmHook hook, long addr)
        {
            _hook = hook;
            _addr = (nint)addr;
        }

        public bool IsEnabled => _hook.IsEnabled;

        public IAsmHook Activate()
        {
            Marshal.Copy(_addr, _orig, 0, 16);
            _hook.Activate();
            FixIfFarJump();
            return this;
        }

        public void Enable()
        {
            if (!_patched) { _hook.Enable(); FixIfFarJump(); return; }
            PatchJump();
        }

        public void Disable()
        {
            if (!_patched) { _hook.Disable(); return; }
            WriteBytes(_addr, _orig, 16);
        }

        void FixIfFarJump()
        {
            // Reloaded.Hooks >2 GB fallback writes FF 25 00 00 00 00 <8-byte target> (14 bytes).
            if (*(ushort*)_addr != 0x25FF || *(int*)(_addr + 2) != 0) return;
            nint target = *(nint*)(_addr + 6);
            nint relay = AllocRelay(_addr);
            if (relay == 0) { Mod.Warn($"near-hook relay: no +-2GB cave for 0x{_addr:X}"); return; }
            byte[] jmpAbs = new byte[14];
            jmpAbs[0] = 0xFF; jmpAbs[1] = 0x25;
            BitConverter.GetBytes((long)target).CopyTo(jmpAbs, 6);
            Marshal.Copy(jmpAbs, 0, relay, 14);
            FlushInstructionCache(GetCurrentProcess(), relay, 14);
            _relay = relay;
            _patched = true;
            PatchJump();
            int n = Interlocked.Increment(ref _relayed);
            if (n == 1) Mod.Info("near-hook relay: active (>2 GB asm hooks routed via 5-byte relative jumps)");
        }

        void PatchJump()
        {
            byte[] patch = new byte[16];
            Array.Copy(_orig, patch, 16);
            patch[0] = 0xE9;
            int rel = (int)((long)_relay - ((long)_addr + 5));
            BitConverter.GetBytes(rel).CopyTo(patch, 1);
            WriteBytes(_addr, patch, 16);
        }

        static void WriteBytes(nint dst, byte[] data, int len)
        {
            VirtualProtect(dst, (nuint)len, 0x40, out uint oldProt);
            Marshal.Copy(data, 0, dst, len);
            VirtualProtect(dst, (nuint)len, oldProt, out _);
            FlushInstructionCache(GetCurrentProcess(), dst, (nuint)len);
        }
    }

    public IAsmHook CreateAsmHook(string[] asmCode, long functionAddress) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress), functionAddress);
    public IAsmHook CreateAsmHook(byte[] asmCode, long functionAddress) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress), functionAddress);
    public IAsmHook CreateAsmHook(string asmCode, long functionAddress) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress), functionAddress);
    public IAsmHook CreateAsmHook(string[] asmCode, long functionAddress, AsmHookBehaviour behaviour) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour), functionAddress);
    public IAsmHook CreateAsmHook(byte[] asmCode, long functionAddress, AsmHookBehaviour behaviour) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour), functionAddress);
    public IAsmHook CreateAsmHook(string asmCode, long functionAddress, AsmHookBehaviour behaviour) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour), functionAddress);
    public IAsmHook CreateAsmHook(string[] asmCode, long functionAddress, AsmHookBehaviour behaviour, int hookLength) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour, hookLength), functionAddress);
    public IAsmHook CreateAsmHook(byte[] asmCode, long functionAddress, AsmHookBehaviour behaviour, int hookLength) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour, hookLength), functionAddress);
    public IAsmHook CreateAsmHook(string asmCode, long functionAddress, AsmHookBehaviour behaviour, int hookLength) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, behaviour, hookLength), functionAddress);
    public IAsmHook CreateAsmHook(string[] asmCode, long functionAddress, AsmHookOptions options) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, options), functionAddress);
    public IAsmHook CreateAsmHook(byte[] asmCode, long functionAddress, AsmHookOptions options) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, options), functionAddress);
    public IAsmHook CreateAsmHook(string asmCode, long functionAddress, AsmHookOptions options) =>
        new SafeAsmHook(_inner.CreateAsmHook(asmCode, functionAddress, options), functionAddress);

    public IReloadedHooksUtilities Utilities => _inner.Utilities;
    public IFunction<TFunction> CreateFunction<TFunction>(long address) => _inner.CreateFunction<TFunction>(address);
    public IHook<TFunction> CreateHook<TFunction>(TFunction function, long functionAddress) => _inner.CreateHook(function, functionAddress);
    public IHook<TFunction> CreateHook<TFunction>(void* function, long functionAddress) => _inner.CreateHook<TFunction>(function, functionAddress);
    public IHook<TFunction> CreateHook<TFunction>(TFunction function, long functionAddress, int minHookLength) => _inner.CreateHook(function, functionAddress, minHookLength);
    public IHook<TFunction> CreateHook<TFunction>(void* function, long functionAddress, int minHookLength) => _inner.CreateHook<TFunction>(function, functionAddress, minHookLength);
    public IHook<TFunction> CreateHook<TFunction>(TFunction function, long functionAddress, int minHookLength, FunctionHookOptions options) => _inner.CreateHook(function, functionAddress, minHookLength, options);
    public IHook<TFunction> CreateHook<TFunction>(void* function, long functionAddress, int minHookLength, FunctionHookOptions options) => _inner.CreateHook<TFunction>(function, functionAddress, minHookLength, options);
    public IHook<TFunction> CreateHook<TFunction>(Type type, string methodName, long functionAddress, int minHookLength, FunctionHookOptions options) => _inner.CreateHook<TFunction>(type, methodName, functionAddress, minHookLength, options);
    public IHook<TFunction> CreateHook<TFunction>(Type type, string methodName, long functionAddress, int minHookLength) => _inner.CreateHook<TFunction>(type, methodName, functionAddress, minHookLength);
    public IHook<TFunction> CreateHook<TFunction>(Type type, string methodName, long functionAddress) => _inner.CreateHook<TFunction>(type, methodName, functionAddress);
    public TFunction CreateWrapper<TFunction>(long functionAddress, out nint wrapperAddress) => _inner.CreateWrapper<TFunction>(functionAddress, out wrapperAddress);
    public nint CreateWrapper<TFunction>(long functionAddress) => _inner.CreateWrapper<TFunction>(functionAddress);
    public nint CreateNativeWrapperX86<TFunction>(nint functionAddress, Reloaded.Hooks.Definitions.X86.IFunctionAttribute fromConvention) => _inner.CreateNativeWrapperX86<TFunction>(functionAddress, fromConvention);
    public nint CreateNativeWrapperX86<TFunction>(nint functionAddress, Reloaded.Hooks.Definitions.X86.IFunctionAttribute fromConvention, Reloaded.Hooks.Definitions.X86.IFunctionAttribute toConvention) => _inner.CreateNativeWrapperX86<TFunction>(functionAddress, fromConvention, toConvention);
    public nint CreateNativeWrapperX64<TFunction>(nint functionAddress, Reloaded.Hooks.Definitions.X64.IFunctionAttribute fromConvention, Reloaded.Hooks.Definitions.X64.IFunctionAttribute toConvention) => _inner.CreateNativeWrapperX64<TFunction>(functionAddress, fromConvention, toConvention);
    public IReverseWrapper<TFunction> CreateReverseWrapper<TFunction>(TFunction function) => _inner.CreateReverseWrapper(function);
    public IReverseWrapper<TFunction> CreateReverseWrapper<TFunction>(nint function) => _inner.CreateReverseWrapper<TFunction>(function);
    public IVirtualFunctionTable VirtualFunctionTableFromObject(nint objectAddress, int numberOfMethods) => _inner.VirtualFunctionTableFromObject(objectAddress, numberOfMethods);
    public IVirtualFunctionTable VirtualFunctionTableFromAddress(nint tableAddress, int numberOfMethods) => _inner.VirtualFunctionTableFromAddress(tableAddress, numberOfMethods);
    public IVirtualFunctionTable HookedVirtualFunctionTableFromObject(nint objectAddress, int numberOfMethods) => _inner.HookedVirtualFunctionTableFromObject(objectAddress, numberOfMethods);
    public IFunctionPtr<TFunction> CreateFunctionPtr<TFunction>(ulong functionPointer) where TFunction : Delegate => _inner.CreateFunctionPtr<TFunction>(functionPointer);
}
