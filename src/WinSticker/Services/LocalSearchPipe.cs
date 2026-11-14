using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using WinSticker.Models;
using static WinSticker.Platform.SearchServiceNativeMethods;

namespace WinSticker.Services;

internal sealed partial class LocalSearchPipe(NamedPipeClientStream pipe) : IDisposable
{
    private const int ProtocolVersion = 5;
    private const string ServiceName = "WinStickerSearch";
    private const string PipeName = "winsticker-search-v5";
    private int _request;

    internal static async Task<LocalSearchPipe?> ConnectAsync(CancellationToken token)
    {
        nint manager = OpenSCManager(null, null, 1);
        if (manager == 0) return null;
        nint service = 0;
        try
        {
            service = OpenService(manager, ServiceName, 0x14); // QUERY_STATUS | START
            if (service == 0 || !ReadServiceStatus(service, out var status)) return null;
            if (status.State == 1 && !StartService(service, 0, 0) && Marshal.GetLastPInvokeError() != 1056)
                return null;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                if (!ReadServiceStatus(service, out status)) return null;
                if (status.State == 4 && status.ProcessId != 0) break;
                if (status.State is not (2 or 4)) return null;
                await Task.Delay(40, token).ConfigureAwait(false);
            }
            if (status.State != 4 || status.ProcessId == 0) return null;

            // FILE_CREATE_PIPE_INSTANCE is deliberately excluded from the access mask.
            var stream = new NamedPipeClientStream(".", PipeName, (PipeAccessRights)0x12019b,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            try
            {
                await stream.ConnectAsync(400, token).ConfigureAwait(false);
                if (!GetNamedPipeServerProcessId(stream.SafePipeHandle, out uint processId) ||
                    !ReadServiceStatus(service, out status) || status.State != 4 || status.ProcessId != processId)
                    throw new IOException("The pipe is not owned by the registered search service.");
                var client = new LocalSearchPipe(stream);
                byte[] hello = await client.ExchangeAsync(1, BitConverter.GetBytes(ProtocolVersion), token).ConfigureAwait(false);
                if (hello.Length != 12 || ReadInt(hello, 0) != ProtocolVersion || (uint)ReadInt(hello, 8) != processId)
                    throw new IOException("Unexpected local search handshake.");
                return client;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        finally
        {
            if (service != 0) CloseServiceHandle(service);
            CloseServiceHandle(manager);
        }
    }

    internal async Task<FileSearchState> IndexStateAsync(CancellationToken token)
    {
        using JsonDocument response = JsonDocument.Parse(await ExchangeAsync(6, [], token).ConfigureAwait(false));
        bool ready = false;
        bool updating = false;
        foreach (JsonElement volume in response.RootElement.EnumerateArray())
        {
            int state = volume.GetProperty("state").GetInt32();
            ready |= state == 1;
            updating |= state is 0 or 2;
        }
        if (updating) return FileSearchState.Updating;
        return ready ? FileSearchState.Ready : FileSearchState.Unavailable;
    }

    internal async Task<ulong> BeginAsync(string query, bool advanced, CancellationToken token)
    {
        string text = query;
        int length = Encoding.UTF8.GetByteCount(text);
        if (length > 4096) throw new ReplyException(5);
        byte[] payload = new byte[32 + length];
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), 1); // case insensitive
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(20), advanced ? 1 : 0);
        Encoding.UTF8.GetBytes(text, payload.AsSpan(32));
        byte[] response = await ExchangeAsync(7, payload, token).ConfigureAwait(false);
        if (response.Length != 16 || BinaryPrimitives.ReadUInt64LittleEndian(response.AsSpan(8)) != 0)
            throw new IOException("Unexpected query reply.");
        return BinaryPrimitives.ReadUInt64LittleEndian(response);
    }

    internal async Task<(List<SearchResultItem> Items, bool HasMore)> ReadPageAsync(ulong result, int offset, int count, string query, CancellationToken token)
    {
        byte[] payload = new byte[20];
        BinaryPrimitives.WriteUInt64LittleEndian(payload, result);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8), (ulong)offset);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16), count);
        return DecodePage(await ExchangeAsync(8, payload, token).ConfigureAwait(false), count, query);
    }

    internal Task FreeAsync(ulong result, CancellationToken token) => ExchangeAsync(9, BitConverter.GetBytes(result), token);

    private static (List<SearchResultItem>, bool) DecodePage(byte[] reply, int count, string query)
    {
        if (reply.Length < 12) throw new IOException("Truncated local search page.");
        int more = ReadInt(reply, 0);
        int rows = ReadInt(reply, 4);
        int blobLength = ReadInt(reply, 8);
        int blobStart = 12 + rows * 56;
        if (more is < 0 or > 1 || rows < 0 || rows > count || (more == 1 && rows != count) ||
            blobLength < 0 || blobLength != reply.Length - blobStart)
            throw new IOException("Invalid local search page.");
        var items = new List<SearchResultItem>(rows);
        for (int i = 0; i < rows; i++)
        {
            ReadOnlySpan<byte> row = reply.AsSpan(12 + i * 56, 56);
            string name = ReadString(reply.AsSpan(blobStart), ReadInt(row, 32), ReadInt(row, 44));
            string parent = ReadString(reply.AsSpan(blobStart), ReadInt(row, 36), ReadInt(row, 48));
            if (!Path.IsPathFullyQualified(parent) || name.Length == 0 || name is "." or ".." || name.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
                throw new IOException("Invalid local file path.");
            long size = BinaryPrimitives.ReadInt64LittleEndian(row[16..]);
            long time = BinaryPrimitives.ReadInt64LittleEndian(row[24..]);
            DateTimeOffset? modified = time is > 0 and <= 2650467743999999999L ? DateTimeOffset.FromFileTime(time) : null;
            items.Add(LocalFileSearchService.CreateResult(Path.Combine(parent, name), (ReadInt(row, 40) & 1) != 0, size >= 0 ? size : null, modified, query));
        }
        return (items, more != 0);
    }

    private async Task<byte[]> ExchangeAsync(ushort opcode, byte[] payload, CancellationToken token)
    {
        int request = unchecked(++_request);
        byte[] frame = new byte[16 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), request);
        payload.CopyTo(frame, 16);
        await pipe.WriteAsync(frame, token).ConfigureAwait(false);
        byte[] header = new byte[16];
        await pipe.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = ReadInt(header, 0);
        if (length is < 0 or > 16_777_216 || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4)) != opcode ||
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) != 1 || ReadInt(header, 8) != request)
            throw new IOException("Invalid local search response frame.");
        byte[] body = new byte[length];
        await pipe.ReadExactlyAsync(body, token).ConfigureAwait(false);
        int status = ReadInt(header, 12);
        if (status != 0) throw new ReplyException(status);
        return body;
    }

    private static int ReadInt(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    // Windows permits unpaired UTF-16 surrogates in filenames. WTF-8 preserves them.
    private static string ReadString(ReadOnlySpan<byte> blob, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > blob.Length - length) throw new IOException("Invalid local search string.");
        ReadOnlySpan<byte> data = blob.Slice(offset, length);
        var result = new StringBuilder(length);
        int start = 0;
        for (int i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] != 0xed || data[i + 1] is < 0xa0 or > 0xbf || (data[i + 2] & 0xc0) != 0x80) continue;
            result.Append(Encoding.UTF8.GetString(data[start..i]));
            result.Append((char)(0xd000 | ((data[i + 1] & 0x3f) << 6) | (data[i + 2] & 0x3f)));
            start = i + 3;
            i += 2;
        }
        result.Append(Encoding.UTF8.GetString(data[start..]));
        return result.ToString();
    }

    public void Dispose() => pipe.Dispose();

    internal sealed class ReplyException(int status) : IOException($"Local search status {status}.")
    {
        internal int Status { get; } = status;
    }

}
