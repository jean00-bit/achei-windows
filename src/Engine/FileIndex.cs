using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Achei
{
    /// <summary>
    /// Índice compacto em memória: nomes guardados em blocos de bytes (UTF-8),
    /// sem um objeto por arquivo. Pais sempre têm número menor que os filhos.
    /// </summary>
    sealed class FileIndex
    {
        public const int FlagDir = 1;
        public static readonly char Sep = Path.DirectorySeparatorChar;
        static readonly long Ft2000 = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

        public int Count;
        public int[] Parent, MTime, NameOff, KeyOff;
        public byte[] Flags, NameBlob, KeyBlob, ExtCode;
        public string[] Roots = new string[0];
        public DateTime BuiltUtc;

        public bool IsDir(int i) { return (Flags[i] & FlagDir) != 0; }

        public string Name(int i)
        {
            return Encoding.UTF8.GetString(NameBlob, NameOff[i], NameOff[i + 1] - NameOff[i]);
        }

        public string FullPath(int i)
        {
            var parts = new List<string>(16);
            for (int p = i; p >= 0; p = Parent[p]) parts.Add(Name(p));
            if (parts.Count == 1)
            {
                string r = parts[0];
                return r.EndsWith(":") ? r + Sep : r;
            }
            var sb = new StringBuilder(160);
            for (int k = parts.Count - 1; k >= 0; k--)
            {
                sb.Append(parts[k]);
                if (k > 0) sb.Append(Sep);
            }
            return sb.ToString();
        }

        /// <summary>Tamanho (em bytes) da extensão, sem o ponto.</summary>
        public int ExtLen(int i)
        {
            if (IsDir(i)) return 0;
            int s = NameOff[i], e = NameOff[i + 1];
            for (int k = e - 1; k > s && k >= e - 11; k--) if (NameBlob[k] == (byte)'.') return e - k - 1;
            return 0;
        }

        /// <summary>Extensão em minúsculas, sem ponto ("" para pastas ou sem extensão).</summary>
        public string Ext(int i)
        {
            if (IsDir(i)) return "";
            int s = NameOff[i], e = NameOff[i + 1];
            for (int k = e - 1; k > s && k >= e - 11; k--)
            {
                if (NameBlob[k] == (byte)'.')
                {
                    int n = e - k - 1;
                    if (n <= 0) return "";
                    var c = new char[n];
                    for (int j = 0; j < n; j++)
                    {
                        byte b = NameBlob[k + 1 + j];
                        if (b >= 0x80) return "";
                        c[j] = (char)(b >= 'A' && b <= 'Z' ? b + 32 : b);
                    }
                    return new string(c);
                }
            }
            return "";
        }

        public static int ToMinutes(long fileTimeUtc)
        {
            if (fileTimeUtc <= Ft2000) return 0;
            long m = (fileTimeUtc - Ft2000) / 600000000L;
            return m > int.MaxValue ? int.MaxValue : (int)m;
        }

        public static int ToMinutes(DateTime utc)
        {
            try { return ToMinutes(utc.ToFileTimeUtc()); } catch { return 0; }
        }

        public static DateTime FromMinutes(int m)
        {
            return m <= 0 ? DateTime.MinValue : DateTime.FromFileTimeUtc(Ft2000 + m * 600000000L).ToLocalTime();
        }

        public static int NowMinutes() { return ToMinutes(DateTime.UtcNow); }

        // ---------- cache em disco ----------
        const string Magic = "ACHEI-IDX-3";

        public void Save(string path)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var w = new BinaryWriter(fs, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(Count);
                w.Write(BuiltUtc.Ticks);
                w.Write(Roots.Length);
                foreach (var r in Roots) w.Write(r);
                WriteInts(w, Parent, Count);
                WriteInts(w, MTime, Count);
                WriteInts(w, NameOff, Count + 1);
                WriteInts(w, KeyOff, Count + 1);
                w.Write(Flags, 0, Count);
                w.Write(ExtCode, 0, Count);
                w.Write(NameOff[Count]); w.Write(NameBlob, 0, NameOff[Count]);
                w.Write(KeyOff[Count]); w.Write(KeyBlob, 0, KeyOff[Count]);
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static FileIndex Load(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var r = new BinaryReader(fs, Encoding.UTF8))
            {
                if (r.ReadString() != Magic) return null;
                var ix = new FileIndex();
                ix.Count = r.ReadInt32();
                ix.BuiltUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                int nr = r.ReadInt32();
                ix.Roots = new string[nr];
                for (int i = 0; i < nr; i++) ix.Roots[i] = r.ReadString();
                ix.Parent = ReadInts(r, ix.Count);
                ix.MTime = ReadInts(r, ix.Count);
                ix.NameOff = ReadInts(r, ix.Count + 1);
                ix.KeyOff = ReadInts(r, ix.Count + 1);
                ix.Flags = r.ReadBytes(ix.Count);
                ix.ExtCode = r.ReadBytes(ix.Count);
                ix.NameBlob = r.ReadBytes(r.ReadInt32());
                ix.KeyBlob = r.ReadBytes(r.ReadInt32());
                if (ix.Flags.Length != ix.Count || ix.ExtCode.Length != ix.Count || ix.NameBlob.Length != ix.NameOff[ix.Count] || ix.KeyBlob.Length != ix.KeyOff[ix.Count])
                    return null;
                return ix;
            }
        }

        static void WriteInts(BinaryWriter w, int[] a, int n)
        {
            var buf = new byte[1 << 16];
            int i = 0;
            while (i < n)
            {
                int c = Math.Min(n - i, buf.Length / 4);
                Buffer.BlockCopy(a, i * 4, buf, 0, c * 4);
                w.Write(buf, 0, c * 4);
                i += c;
            }
        }

        static int[] ReadInts(BinaryReader r, int n)
        {
            var a = new int[n];
            var buf = new byte[1 << 16];
            int i = 0;
            while (i < n)
            {
                int c = Math.Min(n - i, buf.Length / 4);
                int got = 0;
                while (got < c * 4)
                {
                    int k = r.Read(buf, got, c * 4 - got);
                    if (k <= 0) throw new EndOfStreamException();
                    got += k;
                }
                Buffer.BlockCopy(buf, 0, a, i * 4, c * 4);
                i += c;
            }
            return a;
        }
    }

    /// <summary>Monta o índice durante a varredura.</summary>
    sealed class IndexBuilder
    {
        int n;
        int[] parent = new int[1 << 15], mtime = new int[1 << 15], nameOff = new int[(1 << 15) + 1], keyOff = new int[(1 << 15) + 1];
        byte[] flags = new byte[1 << 15], codes = new byte[1 << 15];
        byte[] names = new byte[1 << 20], keys = new byte[1 << 20];
        int nl, kl;

        public int Count { get { return n; } }

        public int Add(int par, string name, bool dir, long fileTimeUtc)
        {
            if (n + 2 >= parent.Length)
            {
                int cap = parent.Length * 2;
                Array.Resize(ref parent, cap);
                Array.Resize(ref mtime, cap);
                Array.Resize(ref flags, cap);
                Array.Resize(ref codes, cap);
                Array.Resize(ref nameOff, cap + 1);
                Array.Resize(ref keyOff, cap + 1);
            }
            parent[n] = par;
            flags[n] = (byte)(dir ? FileIndex.FlagDir : 0);
            mtime[n] = FileIndex.ToMinutes(fileTimeUtc);
            int ns = nl;
            nl = Append(ref names, nl, name);
            kl = AppendFolded(ref keys, kl, name);
            codes[n] = dir ? (byte)0 : Filters.CodeOfName(names, ns, nl);
            nameOff[n + 1] = nl;
            keyOff[n + 1] = kl;
            return n++;
        }

        static int Append(ref byte[] buf, int len, string s)
        {
            int need = len + s.Length * 3;
            if (need > buf.Length)
            {
                int cap = buf.Length;
                while (cap < need) cap *= 2;
                Array.Resize(ref buf, cap);
            }
            return len + Encoding.UTF8.GetBytes(s, 0, s.Length, buf, len);
        }

        /// <summary>Grava o nome já "dobrado" (minúsculo, sem acento) direto em UTF-8, sem criar texto temporário.</summary>
        static int AppendFolded(ref byte[] buf, int len, string s)
        {
            int need = len + s.Length * 3;
            if (need > buf.Length)
            {
                int cap = buf.Length;
                while (cap < need) cap *= 2;
                Array.Resize(ref buf, cap);
            }
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    len += Encoding.UTF8.GetBytes(s, i, 2, buf, len);
                    i++;
                    continue;
                }
                char f = Norm.FoldChar(c);
                if (f < 0x80) buf[len++] = (byte)f;
                else if (f < 0x800) { buf[len++] = (byte)(0xC0 | (f >> 6)); buf[len++] = (byte)(0x80 | (f & 0x3F)); }
                else { buf[len++] = (byte)(0xE0 | (f >> 12)); buf[len++] = (byte)(0x80 | ((f >> 6) & 0x3F)); buf[len++] = (byte)(0x80 | (f & 0x3F)); }
            }
            return len;
        }

        public FileIndex Build(string[] roots, DateTime builtUtc)
        {
            var ix = new FileIndex();
            ix.Count = n;
            ix.Parent = Trim(parent, n);
            ix.MTime = Trim(mtime, n);
            ix.NameOff = Trim(nameOff, n + 1);
            ix.KeyOff = Trim(keyOff, n + 1);
            var f = new byte[n]; Buffer.BlockCopy(flags, 0, f, 0, n); ix.Flags = f;
            var ec = new byte[n]; Buffer.BlockCopy(codes, 0, ec, 0, n); ix.ExtCode = ec;
            var nb = new byte[nl]; Buffer.BlockCopy(names, 0, nb, 0, nl); ix.NameBlob = nb;
            var kb = new byte[kl]; Buffer.BlockCopy(keys, 0, kb, 0, kl); ix.KeyBlob = kb;
            ix.Roots = roots;
            ix.BuiltUtc = builtUtc;
            return ix;
        }

        static int[] Trim(int[] a, int len)
        {
            var r = new int[len];
            Buffer.BlockCopy(a, 0, r, 0, len * 4);
            return r;
        }
    }
}
