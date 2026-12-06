using System.Reflection;
using System.Runtime.InteropServices;
using KerkenezMusic.Core.Native;

namespace KerkenezMusic.Daemon;

public static class NativeIconLoader
{
    public static IntPtr LoadEmbeddedIcon(string resourceSuffix, int desiredSize = 32)
    {
        var asm = typeof(KerkenezMusic.Core.AppPaths).Assembly;
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase));
        if (resName == null) return IntPtr.Zero;

        using var stream = asm.GetManifestResourceStream(resName);
        if (stream == null) return IntPtr.Zero;

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return LoadFromIcoBytes(ms.ToArray(), desiredSize);
    }

    public static IntPtr LoadFromIcoBytes(byte[] icoBytes, int desiredSize = 32)
    {
        if (icoBytes.Length < 22) return IntPtr.Zero;

        ushort reserved = BitConverter.ToUInt16(icoBytes, 0);
        ushort type = BitConverter.ToUInt16(icoBytes, 2);
        ushort count = BitConverter.ToUInt16(icoBytes, 4);
        if (reserved != 0 || type != 1 || count == 0) return IntPtr.Zero;

        int bestIdx = -1;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < count; i++)
        {
            int entryOffset = 6 + i * 16;
            if (entryOffset + 16 > icoBytes.Length) break;

            int w = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
            int diff = Math.Abs(w - desiredSize);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }

        if (bestIdx < 0) return IntPtr.Zero;

        int off = 6 + bestIdx * 16;
        int bytesInRes = BitConverter.ToInt32(icoBytes, off + 8);
        int imageOffset = BitConverter.ToInt32(icoBytes, off + 12);
        if (imageOffset < 0 || bytesInRes <= 0 || imageOffset + bytesInRes > icoBytes.Length)
            return IntPtr.Zero;

        byte[] frame = new byte[bytesInRes];
        Buffer.BlockCopy(icoBytes, imageOffset, frame, 0, bytesInRes);

        return Win32Methods.CreateIconFromResourceEx(
            frame,
            (uint)frame.Length,
            fIcon: true,
            dwVer: 0x00030000,
            cxDesired: desiredSize,
            cyDesired: desiredSize,
            flags: 0);
    }
}
