// Puts a battle costume on a town model, in memory.
// Body and glasses come from the costume, bones / motions / props stay from the town model.
// Extra costume bones (cloth, hair, hats) are added at the end. Returns null if the two don't fit.
using System.Buffers.Binary;
using System.Text;

namespace p4g64.nightmare;

static class CostumeBuild
{
    // Battle-only props: card summon, Hardboiled jacket (rests 12 m away), weapons, Yukiko's fan, Kanji's shields.
    static readonly HashSet<string> Skip = new() { "card", "card_dummy", "sebiro", "kunai_L", "kunai_R", "helper_sensu",
        "helper_sensu_rot", "dummy_shield_A", "dummy_shield_B", "gun_dummy" };
    static readonly string[] Glasses = { "megane", "lens", "lenz" };
    // Town draw bones the costume always replaces (body + glasses). Other town draw bones (net, phone, bike) stay.
    static string[] Body(int member) => member switch
    {
        1 => new[] { "player_body" },
        2 => new[] { "yousuke_body" },
        3 => new[] { "tae_body" },
        8 => new[] { "body", "bottan01", "bottan02", "bottan03", "nakami_body", "nakami_body01" },
        _ => new[] { "body" },
    };

    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    static float F32(byte[] b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o));
    static void W32(byte[] b, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o), v);
    static void WF(byte[] b, int o, double v) => BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(o), (float)v);
    static uint Ref(uint v, int i) => (v & ~0xfffu) | (uint)i;

    readonly record struct Kid(int T, int Q, int H, int S);
    readonly record struct Attr(int T, int R, int S);

    sealed class Gmo
    {
        public byte[] G = null!;
        public int Gp;                 // model chunk (type 3) offset in G
        public List<Kid> K = new();    // model children
    }

    static Gmo Load(byte[] amd)
    {
        if (amd.Length < 8 || Encoding.ASCII.GetString(amd, 0, 4) != "CHNK") throw new InvalidDataException("not CHNK");
        int n = (int)U32(amd, 4), p = 8;
        byte[]? g = null;
        for (int i = 0; i < n; i++)
        {
            int sz = (int)U32(amd, p + 0x14);
            if (sz >= 4 && amd[p + 0x18] == 'O' && amd[p + 0x19] == 'M' && amd[p + 0x1a] == 'G' && amd[p + 0x1b] == '.') { g = amd.AsSpan(p + 0x18, sz).ToArray(); break; }
            p += 0x18 + sz;
        }
        if (g == null) throw new InvalidDataException("no GMO");
        int q = 16; int hs = U16(g, q + 2); q += hs;
        while (true)
        {
            int t = U16(g, q), s = (int)U32(g, q + 4);
            if (t == 3) break;
            if (s < 8) throw new InvalidDataException("no model chunk");
            q += s;
        }
        var m = new Gmo { G = g, Gp = q };
        int mh = U16(g, q + 2), ms = (int)U32(g, q + 4);
        for (int r = q + mh; r < q + ms;)
        {
            int t = U16(g, r), h = U16(g, r + 2), s = (int)U32(g, r + 4);
            if (s < 8) throw new InvalidDataException("bad kid");
            m.K.Add(new Kid(t, r, h, s)); r += s;
        }
        return m;
    }

    static List<Attr> Attrs(byte[] g, Kid k)
    {
        var o = new List<Attr>();
        for (int r = k.Q + k.H; r < k.Q + k.S;)
        {
            int t = U16(g, r), s = (int)U32(g, r + 4);
            if (s < 8) throw new InvalidDataException("bad attr");
            o.Add(new Attr(t, r, s)); r += s;
        }
        return o;
    }

    static string Name(byte[] g, Kid k)
    {
        int a = k.Q + 16, e = a;
        while (e < k.Q + k.H && g[e] != 0) e++;
        return Encoding.Latin1.GetString(g, a, e - a);
    }

    sealed class Bone { public string Name = ""; public int Par = -1; public double[] T = { 0, 0, 0 }, R = { 0, 0, 0 }, S = { 1, 1, 1 }; public List<int>? Blend; }

    static List<Bone> Bones(Gmo m)
    {
        var B = new List<Bone>();
        foreach (var k in m.K)
        {
            if (k.T != 4) continue;
            var b = new Bone { Name = Name(m.G, k) };
            foreach (var a in Attrs(m.G, k))
            {
                if (a.T == 0x8041) b.Par = U16(m.G, a.R + 8) & 0xfff;
                if (a.T == 0x8048) b.T = new double[] { F32(m.G, a.R + 8), F32(m.G, a.R + 12), F32(m.G, a.R + 16) };
                if (a.T == 0x8049) b.R = new double[] { F32(m.G, a.R + 8), F32(m.G, a.R + 12), F32(m.G, a.R + 16) };
                if (a.T == 0x804c) b.S = new double[] { F32(m.G, a.R + 8), F32(m.G, a.R + 12), F32(m.G, a.R + 16) };
                if (a.T == 0x8044)
                {
                    int n = (int)U32(m.G, a.R + 8); b.Blend = new();
                    for (int j = 0; j < n; j++) b.Blend.Add((int)(U32(m.G, a.R + 12 + 4 * j) & 0xfff));
                }
            }
            B.Add(b);
        }
        return B;
    }

    // 4x4 row-major matrices (double).
    static double[] Mul(double[] a, double[] b)
    {
        var r = new double[16];
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
            {
                double s = 0;
                for (int k = 0; k < 4; k++) s += a[i * 4 + k] * b[k * 4 + j];
                r[i * 4 + j] = s;
            }
        return r;
    }
    static double[] Mul3(double[] a, double[] b)
    {
        var r = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                double s = 0;
                for (int k = 0; k < 3; k++) s += a[i * 3 + k] * b[k * 3 + j];
                r[i * 3 + j] = s;
            }
        return r;
    }
    static readonly double[] Eye = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    static double[] Local(Bone b)
    {
        double x = b.R[0], y = b.R[1], z = b.R[2];
        double cx = Math.Cos(x), sx = Math.Sin(x), cy = Math.Cos(y), sy = Math.Sin(y), cz = Math.Cos(z), sz = Math.Sin(z);
        double[] Rx = { 1, 0, 0, 0, cx, -sx, 0, sx, cx }, Ry = { cy, 0, sy, 0, 1, 0, -sy, 0, cy }, Rz = { cz, -sz, 0, sz, cz, 0, 0, 0, 1 };
        double[] D = { b.S[0], 0, 0, 0, b.S[1], 0, 0, 0, b.S[2] };
        var R = Mul3(Mul3(Mul3(Rz, Ry), Rx), D);
        return new[] { R[0], R[1], R[2], b.T[0], R[3], R[4], R[5], b.T[1], R[6], R[7], R[8], b.T[2], 0, 0, 0, 1 };
    }
    static List<double[]> Worlds(List<Bone> B)
    {
        var W = new List<double[]>();
        foreach (var b in B) W.Add(Mul(b.Par >= 0 ? W[b.Par] : Eye, Local(b)));
        return W;
    }
    static double[] Inv(double[] m)
    {
        var a = new double[16]; Array.Copy(m, a, 16);
        var r = (double[])Eye.Clone();
        for (int c = 0; c < 4; c++)
        {
            int p = c;
            for (int i = c + 1; i < 4; i++) if (Math.Abs(a[i * 4 + c]) > Math.Abs(a[p * 4 + c])) p = i;
            if (Math.Abs(a[p * 4 + c]) < 1e-300) throw new InvalidDataException("singular bone matrix");
            if (p != c) for (int j = 0; j < 4; j++) { (a[c * 4 + j], a[p * 4 + j]) = (a[p * 4 + j], a[c * 4 + j]); (r[c * 4 + j], r[p * 4 + j]) = (r[p * 4 + j], r[c * 4 + j]); }
            double d = a[c * 4 + c];
            for (int j = 0; j < 4; j++) { a[c * 4 + j] /= d; r[c * 4 + j] /= d; }
            for (int i = 0; i < 4; i++)
            {
                if (i == c) continue;
                double f = a[i * 4 + c];
                if (f == 0) continue;
                for (int j = 0; j < 4; j++) { a[i * 4 + j] -= f * a[c * 4 + j]; r[i * 4 + j] -= f * r[c * 4 + j]; }
            }
        }
        return r;
    }

    static List<int> SubRefs(byte[] g, int q, int end, int typ)
    {
        var o = new List<int>();
        while (q < end)
        {
            int t = U16(g, q), h = U16(g, q + 2), s = (int)U32(g, q + 4);
            if (t == typ) o.Add(q);
            else if (t is 5 or 6 or 8 or 9) o.AddRange(SubRefs(g, q + h, q + s, typ));
            if (s < 8) break;
            q += s;
        }
        return o;
    }

    static byte[] Chunk(byte[] g, int q, int h, IEnumerable<byte[]> body)
    {
        using var ms = new MemoryStream();
        ms.Write(g, q, h);
        foreach (var b in body) ms.Write(b);
        var r = ms.ToArray();
        W32(r, 4, (uint)r.Length);
        return r;
    }

    static byte[] Slice(byte[] g, int q, int s) => g.AsSpan(q, s).ToArray();

    // vertices (PSP GE layout)
    readonly record struct Ent(int O, int Es, int N);
    sealed class VArr { public int N, Size, Base; public Ent? P, UV; }

    static VArr Arrays(byte[] g, int q, int h)
    {
        uint f = U32(g, q + h); int n = (int)U32(g, q + h + 4);
        int tc = (int)(f & 3), col = (int)((f >> 2) & 7), nrm = (int)((f >> 5) & 3), pos = (int)((f >> 7) & 3), wt = (int)((f >> 9) & 3), nwt = (int)((f >> 14) & 7) + 1;
        int[] esz = { 0, 1, 2, 4 };
        int off = 0, mx = 1;
        var v = new VArr { N = n, Base = q + h + 16 };
        Ent Add(int es, int k) { off = (off + es - 1) / es * es; var e = new Ent(off, es, k); off += es * k; mx = Math.Max(mx, es); return e; }
        if (wt != 0) Add(esz[wt], nwt);
        if (tc != 0) v.UV = Add(esz[tc], 2);
        if (col != 0) Add(col < 7 ? 2 : 4, 1);
        if (nrm != 0) Add(esz[nrm], 3);
        if (pos != 0) v.P = Add(esz[pos], 3);
        v.Size = (off + mx - 1) / mx * mx;
        return v;
    }

    static List<VArr> PartArrays(byte[] b)
    {
        var o = new List<VArr>();
        void Walk(int q, int end)
        {
            while (q < end)
            {
                int t = U16(b, q), h = U16(b, q + 2), s = (int)U32(b, q + 4);
                if (s < 8) return;
                if (t == 7) o.Add(Arrays(b, q, h));
                else if (t is 5 or 6) Walk(q + h, q + s);
                q += s;
            }
        }
        Walk(U16(b, 2), (int)U32(b, 4));
        return o;
    }

    sealed class Quant { public double[] P0 = new double[3], P1 = new double[3], U0 = new double[2], U1 = new double[2]; }

    static Quant QParams(Gmo m)
    {
        var qp = new Quant(); bool p = false, u = false;
        foreach (var k in m.K)
        {
            if (k.T != 0x8015) continue;
            uint kind = U32(m.G, k.Q + 8);
            if (kind == 0x180) { for (int i = 0; i < 3; i++) { qp.P0[i] = F32(m.G, k.Q + 12 + 4 * i); qp.P1[i] = F32(m.G, k.Q + 24 + 4 * i); } p = true; }
            if (kind == 3) { for (int i = 0; i < 2; i++) { qp.U0[i] = F32(m.G, k.Q + 12 + 4 * i); qp.U1[i] = F32(m.G, k.Q + 20 + 4 * i); } u = true; }
        }
        if (!p || !u) throw new InvalidDataException("no quantisation attrs");
        return qp;
    }

    sealed class Dec { public double[][]? Pv, Uv; }

    // Positions / UVs stored as int16 use the model's shared quantisation and are re-encoded; float ones stay as they are.
    // Arrays without UVs (weapons, flat-colour parts) only carry positions.
    static List<Dec> Decode(byte[] b, Quant q)
    {
        var o = new List<Dec>();
        foreach (var a in PartArrays(b))
        {
            if (a.P is not Ent pe || pe.Es == 1 || (a.UV is Ent u1 && u1.Es == 1)) throw new InvalidDataException("vertex format with int8 pos/uv");
            var d = new Dec();
            if (pe.Es == 2)
            {
                d.Pv = new double[a.N][];
                for (int i = 0; i < a.N; i++)
                {
                    int o0 = a.Base + i * a.Size; d.Pv[i] = new double[3];
                    for (int c = 0; c < 3; c++) d.Pv[i][c] = (short)U16(b, o0 + pe.O + 2 * c) / 32768.0 * q.P1[c] + q.P0[c];
                }
            }
            if (a.UV is Ent ue && ue.Es == 2)
            {
                d.Uv = new double[a.N][];
                for (int i = 0; i < a.N; i++)
                {
                    int o0 = a.Base + i * a.Size; d.Uv[i] = new double[2];
                    for (int c = 0; c < 2; c++) d.Uv[i][c] = U16(b, o0 + ue.O + 2 * c) / 32768.0 * q.U1[c] + q.U0[c];
                }
            }
            o.Add(d);
        }
        return o;
    }

    static short Q16(double v) => (short)Math.Clamp(Math.Round(v, MidpointRounding.ToEven), -32768, 32767);
    static ushort QU16(double v) => (ushort)Math.Clamp(Math.Round(v, MidpointRounding.ToEven), 0, 65535);

    static byte[] Encode(byte[] src, List<Dec> vals, Quant q)
    {
        var b = (byte[])src.Clone();
        var arr = PartArrays(b);
        for (int k = 0; k < arr.Count; k++)
        {
            var a = arr[k]; var d = vals[k];
            for (int i = 0; i < a.N; i++)
            {
                int o0 = a.Base + i * a.Size;
                if (d.Pv != null) { var pe = a.P!.Value; for (int c = 0; c < 3; c++) BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(o0 + pe.O + 2 * c), Q16((d.Pv[i][c] - q.P0[c]) / q.P1[c] * 32768)); }
                if (d.Uv != null) { var ue = a.UV!.Value; for (int c = 0; c < 2; c++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o0 + ue.O + 2 * c), QU16((d.Uv[i][c] - q.U0[c]) / q.U1[c] * 32768)); }
            }
        }
        return b;
    }

    // Costume skin bones the town skeleton lacks, last build (for the fit check / logs).
    [ThreadStatic] internal static int LastAppended, LastNeeded;

    // Teddie: same bone names for bear and human, very different sizes. Uses the costume's bone lengths and
    // adjusts the motions, keeping the lowest joint at its original height.
    static readonly string[] LowJoints = { "Bip01 Pelvis_Bone", "Bip01 Head_Bone", "Bip01 L Calf_Bone", "Bip01 R Calf_Bone",
        "Bip01 L Foot_Bone", "Bip01 R Foot_Bone", "Bip01 L Toe0_Bone", "Bip01 R Toe0_Bone" };

    sealed class Curve { public byte[] G = null!; public int At, N, Dim, Mode; public double V(int k, int c) => (double)BitConverter.ToHalf(G, At + 2 * (k * (Dim + 1) + c)); public void Set(int k, int c, double v) => BitConverter.TryWriteBytes(G.AsSpan(At + 2 * (k * (Dim + 1) + c)), (Half)v);
        public double[] Key(int k) { var r = new double[Dim]; for (int c = 0; c < Dim; c++) r[c] = V(k, c + 1); return r; }
        public double[] Eval(double t)
        {
            int i = 0; while (i + 1 < N && V(i + 1, 0) <= t) i++;
            var a = Key(i);
            if (i + 1 >= N || Mode == 0 || t <= V(i, 0)) return a;
            var b = Key(i + 1); double f = (t - V(i, 0)) / (V(i + 1, 0) - V(i, 0)), dot = 0;
            if (Dim == 4) for (int c = 0; c < 4; c++) dot += a[c] * b[c];
            for (int c = 0; c < Dim; c++) a[c] += f * ((dot < 0 ? -b[c] : b[c]) - a[c]);
            return a;
        } }

    static double[] QMat(double[] q)   // x y z w -> 3x3
    {
        double l = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]); if (l < 1e-9) return new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
        double x = q[0] / l, y = q[1] / l, z = q[2] / l, w = q[3] / l;
        return new[] { 1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y), 2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x), 2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y) };
    }
    static double[] QMul(double[] a, double[] b) => new[] {
        a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1], a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0],
        a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3], a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2] };
    static double[] QConj(double[] q) => new[] { -q[0], -q[1], -q[2], q[3] };
    static double[] QEuler(double[] r)
    {
        double[] X = { Math.Sin(r[0] / 2), 0, 0, Math.Cos(r[0] / 2) }, Y = { 0, Math.Sin(r[1] / 2), 0, Math.Cos(r[1] / 2) }, Z = { 0, 0, Math.Sin(r[2] / 2), Math.Cos(r[2] / 2) };
        return QMul(QMul(Z, Y), X);
    }

    // True when a bear model became human.
    static bool Retarget(Gmo town, List<Bone> cost)
    {
        byte[] g = town.G, was = (byte[])g.Clone(); var B = Bones(town); var orig = Bones(town);
        var ti = new Dictionary<string, int>(); for (int i = 0; i < B.Count; i++) ti[B[i].Name] = i;
        var ci = new Dictionary<string, int>(); for (int i = 0; i < cost.Count; i++) ci[cost[i].Name] = i;
        if (!ti.TryGetValue("Bip01 Pelvis_Bone", out int tp) || !ci.TryGetValue("Bip01 Pelvis_Bone", out int cp) || !ti.TryGetValue("Bip01_Bone", out int rootBone)) return false;
        double ha = Worlds(B)[tp][7], hb = Worlds(cost)[cp][7];
        if (Math.Max(ha, hb) < 1.15 * Math.Min(ha, hb)) return false;   // same body

        int bi = 0;
        foreach (var k in town.K)
        {
            if (k.T != 4) continue;
            var b = B[bi++];
            if (!ci.TryGetValue(b.Name, out int c)) continue;
            foreach (var a in Attrs(g, k))
            {
                if (a.T == 0x8048) { b.T = cost[c].T; for (int j = 0; j < 3; j++) WF(g, a.R + 8 + 4 * j, b.T[j]); }
                if (a.T == 0x8049) { b.R = cost[c].R; for (int j = 0; j < 3; j++) WF(g, a.R + 8 + 4 * j, b.R[j]); }
            }
        }

        foreach (var k in town.K)
        {
            if (k.T != 0xb) continue;
            var al = Attrs(g, k); var fc = al.Where(a => a.T == 0xc).ToList();
            var rot = new Dictionary<int, Curve>(); var pos = new Dictionary<int, Curve>(); var used = new HashSet<int>();
            foreach (var a in al)
            {
                if (a.T != 0x80b3) continue;
                uint r = U32(g, a.R + 8), at = U32(g, a.R + 12); int f = (int)(U32(g, a.R + 20) & 0xfff);
                if (r >> 16 != 4 || (at != 0x48 && at != 0x4b)) continue;
                int q = fc[f].R + U16(g, fc[f].R + 2); uint fmt = U32(g, q);
                if ((fmt & 0xf0) != 0x80 || (fmt & 0xf) is not (0 or 1 or 4) || !used.Add(f)) throw new InvalidDataException("motion curve format");
                (at == 0x48 ? pos : rot)[(int)(r & 0xfff)] = new Curve { G = g, At = q + 16, Dim = (int)U32(g, q + 4), N = (int)U32(g, q + 8), Mode = (int)(fmt & 0xf) };
            }
            var old = new Dictionary<int, Curve>(); foreach (var (i, c) in rot) old[i] = new Curve { G = was, At = c.At, Dim = c.Dim, N = c.N, Mode = c.Mode };

            void Rest(int i) { if (!rot.TryGetValue(i, out var c)) return; var q = QEuler(B[i].R); for (int n = 0; n < c.N; n++) for (int j = 0; j < 4; j++) c.Set(n, j + 1, q[j]); }
            foreach (var (i, _) in rot) if (ci.ContainsKey(B[i].Name) && B[i].Name.Contains("Finger")) Rest(i);
            foreach (var side in new[] { "L", "R" })
            {
                if (!ti.TryGetValue($"Bip01 {side} Clavicle_Bone", out int cl) || !ti.TryGetValue($"Bip01 {side} UpperArm_Bone", out int ua) || !rot.TryGetValue(ua, out var arm)) continue;
                var inv = QConj(QEuler(B[cl].R));
                for (int n = 0; n < arm.N; n++)
                {
                    var q = QMul(QMul(inv, old.TryGetValue(cl, out var oc) ? oc.Eval(arm.V(n, 0)) : QEuler(orig[cl].R)), arm.Key(n));
                    for (int j = 0; j < 4; j++) arm.Set(n, j + 1, q[j]);
                }
                Rest(cl);
            }

            foreach (var (i, c) in pos)
                if (i != rootBone && ci.ContainsKey(B[i].Name)) for (int n = 0; n < c.N; n++) for (int j = 0; j < 3; j++) c.Set(n, j + 1, B[i].T[j]);

            if (!pos.TryGetValue(rootBone, out var rp)) continue;
            var up = new double[] { 0, 1, 0 };   // world up in the root bone's parent space
            // lowest joint height, pelvis height, 0..1 how horizontal both thighs are
            (double low, double pel, double sit) Pose(List<Bone> bl, Dictionary<int, Curve> rc, double t, double[] rootT)
            {
                var W = new double[bl.Count][]; double low = double.MaxValue;
                for (int i = 0; i < bl.Count; i++)
                {
                    var L = Local(bl[i]);
                    if (rc.TryGetValue(i, out var c)) { var R = QMat(c.Eval(t)); for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++) L[y * 4 + x] = R[y * 3 + x] * bl[i].S[x]; }
                    if (i == rootBone)
                        for (int y = 0; y < 3; y++) { L[y * 4 + 3] = rootT[y]; if (bl[i].Par >= 0) up[y] = W[bl[i].Par][4 + y]; }
                    W[i] = Mul(bl[i].Par >= 0 ? W[bl[i].Par] : Eye, L);
                    if (LowJoints.Contains(bl[i].Name)) low = Math.Min(low, W[i][7]);
                }
                double sit = 1;
                foreach (var side in new[] { "L", "R" })
                    if (ti.TryGetValue($"Bip01 {side} Thigh_Bone", out int th) && ti.TryGetValue($"Bip01 {side} Calf_Bone", out int ca))
                    {
                        double dx = W[th][3] - W[ca][3], dy = W[th][7] - W[ca][7], dz = W[th][11] - W[ca][11];
                        sit = Math.Min(sit, Math.Clamp((0.7 - Math.Abs(dy) / Math.Sqrt(dx * dx + dy * dy + dz * dz)) / 0.3, 0, 1));
                    }
                return (low, W[tp][7], sit);
            }
            for (int n = 0; n < rp.N; n++)
            {
                double t = rp.V(n, 0); var T = rp.Key(n);
                var a = Pose(orig, old, t, T); var b = Pose(B, rot, t, T);
                double d = a.low - b.low;
                // on a chair the pelvis keeps its height; the bear's legs hang in the air there, a human's reach the floor
                double w = a.sit * (ha < hb ? Math.Clamp((a.low - 10) / 25, 0, 1) : 1);
                d += w * (Math.Max(a.pel - b.pel, ha < hb ? 1 - b.low : double.MinValue) - d);
                for (int j = 0; j < 3; j++) rp.Set(n, j + 1, T[j] + d * up[j]);
            }
        }
        return ha < hb;
    }

    // Builds the costume version of a town model. Throws on any structural mismatch.
    internal static byte[] Build(byte[] town, byte[] costume, int member)
    {
        var GM = Load(town); var CM = Load(costume);
        bool human = member == 8 && Retarget(GM, Bones(CM));
        byte[] G = GM.G, C = CM.G; var GK = GM.K; var CK = CM.K;
        var gb = GK.Where(k => k.T == 4).ToList(); var cb = CK.Where(k => k.T == 4).ToList();
        var gidx = new Dictionary<string, int>();
        for (int i = 0; i < gb.Count; i++) gidx[Name(G, gb[i])] = i;
        var cname = cb.Select(k => Name(C, k)).ToList();
        var CBL = Bones(CM); var CW = Worlds(CBL); var GBL = Bones(GM); var GW = Worlds(GBL);
        bool skipBone(int i) => Skip.Contains(cname[i].Replace("_Bone", ""));
        var cAttrs = cb.Select(k => Attrs(C, k)).ToList();

        var need = new SortedSet<int>();
        for (int i = 0; i < cb.Count; i++)
        {
            if (!cAttrs[i].Any(a => a.T == 0x804e) || skipBone(i)) continue;
            need.Add(i);
            if (CBL[i].Blend != null) foreach (var x in CBL[i].Blend!) need.Add(x);
        }
        foreach (int i0 in need.ToList()) { int i = i0; while (CBL[i].Par >= 0) { i = CBL[i].Par; need.Add(i); } }

        var newb = new List<(string name, Kid k, List<byte[]> keep)>();
        foreach (int i in need)
        {
            if (gidx.ContainsKey(cname[i])) continue;
            var keep = new List<byte[]>();
            foreach (var a in cAttrs[i])
            {
                if (a.T is 0x8014 or 0x8044 or 0x8045 or 0x804e) continue;
                var x = Slice(C, a.R, a.S);
                if (a.T == 0x8041) W32(x, 8, Ref(U32(x, 8), gidx[cname[CBL[i].Par]]));
                keep.Add(x);
            }
            gidx[cname[i]] = gb.Count + newb.Count; newb.Add((cname[i], cb[i], keep));
            GW.Add(CW[i]);
        }
        LastAppended = newb.Count; LastNeeded = need.Count;

        var Cp = CK.Where(k => k.T == 5).ToList(); var Cm = CK.Where(k => k.T == 8).ToList(); var Ct = CK.Where(k => k.T == 0xa).ToList();
        var Gp = GK.Where(k => k.T == 5).ToList(); var Gm = GK.Where(k => k.T == 8).ToList(); var Gt = GK.Where(k => k.T == 0xa).ToList();
        if (Gp.Count == 0 || Gm.Count == 0 || Gt.Count == 0 || Cp.Count == 0) throw new InvalidDataException("missing parts / materials / textures");

        var cdraw = new HashSet<string>();
        for (int i = 0; i < cb.Count; i++) if (cAttrs[i].Any(a => a.T == 0x804e)) cdraw.Add(cname[i]);
        var drop = new HashSet<string>(cdraw);
        foreach (var b in Body(member).Concat(Glasses)) drop.Add(b + "_Bone");
        if (human) foreach (var b in new[] { "boushi", "hatena", "partyhat01" }) drop.Add(b + "_Bone");   // hats sized for the bear head float above a human one

        // Chie's battle models (bc003*) omit her lower legs because her battle weapon supplies calves/shoes.
        // When a battle body bone has no Calf/Foot/Toe in its skin blend list, keep the town model's lower-leg parts.
        static bool IsLegBone(string bn) => bn.Contains("Calf", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Foot", StringComparison.OrdinalIgnoreCase)
            || bn.Contains("Toe", StringComparison.OrdinalIgnoreCase);
        var keepBodyDraw = new Dictionary<string, List<(int pidx, byte[] attr)>>();
        if (member == 3)
        {
            for (int bi = 0; bi < gb.Count; bi++)
            {
                string bname = Name(G, gb[bi]);
                if (!drop.Contains(bname)) continue;
                int ci = cname.IndexOf(bname);
                if (ci < 0 || CBL[ci].Blend == null || CBL[ci].Blend!.Any(idx => IsLegBone(cname[idx]))) continue;
                var gbl = GBL[bi].Blend;
                if (gbl == null) continue;
                var legSlots = new HashSet<int>();
                for (int s = 0; s < gbl.Count; s++) if (IsLegBone(GBL[gbl[s]].Name)) legSlots.Add(s);
                if (legSlots.Count == 0) continue;
                foreach (var a in Attrs(G, gb[bi]))
                {
                    if (a.T != 0x804e) continue;
                    int pidx = (int)(U32(G, a.R + 8) & 0xfff);
                    bool usesLeg = false;
                    foreach (int r in SubRefs(G, Gp[pidx].Q + Gp[pidx].H, Gp[pidx].Q + Gp[pidx].S, 0x8062))
                    {
                        int n = (int)U32(G, r + 8);
                        for (int j = 0; j < n; j++) if (legSlots.Contains((int)U32(G, r + 12 + 4 * j))) { usesLeg = true; break; }
                        if (usesLeg) break;
                    }
                    if (!usesLeg) continue;
                    if (!keepBodyDraw.TryGetValue(bname, out var dl)) keepBodyDraw[bname] = dl = new();
                    dl.Add((pidx, Slice(G, a.R, a.S)));
                }
            }
        }

        var keepP = new List<int>();
        foreach (var k in gb)
        {
            if (drop.Contains(Name(G, k))) continue;
            foreach (var a in Attrs(G, k)) if (a.T == 0x804e) keepP.Add((int)(U32(G, a.R + 8) & 0xfff));
        }
        foreach (var dl in keepBodyDraw.Values) foreach (var (pidx, _) in dl) if (!keepP.Contains(pidx)) keepP.Add(pidx);
        var keepM = new SortedSet<int>(); foreach (int i in keepP) foreach (int r in SubRefs(G, Gp[i].Q + Gp[i].H, Gp[i].Q + Gp[i].S, 0x8061)) keepM.Add((int)(U32(G, r + 8) & 0xfff));
        var keepT = new SortedSet<int>(); foreach (int i in keepM) foreach (int r in SubRefs(G, Gm[i].Q + Gm[i].H, Gm[i].Q + Gm[i].S, 0x8091)) keepT.Add((int)(U32(G, r + 8) & 0xfff));
        var pmap = new Dictionary<int, int>(); for (int n = 0; n < keepP.Count; n++) pmap[keepP[n]] = Cp.Count + n;
        var mmap = new Dictionary<int, int>(); { int n = 0; foreach (int o in keepM) mmap[o] = Cm.Count + n++; }
        var tmap = new Dictionary<int, int>(); { int n = 0; foreach (int o in keepT) tmap[o] = Ct.Count + n++; }

        byte[] Patched(byte[] g, Kid k, int typ, Dictionary<int, int> mp)
        {
            var b = Slice(g, k.Q, k.S);
            foreach (int r in SubRefs(g, k.Q + k.H, k.Q + k.S, typ)) { int o = r - k.Q; uint v = U32(b, o + 8); W32(b, o + 8, Ref(v, mp[(int)(v & 0xfff)])); }
            return b;
        }
        byte[] FixSub(byte[] g, Kid k, Dictionary<int, int>? slot)
        {
            var b = Slice(g, k.Q, k.S);
            if (slot == null) return b;
            foreach (int r in SubRefs(g, k.Q + k.H, k.Q + k.S, 0x8062))
            {
                int o = r - k.Q; int n = (int)U32(b, o + 8);
                for (int j = 0; j < n; j++) W32(b, o + 12 + 4 * j, (uint)slot[(int)U32(b, o + 12 + 4 * j)]);
            }
            return b;
        }

        var CQ = QParams(CM); var GQ = QParams(GM);
        var cidx = new Dictionary<string, int>(); for (int k = 0; k < cname.Count; k++) cidx[cname[k]] = k;

        var cattr = new Dictionary<string, List<byte[]>>(); var subsetFix = new Dictionary<int, Dictionary<int, int>>();
        for (int i = 0; i < cb.Count; i++)
        {
            var al = cAttrs[i].Where(a => a.T is 0x8014 or 0x8044 or 0x8045 or 0x804e).ToList();
            if (!al.Any(a => a.T == 0x804e) || skipBone(i)) continue;
            var blobs = new List<byte[]>();
            int gi = gidx[cname[i]];
            var gal = gi < gb.Count ? Attrs(G, gb[gi]) : new List<Attr>();
            var g44 = gal.Where(a => a.T == 0x8044).ToList(); var c44 = al.Where(a => a.T == 0x8044).ToList();
            if (g44.Count > 0 && c44.Count > 0)
            {
                int gr = g44[0].R; int n = (int)U32(G, gr + 8); uint r0 = U32(G, gr + 12);
                var gslots = new List<string>(); for (int j = 0; j < n; j++) gslots.Add(GBL[(int)(U32(G, gr + 12 + 4 * j) & 0xfff)].Name);
                int cr = c44[0].R; int m = (int)U32(C, cr + 8);
                var cslots = new List<string>(); for (int j = 0; j < m; j++) cslots.Add(cname[(int)(U32(C, cr + 12 + 4 * j) & 0xfff)]);
                foreach (var x in cslots.ToList()) if (!gslots.Contains(x)) gslots.Add(x);
                n = gslots.Count;
                var slot = new Dictionary<int, int>(); for (int k = 0; k < cslots.Count; k++) slot[k] = gslots.IndexOf(cslots[k]);
                var D = CW[i];
                double[] Wb(string x) => cidx.TryGetValue(x, out int ci) ? CW[ci] : GW[gidx[x]];
                var offs = new byte[64 * n];
                for (int s = 0; s < n; s++)
                {
                    var M = Mul(Inv(Wb(gslots[s])), D);
                    for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) WF(offs, s * 64 + (c * 4 + r) * 4, M[r * 4 + c]);   // column-major
                }
                var refs = new byte[4 * n];
                for (int s = 0; s < n; s++) W32(refs, 4 * s, Ref(r0, gidx[gslots[s]]));
                foreach (var a in al)
                {
                    if (a.T == 0x8044) blobs.Add(AttrBlob(0x8044, n, refs));
                    else if (a.T == 0x8045) blobs.Add(AttrBlob(0x8045, n, offs));
                    else blobs.Add(Slice(C, a.R, a.S));
                }
                foreach (var a in al) if (a.T == 0x804e) subsetFix[(int)(U32(C, a.R + 8) & 0xfff)] = slot;
                cattr[cname[i]] = blobs; continue;
            }
            foreach (var a in al)
            {
                var x = Slice(C, a.R, a.S);
                if (a.T == 0x8044)
                {
                    int n = (int)U32(x, 8);
                    for (int j = 0; j < n; j++) { uint v = U32(x, 12 + 4 * j); W32(x, 12 + 4 * j, Ref(v, gidx[cname[(int)(v & 0xfff)]])); }
                }
                blobs.Add(x);
            }
            cattr[cname[i]] = blobs;
        }

        var outl = new List<byte[]>();
        Quant? NQ = null;
        for (int ki = 0; ki < GK.Count; ki++)
        {
            var k = GK[ki];
            if (k.T == 4)
            {
                string name = Name(G, k); var al = Attrs(G, k);
                List<byte[]> keep;
                if (drop.Contains(name))
                {
                    keep = al.Where(a => a.T is not (0x8014 or 0x8044 or 0x8045 or 0x804e)).Select(a => Slice(G, a.R, a.S)).ToList();
                    if (cattr.TryGetValue(name, out var ca)) keep.AddRange(ca);
                    if (keepBodyDraw.TryGetValue(name, out var dl))
                        foreach (var (pidx, raw) in dl)
                        {
                            var x = (byte[])raw.Clone();
                            W32(x, 8, Ref(U32(x, 8), pmap[pidx]));
                            keep.Add(x);
                        }
                }
                else
                {
                    keep = new();
                    foreach (var a in al)
                    {
                        var x = Slice(G, a.R, a.S);
                        if (a.T == 0x804e) { uint v = U32(x, 8); W32(x, 8, Ref(v, pmap[(int)(v & 0xfff)])); }
                        keep.Add(x);
                    }
                }
                outl.Add(Chunk(G, k.Q, k.H, keep));
                if (k == gb[^1])
                    foreach (var nb in newb)
                    {
                        var body = new List<byte[]>(nb.keep);
                        if (cattr.TryGetValue(nb.name, out var ca2)) body.AddRange(ca2);
                        outl.Add(Chunk(C, nb.k.Q, nb.k.H, body));
                    }
            }
            else if (k.T == 5)
            {
                if (k != Gp[0]) continue;
                var parts = new List<(byte[] b, Quant q)>();
                for (int n2 = 0; n2 < Cp.Count; n2++) parts.Add((FixSub(C, Cp[n2], subsetFix.GetValueOrDefault(n2)), CQ));
                foreach (int i in keepP) parts.Add((Patched(G, Gp[i], 0x8061, mmap), GQ));
                var dec = parts.Select(p => Decode(p.b, p.q)).ToList();
                double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
                double[] ulo = { double.MaxValue, double.MaxValue }, uhi = { double.MinValue, double.MinValue };
                bool any = false, anyU = false;
                foreach (var d in dec) foreach (var a in d)
                    {
                        if (a.Pv != null) foreach (var v in a.Pv) { any = true; for (int c = 0; c < 3; c++) { lo[c] = Math.Min(lo[c], v[c]); hi[c] = Math.Max(hi[c], v[c]); } }
                        if (a.Uv != null) foreach (var v in a.Uv) { anyU = true; for (int c = 0; c < 2; c++) { ulo[c] = Math.Min(ulo[c], v[c]); uhi[c] = Math.Max(uhi[c], v[c]); } }
                    }
                if (!anyU) throw new InvalidDataException("no int16 uvs");
                if (!any) throw new InvalidDataException("no int16 positions");
                var nq = new Quant();
                double span = Math.Max(hi[0] - lo[0], Math.Max(hi[1] - lo[1], hi[2] - lo[2]));
                for (int c = 0; c < 3; c++) { nq.P0[c] = (lo[c] + hi[c]) / 2; nq.P1[c] = span / 2 * 1.001; }
                for (int c = 0; c < 2; c++) { nq.U0[c] = ulo[c]; nq.U1[c] = Math.Max((uhi[c] - ulo[c]) / 2 * 1.001, 1e-6); }
                NQ = nq;
                for (int i = 0; i < parts.Count; i++) outl.Add(Encode(parts[i].b, dec[i], nq));
            }
            else if (k.T == 8)
            {
                if (k != Gm[0]) continue;
                foreach (var c in Cm) outl.Add(Slice(C, c.Q, c.S));
                foreach (int i in keepM) outl.Add(Patched(G, Gm[i], 0x8091, tmap));
            }
            else if (k.T == 0xa)
            {
                if (k != Gt[0]) continue;
                foreach (var c in Ct) outl.Add(Slice(C, c.Q, c.S));
                foreach (int i in keepT) outl.Add(Slice(G, Gt[i].Q, Gt[i].S));
            }
            else outl.Add(Slice(G, k.Q, k.S));
        }
        if (NQ == null) throw new InvalidDataException("no parts written");

        var c14 = CK.FirstOrDefault(k => k.T == 0x8014);
        if (c14.S == 0) throw new InvalidDataException("costume has no bounding box");
        for (int i = 0; i < outl.Count; i++)
        {
            var b = outl[i]; int t = U16(b, 0);
            if (t == 0x8015)
            {
                uint kind = U32(b, 8);
                if (kind == 0x180) { for (int c = 0; c < 3; c++) { WF(b, 12 + 4 * c, NQ.P0[c]); WF(b, 24 + 4 * c, NQ.P1[c]); } }
                if (kind == 3) { for (int c = 0; c < 2; c++) { WF(b, 12 + 4 * c, NQ.U0[c]); WF(b, 20 + 4 * c, NQ.U1[c]); } }
            }
            if (t == 0x8014)
            {
                for (int c = 0; c < 3; c++) WF(b, 8 + 4 * c, Math.Min(F32(b, 8 + 4 * c), F32(C, c14.Q + 8 + 4 * c)));
                for (int c = 3; c < 6; c++) WF(b, 8 + 4 * c, Math.Max(F32(b, 8 + 4 * c), F32(C, c14.Q + 8 + 4 * c)));
            }
        }

        int mh = U16(G, GM.Gp + 2), msz = (int)U32(G, GM.Gp + 4);
        var model = Chunk(G, GM.Gp, mh, outl);
        int fh = U16(G, 16 + 2), fs = (int)U32(G, 16 + 4);
        var filec = Chunk(G, 16, fh, new[] { Slice(G, 16 + fh, GM.Gp - (16 + fh)), model, Slice(G, GM.Gp + msz, 16 + fs - (GM.Gp + msz)) });
        using var outm = new MemoryStream();
        outm.Write(G, 0, 16); outm.Write(filec); outm.Write(G, 16 + fs, G.Length - (16 + fs));
        var gmob = outm.ToArray();

        // CHNK container: the GMO chunk is replaced, other chunks (NECK_BENDER head motions, EFFECT_*) are kept as
        // they are - they address town bones by index and town bone indices do not change.
        using var res = new MemoryStream();
        res.Write(town, 0, 8);
        int cn = (int)U32(town, 4), cp = 8; bool done = false;
        for (int i = 0; i < cn; i++)
        {
            int sz = (int)U32(town, cp + 0x14);
            bool gmo = !done && sz >= 4 && town[cp + 0x18] == 'O' && town[cp + 0x19] == 'M' && town[cp + 0x1a] == 'G' && town[cp + 0x1b] == '.';
            if (!gmo) { res.Write(town, cp, 0x18 + sz); cp += 0x18 + sz; continue; }
            var hdr = Slice(town, cp, 0x18); W32(hdr, 0x14, (uint)gmob.Length);
            res.Write(hdr); res.Write(gmob); done = true; cp += 0x18 + sz;
        }
        if (cp != town.Length) res.Write(town, cp, town.Length - cp);
        return res.ToArray();
    }

    static byte[] AttrBlob(int type, int n, byte[] data)
    {
        var b = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)type);
        W32(b, 4, (uint)(12 + data.Length)); W32(b, 8, (uint)n);
        data.CopyTo(b, 12);
        return b;
    }
}
