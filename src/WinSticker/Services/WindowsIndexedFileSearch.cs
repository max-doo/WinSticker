using System.Runtime.InteropServices;
using WinSticker.Models;
using WinSticker.Platform;

namespace WinSticker.Services;

/// <summary>Queries the current user's Windows Search catalog in JIT and Native AOT builds.</summary>
internal static unsafe class WindowsIndexedFileSearch
{
    private const string Connection = "Provider=Search.CollatorDSO.1;Extended Properties=\"Application=Windows\"";
    private static readonly Guid RecordsetClass = new("00000535-0000-0010-8000-00AA006D2EA4");
    private static readonly Guid DispatchId = new("00020400-0000-0000-C000-000000000046");

    internal static SearchFileQueryPage Search(string query, int offset, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string literal = string.Concat(query.Select(character => character switch
        {
            '\'' => "''",
            '%' => "[%]",
            '_' => "[_]",
            '[' => "[[]",
            _ => character.ToString()
        }));
        string sql = FormattableString.Invariant($"SELECT System.ItemUrl, System.Size, System.DateModified FROM SystemIndex WHERE SCOPE='file:' AND System.FileName LIKE '%{literal}%' ORDER BY System.FileName, System.ItemUrl");
        Marshal.ThrowExceptionForHR(Ole32NativeMethods.CoInitializeEx(0, 0));
        try
        {
            Marshal.ThrowExceptionForHR(Ole32NativeMethods.CoCreateInstance(in RecordsetClass, 0, 1, in DispatchId, out nint instance));
            using var recordset = new Dispatch(instance);
            // IDispatch takes arguments in reverse order. ADO constants are
            // adCmdText, adLockReadOnly and adOpenForwardOnly respectively.
            using var connection = Variant.Text(Connection);
            using var statement = Variant.Text(sql);
            using var ignored = recordset.Call("Open", 1, [Variant.Integer(1), Variant.Integer(1), Variant.Integer(0), connection, statement]);
            int eof = recordset.Member("EOF");
            int moveNext = recordset.Member("MoveNext");
            using var fields = recordset.Call("Fields", 2).TakeDispatch();
            int item = fields.Member("Item");
            using var urlField = fields.Call(item, 2, [Variant.Integer(0)]).TakeDispatch();
            using var sizeField = fields.Call(item, 2, [Variant.Integer(1)]).TakeDispatch();
            using var dateField = fields.Call(item, 2, [Variant.Integer(2)]).TakeDispatch();
            int value = urlField.Member("Value");
            var rows = new List<SearchResultItem>(count);
            int position = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var end = recordset.Call(eof, 2);
                if (end.Boolean) break;
                using var url = urlField.Call(value, 2);
                if (TryGetLocalPath(url.String, out string path))
                {
                    bool directory = Directory.Exists(path);
                    if (directory || File.Exists(path))
                    {
                        if (position >= offset)
                        {
                            if (rows.Count == count) return new(rows, position + 1, position);
                            using var size = sizeField.Call(value, 2);
                            using var date = dateField.Call(value, 2);
                            rows.Add(LocalFileSearchService.CreateResult(path, directory, size.Number, date.Date, query));
                        }
                        position++;
                    }
                }
                using var moved = recordset.Call(moveNext, 1);
            }
            return new(rows, position, position);
        }
        finally
        {
            Ole32NativeMethods.CoUninitialize();
        }
    }

    private static bool TryGetLocalPath(string? url, out string path)
    {
        path = string.Empty;
        if (url is null || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return false;
        string relative = url[5..];
        if (relative.StartsWith("///", StringComparison.Ordinal)) relative = relative[3..];
        if (relative.Length < 4 || !char.IsAsciiLetter(relative[0]) || relative[1] != ':' || relative[2] is not ('/' or '\\'))
            return false;
        path = relative.Replace('/', '\\');
        return path.IndexOf('\0') < 0;
    }

    private sealed class Dispatch(nint instance) : IDisposable
    {
        public int Member(string name)
        {
            Guid iid = default;
            int id;
            fixed (char* text = name)
            {
                char* argument = text;
                var getIds = (delegate* unmanaged[Stdcall]<nint, Guid*, char**, uint, uint, int*, int>)(*(nint**)instance)[5];
                Marshal.ThrowExceptionForHR(getIds(instance, &iid, &argument, 1, 0, &id));
            }
            return id;
        }

        public Variant Call(string member, ushort flags, Span<Variant> arguments = default) => Call(Member(member), flags, arguments);

        public Variant Call(int member, ushort flags, Span<Variant> arguments = default)
        {
            Guid iid = default;
            Variant result = default;
            fixed (Variant* data = arguments)
            {
                var parameters = new DispatchParameters { Arguments = data, Count = (uint)arguments.Length };
                var invoke = (delegate* unmanaged[Stdcall]<nint, int, Guid*, uint, ushort, DispatchParameters*, Variant*, nint, nint, int>)(*(nint**)instance)[6];
                int hr = invoke(instance, member, &iid, 0, flags, &parameters, &result, 0, 0);
                if (hr < 0)
                {
                    result.Dispose();
                    Marshal.ThrowExceptionForHR(hr);
                }
            }
            return result;
        }

        public void Dispose() => ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)instance)[2])(instance);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatchParameters
    {
        public Variant* Arguments;
        public nint NamedArguments;
        public uint Count;
        public uint NamedCount;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant : IDisposable
    {
        [FieldOffset(0)] private ushort _type;
        [FieldOffset(8)] private nint _pointer;
        [FieldOffset(8)] private long _long;
        [FieldOffset(8)] private double _double;
        public static Variant Text(string value) => new() { _type = 8, _pointer = Marshal.StringToBSTR(value) };
        public static Variant Integer(int value) => new() { _type = 3, _long = value };
        public readonly string? String => _type == 8 && _pointer != 0 ? Marshal.PtrToStringBSTR(_pointer) : null;
        public readonly bool Boolean => _type == 11 && (short)_long != 0;
        public readonly long? Number => _type switch { 3 => (int)_long, 19 => (uint)_long, 20 or 21 when _long >= 0 => _long, _ => null };
        public readonly DateTimeOffset? Date => _type == 7 ? new(DateTime.SpecifyKind(DateTime.FromOADate(_double), DateTimeKind.Utc)) : null;

        public Dispatch TakeDispatch()
        {
            if (_type != 9 || _pointer == 0)
            {
                Dispose();
                throw new InvalidDataException("Windows Search returned an unexpected COM object.");
            }
            var value = new Dispatch(_pointer);
            this = default;
            return value;
        }

        public void Dispose()
        {
            fixed (Variant* value = &this) Ole32NativeMethods.VariantClear((nint)value);
        }
    }

}
