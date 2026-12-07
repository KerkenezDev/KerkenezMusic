using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.AudioAnalysis;

[SupportedOSPlatform("windows")]
public static class WindowsMediaFoundationDecoder
{
    private const uint MfVersion = 0x00020070;
    private const int MfSourceReaderFirstAudioStream = unchecked((int)0xFFFFFFFD);
    private const int TargetSampleRate = 11025;
    private const int MaxWindowSeconds = 28;

    private static readonly Guid MfMediaTypeAudio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid MfAudioFormatPcm = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid MfMtMajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    private static readonly Guid MfMtSubtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    private static readonly Guid MfMtAudioNumChannels = new("37E48BF5-645E-4C5B-89DE-ADA9E29B696A");
    private static readonly Guid MfMtAudioSamplesPerSecond = new("5FAEEAE7-0290-4C31-9E8A-C534F68D9DBA");
    private static readonly Guid MfMtAudioBitsPerSample = new("F2DEB57F-40FA-4764-AA33-ED4F2D1FF669");
    private static readonly Guid MfPdDuration = new("6C990D33-BB8E-477A-8598-0D5D96FCD888");
    private static readonly Guid MfMediaTypePcmGuid = new("E436EB8A-524F-11CE-9F53-0020AF0BA770");

    private static readonly object StartupLock = new();
    private static bool _mfStarted;

    public static TrackSonicFeatures? DecodeAndExtract(string filePath, long fileSizeBytes, long lastWriteUtcTicks)
    {
        var decoded = DecodeMonoWindow(filePath);
        if (decoded == null) return null;

        return SonicFeatureExtractor.Extract(
            filePath,
            fileSizeBytes,
            lastWriteUtcTicks,
            decoded.Value.Samples,
            decoded.Value.SampleRate);
    }

    public static (float[] Samples, int SampleRate)? DecodeMonoWindow(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        IMFSourceReader? reader = null;
        IMFMediaType? reqType = null;
        IMFMediaType? actualType = null;

        try
        {
            if (!EnsureMfStarted())
                return null;

            int hr = MFCreateSourceReaderFromURL(filePath, IntPtr.Zero, out reader);
            if (hr < 0 || reader == null)
                return null;

            // Ask for uncompressed 16-bit PCM without forcing sample rate so every codec
            // (FLAC/MP3/AAC/M4A/WAV/Opus/WMA) decodes without requiring a resampler MFT.
            hr = MFCreateMediaType(out reqType);
            if (hr < 0 || reqType == null)
                return null;

            reqType.SetGUID(MfMtMajorType, MfMediaTypeAudio);
            reqType.SetGUID(MfMtSubtype, MfAudioFormatPcm);
            reqType.SetUINT32(MfMtAudioBitsPerSample, 16);

            hr = reader.SetCurrentMediaType(MfSourceReaderFirstAudioStream, IntPtr.Zero, reqType);
            if (hr < 0)
                return null;

            hr = reader.GetCurrentMediaType(MfSourceReaderFirstAudioStream, out actualType);
            if (hr < 0 || actualType == null)
                return null;

            int channels = 2;
            int srcRate = 44100;
            if (actualType.GetUINT32(MfMtAudioNumChannels, out uint chVal) >= 0 && chVal > 0 && chVal <= 16)
                channels = (int)chVal;
            if (actualType.GetUINT32(MfMtAudioSamplesPerSecond, out uint srVal) >= 0 && srVal >= 8000 && srVal <= 384000)
                srcRate = (int)srVal;

            // Seek into the meat of longer tracks (~25%) to skip long intros/fade-ins.
            long durationHns = TryGetDurationHns(reader);
            if (durationHns >= 45L * 10_000_000L)
            {
                SeekToHns(reader, durationHns / 4);
            }

            int decimateStep = Math.Max(1, (int)Math.Round(srcRate / (double)TargetSampleRate));
            int outRate = srcRate / decimateStep;
            int maxTargetSamples = outRate * MaxWindowSeconds;
            var samples = new List<float>(Math.Min(maxTargetSamples, outRate * 16));

            double accumMono = 0.0;
            int accumCount = 0;

            while (samples.Count < maxTargetSamples)
            {
                hr = reader.ReadSample(
                    MfSourceReaderFirstAudioStream,
                    0,
                    out _,
                    out uint flags,
                    out _,
                    out IMFSample? sample);

                if (hr < 0)
                    break;

                if (sample != null)
                {
                    IMFMediaBuffer? buffer = null;
                    bool locked = false;
                    try
                    {
                        if (sample.ConvertToContiguousBuffer(out buffer) >= 0 && buffer != null)
                        {
                            if (buffer.Lock(out IntPtr dataPtr, out _, out uint curLen) >= 0)
                            {
                                locked = true;
                                int bytesPerFrame = channels * 2;
                                int frameCount = (int)(curLen / (uint)bytesPerFrame);
                                int shortCount = frameCount * channels;
                                var pcm = new short[shortCount];
                                Marshal.Copy(dataPtr, pcm, 0, shortCount);

                                for (int f = 0; f < frameCount; f++)
                                {
                                    double sum = 0.0;
                                    int baseIdx = f * channels;
                                    for (int c = 0; c < channels; c++)
                                        sum += pcm[baseIdx + c] / 32768.0;

                                    accumMono += sum / channels;
                                    accumCount++;

                                    if (accumCount >= decimateStep)
                                    {
                                        samples.Add((float)(accumMono / accumCount));
                                        accumMono = 0.0;
                                        accumCount = 0;
                                        if (samples.Count >= maxTargetSamples)
                                            break;
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (locked && buffer != null) buffer.Unlock();
                        SafeRelease(buffer);
                        SafeRelease(sample);
                    }
                }

                // MF_SOURCE_READERF_ENDOFSTREAM = 0x2, MF_SOURCE_READERF_ERROR = 0x1
                if ((flags & 0x3) != 0)
                    break;
            }

            return samples.Count >= 512 ? (samples.ToArray(), outRate) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            SafeRelease(actualType);
            SafeRelease(reqType);
            SafeRelease(reader);
        }
    }

    private static bool EnsureMfStarted()
    {
        lock (StartupLock)
        {
            if (_mfStarted) return true;
            try
            {
                int hr = MFStartup(MfVersion, 0);
                _mfStarted = hr >= 0;
                return _mfStarted;
            }
            catch
            {
                return false;
            }
        }
    }

    private static long TryGetDurationHns(IMFSourceReader reader)
    {
        var pv = default(PropVariantLong);
        try
        {
            // MF_SOURCE_READER_MEDIASOURCE = unchecked((int)0xFFFFFFFF)
            int hr = reader.GetPresentationAttribute(unchecked((int)0xFFFFFFFF), MfPdDuration, out pv);
            if (hr >= 0 && (pv.vt == 20 || pv.vt == 21)) // VT_I8 | VT_UI8
                return pv.longValue;
        }
        catch { }
        return 0;
    }

    private static void SeekToHns(IMFSourceReader reader, long posHns)
    {
        try
        {
            var pv = new PropVariantLong { vt = 20 /* VT_I8 */, longValue = posHns };
            reader.SetCurrentPosition(Guid.Empty, ref pv);
        }
        catch { }
    }

    private static void SafeRelease(object? comObj)
    {
        if (comObj != null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariantLong
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long longValue;
    }

    [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(int dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
        [PreserveSig] int SetStreamSelection(int dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
        [PreserveSig] int GetNativeMediaType(int dwStreamIndex, int dwMediaTypeIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int GetCurrentMediaType(int dwStreamIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int SetCurrentMediaType(int dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
        [PreserveSig] int SetCurrentPosition([In] Guid guidTimeFormat, ref PropVariantLong varPosition);
        [PreserveSig] int ReadSample(int dwStreamIndex, int dwControlFlags, out int pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IMFSample? ppSample);
        [PreserveSig] int Flush(int dwStreamIndex);
        [PreserveSig] int GetServiceForStream(int dwStreamIndex, [In] Guid guidService, [In] Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetPresentationAttribute(int dwStreamIndex, [In] Guid guidAttribute, out PropVariantLong pvarAttribute);
    }

    [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        // IMFAttributes (30 methods in exact Windows SDK vtable order)
        [PreserveSig] int GetItem([In] Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] Guid guidKey, IntPtr Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32([In] Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] Guid guidKey, [In] Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem([In] Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] Guid guidKey, [In] Guid guidValue);
        [PreserveSig] int SetString([In] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IntPtr pDest);

        // IMFMediaType
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
        [PreserveSig] int IsCompressedFormat([MarshalAs(UnmanagedType.Bool)] out bool pfCompressed);
        [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
        [PreserveSig] int GetRepresentation([In] Guid guidRepresentation, out IntPtr ppvRepresentation);
        [PreserveSig] int FreeRepresentation([In] Guid guidRepresentation, IntPtr pvRepresentation);
    }

    [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        // IMFAttributes (30 methods)
        [PreserveSig] int GetItem([In] Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] Guid guidKey, IntPtr Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32([In] Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] Guid guidKey, [In] Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem([In] Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] Guid guidKey, [In] Guid guidValue);
        [PreserveSig] int SetString([In] Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IntPtr pDest);

        // IMFSample
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
        [PreserveSig] int CopyToBuffer(IntPtr pBuffer, uint cbMaxLength);
    }

    [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }
}
