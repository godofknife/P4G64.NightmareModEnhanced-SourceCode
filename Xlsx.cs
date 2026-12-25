// Small .xlsx reader.
using System.Xml.Linq;

namespace p4g64.nightmare;

static class Xlsx
{
    // Every sheet as (name, rows); a row is its cells as text, blank cells "" (column positions kept).
    public static List<(string Name, List<List<string>> Rows)> Read(string path)
    {
        var res = new List<(string, List<List<string>>)>();
        using var zip = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var z = new System.IO.Compression.ZipArchive(zip);
        XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XDocument X(string e) => XDocument.Load(z.GetEntry(e)!.Open());
        var shared = z.GetEntry("xl/sharedStrings.xml") is null ? new List<string>()
            : X("xl/sharedStrings.xml").Root!.Elements(m + "si").Select(si => string.Concat(si.Descendants(m + "t").Select(t => t.Value))).ToList();
        var rels = X("xl/_rels/workbook.xml.rels").Root!.Elements().ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
        foreach (var sh in X("xl/workbook.xml").Descendants(m + "sheet"))
        {
            string name = (string)sh.Attribute("name")!, t = rels[(string)sh.Attribute(r + "id")!].TrimStart('/');
            res.Add((name, Rows(X(t.StartsWith("xl/") ? t : "xl/" + t), m, shared)));
        }
        return res;
    }

    public static string Cell(List<string> row, int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";

    static List<List<string>> Rows(XDocument d, XNamespace m, List<string> shared)
    {
        var res = new List<List<string>>();
        foreach (var row in d.Descendants(m + "row"))
        {
            var l = new List<string>();
            foreach (var c in row.Elements(m + "c"))
            {
                int col = 0;
                foreach (var ch in (string?)c.Attribute("r") ?? "") { if (!char.IsLetter(ch)) break; col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); }
                col = col == 0 ? l.Count : col - 1;
                while (l.Count < col) l.Add("");
                string t = (string?)c.Attribute("t") ?? "", v = (string?)c.Element(m + "v") ?? "";
                l.Add(t == "s" ? shared[int.Parse(v)] : t == "inlineStr" ? string.Concat(c.Descendants(m + "t").Select(x => x.Value)) : v);
            }
            int rn = (int?)row.Attribute("r") ?? res.Count + 1;
            while (res.Count < rn - 1) res.Add(new());
            res.Add(l);
        }
        return res;
    }
}
