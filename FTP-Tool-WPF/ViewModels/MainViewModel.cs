using FTP_Tool.Services;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;

namespace FTP_Tool.ViewModels
{
    /// <summary>
    /// Lightweight ViewModel: exposes status properties and provides a small
    /// file-list cache with bounded size + TTL eviction.
    /// </summary>
    /// <remarks>
    /// Cache changes vs. previous version:
    /// <list type="bullet">
    ///   <item>Bounded capacity (default 32 entries) — LRU-ish eviction when full
    ///     so the cache cannot grow without bound over a long-running session.</item>
    ///   <item>Expired entries are removed on read instead of lingering until
    ///     they are overwritten.</item>
    ///   <item>Cache key no longer pretends to be unique per-credential; the
    ///     username is included for grouping only and the caller is expected to
    ///     invalidate the cache when credentials change. (Including the password
    ///     in the key would be a security smell.)</item>
    /// </list>
    /// </remarks>
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private const int MaxCacheEntries = 32;

        private readonly FtpService _ftpService;
        private readonly ConcurrentDictionary<string, (string[] Files, DateTime LoadedAt)> _cache = new();

        public MainViewModel(FtpService ftpService)
        {
            _ftpService = ftpService ?? throw new ArgumentNullException(nameof(ftpService));
        }

        // Simple status properties for binding
        private string _statusText = "Ready";
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private string _lastCheck = "-";
        public string LastCheck
        {
            get => _lastCheck;
            set => SetProperty(ref _lastCheck, value);
        }

        private string _lastError = "-";
        public string LastError
        {
            get => _lastError;
            set => SetProperty(ref _lastError, value);
        }

        private int _downloadedCount;
        public int DownloadedCount
        {
            get => _downloadedCount;
            set => SetProperty(ref _downloadedCount, value);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (!Equals(field, value))
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }

        // Get cached file list; cache TTL in seconds
        public async Task<string[]> GetCachedFileListAsync(string host, int port, NetworkCredential creds, string remoteFolder, int ttlSeconds, CancellationToken token)
        {
            var key = GetCacheKey(host, port, creds, remoteFolder);

            if (_cache.TryGetValue(key, out var entry))
            {
                if ((DateTime.UtcNow - entry.LoadedAt).TotalSeconds < ttlSeconds)
                {
                    return entry.Files;
                }
                // Expired — drop the stale entry.
                _cache.TryRemove(key, out _);
            }

            var files = await _ftpService.ListFilesAsync(host, port, creds, remoteFolder, token).ConfigureAwait(false);
            _cache[key] = (files, DateTime.UtcNow);

            // Bound the cache size.
            if (_cache.Count > MaxCacheEntries)
            {
                // Evict the oldest by LoadedAt. Cheap enough for 32 entries.
                var oldest = _cache.OrderBy(kv => kv.Value.LoadedAt).First();
                _cache.TryRemove(oldest.Key, out _);
            }
            return files;
        }

        public void InvalidateCache(string host, int port, NetworkCredential creds, string remoteFolder)
        {
            var key = GetCacheKey(host, port, creds, remoteFolder);
            _cache.TryRemove(key, out _);
        }

        public void ClearCache() => _cache.Clear();

        private static string GetCacheKey(string host, int port, NetworkCredential creds, string remoteFolder)
        {
            return string.Concat(host ?? string.Empty, ":", port.ToString(), "|", creds?.UserName ?? string.Empty, "|", remoteFolder ?? string.Empty).ToLowerInvariant();
        }

        public void Dispose()
        {
            ClearCache();
        }
    }
}
