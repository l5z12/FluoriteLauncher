using System.Text;

namespace Fluorite.Core.Logging;

/// <summary>
/// Follows a growing UTF-8 log file line by line without splitting partial lines at EOF. Used for file-backed game
/// output so a restarted launcher can reattach and read everything from the beginning.
/// </summary>
public static class FileLogTailer
{
    private const int ReadBufferSize = 16 * 1024;
    private const int MaxLineBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Reads <paramref name="path"/> from byte 0, emitting each complete line to <paramref name="onLine"/> until
    /// <paramref name="processExited"/> is signaled and EOF is reached, or <paramref name="stop"/> is cancelled.
    /// </summary>
    public static void Tail(string path, WaitHandle processExited, Action<string> onLine, int pollIntervalMs = 50, CancellationToken stop = default) =>
        Tail(path, processExited, (line, _) => onLine(line), pollIntervalMs, stop);

    /// <summary>
    /// Like <see cref="Tail(string, WaitHandle, Action{string}, int, CancellationToken)"/>, also reporting whether each
    /// line came from bytes already present when tailing started (<c>isHistorical = true</c>, e.g. on reattach).
    /// </summary>
    public static void Tail(string path, WaitHandle processExited, Action<string, bool> onLine, int pollIntervalMs = 50, CancellationToken stop = default)
    {
        if (!File.Exists(path))
            return;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, ReadBufferSize, FileOptions.SequentialScan);
            var initialLength = stream.Length;
            var buffer = new byte[ReadBufferSize];
            using var pending = new MemoryStream();
            var waits = new[] { processExited, stop.WaitHandle };
            var exitedDrained = false;

            while (!stop.IsCancellationRequested)
            {
                var posBefore = stream.Position;
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    var isHistorical = posBefore < initialLength;
                    ProcessChunk(buffer.AsSpan(0, read), pending, line => onLine(line, isHistorical));
                    exitedDrained = false;
                    continue;
                }

                if (processExited.WaitOne(0))
                {
                    if (exitedDrained)
                        break;
                    // One short pause after exit in case the OS/child buffers are still flushing the last write.
                    exitedDrained = true;
                    if (stop.WaitHandle.WaitOne(20))
                        break;
                    continue;
                }

                if (WaitHandle.WaitAny(waits, pollIntervalMs) == 1)
                    break;
            }

            if (!stop.IsCancellationRequested && pending.Length > 0)
                EmitPending(pending, line => onLine(line, stream.Position <= initialLength));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // File removed or inaccessible while stopping.
        }
    }

    /// <summary>
    /// Reads all lines from a completed output file (shared read, UTF-8). If the file exceeds <paramref name="maxBytes"/>,
    /// keeps the trailing slice (starting after the first newline so no partial line is emitted).
    /// </summary>
    public static IReadOnlyList<string> ReadAllLines(string path, long maxBytes = 32 * 1024 * 1024)
    {
        var lines = new List<string>();
        if (!File.Exists(path))
            return lines;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, ReadBufferSize, FileOptions.SequentialScan);
            var skipFirstPartial = false;
            if (maxBytes > 0 && stream.Length > maxBytes)
            {
                stream.Seek(-maxBytes, SeekOrigin.End);
                skipFirstPartial = true;
            }
            var buffer = new byte[ReadBufferSize];
            using var pending = new MemoryStream();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ProcessChunk(buffer.AsSpan(0, read), pending, line =>
                {
                    if (skipFirstPartial)
                    {
                        skipFirstPartial = false;
                        return;
                    }
                    lines.Add(line);
                });
            }
            if (pending.Length > 0 && !skipFirstPartial)
                EmitPending(pending, lines.Add);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return lines;
    }

    private static void ProcessChunk(ReadOnlySpan<byte> chunk, MemoryStream pending, Action<string> onLine)
    {
        var start = 0;
        for (var i = 0; i < chunk.Length; i++)
        {
            if (chunk[i] != (byte)'\n')
                continue;

            var slice = chunk[start..i];
            if (pending.Length == 0)
            {
                if (slice.Length > 0 && slice[^1] == (byte)'\r')
                    slice = slice[..^1];
                onLine(Utf8.GetString(slice));
            }
            else
            {
                pending.Write(slice);
                EmitPending(pending, onLine);
            }
            start = i + 1;
        }

        if (start < chunk.Length)
        {
            pending.Write(chunk[start..]);
            if (pending.Length >= MaxLineBytes)
                EmitPending(pending, onLine);
        }
    }

    private static void EmitPending(MemoryStream pending, Action<string> onLine)
    {
        var span = pending.GetBuffer().AsSpan(0, (int)pending.Length);
        if (span.Length > 0 && span[^1] == (byte)'\r')
            span = span[..^1];
        onLine(Utf8.GetString(span));
        pending.SetLength(0);
    }
}
