using FTP_Tool.Models;
using System.IO;
using System.Text.Json;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Loads and persists <see cref="AppSettings"/> as JSON.
    /// </summary>
    /// <remarks>
    /// Saves are serialized through a semaphore (concurrent fire-and-forget
    /// saves from UI handlers will not interleave) and are atomic: the file
    /// is written to a <c>.tmp</c> sibling first and then renamed into place.
    /// This prevents the "corrupted settings JSON" class of bugs that the
    /// previous <see cref="File.WriteAllTextAsync(string, string)"/> implementation
    /// was vulnerable to (process crash mid-write → settings.json truncated →
    /// load returns a default <see cref="AppSettings"/> on next launch, losing
    /// all user configuration silently).
    /// </remarks>
    public class SettingsService : IDisposable
    {
        private readonly string _path;
        private readonly SemaphoreSlim _saveLock = new(1, 1);
        private bool _disposed;

        private static readonly JsonSerializerOptions s_loadOptions = new() { PropertyNameCaseInsensitive = true };
        private static readonly JsonSerializerOptions s_saveOptions = new() { WriteIndented = true };

        public SettingsService(string filePath)
        {
            _path = filePath;
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir); // idempotent
        }

        public async Task<AppSettings> LoadAsync()
        {
            if (!File.Exists(_path)) return new AppSettings();

            try
            {
                var s = await File.ReadAllTextAsync(_path).ConfigureAwait(false);
                var settings = JsonSerializer.Deserialize<AppSettings>(s, s_loadOptions);
                if (settings == null) return new AppSettings();

                // Light-weight forward-compatible migration: any new fields default
                // sensibly because they are initialized in the AppSettings ctor and
                // System.Text.Json only overwrites properties present in the JSON.
                return settings;
            }
            catch (Exception ex)
            {
                // Don't silently destroy the corrupted file — back it up so the
                // user can recover credentials/hosts/etc.
                try
                {
                    var backup = _path + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                    if (File.Exists(_path)) File.Copy(_path, backup, overwrite: true);
                    System.Diagnostics.Trace.TraceError($"Settings file '{_path}' could not be parsed: {ex.Message}. Backed up to '{backup}'.");
                }
                catch
                {
                    // Best-effort backup; don't mask the original parse error.
                }
                return new AppSettings();
            }
        }

        public async Task SaveAsync(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            await _saveLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var s = JsonSerializer.Serialize(settings, s_saveOptions);
                var tmpPath = _path + ".tmp";

                // Write to a temp file first...
                await File.WriteAllTextAsync(tmpPath, s).ConfigureAwait(false);

                // ...then atomically replace the destination. File.Replace is
                // preferred when the destination already exists because it is
                // atomic on NTFS, but it requires a backup path. Simpler:
                // File.Move with overwrite is atomic enough on Windows for our
                // purposes (the temp file lives in the same volume).
                if (File.Exists(_path))
                    File.Replace(tmpPath, _path, destinationBackupFileName: null);
                else
                    File.Move(tmpPath, _path);
            }
            finally
            {
                _saveLock.Release();
            }
        }

        /// <summary>
        /// Disposes the internal save-lock semaphore. CA1001 compliance.
        /// Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _saveLock.Dispose(); } catch { }
            GC.SuppressFinalize(this);
        }
    }
}
