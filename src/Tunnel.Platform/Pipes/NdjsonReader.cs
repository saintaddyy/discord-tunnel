using System.Text;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// Reads UTF-8, <c>\n</c>-terminated lines (a trailing <c>\r</c> is stripped). Returns null at end of stream; an unterminated
/// last line is dropped. Throws <see cref="InvalidDataException"/> as soon as a line is longer than <c>maxLineBytes</c>
/// (without its <c>\n</c>), so a client cannot make the service buffer without bound. Not thread-safe: one reader per stream.
/// </summary>
public sealed class NdjsonReader(Stream s, int maxLineBytes = 65536)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private byte[] buffer = new byte[Math.Min(4096, maxLineBytes + 1)];
    private int start;
    private int end;
    private int scanned;   // bytes after start already known not to be '\n'

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var nl = Array.IndexOf(buffer, (byte)'\n', start + scanned, end - start - scanned);
            if (nl >= 0)
            {
                var len = nl - start;
                if (len > maxLineBytes)
                    throw new InvalidDataException($"Line longer than {maxLineBytes} bytes");
                var textLen = len > 0 && buffer[nl - 1] == (byte)'\r' ? len - 1 : len;
                var line = Utf8.GetString(buffer, start, textLen);
                start = nl + 1;
                scanned = 0;
                return line;
            }

            scanned = end - start;
            if (scanned > maxLineBytes)
                throw new InvalidDataException($"Line longer than {maxLineBytes} bytes");

            MakeRoom();
            var n = await s.ReadAsync(buffer.AsMemory(end), ct).ConfigureAwait(false);
            if (n == 0)
                return null;
            end += n;
        }
    }

    private void MakeRoom()
    {
        if (end < buffer.Length)
            return;
        var pending = end - start;
        if (start > 0)
        {
            Buffer.BlockCopy(buffer, start, buffer, 0, pending);
            start = 0;
            end = pending;
            if (end < buffer.Length)
                return;
        }
        // pending fills the whole buffer and is at most maxLineBytes: grow (max line + '\n' + one spare byte to detect overflow)
        var size = (int)Math.Max(buffer.Length + 1L, Math.Min(buffer.Length * 2L, maxLineBytes + 2L));
        var bigger = new byte[size];
        Buffer.BlockCopy(buffer, 0, bigger, 0, end);
        buffer = bigger;
    }
}
