using People.Core.Helpers;

namespace People.Core.Tests;

[TestClass]
public sealed class ReceivedFilePolicyTests
{
    [TestMethod]
    [DataRow("setup.exe")]
    [DataRow("SETUP.EXE")]
    [DataRow("invoice.pdf.exe")]
    [DataRow("photo.jpg        .scr")]
    [DataRow("run.bat")]
    [DataRow("script.ps1")]
    [DataRow("macro.vbs")]
    [DataRow("page.hta")]
    [DataRow("shortcut.lnk")]
    [DataRow("site.url")]
    [DataRow("disk.iso")]
    [DataRow("disk.vhdx")]
    [DataRow("app.appinstaller")]
    [DataRow("package.msix")]
    [DataRow("help.chm")]
    [DataRow("tweak.reg")]
    [DataRow("tool.py")]
    [DataRow("payload.js")]
    [DataRow("installer.msi")]
    // Full paths, as the launcher passes them: the drive letter's colon must not hide the extension.
    [DataRow(@"C:\Users\me\AppData\Local\Packages\People\LocalState\Media\ABC\setup.exe")]
    [DataRow(@"D:\Media\x\invoice.pdf.scr")]
    [DataRow(@"C:\Media\x\a.exe:Zone.Identifier")]
    public void IsDangerous_ReturnsTrue_ForTypesThatRunCode(string fileName)
    {
        Assert.IsTrue(ReceivedFilePolicy.IsDangerous(fileName), fileName);
    }

    [TestMethod]
    [DataRow("report.pdf")]
    [DataRow("photo.jpg")]
    [DataRow("notes.final.docx")]
    [DataRow("song.mp3")]
    [DataRow("archive.zip")]
    [DataRow("readme")]
    [DataRow(@"C:\Media\x\report.pdf")]
    [DataRow("")]
    [DataRow(null)]
    public void IsDangerous_ReturnsFalse_ForDocumentsAndMedia(string? fileName)
    {
        Assert.IsFalse(ReceivedFilePolicy.IsDangerous(fileName), fileName ?? "(null)");
    }

    [TestMethod]
    public void IsDangerous_SeesThroughRightToLeftOverride()
    {
        // Displays as "invoiceexe.pdf" but Windows runs it as an .exe.
        var name = "invoice\u202Efdp.exe";

        Assert.AreEqual(".exe", ReceivedFilePolicy.GetEffectiveExtension(name));
        Assert.IsTrue(ReceivedFilePolicy.IsDangerous(name));
    }

    [TestMethod]
    public void IsDangerous_SeesThroughOtherInvisibleCharacters()
    {
        Assert.IsTrue(ReceivedFilePolicy.IsDangerous("photo.e\u200Bxe"));
        Assert.IsTrue(ReceivedFilePolicy.IsDangerous("photo\u2066.exe\u2069"));
    }

    [TestMethod]
    [DataRow("payload.exe.", ".exe")]
    [DataRow("payload.exe . .", ".exe")]
    [DataRow("payload.exe:Zone.Identifier", ".exe")]
    [DataRow("payload.exe::$DATA", ".exe")]
    [DataRow(@"..\..\Startup\payload.bat", ".bat")]
    [DataRow("folder/payload.cmd", ".cmd")]
    [DataRow(".exe", ".exe")]
    [DataRow("archive.tar.gz", ".gz")]
    public void GetEffectiveExtension_MatchesWhatWindowsActsOn(string fileName, string expected)
    {
        Assert.AreEqual(expected, ReceivedFilePolicy.GetEffectiveExtension(fileName));
    }

    [TestMethod]
    public void GetDisplayName_ShowsTheRealOrderOfCharacters()
    {
        Assert.AreEqual("invoicefdp.exe", ReceivedFilePolicy.GetDisplayName("invoice\u202Efdp.exe"));
        Assert.AreEqual("report.pdf", ReceivedFilePolicy.GetDisplayName(@"C:\temp\report.pdf"));
    }

    [TestMethod]
    [DataRow(@"..\..\evil.txt", "_.._evil.txt")]
    [DataRow("a/b\\c.txt", "a_b_c.txt")]
    [DataRow("name.pdf:hidden", "name.pdf_hidden")]
    [DataRow("CON", "_CON")]
    [DataRow("con.txt", "_con.txt")]
    [DataRow("LPT1.doc", "_LPT1.doc")]
    [DataRow("trailing.  ", "trailing")]
    [DataRow("  spaced name.jpg ", "spaced name.jpg")]
    [DataRow("tab\tname.txt", "tab_name.txt")]
    public void SanitizeFileName_ProducesASingleSafeName(string input, string expected)
    {
        Assert.AreEqual(expected, ReceivedFilePolicy.SanitizeFileName(input));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("...")]
    [DataRow("///")]
    public void SanitizeFileName_UsesFallbackWhenNothingIsLeft(string? input)
    {
        Assert.AreEqual("fallback", ReceivedFilePolicy.SanitizeFileName(input, "fallback"));
    }

    [TestMethod]
    public void SanitizeFileName_RemovesInvisibleCharactersSoTheExtensionIsVisible()
    {
        var safe = ReceivedFilePolicy.SanitizeFileName("invoice\u202Efdp.exe");

        Assert.AreEqual("invoicefdp.exe", safe);
        Assert.IsTrue(ReceivedFilePolicy.IsDangerous(safe));
    }

    [TestMethod]
    public void SanitizeFileName_CapsLengthAndKeepsTheExtension()
    {
        var safe = ReceivedFilePolicy.SanitizeFileName(new string('a', 500) + ".pdf");

        Assert.AreEqual(ReceivedFilePolicy.MaxFileNameLength, safe.Length);
        Assert.IsTrue(safe.EndsWith(".pdf", StringComparison.Ordinal), safe);
    }

    [TestMethod]
    public void SanitizeFileName_DoesNotSplitASurrogatePair()
    {
        // 119 'a' characters then an emoji: cutting at 120 would split the pair.
        var name = new string('a', ReceivedFilePolicy.MaxFileNameLength - 1) + "\U0001F600\U0001F600";

        var safe = ReceivedFilePolicy.SanitizeFileName(name);

        Assert.IsFalse(char.IsHighSurrogate(safe[^1]), "Name ends in half a surrogate pair.");
    }

    [TestMethod]
    [DataRow("3EB0C767D82B3F9A", "3EB0C767D82B3F9A")]
    [DataRow(@"..\x", "x")]
    [DataRow("", "item")]
    [DataRow(null, "item")]
    public void SanitizePathSegment_KeepsOnlySafeCharacters(string? input, string expected)
    {
        Assert.AreEqual(expected, ReceivedFilePolicy.SanitizePathSegment(input));
    }
}
