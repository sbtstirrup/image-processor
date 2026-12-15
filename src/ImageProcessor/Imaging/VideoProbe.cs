using System.Runtime.InteropServices;

namespace ImageProcessor.Imaging;

/// <summary>What <see cref="VideoProbe"/> found.</summary>
public enum VideoProbeResult
{
    /// <summary>A frame was decoded.</summary>
    Decodes,

    /// <summary>Media Foundation does not recognise the file as media at all.</summary>
    NotMedia,

    /// <summary>The file opens but holds no picture, only sound.</summary>
    NoVideoStream,

    /// <summary>No installed decoder takes the video stream.</summary>
    NoDecoder,

    /// <summary>A decoder was found but no frame came out of it.</summary>
    DecodeFailed,
}

/// <summary>
/// Answers "can this video be decoded?" by decoding one frame with a Media Foundation source
/// reader. That is the same container parsers and codecs <see cref="VideoDecoder"/> ends up
/// using, without the editing pipeline it builds around them, which makes this many times
/// quicker; the frame is not converted or returned.
/// </summary>
public static class VideoProbe
{
    private const uint FirstVideoStream = 0xFFFFFFFC;
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint MediaSource = 0xFFFFFFFF;

    private const uint ReaderError = 0x1;
    private const uint ReaderEndOfStream = 0x2;

    private const int InvalidStreamNumber = unchecked((int)0xC00D36B3);

    /// <summary>Gaps and format changes come back as reads without a frame; this many in a row is a failure.</summary>
    private const int MaxReads = 200;

    private const ushort VariantInt64 = 20;

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid VideoType = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid Duration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly Guid LowLatency = new("9C27891A-ED7A-40e1-88E8-B22727A024EE");
    private static readonly Guid EnableVideoProcessing = new("FB394F3D-CCF1-42EE-BBB3-F9B845D5681D");

    /// <summary>
    /// Output formats to ask for, in order. NV12 is what the common decoders (H.264, HEVC)
    /// produce themselves; RGB32 is what the reader can convert anything else to.
    /// </summary>
    private static readonly Guid[] OutputFormats =
    [
        new("3231564E-0000-0010-8000-00AA00389B71"),
        new("00000016-0000-0010-8000-00AA00389B71"),
    ];

    /// <summary>Media Foundation is started once and left running for the life of the process.</summary>
    private static readonly int Startup = MFStartup(0x00020070, 1);

    /// <summary>
    /// Tries to decode the frame at <paramref name="position"/> (0 = start, 1 = end) of the
    /// video. Blocks while it works: call it from a worker thread.
    /// </summary>
    public static VideoProbeResult Probe(string path, double position = 0.5)
    {
        if (Startup < 0)
        {
            return VideoProbeResult.DecodeFailed;
        }

        // Low latency makes the decoder hand over a frame as soon as it has one, and keeps it
        // from starting a pool of worker threads that then takes longer to stop than the
        // decode took.
        IMFAttributes? options = null;
        IMFSourceReader? reader = null;
        try
        {
            if (MFCreateAttributes(out options, 2) >= 0)
            {
                options.SetUINT32(LowLatency, 1);
                options.SetUINT32(EnableVideoProcessing, 1);
            }
            if (MFCreateSourceReaderFromURL(path, options, out reader) < 0 || reader is null)
            {
                return VideoProbeResult.NotMedia;
            }

            reader.SetStreamSelection(AllStreams, false);
            int selected = reader.SetStreamSelection(FirstVideoStream, true);
            if (selected < 0)
            {
                return selected == InvalidStreamNumber ? VideoProbeResult.NoVideoStream : VideoProbeResult.NoDecoder;
            }

            bool hasDecoder = false;
            foreach (var format in OutputFormats)
            {
                if (SetOutputFormat(reader, format))
                {
                    hasDecoder = true;
                    break;
                }
            }
            if (!hasDecoder)
            {
                return VideoProbeResult.NoDecoder;
            }

            // A file that cannot say how long it is, or cannot seek, is read from the start instead.
            bool fromStart = true;
            if (position > 0 && reader.GetPresentationAttribute(MediaSource, Duration, out var length) >= 0 && length.Value > 0)
            {
                var target = new PropVariant { Type = VariantInt64, Value = (long)(length.Value * Math.Clamp(position, 0, 1)) };
                fromStart = reader.SetCurrentPosition(Guid.Empty, target) < 0;
            }

            if (ReadFrame(reader))
            {
                return VideoProbeResult.Decodes;
            }
            if (fromStart)
            {
                return VideoProbeResult.DecodeFailed;
            }

            // Nothing at that point (the seek can land past the last frame of a very short
            // clip): the start of the file is as good a proof.
            var start = new PropVariant { Type = VariantInt64, Value = 0 };
            return reader.SetCurrentPosition(Guid.Empty, start) >= 0 && ReadFrame(reader)
                ? VideoProbeResult.Decodes
                : VideoProbeResult.DecodeFailed;
        }
        catch (COMException)
        {
            return VideoProbeResult.DecodeFailed;
        }
        finally
        {
            if (reader is not null)
            {
                Marshal.ReleaseComObject(reader);
            }
            if (options is not null)
            {
                Marshal.ReleaseComObject(options);
            }
        }
    }

    private static bool SetOutputFormat(IMFSourceReader reader, Guid format)
    {
        if (MFCreateMediaType(out IntPtr pointer) < 0)
        {
            return false;
        }
        try
        {
            var type = (IMFAttributes)Marshal.GetObjectForIUnknown(pointer);
            try
            {
                type.SetGUID(MajorType, VideoType);
                type.SetGUID(Subtype, format);
                return reader.SetCurrentMediaType(FirstVideoStream, IntPtr.Zero, pointer) >= 0;
            }
            finally
            {
                Marshal.ReleaseComObject(type);
            }
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static bool ReadFrame(IMFSourceReader reader)
    {
        for (int i = 0; i < MaxReads; i++)
        {
            if (reader.ReadSample(FirstVideoStream, 0, out _, out uint flags, out _, out IntPtr sample) < 0)
            {
                return false;
            }
            if (sample != IntPtr.Zero)
            {
                Marshal.Release(sample);
                return true;
            }
            if ((flags & (ReaderError | ReaderEndOfStream)) != 0)
            {
                return false;
            }
        }
        return false;
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IntPtr type);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateAttributes(out IMFAttributes attributes, uint initialSize);

    [DllImport("mfreadwrite.dll", ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IMFAttributes? attributes, out IMFSourceReader? reader);

    /// <summary>A PROPVARIANT holding nothing wider than a 64-bit integer.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public long Value;
    }

    // The methods are declared in vtable order; ones this class never calls are there to
    // keep the later ones in their slots.

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] out bool selected);
        [PreserveSig] int SetStreamSelection(uint stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
        [PreserveSig] int GetNativeMediaType(uint stream, uint index, out IntPtr type);
        [PreserveSig] int GetCurrentMediaType(uint stream, out IntPtr type);
        [PreserveSig] int SetCurrentMediaType(uint stream, IntPtr reserved, IntPtr type);
        [PreserveSig] int SetCurrentPosition(in Guid timeFormat, in PropVariant position);
        [PreserveSig] int ReadSample(uint stream, uint controlFlags, out uint actualStream, out uint streamFlags, out long timestamp, out IntPtr sample);
        [PreserveSig] int Flush(uint stream);
        [PreserveSig] int GetServiceForStream(uint stream, in Guid service, in Guid interfaceId, out IntPtr result);
        [PreserveSig] int GetPresentationAttribute(uint stream, in Guid attribute, out PropVariant value);
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem(in Guid key, IntPtr value);
        [PreserveSig] int GetItemType(in Guid key, out int type);
        [PreserveSig] int CompareItem(in Guid key, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool result);
        [PreserveSig] int Compare(IntPtr other, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool result);
        [PreserveSig] int GetUINT32(in Guid key, out uint value);
        [PreserveSig] int GetUINT64(in Guid key, out ulong value);
        [PreserveSig] int GetDouble(in Guid key, out double value);
        [PreserveSig] int GetGUID(in Guid key, out Guid value);
        [PreserveSig] int GetStringLength(in Guid key, out uint length);
        [PreserveSig] int GetString(in Guid key, IntPtr value, uint size, IntPtr length);
        [PreserveSig] int GetAllocatedString(in Guid key, out IntPtr value, out uint length);
        [PreserveSig] int GetBlobSize(in Guid key, out uint size);
        [PreserveSig] int GetBlob(in Guid key, IntPtr buffer, uint size, IntPtr written);
        [PreserveSig] int GetAllocatedBlob(in Guid key, out IntPtr buffer, out uint size);
        [PreserveSig] int GetUnknown(in Guid key, in Guid interfaceId, out IntPtr result);
        [PreserveSig] int SetItem(in Guid key, IntPtr value);
        [PreserveSig] int DeleteItem(in Guid key);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid key, uint value);
        [PreserveSig] int SetUINT64(in Guid key, ulong value);
        [PreserveSig] int SetDouble(in Guid key, double value);
        [PreserveSig] int SetGUID(in Guid key, in Guid value);
    }
}
