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

    [TestMethod]
    public void EveryPreviewKindWithAnIconUsesTheFont()
    {
        foreach (var kind in Enum.GetValues<MessageKind>())
        {
            var glyph = PeopleIcons.Preview(kind);
            if (glyph.Length == 0) continue;
            Assert.IsTrue(typeof(PeopleIcons).GetFields().Any(field => field.IsLiteral && (string)field.GetRawConstantValue()! == glyph), $"{kind}");
        }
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
