using People.Core.Engine;
using People.Services;
using Windows.Media.MediaProperties;

namespace People.AppTests;

/// <summary>
/// What goes of a photo or video, standard and HD (31 Dec: send a video as it is when it can,
/// the standard copy first, and say when HD makes no difference; UX-CHAT-119, UX-CHAT-130). One test per
/// row of the table in the video-speed report. The rules read numbers only: made-up ones here.
/// </summary>
[TestClass]
public sealed class VideoRulesTests
{
    private static readonly string H264 = MediaEncodingSubtypes.H264;
    private static readonly string Hevc = MediaEncodingSubtypes.Hevc;
    private static readonly string Aac = MediaEncodingSubtypes.Aac;

    private static VideoCopy.Facts Video(uint width, uint height, uint bitrate, bool playable = true) => new(width, height, bitrate, playable);

    [TestMethod]
    public void Playable_IsH264WithAacOrNoSoundInAnMp4File()
    {
        Assert.IsTrue(VideoCopy.Playable(H264, null, @"C:\made-up\made-up.mp4"), "no sound, as the 50-minute video");
        Assert.IsTrue(VideoCopy.Playable(H264, Aac, @"C:\made-up\made-up.MP4"));
        Assert.IsTrue(VideoCopy.Playable(H264, Aac, @"C:\made-up\made-up.m4v"));
        Assert.IsFalse(VideoCopy.Playable(Hevc, Aac, @"C:\made-up\made-up.mp4"), "HEVC: many phones' camera videos");
        Assert.IsFalse(VideoCopy.Playable(H264, MediaEncodingSubtypes.Mp3, @"C:\made-up\made-up.mp4"));
        Assert.IsFalse(VideoCopy.Playable(H264, Aac, @"C:\made-up\made-up.mov"), "not an MP4 file");
        Assert.IsFalse(VideoCopy.Playable(null, null, @"C:\made-up\made-up.mp4"), "Windows couldn't read it");
        Assert.IsFalse(VideoCopy.Playable(null, @"C:\made-up\made-up.mp4"));
    }

    [TestMethod]
    public void UpTo850_PlayableAndLight_GoesAsItIsWithoutHd()
    {
        var video = Video(850, 478, 1_600_000);
        Assert.IsTrue(VideoCopy.Fits(video, VideoCopy.Standard), "as it is, one file");
        Assert.IsFalse(VideoCopy.HdMatters(video), "HD makes no difference: the button is greyed out");
    }

    [TestMethod]
    public void UpTo850_HevcOrHeavy_GetsAStandardCopyAndNoHd()
    {
        foreach (var video in new[] { Video(850, 478, 1_600_000, playable: false), Video(640, 360, 4_000_000) })
        {
            Assert.IsFalse(VideoCopy.Fits(video, VideoCopy.Standard), "a standard copy, one file");
            Assert.IsFalse(VideoCopy.HdMatters(video), "an HD copy would be the same size again");
        }
    }

    [TestMethod]
    public void From850To720p_PlayableAndLight_GoesAsItIsWithoutHd()
    {
        // The 50-minute video: 1280 by 720 at 0.14 Mbit/s without sound. The phone sent it as it is.
        foreach (var video in new[] { Video(1280, 720, 139_312), Video(720, 1280, 2_000_000), Video(960, 540, 1_000_000), Video(1280, 720, 0) })
        {
            Assert.IsTrue(VideoCopy.Fits(video, VideoCopy.Standard), $"{video}: as it is, one file, uploaded once");
            Assert.IsFalse(VideoCopy.HdMatters(video), $"{video}: no HD copy, so never the same file twice");
        }
    }

    [TestMethod]
    public void From850To720p_HeavyOrHevc_GetsAStandardCopyThenAnHdCopy()
    {
        var hevc = Video(1280, 720, 1_000_000, playable: false);
        Assert.IsFalse(VideoCopy.Fits(hevc, VideoCopy.Standard));
        Assert.IsTrue(VideoCopy.HdMatters(hevc));
        Assert.IsFalse(VideoCopy.HdIsTheFile(hevc), "its HD copy is a 720p copy, H.264");

        var heavy = Video(1280, 720, 3_000_000);
        Assert.IsFalse(VideoCopy.Fits(heavy, VideoCopy.Standard), "over the standard copy's bits");
        Assert.IsTrue(VideoCopy.HdMatters(heavy));
        Assert.IsTrue(VideoCopy.HdIsTheFile(heavy), "its HD copy is the file itself, beside a different standard copy");

        var heavier = Video(1280, 720, 5_000_000);
        Assert.IsTrue(VideoCopy.HdMatters(heavier));
        Assert.IsFalse(VideoCopy.HdIsTheFile(heavier), "a 720p copy of at most 2.5 Mbit/s");
    }

    [TestMethod]
    public void Over720p_GetsAStandardCopyThenA720pCopy()
    {
        foreach (var video in new[] { Video(1920, 1080, 8_000_000), Video(1080, 1920, 8_000_000), Video(1920, 1080, 1_000_000), Video(3840, 2160, 20_000_000, playable: false) })
        {
            Assert.IsFalse(VideoCopy.Fits(video, VideoCopy.Standard), $"{video}: a standard copy");
            Assert.IsTrue(VideoCopy.HdMatters(video), $"{video}: the button can be chosen");
            Assert.IsFalse(VideoCopy.HdIsTheFile(video), $"{video}: its HD copy is a 720p copy");
        }
    }

    [TestMethod]
    public void AVideoThatGoesAsItIs_NeverHasAnHdCopy()
    {
        // 31 Dec: the same file must never be uploaded twice.
        uint[] sides = [320, 480, 640, 720, 850, 960, 1080, 1280, 1920, 3840];
        uint[] bits = [0, 100_000, 1_600_000, 2_125_000, 2_200_000, 3_125_000, 8_000_000];
        foreach (var width in sides)
        foreach (var height in sides)
        foreach (var bitrate in bits)
        foreach (var playable in new[] { true, false })
        {
            var video = Video(width, height, bitrate, playable);
            if (VideoCopy.Fits(video, VideoCopy.Standard)) Assert.IsFalse(VideoCopy.HdMatters(video), video.ToString());
            if (!playable) Assert.IsFalse(VideoCopy.Fits(video, VideoCopy.Standard) || VideoCopy.HdIsTheFile(video), $"{video}: phones may not play it");
        }
    }

    /// <summary>
    /// The tester's case, a regression test: a long, light 1280 × 720 H.264 MP4 without sound, its index at the end.
    /// The phone sends it as it is with HD not selected, with the HD badge (phone-facts.md, 31 Dec); People did
    /// too until d10 made a copy of every video. With HD off and on: no conversion, one upload, and "HD" at the
    /// sender, as its shorter side is 720. The index's place isn't read: the phone plays it at the end.
    /// </summary>
    [TestMethod]
    public void LongLight720pVideo_GoesAsItIsInOneUpload_WithOrWithoutHd_AndShowsHd()
    {
        Assert.IsTrue(VideoCopy.Playable(H264, null, @"C:\made-up\made-up.mp4"), "H.264 without sound in an MP4 file");
        var video = Video(1280, 720, 139_312);

        Assert.IsTrue(VideoCopy.Fits(video, VideoCopy.Standard), "HD off: as it is, no conversion");
        Assert.IsFalse(VideoCopy.HdMatters(video), "HD on: no HD copy follows, so one upload; the menu's HD is greyed out");
        Assert.IsFalse(VideoCopy.OriginalMatters(video), "Original would send the same file");
        Assert.IsTrue(MediaQuality.ShowsHd(MessageKind.Video, hdCopy: false, 1280, 720), "the sender's bubble shows HD, as the phone's did");
    }

    /// <summary>Original (UX-CHAT-131): the file as it is where phones send their own camera videos so.</summary>
    [TestMethod]
    public void OriginalAsItIs_IsH264OrHevcWithAacOrNoSoundInAnMp4OrMovFile()
    {
        Assert.IsTrue(VideoCopy.OriginalAsItIs(H264, Aac, @"C:\made-up\made-up.mp4"));
        Assert.IsTrue(VideoCopy.OriginalAsItIs(Hevc, Aac, @"C:\made-up\made-up.MOV"), "a phone's camera video");
        Assert.IsTrue(VideoCopy.OriginalAsItIs(Hevc, null, @"C:\made-up\made-up.m4v"));
        Assert.IsFalse(VideoCopy.OriginalAsItIs(H264, MediaEncodingSubtypes.Mp3, @"C:\made-up\made-up.mp4"), "another sound: its HD copy goes");
        Assert.IsFalse(VideoCopy.OriginalAsItIs(MediaEncodingSubtypes.Mpeg2, Aac, @"C:\made-up\made-up.mp4"));
        Assert.IsFalse(VideoCopy.OriginalAsItIs(H264, Aac, @"C:\made-up\made-up.avi"), "not an MP4 or QuickTime file");
        Assert.IsFalse(VideoCopy.OriginalAsItIs(null, @"C:\made-up\made-up.mp4"), "Windows couldn't read it");
    }

    [TestMethod]
    public void OriginalMatters_OnlyWhenStandardDoesntSendTheFileAsItIs()
    {
        Assert.IsFalse(VideoCopy.OriginalMatters(Video(1280, 720, 139_312)), "the 50-minute video goes as it is already: greyed out");
        Assert.IsFalse(VideoCopy.OriginalMatters(Video(850, 478, 1_600_000)));
        Assert.IsTrue(VideoCopy.OriginalMatters(Video(1920, 1080, 8_000_000)));
        Assert.IsTrue(VideoCopy.OriginalMatters(Video(1280, 720, 1_000_000, playable: false)), "HEVC: Standard makes a copy");
        uint[] sides = [480, 850, 1280, 1920];
        foreach (var width in sides)
        foreach (var bitrate in new uint[] { 0, 1_000_000, 8_000_000 })
        foreach (var playable in new[] { true, false })
        {
            var video = Video(width, width * 9 / 16, bitrate, playable);
            Assert.AreEqual(!VideoCopy.Fits(video, VideoCopy.Standard), VideoCopy.OriginalMatters(video), $"{video}: one rule for the menu and for sending");
        }
    }

    [TestMethod]
    public void APhoto_HasAnHdCopyOnlyWhenLargerThanItsStandardCopy()
    {
        Assert.IsFalse(MediaPreparer.HdMatters(1600, 1200));
        Assert.IsFalse(MediaPreparer.HdMatters(1200, 1600));
        Assert.IsTrue(MediaPreparer.HdMatters(1601, 900));
        Assert.IsTrue(MediaPreparer.HdMatters(3000, 4000));
    }
}