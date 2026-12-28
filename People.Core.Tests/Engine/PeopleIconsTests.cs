using System.Buffers.Binary;
using System.Reflection;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>
/// The People Icons font (UX-ICON-05): every icon the code names is in tools/icon-font/icons.txt under the
/// same code point, and in the built font, so a renamed or dropped icon fails here, not as a blank square.
/// </summary>
[TestClass]
public sealed class PeopleIconsTests
{
    private static readonly DirectoryInfo Repo = FindRepo();

    [TestMethod]
    public void EveryIconInTheCodeIsListedAndInTheFont()
    {
        var listed = Listed();
        var inCode = typeof(PeopleIcons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .ToDictionary(field => field.Name, field => char.ConvertToUtf32((string)field.GetRawConstantValue()!, 0));
        CollectionAssert.AreEquivalent(listed.Keys.ToList(), inCode.Keys.ToList(), "the same names in icons.txt and PeopleIcons");
        foreach (var (name, code) in inCode)
        {
            Assert.AreEqual(listed[name], code, $"{name}: the code point in icons.txt");
        }

        var font = Path.Combine(Repo.FullName, "People", "Assets", "Fonts", "PeopleIcons.ttf");
        var mapped = MappedCodePoints(File.ReadAllBytes(font));
        foreach (var (name, code) in inCode)
        {
            Assert.Contains(code, mapped, $"{name} (U+{code:X4}) is in PeopleIcons.ttf; rebuild it with tools/icon-font");
        }
        Assert.HasCount(inCode.Count, mapped, "the font holds only the listed icons");
    }

    /// <summary>
    /// Each glyph's left side bearing is its outline's left edge, as TrueType expects. With 0, Windows drew
    /// every icon from its left edge, about 2 epx left of centre at 20 px (C5 retest 3: the missed call card).
    /// </summary>
    [TestMethod]
    public void EveryIconIsPlacedWhereItsOutlineIs()
    {
        var font = File.ReadAllBytes(Path.Combine(Repo.FullName, "People", "Assets", "Fonts", "PeopleIcons.ttf"));
        int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
        short S16(int at) => BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(at));
        var tables = new Dictionary<string, int>();
        for (var i = 0; i < U16(4); i++)
        {
            var record = 12 + i * 16;
            tables[System.Text.Encoding.ASCII.GetString(font, record, 4)] = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
        }
        var longLoca = S16(tables["head"] + 50) == 1;
        var glyphs = U16(tables["maxp"] + 4);
        var metrics = U16(tables["hhea"] + 34);
        int Loca(int glyph) => longLoca
            ? (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(tables["loca"] + glyph * 4))
            : U16(tables["loca"] + glyph * 2) * 2;
        for (var glyph = 1; glyph < glyphs; glyph++)
        {
            if (Loca(glyph) == Loca(glyph + 1)) continue; // empty: nothing to place
            var xMin = S16(tables["glyf"] + Loca(glyph) + 2);
            var lsb = glyph < metrics ? S16(tables["hmtx"] + glyph * 4 + 2) : S16(tables["hmtx"] + metrics * 4 + (glyph - metrics) * 2);
            Assert.AreEqual(xMin, lsb, $"glyph {glyph}: its left side bearing; rebuild the font with tools/icon-font");
        }
    }

    [TestMethod]
    public void EveryPreviewKindWithAnIconUsesTheFont()
    {
        foreach (var kind in Enum.GetValues<MessageKind>())
        {
            var glyph = PeopleIcons.Preview(kind);
            if (glyph.Length == 0) continue;
            // A photo's outlined picture is Segoe's (Ashish's choice, 27 Dec): the view draws it with Segoe Fluent Icons.
            if (SegoeGlyphs.IsSegoe(glyph))
            {
                Assert.AreEqual(SegoeGlyphs.Photo, glyph, $"{kind}");
                continue;
            }
            Assert.IsFalse(SegoeGlyphs.IsSegoe(PeopleIcons.Timer), "People Icons' own code points read as its own");
            Assert.IsTrue(typeof(PeopleIcons).GetFields().Any(field => field.IsLiteral && (string)field.GetRawConstantValue()! == glyph), $"{kind}");
        }
    }

    /// <summary>The chat list's icons are all filled People Icons (C4 retest 2; Ashish, 27 Dec), a photo's too.</summary>
    [TestMethod]
    public void EveryListPreviewIconIsFilledPeopleIcons()
    {
        foreach (var kind in Enum.GetValues<MessageKind>())
        {
            var glyph = PeopleIcons.ListPreview(kind);
            if (glyph.Length == 0) continue;
            Assert.IsFalse(SegoeGlyphs.IsSegoe(glyph), $"{kind}: not Segoe's outline");
            Assert.IsTrue(typeof(PeopleIcons).GetFields().Any(field => field.IsLiteral && (string)field.GetRawConstantValue()! == glyph), $"{kind}");
        }
        Assert.AreEqual(PeopleIcons.Photo, PeopleIcons.ListPreview(MessageKind.Image));
        Assert.AreEqual(SegoeGlyphs.Photo, PeopleIcons.Preview(MessageKind.Image), "quotes and the pinned bar keep the outlined picture");
    }

    private static Dictionary<string, int> Listed()
    {
        var path = Path.Combine(Repo.FullName, "tools", "icon-font", "icons.txt");
        return File.ReadAllLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => parts[2], parts => Convert.ToInt32(parts[0], 16));
    }

    /// <summary>The code points of a TrueType font's Windows Unicode BMP map (cmap format 4).</summary>
    private static HashSet<int> MappedCodePoints(byte[] font)
    {
        ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
        uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at));
        var tables = U16(4);
        var cmap = -1;
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + i * 16;
            if (U32(record) == 0x636D6170) cmap = (int)U32(record + 8); // "cmap"
        }
        Assert.IsGreaterThanOrEqualTo(0, cmap, "a cmap table");
        for (var i = 0; i < U16(cmap + 2); i++)
        {
            var record = cmap + 4 + i * 8;
            if (U16(record) != 3 || U16(record + 2) != 1) continue;
            var sub = cmap + (int)U32(record + 4);
            Assert.AreEqual(4, U16(sub), "format 4");
            var segments = U16(sub + 6) / 2;
            var ends = sub + 14;
            var starts = ends + segments * 2 + 2;
            var codes = new HashSet<int>();
            for (var s = 0; s < segments; s++)
            {
                int start = U16(starts + s * 2), end = U16(ends + s * 2);
                if (start == 0xFFFF) continue;
                for (var code = start; code <= end; code++) codes.Add(code);
            }
            return codes;
        }
        Assert.Fail("no Windows Unicode map");
        return [];
    }

    private static DirectoryInfo FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "People.slnx"))) return dir;
        }
        throw new InvalidOperationException("the repo's People.slnx");
    }
}
