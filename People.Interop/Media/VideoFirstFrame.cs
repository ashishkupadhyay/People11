using System.Runtime.InteropServices;

namespace People.Interop.Media;

/// <summary>A video's first frame as it shows, turned as the video is marked: top-down 32-bit BGRX rows, <c>Width * 4</c> bytes each.</summary>
public sealed record VideoFrame(byte[] Pixels, int Width, int Height);

/// <summary>
/// Reads a downloaded video's first frame with Media Foundation's Source Reader, decoded in software
/// with no Direct3D device (plan-09 performance, 2026-12-23). A harness with made-up videos measured it
/// against <c>Windows.Media.Editing.MediaComposition</c>, which the bubble used before: about half the
/// memory while it runs (29 to 39 MB against 59 to 89 MB) and none of it held afterwards (against 42 to
/// 65 MB held until .NET collected), in 160 to 300 ms against 480 to 890 ms for the first.
/// </summary>
/// <remarks>
/// Microsoft Learn: "Source Reader", "Using the Source Reader to Process Media Data" and
/// <c>MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING</c>, which is meant for "a small number of frames — for
/// example, to create a video thumbnail". Only the video stream is read. The file is untrusted
/// (SEC-FILE-08): its frame size is checked before any pixel is copied, and any failure gives null, so
/// the caller can try another way. Call it off the UI thread: it blocks.
/// <para>
/// <c>MF_LOW_LATENCY</c> is set too (C4 memory follow-up): the decoder then gives the first frame without
/// filling its queue of frames first. With the same made-up videos the memory while it runs fell from 14 to
/// 42 MB to 6 to 18 MB and the JPEG came out byte for byte the same. The first frame took about as long
/// (244 to 351 ms), later ones 150 ms instead of 55 to 85 ms; this runs off the UI thread.
/// About 11 MB stays once in the process either way: Media Foundation's own libraries.
/// </para>
/// <para>
/// A phone's portrait video is stored on its side with a turn mark (<c>MF_MT_VIDEO_ROTATION</c>), which
/// the frame is turned by here, clockwise, as Windows' own player shows it (d12, checked against
/// <c>MediaComposition</c> with made-up videos turned by 90, 180 and 270). <c>MediaComposition</c> made
/// those frames before: for an HEVC video turned by 90 it leaves every row under the video's stored
/// height unfilled, which shows green, when the picture is taller than that (29 Dec retest: the send
/// screen's frame and the small picture sent with the message).
/// </para>
/// </remarks>
public static unsafe partial class VideoFirstFrame
{
    /// <summary>Larger frames are not copied (64 MB of pixels); the caller tries another way.</summary>
    public const int MaxSide = 4096;

    private const uint MfVersion = 0x00020070;
    private const uint FirstVideoStream = 0xFFFFFFFC;
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint ReadError = 0x1, EndOfStream = 0x2;
    private const int Tries = 30;

    private static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    /// <summary>MF_LOW_LATENCY (mfapi.h).</summary>
    private static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid VideoType = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid DisplayAperture = new("d7388766-18fe-48c6-a177-ee894867c8c4");
    private static readonly Guid Rotation = new("c380465d-2271-428c-9b83-ecea3b4a85c1");

    // Vtable slots (mfobjects.h, mfreadwrite.h): IMFAttributes, then IMFMediaType, IMFSample, IMFMediaBuffer, IMFSourceReader.
    private const int GetUint32 = 7, GetUint64 = 8, GetBlob = 15, SetUint32 = 21, SetGuid = 24;
    private const int ConvertToContiguousBuffer = 41;
    private const int Lock = 3, Unlock = 4;
    private const int SetStreamSelection = 4, GetNativeMediaType = 5, GetCurrentMediaType = 6, SetCurrentMediaType = 7, ReadSample = 9;

    /// <summary>The first frame, or null when Media Foundation can't decode it this way.</summary>
    public static VideoFrame? Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (MFStartup(MfVersion, 0) < 0) return null;
        nint attributes = 0, reader = 0, wanted = 0, native = 0, current = 0, sample = 0, buffer = 0;
        try
        {
            if (MFCreateAttributes(out attributes, 2) < 0) return null;
            var setUint32 = (delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, SetUint32);
            var (enable, low) = (EnableVideoProcessing, LowLatency);
            if (setUint32(attributes, &enable, 1) < 0 || setUint32(attributes, &low, 1) < 0) return null;
            if (MFCreateSourceReaderFromURL(path, attributes, out reader) < 0) return null;

            var select = (delegate* unmanaged[Stdcall]<nint, uint, int, int>)Slot(reader, SetStreamSelection);
            if (select(reader, AllStreams, 0) < 0 || select(reader, FirstVideoStream, 1) < 0) return null;

            var getNative = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Slot(reader, GetNativeMediaType);
            if (getNative(reader, FirstVideoStream, 0, &native) < 0) return null;
            var rotation = (int)UInt32Of(native, Rotation, 0);
            if (rotation is not (0 or 90 or 180 or 270)) return null;

            if (MFCreateMediaType(out wanted) < 0) return null;
            var (major, sub, video, rgb) = (MajorType, SubType, VideoType, Rgb32);
            var setGuid = (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(wanted, SetGuid);
            if (setGuid(wanted, &major, &video) < 0 || setGuid(wanted, &sub, &rgb) < 0) return null;
            var setCurrent = (delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Slot(reader, SetCurrentMediaType);
            if (setCurrent(reader, FirstVideoStream, 0, wanted) < 0) return null;

            var read = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Slot(reader, ReadSample);
            for (var i = 0; i < Tries && sample == 0; i++)
            {
                uint stream, flags;
                long time;
                if (read(reader, FirstVideoStream, 0, &stream, &flags, &time, &sample) < 0 || (flags & (ReadError | EndOfStream)) != 0) return null;
            }
            if (sample == 0) return null;

            var getCurrent = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(reader, GetCurrentMediaType);
            if (getCurrent(reader, FirstVideoStream, &current) < 0) return null;
            var contiguous = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, ConvertToContiguousBuffer);
            if (contiguous(sample, &buffer) < 0) return null;
            return Copy(current, buffer, rotation);
        }
        catch (Exception ex) when (ex is SEHException or ArgumentException or OverflowException)
        {
            return null;
        }
        finally
        {
            foreach (var p in new[] { buffer, sample, current, wanted, native, reader, attributes })
            {
                if (p != 0) Marshal.Release(p);
            }
            MFShutdown();
        }
    }

    /// <summary>
    /// The frame's visible area, top-down and turned by <paramref name="rotation"/> clockwise, from the
    /// decoder's buffer, which may be taller (16-row padding). Each pixel goes straight to its turned place:
    /// no second buffer.
    /// </summary>
    private static VideoFrame? Copy(nint type, nint buffer, int rotation)
    {
        var size = UInt64Of(type, FrameSize);
        int width = (int)(size >> 32), height = (int)(size & 0xFFFFFFFF);
        var stride = (int)UInt32Of(type, DefaultStride, (uint)(width * 4));
        var (left, top, shownWidth, shownHeight) = (0, 0, width, height);
        var area = stackalloc byte[16];
        uint got;
        var aperture = DisplayAperture;
        var blob = (delegate* unmanaged[Stdcall]<nint, Guid*, byte*, uint, uint*, int>)Slot(type, GetBlob);
        if (blob(type, &aperture, area, 16, &got) >= 0 && got == 16)
        {
            // MFVideoArea: OffsetX and OffsetY as MFOffset (fraction, then whole value), then a SIZE.
            (left, top, shownWidth, shownHeight) = (*(short*)(area + 2), *(short*)(area + 6), *(int*)(area + 8), *(int*)(area + 12));
        }
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide || Math.Abs(stride) < width * 4) return null;
        if (left < 0 || top < 0 || shownWidth <= 0 || shownHeight <= 0 || left + shownWidth > width || top + shownHeight > height) return null;

        byte* data;
        uint max, length;
        if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, Lock))(buffer, &data, &max, &length) < 0) return null;
        try
        {
            if ((long)length < (long)Math.Abs(stride) * height) return null;
            var (w, h) = (shownWidth, shownHeight);
            var pixels = new byte[w * 4 * h];
            var (outWidth, outHeight) = rotation is 90 or 270 ? (h, w) : (w, h);
            var output = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            for (var y = 0; y < h; y++)
            {
                // A negative stride is a bottom-up image: its first row in memory is the last one shown.
                var row = stride > 0 ? top + y : height - 1 - (top + y);
                var from = new ReadOnlySpan<uint>(data + (long)row * Math.Abs(stride) + left * 4, w);
                if (rotation == 0)
                {
                    from.CopyTo(output.Slice(y * w, w));
                    continue;
                }
                for (var x = 0; x < w; x++)
                {
                    var at = rotation switch
                    {
                        90 => x * outWidth + (h - 1 - y),
                        180 => (h - 1 - y) * outWidth + (w - 1 - x),
                        _ => (w - 1 - x) * outWidth + y,
                    };
                    output[at] = from[x];
                }
            }
            return new VideoFrame(pixels, outWidth, outHeight);
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, Unlock))(buffer);
        }
    }

    private static uint UInt32Of(nint attributes, Guid key, uint missing)
    {
        uint value;
        return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(attributes, GetUint32))(attributes, &key, &value) >= 0 ? value : missing;
    }

    private static ulong UInt64Of(nint attributes, Guid key)
    {
        ulong value;
        return ((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(attributes, GetUint64))(attributes, &key, &value) >= 0 ? value : 0;
    }

    private static nint Slot(nint com, int index) => (*(nint**)com)[index];

    [LibraryImport("mfplat.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFShutdown();

    [LibraryImport("mfplat.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateAttributes(out nint attributes, uint size);

    [LibraryImport("mfplat.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateMediaType(out nint type);

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);
}
