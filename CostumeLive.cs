// Equipped costumes also show outside of battle.
// The models in data/costume_models.txt are bound to an empty file through CriFs and FileEmulationFramework fills it
// with the vanilla or the costume model when the game opens it. Paths another mod replaces are left alone.
// CRI remembers the size from boot, so every model has a fixed slot size and is padded with zeros.
// Padded models look for textures in field/hrestex/dummy, those names are in data/costume_textures.txt.
using CriFs.V2.Hook.Interfaces;
using CriFsV2Lib.Definitions;
using CriFsV2Lib.Definitions.Structs;
using FileEmulationFramework.Interfaces;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Mod.Interfaces;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace p4g64.nightmare;

static unsafe class CostumeLive
{
    sealed class Model
    {
        public required string Rel;          // model/npc/n1_1.AMD
        public required int Member;          // 1 Yu .. 8 Teddie
        public required string Stub;         // full path of the empty stub bound in its place
        public required CpkFile Vanilla;
        public required int Size;            // fixed file size CRI sees (bound at boot): content + zero padding
        public volatile byte[]? Current;     // bytes chosen at the last Find (served to new reads)
        public volatile string? Pack;        // costume pack of Current, null = vanilla
    }

    [Function(CallingConventions.Microsoft)] public delegate nint FindFn(nint bndrhn, nint path, nint finfo, int* exist);

    static readonly Dictionary<string, Model> ByRel = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Model> ByStub = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, CpkFile> Cpk = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, byte> Logged = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, CpkFile> TexByStub = new(StringComparer.OrdinalIgnoreCase);         // field dummy stub -> dds
    static readonly object Io = new();
    static ICpkReader? _reader;
    static IHook<FindFn>? _find;
    static nint _memberVar;
    static int _bound;

    // Built / extracted models, newest last; capped by total size.
    static readonly LinkedList<(string key, byte[] data)> Cache = new();
    const long CacheCap = 96L << 20;
    static long _cacheBytes;

    // Content builder: (model, member, pack name, pack AMD bytes, vanilla bytes) -> costume model, or null to stay vanilla.
    // A costume whose skeleton fits the town model less than half (bear suit on a human body, etc.) stays vanilla:
    // more than half of its skin bones would hang from appended rest-pose bones that town motions never move.
    internal static Func<string, int, string, byte[], byte[], byte[]?> Builder = (rel, member, pack, amd, town) =>
    {
        var r = CostumeBuild.Build(town, amd, member);
        return CostumeBuild.LastAppended * 2 > Math.Max(1, CostumeBuild.LastNeeded) ? null : r;
    };

    public static void Start(IModLoader loader)
    {
        if (!Mod.Cfg.CostumeTown) return;
        loader.GetController<ICriFsRedirectorApi>().TryGetTarget(out var crifs);
        loader.GetController<IEmulationFramework>().TryGetTarget(out var fef);
        if (crifs == null || fef == null) { Mod.Error("costume town: CriFs or FileEmulationFramework missing, off."); return; }

        string list = Path.Combine(Mod.ModDir, "data", "costume_models.txt");
        if (!File.Exists(list)) { Mod.Error("costume town: data/costume_models.txt missing, off."); return; }
        string game = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule!.FileName)!;
        var sw = Stopwatch.StartNew();
        _reader = crifs.GetCriFsLib().CreateCpkReader(new FileStream(Path.Combine(game, "data.cpk"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite), true);
        foreach (var f in _reader.GetFiles())
        {
            string name = string.IsNullOrEmpty(f.Directory) ? f.FileName : f.Directory + "/" + f.FileName;
            Cpk[name] = f;
        }

        string stubDir = Path.GetFullPath(Path.Combine(Mod.ModDir, "CostumeLive"));
        var emu = new Emulated();
        foreach (var line in File.ReadAllLines(list))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2 || p[0].StartsWith('#') || !int.TryParse(p[0], out int member) || member is < 1 or > 8) continue;
            if (!Cpk.TryGetValue(p[1], out var van)) continue;
            string stub = Path.Combine(stubDir, p[1].Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(stub)!);
            int size = p.Length > 2 && int.TryParse(p[2], out int u) && u >= van.ExtractSize ? u : van.ExtractSize;   // no slot column: vanilla only
            var m = new Model { Rel = p[1], Member = member, Stub = stub, Vanilla = van, Size = size };
            ByRel[m.Rel] = m; ByStub[stub] = m;
            fef.RegisterVirtualFile(stub, emu, false);
        }
        string texList = Path.Combine(Mod.ModDir, "data", "costume_textures.txt");
        if (File.Exists(texList))
            foreach (var line in File.ReadAllLines(texList))
            {
                string n = line.Trim();
                if (n.Length == 0 || n.StartsWith('#') || !Cpk.TryGetValue("model/hrestex/dummy/" + n, out var dds)) continue;
                string stub = Path.Combine(stubDir, "field", "hrestex", "dummy", n);
                Directory.CreateDirectory(Path.GetDirectoryName(stub)!);
                TexByStub[stub] = dds;
                fef.RegisterVirtualFile(stub, emu, false);
            }
        crifs.AddBindCallback(Bind);
        Mod.Info($"costume town: {ByRel.Count} party models + {TexByStub.Count} field HD textures registered ({sw.ElapsedMilliseconds} ms).");

        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 40 49 8B F9 49 8B D8 48 8B F2 48 8B E9 4D 85 C9 74 04 41 83 21 00",
            "criFsBinder_Find (costume)", a => _find = Mod.Hooks.CreateHook<FindFn>(Find, a).Activate());
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 03 04 74 0D 33 C0 48 8B 5C 24 30 48 83 C4 20 5F C3 48 0F BF 43 02 4C 8B 05",
            "costume member table", a =>
            {
                if (*(ushort*)(a + 0x41) != 0x0348 || *(byte*)(a + 0x43) != 0x15) { Mod.Error("costume town: member table layout differs, costumes stay vanilla"); return; }
                _memberVar = Mod.RipTarget(a + 0x44);
            });
    }

    static void Bind(ICriFsRedirectorApi.BindContext ctx)
    {
        int skipped = 0;
        foreach (var m in ByRel.Values)
        {
            string key = "R2" + Path.DirectorySeparatorChar + m.Rel.Replace('/', Path.DirectorySeparatorChar);
            if (ctx.RelativePathToFileMap.ContainsKey(key)) { skipped++; continue; }   // another mod replaces it: theirs wins
            ctx.RelativePathToFileMap[key] = new List<ICriFsRedirectorApi.BindFileInfo>
                { new() { FullPath = m.Stub, LastWriteTime = DateTime.Now, ModId = "p4g64.NightmareMod" } };
            _bound++;
        }
        int tex = 0;
        foreach (var stub in TexByStub.Keys)
        {
            string key = "R2" + Path.DirectorySeparatorChar + Path.Combine("field", "hrestex", "dummy", Path.GetFileName(stub));
            if (ctx.RelativePathToFileMap.ContainsKey(key)) continue;
            ctx.RelativePathToFileMap[key] = new List<ICriFsRedirectorApi.BindFileInfo>
                { new() { FullPath = stub, LastWriteTime = DateTime.Now, ModId = "p4g64.NightmareMod" } };
            tex++;
        }
        Mod.Info($"costume town: {_bound} party models, {tex} field HD textures bound" + (skipped > 0 ? $", {skipped} left to other mods" : "") + ".");
    }

    // costume choice

    static string? EquippedPack(int member)
    {
        if (_memberVar == 0) return null;
        nint rec = *(nint*)_memberVar;
        if (rec == 0) return null;
        int item = *(ushort*)(rec + member * 0x84 - 0x32) - 0x701;
        if (item < 0 || item % 8 != member - 1) return null;
        int k = item / 8;
        string pack = k == 0 ? $"bc{member:000}" : $"bc{member:000}_c{k:x}";
        return Cpk.ContainsKey($"model/pack/{pack}.pac") ? pack : null;
    }

    static byte[]? Choose(Model m)
    {
        string? pack = EquippedPack(m.Member);
        byte[]? data = null;
        if (pack != null)
        {
            try
            {
                data = Cached(m.Rel + "|" + pack, () =>
                {
                    var sw = Stopwatch.StartNew();
                    byte[]? amd = PackAmd(pack);
                    byte[]? r = amd == null ? null : Builder(m.Rel, m.Member, pack, amd, VanillaBytes(m));
                    if (Logged.TryAdd(m.Rel + "|" + pack, 0))
                        Mod.Info(r == null ? $"costume town: {m.Rel} + {pack}: not built, vanilla kept."
                                           : $"costume town: {m.Rel} + {pack}: {r.Length / 1024} KB in {sw.ElapsedMilliseconds} ms.");
                    return r;
                });
            }
            catch (Exception e)
            {
                if (Logged.TryAdd("err|" + m.Rel + "|" + pack, 0)) Mod.Error($"costume town: {m.Rel} + {pack} failed, vanilla kept: {e.Message}");
            }
        }
        if (data != null && data.Length > m.Size)
        {
            if (Logged.TryAdd("big|" + m.Rel + "|" + pack, 0)) Mod.Error($"costume town: {m.Rel} + {pack} is {data.Length} bytes, over its {m.Size} slot; vanilla kept.");
            data = null;
        }
        if (data == null) pack = null;
        m.Pack = pack; m.Current = data;     // null = vanilla (extracted lazily on read)
        return data;
    }

    static byte[]? PackAmd(string pack) => Cached("pack|" + pack, () =>
    {
        byte[] pac = Extract(Cpk[$"model/pack/{pack}.pac"]);
        int n = BitConverter.ToInt32(pac, 0), p = 4;
        for (int i = 0; i < n && p + 0x24 <= pac.Length; i++)
        {
            string name = System.Text.Encoding.ASCII.GetString(pac, p, 0x20).Split('\0')[0];
            int size = BitConverter.ToInt32(pac, p + 0x20); p += 0x24;
            if (name.Equals(pack + ".AMD", StringComparison.OrdinalIgnoreCase)) return pac.AsSpan(p, size).ToArray();
            p += size;
        }
        return null;
    });

    static byte[] VanillaBytes(Model m) => Cached("van|" + m.Rel, () => Extract(m.Vanilla))!;

    static byte[] Extract(CpkFile f)
    {
        lock (Io)
        {
            using var r = _reader!.ExtractFile(f);
            return r.Span.ToArray();
        }
    }

    static byte[]? Cached(string key, Func<byte[]?> make)
    {
        lock (Cache)
            for (var n = Cache.Last; n != null; n = n.Previous)
                if (n.Value.key == key) { Cache.Remove(n); Cache.AddLast(n); return n.Value.data; }
        byte[]? d = make();
        if (d == null) return null;
        lock (Cache)
        {
            Cache.AddLast((key, d)); _cacheBytes += d.Length;
            while (_cacheBytes > CacheCap && Cache.First != null) { _cacheBytes -= Cache.First.Value.data.Length; Cache.RemoveFirst(); }
        }
        return d;
    }

    // CRI Find hook---

    static nint Find(nint bndrhn, nint path, nint finfo, int* exist)
    {
        string? s = path == 0 ? null : Marshal.PtrToStringAnsi(path);
        if (s == null || s.Length < 6) return _find!.OriginalFunction(bndrhn, path, finfo, exist);
        try
        {
            string rel = s.Replace('\\', '/').TrimStart('/');
            if (ByRel.TryGetValue(rel, out var m))
            {
                Choose(m);     // file size stays the fixed slot (CRI keeps the size it saw at boot)
                return _find!.OriginalFunction(bndrhn, path, finfo, exist);
            }
        }
        catch (Exception e)
        {
            if (Logged.TryAdd("finderr", 0)) Mod.Error("costume town: find hook error (vanilla used): " + e.Message);
        }
        return _find!.OriginalFunction(bndrhn, path, finfo, exist);
    }

    // RAM-served stub files---

    sealed class Emulated : IEmulatedFile
    {
        readonly ConcurrentDictionary<nint, byte[]> _open = new();

        public long GetFileSize(nint handle, IFileInformation info)
        {
            try { return ByStub.TryGetValue(info.FilePath, out var m) ? m.Size : TexByStub.TryGetValue(info.FilePath, out var t) ? t.ExtractSize : -1; }
            catch { return -1; }
        }

        public bool ReadData(nint handle, byte* buffer, uint length, long offset, IFileInformation info, out int numReadBytes)
        {
            numReadBytes = 0;
            try
            {
                byte[] d; int size;
                if (ByStub.TryGetValue(info.FilePath, out var m))
                {
                    if (offset == 0 || !_open.TryGetValue(handle, out d!)) _open[handle] = d = m.Current ?? VanillaBytes(m);
                    size = m.Size;
                }
                else if (TexByStub.TryGetValue(info.FilePath, out var t))
                {
                    d = Cached("dds|" + t.FileName, () => Extract(t))!;
                    size = d.Length;
                }
                else return false;
                if (offset < 0 || offset >= size) return false;
                int n = (int)Math.Min(length, size - offset);
                var dst = new Span<byte>(buffer, n);
                int have = offset < d.Length ? (int)Math.Min(n, d.Length - offset) : 0;
                if (have > 0) d.AsSpan((int)offset, have).CopyTo(dst);
                dst[have..].Clear();                                  // zero padding up to the fixed size
                numReadBytes = n;
                return true;
            }
            catch (Exception e)
            {
                if (Logged.TryAdd("readerr", 0)) Mod.Error("costume town: read error: " + e.Message);
                return false;
            }
        }

        public void CloseHandle(nint handle, IFileInformation info) => _open.TryRemove(handle, out _);

        public bool TryGetLastWriteTime(nint handle, IFileInformation info, out DateTime? lastWriteTime)
        {
            lastWriteTime = null;
            return false;
        }
    }
}
