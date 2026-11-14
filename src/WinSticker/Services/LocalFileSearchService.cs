using System.Runtime.InteropServices;
using WinSticker.Models;

namespace WinSticker.Services;

internal sealed record SearchFileQueryPage(IReadOnlyList<SearchResultItem> Items, int TotalMatchedCount, int NextOffset, bool Reset = false)
{
    internal static SearchFileQueryPage Empty { get; } = new([], 0, 0);
}

/// <summary>Owns the current file query and switches between the installed service and the user index.</summary>
public sealed class LocalFileSearchService(SettingsService settings) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LocalSearchPipe? _pipe;
    private string? _query;
    private ulong _result;
    private int _offset;
    private bool _advanced;
    private int _state;
    private bool _disposed;

    public FileSearchState State => (FileSearchState)Volatile.Read(ref _state);

    internal async Task<SearchFileQueryPage> SearchPageAsync(string query, int offset, int count, CancellationToken cancellationToken)
    {
        query = query.Trim();
        if (query.Length == 0 || !settings.Settings.Search.SearchFilesEnabled || _disposed)
        {
            if (!settings.Settings.Search.SearchFilesEnabled) SetState(FileSearchState.Unknown);
            return SearchFileQueryPage.Empty;
        }

        if (query.Length > 4096 || query.Contains('\0'))
        {
            SetState(FileSearchState.InvalidQuery);
            return SearchFileQueryPage.Empty;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool advanced = settings.Settings.Search.SearchAdvancedSyntaxEnabled;
#if !WINSTICKER_STORE
            if (offset == 0 || _pipe is not null)
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                budget.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    LocalSearchPipe? pipe = _pipe;
                    if (pipe is null)
                    {
                        pipe = await LocalSearchPipe.ConnectAsync(budget.Token).ConfigureAwait(false);
                        if (cancellationToken.IsCancellationRequested) pipe?.Dispose();
                        cancellationToken.ThrowIfCancellationRequested();
                        _pipe = pipe;
                    }
                    if (pipe is not null)
                    {
                        bool reset = offset > 0 && (_query != query || _advanced != advanced || _offset != offset);
                        if (reset) offset = 0;
                        try
                        {
                            var page = await ReadPipePageAsync(pipe, query, advanced, offset, count, budget.Token).ConfigureAwait(false);
                            return page with { Reset = reset };
                        }
                        catch (LocalSearchPipe.ReplyException exception) when (exception.Status == 2)
                        {
                            var page = await ReadPipePageAsync(pipe, query, advanced, 0, count, budget.Token).ConfigureAwait(false);
                            return page with { Reset = true };
                        }
                    }
                }
                catch (LocalSearchPipe.ReplyException exception) when (exception.Status == 5)
                {
                    SetState(FileSearchState.InvalidQuery);
                    return SearchFileQueryPage.Empty with { Reset = true };
                }
                catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
                {
                    CloseSession();
                    cancellationToken.ThrowIfCancellationRequested();
                    App.Log($"[FileSearch] Local index unavailable ({exception.GetType().Name}).");
                    if (offset > 0)
                    {
                        var page = await SearchWindowsAsync(query, advanced, 0, count, cancellationToken).ConfigureAwait(false);
                        return page with { Reset = true };
                    }
                }
            }
#endif
            bool sourceChanged = offset > 0 && State is FileSearchState.Ready or FileSearchState.Updating;
            var windowsPage = await SearchWindowsAsync(query, advanced, sourceChanged ? 0 : offset, count, cancellationToken).ConfigureAwait(false);
            return windowsPage with { Reset = sourceChanged };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SearchFileQueryPage> ReadPipePageAsync(LocalSearchPipe pipe, string query, bool advanced, int offset, int count, CancellationToken token)
    {
        if (offset == 0)
        {
            if (_result != 0) await pipe.FreeAsync(_result, token).ConfigureAwait(false);
            _result = 0;
            SetState(await pipe.IndexStateAsync(token).ConfigureAwait(false));
            _result = await pipe.BeginAsync(query, advanced, token).ConfigureAwait(false);
            _query = query;
            _advanced = advanced;
        }
        var items = new List<SearchResultItem>(count);
        bool more = true;
        while (more && items.Count < count)
        {
            var page = await pipe.ReadPageAsync(_result, offset + items.Count, Math.Min(64, count - items.Count), query, token).ConfigureAwait(false);
            items.AddRange(page.Items);
            more = page.HasMore;
        }
        _offset = checked(offset + items.Count);
        return new(items, checked(_offset + (more ? 1 : 0)), _offset);
    }

    private async Task<SearchFileQueryPage> SearchWindowsAsync(string query, bool advanced, int offset, int count, CancellationToken token)
    {
        if (advanced)
        {
            SetState(FileSearchState.AdvancedUnavailable);
            return SearchFileQueryPage.Empty;
        }
        try
        {
            var page = await Task.Run(() => WindowsIndexedFileSearch.Search(query, offset, count, token), token).ConfigureAwait(false);
            SetState(FileSearchState.WindowsIndex);
            return page;
        }
        catch (Exception ex) when (ex is COMException or InvalidDataException)
        {
            SetState(FileSearchState.Unavailable);
            App.Log($"[FileSearch] Windows Search failed (0x{ex.HResult:X8}).");
            return SearchFileQueryPage.Empty;
        }
    }

    private void SetState(FileSearchState state) => Volatile.Write(ref _state, (int)state);

    internal void CloseSession()
    {
        Interlocked.Exchange(ref _pipe, null)?.Dispose();
        _result = 0;
        _query = null;
        _offset = 0;
    }

    public void Dispose()
    {
        _disposed = true;
        CloseSession();
    }

    internal static SearchResultItem CreateResult(string path, bool directory, long? size, DateTimeOffset? modified, string query)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string stem = Path.GetFileNameWithoutExtension(name);
        double score = name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 100
            : stem.Equals(query, StringComparison.OrdinalIgnoreCase) ? 90
            : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 80
            : name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 50 : 10;
        return new SearchResultItem
        {
            Kind = directory ? SearchResultKind.Folder : SearchResultKind.File,
            Title = name,
            Subtitle = Path.GetDirectoryName(path),
            DetailPath = path,
            FileSize = directory ? null : size,
            ModifiedAt = modified,
            RelevanceScore = score
        };
    }
}
