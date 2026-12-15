using System;
using System.Collections.Generic;
using System.Text;

namespace Achei
{
    /// <summary>
    /// "Dobra" o texto para comparação: minúsculas, sem acentos e com separadores
    /// (_ - . , ( ) etc.) virando espaço. Mantém 1 caractere para 1 caractere,
    /// então as posições do texto dobrado batem com as do nome original (destaque).
    /// </summary>
    static class Norm
    {
        static readonly char[] Table = BuildTable();

        static char[] BuildTable()
        {
            var t = new char[0x250];
            for (int i = 0; i < t.Length; i++)
            {
                char c = (char)i;
                char r = char.ToLowerInvariant(c);
                if (i >= 0x80)
                {
                    try
                    {
                        string d = r.ToString().Normalize(NormalizationForm.FormD);
                        if (d.Length > 0 && d[0] < 0x80 && char.IsLetter(d[0])) r = char.ToLowerInvariant(d[0]);
                    }
                    catch { }
                }
                t[i] = r;
            }
            t[0xF8] = 'o'; t[0xD8] = 'o'; t[0xBA] = 'o'; t[0xAA] = 'a';
            t[0x111] = 'd'; t[0x110] = 'd'; t[0x142] = 'l'; t[0x141] = 'l';
            foreach (char s in "_-.,;()[]{}+&'\"!#=~^` ")
                t[s] = ' ';
            return t;
        }

        public static char FoldChar(char c)
        {
            if (c < Table.Length) return Table[c];
            if (c == '–' || c == '—' || c == '’' || c == '‘') return ' ';
            return char.ToLowerInvariant(c);
        }

        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var a = new char[s.Length];
            for (int i = 0; i < s.Length; i++) a[i] = FoldChar(s[i]);
            return new string(a);
        }

        /// <summary>Busca de bytes simples e rápida.</summary>
        public static int IndexOf(byte[] hay, int off, int len, byte[] needle, int from)
        {
            int m = needle.Length;
            if (m == 0) return from <= len ? from : -1;
            int last = len - m;
            byte first = needle[0];
            for (int i = from; i <= last; i++)
            {
                if (hay[off + i] != first) continue;
                int k = 1;
                while (k < m && hay[off + i + k] == needle[k]) k++;
                if (k == m) return i;
            }
            return -1;
        }
    }

    /// <summary>Filtros (chips) de tipo de arquivo.</summary>
    static class Filters
    {
        // 1 pdf, 2 texto, 3 planilha, 4 imagem, 5 apresentação, 6 e-mail, 7 xps
        static readonly Dictionary<ulong, byte> CodeMap = BuildCodes();

        static Dictionary<ulong, byte> BuildCodes()
        {
            var d = new Dictionary<ulong, byte>();
            Action<string, byte> add = (list, c) => { foreach (var e in list.Split(' ')) d[Pack(e)] = c; };
            add("pdf", 1);
            add("doc docx docm odt rtf txt md", 2);
            add("xls xlsx xlsm xlsb csv ods", 3);
            add("jpg jpeg png gif bmp webp heic heif tif tiff svg ico jfif", 4);
            add("ppt pptx pps ppsx odp", 5);
            add("msg eml", 6);
            add("xps", 7);
            return d;
        }

        static ulong Pack(string e)
        {
            ulong k = 0;
            foreach (char c in e) k = (k << 8) | (byte)char.ToLowerInvariant(c);
            return k;
        }

        /// <summary>Código do tipo a partir dos bytes do nome (sem alocar nada).</summary>
        public static byte CodeOfName(byte[] b, int s, int e)
        {
            for (int k = e - 1; k > s && k >= e - 6; k--)
            {
                if (b[k] != (byte)'.') continue;
                ulong key = 0;
                for (int j = k + 1; j < e; j++)
                {
                    byte c = b[j];
                    if (c >= 0x80) return 0;
                    if (c >= 'A' && c <= 'Z') c += 32;
                    key = (key << 8) | c;
                }
                byte code;
                return CodeMap.TryGetValue(key, out code) ? code : (byte)0;
            }
            return 0;
        }

        public static byte Code(string ext)
        {
            if (string.IsNullOrEmpty(ext) || ext.Length > 5) return 0;
            byte code;
            return CodeMap.TryGetValue(Pack(ext), out code) ? code : (byte)0;
        }

        public static bool AcceptCode(int f, bool isDir, byte code)
        {
            switch (f)
            {
                case 1: return !isDir && code >= 1 && code <= 7;
                case 2: return !isDir && code == 1;
                case 3: return !isDir && code == 3;
                case 4: return !isDir && code == 4;
                case 5: return isDir;
            }
            return true;
        }

        public static bool DocBonusCode(byte code) { return code >= 1 && code <= 6; }

        public static readonly string[] Names = { "Tudo", "Documentos", "PDF", "Planilhas", "Imagens", "Pastas" };

        static readonly HashSet<string> Docs = Set("pdf doc docx docm odt rtf txt xls xlsx xlsm xlsb csv ods ppt pptx pps ppsx odp md msg eml xps");
        static readonly HashSet<string> Pdf = Set("pdf");
        static readonly HashSet<string> Sheets = Set("xls xlsx xlsm xlsb csv ods");
        static readonly HashSet<string> Images = Set("jpg jpeg png gif bmp webp heic heif tif tiff svg ico jfif");
        public static readonly HashSet<string> DocBonus = Set("pdf doc docx xls xlsx xlsm csv ppt pptx odt ods txt rtf msg eml");

        static HashSet<string> Set(string s)
        {
            return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase);
        }

        public static bool NeedsExt(int f) { return f >= 1 && f <= 4; }

        public static bool Accept(int f, bool isDir, string ext)
        {
            switch (f)
            {
                case 0: return true;
                case 1: return !isDir && Docs.Contains(ext);
                case 2: return !isDir && Pdf.Contains(ext);
                case 3: return !isDir && Sheets.Contains(ext);
                case 4: return !isDir && Images.Contains(ext);
                case 5: return isDir;
            }
            return true;
        }
    }
}
