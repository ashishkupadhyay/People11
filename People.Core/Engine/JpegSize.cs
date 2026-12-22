namespace People.Core.Engine;

/// <summary>
/// A JPEG's width and height, read from its frame header without decoding it: a link preview goes
/// across the top of its bubble only when its picture is wide enough (C3a test, UX-CHAT-31). The
/// bytes come from a stranger, so every length is checked and nothing is read past the end
/// (SEC-FILE-08); anything else gives <see langword="null"/>.
/// </summary>
public static class JpegSize
{
    public static (int Width, int Height)? Read(byte[]? jpeg)
    {
        if (jpeg is not { Length: >= 4 } || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return null;
        var at = 2;
        while (at + 4 <= jpeg.Length)
        {
            if (jpeg[at] != 0xFF) return null;
            var marker = jpeg[at + 1];
            if (marker == 0xFF) { at++; continue; } // fill byte
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { at += 2; continue; } // no length
            if (marker is 0xD9 or 0xDA) return null; // the end, or the picture's data before any frame
            var length = (jpeg[at + 2] << 8) | jpeg[at + 3];
            if (length < 2 || at + 2 + length > jpeg.Length) return null;
            // A frame header: SOF0 to SOF15 but DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (length < 7) return null;
                var height = (jpeg[at + 5] << 8) | jpeg[at + 6];
                var width = (jpeg[at + 7] << 8) | jpeg[at + 8];
                return width > 0 && height > 0 ? (width, height) : null;
            }
            at += 2 + length;
        }
        return null;
    }
}
