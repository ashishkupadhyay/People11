namespace People.Core.Engine;

/// <summary>
/// Ends a voice note's Ogg without an empty packet (d9 retest). Concentus closes the stream with a last
/// page that holds one packet of no bytes; an Opus packet has at least one byte (RFC 6716, 3.1), and
/// Windows' decoder fails on it with DecodingError. It reads ahead of what is heard, so the note
/// stopped about 4 s before its end. The page goes and the page before it ends the stream: same
/// granule position, so the same length.
/// </summary>
public static class OggEnd
{
    private const byte EndOfStream = 0x04;
    private static readonly uint[] Table = MakeTable();

    /// <summary>Whether the Ogg ends with a page of empty packets only; reads only its last bytes.</summary>
    public static bool NeedsFix(ReadOnlySpan<byte> tail) => LastPage(tail) is { } last && IsEmptyEnd(tail, last);

    /// <summary>The note without its empty last page, the page before ending the stream; the same bytes when there is none.</summary>
    public static byte[] Fix(byte[] ogg)
    {
        if (LastPage(ogg) is not { } last || !IsEmptyEnd(ogg, last) || last == 0) return ogg;
        if (LastPage(ogg.AsSpan(0, last)) is not { } before) return ogg;
        var fixedOgg = ogg[..last];
        fixedOgg[before + 5] |= EndOfStream;
        Stamp(fixedOgg.AsSpan(before));
        return fixedOgg;
    }

    /// <summary>Where the last whole page starts, if the bytes end on one.</summary>
    private static int? LastPage(ReadOnlySpan<byte> ogg)
    {
        for (var at = ogg.Length - 27; at >= 0; at--)
        {
            if (ogg[at] != (byte)'O' || ogg[at + 1] != (byte)'g' || ogg[at + 2] != (byte)'g' || ogg[at + 3] != (byte)'S') continue;
            if (PageLength(ogg[at..]) == ogg.Length - at) return at;
        }
        return null;
    }

    private static int? PageLength(ReadOnlySpan<byte> page)
    {
        if (page.Length < 27) return null;
        int segments = page[26];
        if (page.Length < 27 + segments) return null;
        var length = 27 + segments;
        for (var i = 0; i < segments; i++) length += page[27 + i];
        return length;
    }

    private static bool IsEmptyEnd(ReadOnlySpan<byte> ogg, int at)
    {
        var page = ogg[at..];
        if ((page[5] & EndOfStream) == 0) return false;
        int segments = page[26];
        for (var i = 0; i < segments; i++)
        {
            if (page[27 + i] != 0) return false;
        }
        return true;
    }

    /// <summary>The page's CRC again (Ogg's: polynomial 0x04C11DB7, not reflected, over the page with the field at 0).</summary>
    private static void Stamp(Span<byte> page)
    {
        var length = PageLength(page) ?? page.Length;
        page[22] = page[23] = page[24] = page[25] = 0;
        uint crc = 0;
        foreach (var b in page[..length]) crc = (crc << 8) ^ Table[((crc >> 24) ^ b) & 0xFF];
        page[22] = (byte)crc;
        page[23] = (byte)(crc >> 8);
        page[24] = (byte)(crc >> 16);
        page[25] = (byte)(crc >> 24);
    }

    /// <summary>Whether a page's CRC is right: the tests check every page.</summary>
    public static bool CrcHolds(ReadOnlySpan<byte> page)
    {
        var copy = page.ToArray();
        Stamp(copy);
        return copy.AsSpan(22, 4).SequenceEqual(page.Slice(22, 4));
    }

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var r = i << 24;
            for (var j = 0; j < 8; j++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            table[i] = r;
        }
        return table;
    }
}