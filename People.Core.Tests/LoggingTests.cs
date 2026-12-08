using Microsoft.Extensions.Logging;
using People.Core.Diagnostics;
using People.Core.Helpers;

namespace People.Core.Tests;

[TestClass]
public sealed class LogRedactorTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [TestMethod]
    public void HashIdentifier_IsStableAndHidesTheValue()
    {
        var redactor = new LogRedactor(Key);

        var a = redactor.HashIdentifier("15551234567@s.whatsapp.net");
        var b = redactor.HashIdentifier("wa_15551234567@s.whatsapp.net");

        Assert.AreEqual(a, b, "The wa_ prefix must not change the hash.");
        Assert.DoesNotContain("1555", a);
        Assert.IsTrue(a.StartsWith("id:", StringComparison.Ordinal), a);
    }

    [TestMethod]
    public void HashIdentifier_DependsOnTheKey()
    {
        var other = new LogRedactor(Enumerable.Range(2, 32).Select(i => (byte)i).ToArray());

        Assert.AreNotEqual(new LogRedactor(Key).HashIdentifier("15551234567"), other.HashIdentifier("15551234567"));
    }

    [TestMethod]
    public void ScrubText_RemovesJidsPhoneNumbersAndPaths()
    {
        var redactor = new LogRedactor(Key);
        var text = "Send to 15551234567@s.whatsapp.net and 120363025246125486@g.us failed; " +
                   "number +15559876543; file 'C:\\Users\\Dana Smith\\Media\\holiday photo.jpg'; " +
                   "db C:\\Users\\dana\\AppData\\Local\\People\\whatsapp_session.db";

        var scrubbed = redactor.ScrubText(text);

        Assert.DoesNotContain("15551234567", scrubbed);
        Assert.DoesNotContain("120363025246125486", scrubbed);
        Assert.DoesNotContain("5559876543", scrubbed);
        Assert.DoesNotContain("Dana", scrubbed);
        Assert.DoesNotContain("holiday", scrubbed);
        Assert.DoesNotContain("dana", scrubbed);
        Assert.Contains(LogRedactor.ErasedPath, scrubbed);
    }

    [TestMethod]
    public void ScrubText_KeepsOrdinaryDiagnostics()
    {
        var redactor = new LogRedactor(Key);

        Assert.AreEqual("Sync progress: 42% after 3 attempts (HResult 0x80070490)",
            redactor.ScrubText("Sync progress: 42% after 3 attempts (HResult 0x80070490)"));
    }

    [TestMethod]
    public void RedactParameter_HashesIdentifiersAndErasesContent()
    {
        var redactor = new LogRedactor(Key);

        Assert.AreEqual(redactor.HashIdentifier("123@lid"), redactor.RedactParameter("ChatId", "123@lid"));
        Assert.AreEqual(LogRedactor.ErasedValue, redactor.RedactParameter("FileName", "secret plans.pdf"));
        Assert.AreEqual(LogRedactor.ErasedValue, redactor.RedactParameter("Text", "hello there"));
        Assert.AreEqual(LogRedactor.ErasedValue, redactor.RedactParameter("DbPath", @"C:\Users\x\db"));
        Assert.AreEqual("42", redactor.RedactParameter("Progress", 42));
    }

    [TestMethod]
    public void FormatException_ScrubsMessagesButKeepsTypeAndStack()
    {
        var redactor = new LogRedactor(Key);
        Exception thrown;
        try
        {
            throw new InvalidOperationException("Chat 15551234567@s.whatsapp.net failed",
                new FileNotFoundException("Could not find file 'C:\\Users\\Dana\\Media\\secret.pdf'."));
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        var text = redactor.FormatException(thrown);

        Assert.Contains("System.InvalidOperationException", text);
        Assert.Contains("System.IO.FileNotFoundException", text);
        Assert.Contains("HResult 0x", text);
        Assert.Contains(nameof(FormatException_ScrubsMessagesButKeepsTypeAndStack), text);
        Assert.DoesNotContain("15551234567", text);
        Assert.DoesNotContain("secret.pdf", text);
        Assert.DoesNotContain("Dana", text);
    }
}

[TestClass]
public sealed class RollingFileLoggerProviderTests
{
    private string _dir = string.Empty;

    [TestInitialize]
    public void CreateFolder()
    {
        _dir = Path.Combine(Path.GetTempPath(), "PeopleTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [TestMethod]
    public void Log_WritesRedactedLinesToTheDailyFile()
    {
        using (var provider = new RollingFileLoggerProvider(_dir, new LogRedactor(new byte[32])))
        {
            var logger = provider.CreateLogger("People.Providers.WhatsApp.WhatsAppProvider");
            logger.LogInformation("Opened chat {ChatId} with file {FileName} at {Progress}%", "15551234567@s.whatsapp.net", "tax return.pdf", 50);
            logger.LogError(new InvalidOperationException("boom for 15551234567@s.whatsapp.net"), "Send failed");
            provider.Flush();
        }

        var files = Directory.GetFiles(_dir, "people-*.log");
        Assert.HasCount(1, files);
        var text = File.ReadAllText(files[0]);

        Assert.Contains("INF WhatsAppProvider: Opened chat id:", text);
        Assert.Contains("with file [redacted] at 50%", text);
        Assert.Contains("ERR WhatsAppProvider: Send failed", text);
        Assert.Contains("System.InvalidOperationException", text);
        Assert.DoesNotContain("15551234567", text);
        Assert.DoesNotContain("tax return", text);
    }

    [TestMethod]
    public void Log_BelowMinimumLevel_IsNotWritten()
    {
        using (var provider = new RollingFileLoggerProvider(_dir, LogRedactor.CreateEphemeral(), LogLevel.Information))
        {
            provider.CreateLogger("Test").LogDebug("debug detail");
            provider.Flush();
        }

        var text = string.Concat(Directory.GetFiles(_dir, "*.log").Select(File.ReadAllText));
        Assert.DoesNotContain("debug detail", text);
    }

    [TestMethod]
    public void Log_RollsToANewFileAtTheSizeLimitAndKeepsMaxFiles()
    {
        using (var provider = new RollingFileLoggerProvider(_dir, LogRedactor.CreateEphemeral(), maxFileBytes: 2048, maxFiles: 3))
        {
            var logger = provider.CreateLogger("Test");
            for (var i = 0; i < 200; i++)
            {
                logger.LogInformation("Line {Index} {Padding}", i, new string('x', 40));
                if (i % 20 == 0) provider.Flush();
            }
            provider.Flush();
        }

        var files = Directory.GetFiles(_dir, "people-*.log");
        Assert.HasCount(3, files);
        foreach (var file in files)
        {
            Assert.IsLessThanOrEqualTo(2048L, new FileInfo(file).Length, file);
        }
    }

    [TestMethod]
    public void ReadRecentLines_ReturnsTheNewestLines()
    {
        using var provider = new RollingFileLoggerProvider(_dir, LogRedactor.CreateEphemeral());
        var logger = provider.CreateLogger("Test");
        for (var i = 0; i < 10; i++) logger.LogInformation("Entry {Index}", i);

        var lines = provider.ReadRecentLines(3);

        Assert.HasCount(3, lines);
        Assert.EndsWith("Entry 9", lines[^1]);
    }
}

[TestClass]
public sealed class MarkOfTheWebTests
{
    [TestMethod]
    public void Apply_WritesInternetZoneIdentifier()
    {
        var path = Path.Combine(Path.GetTempPath(), "PeopleTests-motw-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllText(path, "test");
        try
        {
            if (!MarkOfTheWeb.Apply(path))
            {
                Assert.Inconclusive("The temp folder's volume does not support alternate data streams.");
            }

            Assert.IsTrue(MarkOfTheWeb.IsMarked(path));
            Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Apply_ReturnsFalseForMissingFile()
    {
        Assert.IsFalse(MarkOfTheWeb.Apply(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N"))));
    }
}
