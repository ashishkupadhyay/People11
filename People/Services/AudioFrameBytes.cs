using System.Runtime.InteropServices;
using Windows.Media;

namespace People.Services;

/// <summary>
/// An <see cref="AudioFrame"/>'s bytes, through IMemoryBufferByteAccess, which CsWinRT doesn't project.
/// The voice decoder (C3b) and the microphone (D4b) read frames this way.
/// </summary>
internal static class AudioFrameBytes
{
    private static readonly Guid ByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");

    /// <summary>IMemoryBufferByteAccess.GetBuffer: its third method after IUnknown's three.</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBuffer(nint self, out nint data, out uint capacity);

    /// <summary>The method and where it is, swapped as one: the decoder and the microphone read on their own threads.</summary>
    private sealed record Cached(nint At, GetBuffer Call);

    private static Cached? _cached;

    /// <summary>Hands the frame's bytes to <paramref name="read"/> while they are locked; its answer comes back.</summary>
    public static T Read<T>(AudioFrame frame, Func<nint, int, T> read)
    {
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        var unknown = WinRT.MarshalInspectable<object>.FromManaged(reference);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in ByteAccess, out var access));
            try
            {
                var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(access), 3 * IntPtr.Size);
                var cached = _cached;
                if (cached is null || cached.At != method)
                {
                    cached = new Cached(method, Marshal.GetDelegateForFunctionPointer<GetBuffer>(method));
                    _cached = cached;
                }
                Marshal.ThrowExceptionForHR(cached.Call(access, out var data, out _));
                return read(data, (int)buffer.Length);
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}
