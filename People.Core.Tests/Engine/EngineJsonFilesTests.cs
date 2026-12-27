using System.Text;
using System.Text.Json;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Sending files' JSON (plan-09 D4b), as <c>engine/ffi/media_sending.rs</c> reads and writes it. Made-up data.</summary>
[TestClass]
public sealed class EngineJsonFilesTests
{
    [TestMethod]
    public void WriteSendOptions_LeavesOutWhatDoesntApply()
    {
        var photo = new OutgoingFile(@"C:\made-up\one.jpg", OutgoingKind.Image) { Caption = "made up", Width = 1600, Height = 1200, Album = "3EB0A", FileName = "one.jpg" };

        using var json = JsonDocument.Parse(EngineJson.WriteSendOptions(photo));

        var root = json.RootElement;
        Assert.AreEqual("image", root.GetProperty("kind").GetString());
        Assert.AreEqual("made up", root.GetProperty("caption").GetString());
        Assert.AreEqual(1600, root.GetProperty("width").GetInt32());
        Assert.AreEqual("3EB0A", root.GetProperty("album").GetString());
        Assert.IsFalse(root.TryGetProperty("fileName", out _), "a photo has no name on the phone");
        Assert.IsFalse(root.TryGetProperty("quoted", out _));
        Assert.IsFalse(root.TryGetProperty("waveform", out _));
        Assert.IsFalse(root.TryGetProperty("hdPath", out _));
    }

    [TestMethod]
    public void WriteSendOptions_APhotosHdCopyGoesWithItsSides()
    {
        var photo = new OutgoingFile(@"C:\made-up\one.jpg", OutgoingKind.Image) { Hd = new HdCopy(@"C:\made-up\one-hd.jpg", 4000, 3000, Temporary: true) };
        var document = new OutgoingFile(@"C:\made-up\one.mp4", OutgoingKind.Document) { Hd = new HdCopy(@"C:\made-up\one-hd.jpg", 4000, 3000, Temporary: true) };

        using var json = JsonDocument.Parse(EngineJson.WriteSendOptions(photo));
        using var other = JsonDocument.Parse(EngineJson.WriteSendOptions(document));

        Assert.AreEqual(@"C:\made-up\one-hd.jpg", json.RootElement.GetProperty("hdPath").GetString());
        Assert.AreEqual(4000, json.RootElement.GetProperty("hdWidth").GetInt32());
        Assert.AreEqual(3000, json.RootElement.GetProperty("hdHeight").GetInt32());
        Assert.IsFalse(other.RootElement.TryGetProperty("hdPath", out _), "the core takes a photo's or a video's only");
    }

    [TestMethod]
    public void WriteSendOptions_ADocumentKeepsItsNameAndAVoiceNoteItsBars()
    {
        using var document = JsonDocument.Parse(EngineJson.WriteSendOptions(new OutgoingFile(@"C:\made-up\a.pdf", OutgoingKind.Document) { FileName = "a.pdf", Quoted = 7 }));
        using var voice = JsonDocument.Parse(EngineJson.WriteSendOptions(new OutgoingFile(@"C:\made-up\a.ogg", OutgoingKind.Voice) { Waveform = [0, 1, 2], DurationMs = 4000 }));

        Assert.AreEqual("a.pdf", document.RootElement.GetProperty("fileName").GetString());
        Assert.AreEqual(7, document.RootElement.GetProperty("quoted").GetInt64());
        Assert.AreEqual("AAEC", voice.RootElement.GetProperty("waveform").GetString());
        Assert.AreEqual(4000, voice.RootElement.GetProperty("durationMs").GetInt64());
    }

    [TestMethod]
    public void TheAnswersAreChecked()
    {
        Assert.AreEqual("3EB0A1", EngineJson.ReadAlbum("""{"album":"3EB0A1"}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadAlbum("""{"album":"3EB0 A1"}"""));
        Assert.IsTrue(EngineJson.ReadStopped("""{"stopped":true}"""));
        Assert.IsFalse(EngineJson.ReadStopped("""{"stopped":false}"""));
        Assert.IsNull(EngineJson.ReadStopped("""{"stopped":null}"""));
        Assert.AreEqual(new MediaLimits(1, 2, 3, 4), EngineJson.ReadLimits("""{"image":1,"video":2,"audio":3,"document":4}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadLimits("""{"image":0,"video":2,"audio":3,"document":4}"""));
    }

    [TestMethod]
    public void ReadEvents_TakesTheEnginesUploadsAndSkipsAnHdCopysAndTheOldCores()
    {
        var batch = Encoding.UTF8.GetBytes("""
            [{"type":"uploadProgress","messageId":"12","phase":"uploading","done":5,"total":10},
             {"type":"uploadProgress","messageId":"12.hd","phase":"uploading","done":5,"total":10},
             {"type":"uploadProgress","messageId":"3EB0OLD","phase":"uploaded","done":10,"total":10},
             {"type":"uploadProgress","messageId":"13","phase":"later","done":0,"total":0}]
            """);

        var events = EngineJson.ReadEvents(batch);

        var upload = (EngineEvent.Upload)events.Single();
        Assert.AreEqual(new UploadProgress(12, UploadPhase.Uploading, 5, 10), upload.Progress);
    }

    [TestMethod]
    public void AMessagesFile_SaysWhetherItIsUploading()
    {
        var page = EngineJson.ReadMessagePage("""
            {"rev":1,"more":false,"messages":[{"id":1,"waId":"W","tsMs":1,"tsSource":0,"kind":2,"text":null,"caption":null,
             "details":null,"named":[],"forwarded":0,"ack":0,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,
             "starred":false,"hasThumbnail":true,"sender":{"id":0,"jid":null,"name":null,"saved":false,"firstName":null},
             "quote":null,"media":{"state":2,"hd":false,"mime":"image/jpeg","fileName":null,"size":1,"width":1,"height":1,
             "durationMs":null,"waveform":null,"localPath":"1.jpg","uploading":true},"preview":null,"reactions":[]}]}
            """);

        Assert.IsTrue(page.Messages.Single().Media?.Uploading);
    }
}
