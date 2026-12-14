using System.Buffers.Binary;

namespace Fluorite.Core;

/// <summary>
/// Packs PNG-compressed frames into a Windows <c>.ico</c> file (Vista+ PNG-in-ICO format, the same format
/// <c>AppIcon.ico</c> uses) and computes centered aspect-fit rectangles for non-square source images.
/// </summary>
public static class IcoEncoder
{
    /// <summary>Standard square icon sizes embedded in generated shortcut icons.</summary>
    public static ReadOnlySpan<int> StandardSizes => [16, 32, 48, 64, 256];

    /// <summary>True when <paramref name="bytes"/> starts with a valid ICO header (type 1, at least one image).</summary>
    public static bool IsIco(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 22
        && BinaryPrimitives.ReadUInt16LittleEndian(bytes) == 0
        && BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) > 0;

    /// <summary>
    /// Computes the centered, aspect-preserving rectangle for fitting a <paramref name="srcWidth"/> ×
    /// <paramref name="srcHeight"/> image into a <paramref name="targetSize"/> × <paramref name="targetSize"/> square.
    /// </summary>
    public static (int X, int Y, int Width, int Height) ComputeFitRect(int srcWidth, int srcHeight, int targetSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetSize);

        int width, height;
        if (srcWidth >= srcHeight)
        {
            width = targetSize;
            height = Math.Clamp((int)Math.Round((double)srcHeight * targetSize / srcWidth), 1, targetSize);
        }
        else
        {
            height = targetSize;
            width = Math.Clamp((int)Math.Round((double)srcWidth * targetSize / srcHeight), 1, targetSize);
        }
        return ((targetSize - width) / 2, (targetSize - height) / 2, width, height);
    }

    /// <summary>Packs one or more square PNG frames (each 1–256 px) into a single <c>.ico</c> byte array.</summary>
    public static byte[] PackPngFrames(IReadOnlyList<(int Size, byte[] PngBytes)> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0 || frames.Count > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(frames), "ICO must contain between 1 and 65535 frames.");

        var headerSize = 6 + (16 * frames.Count);
        var totalSize = headerSize;
        foreach (var (size, png) in frames)
        {
            if (size is < 1 or > 256)
                throw new ArgumentOutOfRangeException(nameof(frames), $"Icon frame size {size} must be between 1 and 256.");
            if (png is not { Length: > 0 })
                throw new ArgumentException("Icon frame PNG payload must not be empty.", nameof(frames));
            totalSize = checked(totalSize + png.Length);
        }

        var output = new byte[totalSize];
        var span = output.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[0..], 0); // Reserved
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], 1); // Type: Icon
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], (ushort)frames.Count);

        var entryOffset = 6;
        var dataOffset = headerSize;
        foreach (var (size, png) in frames)
        {
            var dim = size == 256 ? (byte)0 : (byte)size;
            span[entryOffset] = dim;                                                      // bWidth
            span[entryOffset + 1] = dim;                                                  // bHeight
            span[entryOffset + 2] = 0;                                                    // bColorCount
            span[entryOffset + 3] = 0;                                                    // bReserved
            BinaryPrimitives.WriteUInt16LittleEndian(span[(entryOffset + 4)..], 1);       // wPlanes
            BinaryPrimitives.WriteUInt16LittleEndian(span[(entryOffset + 6)..], 32);      // wBitCount
            BinaryPrimitives.WriteUInt32LittleEndian(span[(entryOffset + 8)..], (uint)png.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(entryOffset + 12)..], (uint)dataOffset);
            png.CopyTo(span[dataOffset..]);
            entryOffset += 16;
            dataOffset += png.Length;
        }
        return output;
    }
}
