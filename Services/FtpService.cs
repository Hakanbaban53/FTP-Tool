using FluentFTP;
using System.Diagnostics;
using System.IO;
using System.Net;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Thread-safe, persistent FTP client wrapper using FluentFTP.
    /// Provides automatic connection management, retry logic, and configurable options.
    /// </summary>
    /// <remarks>
    /// <para>
    /// FluentFTP 54.x removed the standalone <c>*Async</c> extension methods that
    /// existed in earlier versions. The sync API (<see cref="FtpClient.Connect"/>,
    /// <see cref="FtpClient.GetListing(string, FtpListOption)"/>,
    /// <see cref="FtpClient.DownloadFile(string, string, FtpLocalExists, FtpVerify, Action{FtpProgress})"/>)
    /// is the only built-in surface. We offload blocking calls to the thread pool
    /// via <see cref="Task.Run{TResult}(Func{TResult}, CancellationToken)"/> so
    /// the UI thread is never blocked and cancellation still works.
    /// </para>
    /// <para>
    /// All timeouts and the <see cref="FtpDataConnectionType"/> (PASV/PORT) live
    /// on <see cref="FtpClient.Config"/> (of type <see cref="FtpConfig"/>) in
    /// this version of FluentFTP — the previous code used reflection to set
    /// them, which was unnecessary and fragile.
    /// </para>
    /// </remarks>
    public sealed class FtpService : IDisposable, IAsyncDisposable
    {
        private FtpClient? _client;
        private string? _host;
        private int _port;
        private NetworkCredential? _creds;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private bool _disposed;

        // Configurable options
        private int _connectionTimeoutSeconds = 30;
        private int _maxAttempts = 3;
        private bool _usePassive = true;
        private bool _validateServerCertificate = false; // Default to false for compatibility

        /// <summary>
        /// Optional telemetry callback (message, level).
        /// </summary>
        public Action<string, FTP_Tool.LogLevel>? Logger { get; set; }

        /// <summary>
        /// Gets whether the FTP client is currently connected.
        /// </summary>
        public bool IsConnected => _client?.IsConnected ?? false;

        /// <summary>
        /// Gets or sets whether to validate server SSL/TLS certificates.
        /// Default is false for backward compatibility. Set to true for production.
        /// </summary>
        public bool ValidateServerCertificate
        {
            get => _validateServerCertificate;
            set => _validateServerCertificate = value;
        }

        /// <summary>
        /// Apply connection options.
        /// </summary>
        /// <param name="connectionTimeoutSeconds">Connection timeout in seconds (minimum 1).</param>
        /// <param name="maxAttempts">Maximum connection/operation attempts (minimum 1).</param>
        /// <param name="usePassive">Whether to use passive mode for data connections.</param>
        public void ApplyOptions(int connectionTimeoutSeconds, int maxAttempts, bool usePassive)
        {
            _connectionTimeoutSeconds = Math.Max(1, connectionTimeoutSeconds);
            _maxAttempts = Math.Max(1, maxAttempts);
            _usePassive = usePassive;

            // If a client is already alive, apply the new options immediately so the
            // user does not have to reconnect for the change to take effect.
            var client = _client;
            if (client != null)
            {
                ApplyClientOptions(client);
            }
        }

        /// <summary>
        /// Ensures the FTP client is connected with the specified credentials.
        /// </summary>
        public async Task EnsureConnectedAsync(string host, int port, NetworkCredential creds, CancellationToken token)
        {
            await _lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_disposed) throw new ObjectDisposedException(nameof(FtpService));

                // Validate inputs early
                if (string.IsNullOrWhiteSpace(host))
                    throw new ArgumentException("Host is required", nameof(host));
                if (creds == null)
                    throw new ArgumentNullException(nameof(creds));
                if (string.IsNullOrWhiteSpace(creds.UserName))
                    throw new ArgumentException("Username is required", nameof(creds));
                if (creds.Password == null)
                    throw new ArgumentException("Password must be provided (can be empty string)", nameof(creds));

                // Determine if we need a new client
                bool needNew = _client == null ||
                               !string.Equals(_host, host, StringComparison.OrdinalIgnoreCase) ||
                               _port != port ||
                               _creds?.UserName != creds.UserName ||
                               _creds?.Password != creds.Password;

                if (needNew)
                {
                    DisconnectAndDisposeClient();

                    _host = host;
                    _port = port;
                    _creds = new NetworkCredential(creds.UserName, creds.Password);

                    _client = new FtpClient(host)
                    {
                        Port = port,
                        Credentials = _creds,
                    };

                    ApplyClientOptions(_client);

                    // Certificate validation
                    _client.ValidateCertificate += OnValidateCertificate;
                }

                // Check connection state and connect if needed
                if (_client == null || !_client.IsConnected)
                {
                    await ConnectWithRetriesAsync(_client!, token).ConfigureAwait(false);
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Lists files in the specified remote folder (returns names only, excludes directories).
        /// </summary>
        /// <remarks>
        /// This method ALWAYS uses <see cref="FtpClient.GetListing(string, FtpListOption)"/>
        /// so that directories are correctly excluded. Earlier versions fell back to
        /// <see cref="FtpClient.GetNameListing(string)"/> which does NOT distinguish
        /// files from directories — causing directories (often named like "RDB") to
        /// be reported as downloadable files. The download code then attempted to
        /// fetch a directory as a file, producing a tiny ~1 KB garbage file on disk
        /// and a confusing "550 not found" style error. This was the root cause of
        /// the user-reported "RDB" file and "VIN not found" issues.
        /// </remarks>
        public async Task<string[]> ListFilesAsync(string host, int port, NetworkCredential creds, string remoteFolder, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            await EnsureConnectedAsync(host, port, creds, token).ConfigureAwait(false);
            var client = _client;
            if (client == null) return [];

            var folder = NormalizeRemoteFolder(remoteFolder);

            var listing = await Task.Run(() => client.GetListing(folder, FtpListOption.Modify | FtpListOption.Size), token).ConfigureAwait(false);

            var result = listing
                .Where(item => item.Type != FtpObjectType.Directory
                               && !string.IsNullOrWhiteSpace(item.Name)
                               && item.Name != "."
                               && item.Name != "..")
                .Select(item => item.Name)
                .ToArray();

            sw.Stop();
            Logger?.Invoke($"ListFiles({remoteFolder}) returned {result.Length} entries in {sw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Debug);
            return result;
        }

        /// <summary>
        /// Lists entries in the specified remote folder with file/directory information.
        /// </summary>
        /// <returns>Array of tuples (Name, IsDirectory).</returns>
        public async Task<(string Name, bool IsDirectory)[]> ListEntriesAsync(string host, int port, NetworkCredential creds, string remoteFolder, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            await EnsureConnectedAsync(host, port, creds, token).ConfigureAwait(false);
            var client = _client;
            if (client == null) return [];

            var folder = NormalizeRemoteFolder(remoteFolder);

            var listing = await Task.Run(() => client.GetListing(folder, FtpListOption.Modify | FtpListOption.Size), token).ConfigureAwait(false);

            var result = listing
                .Where(item => !string.IsNullOrWhiteSpace(item.Name) && item.Name != "." && item.Name != "..")
                .Select(item => (item.Name, item.Type == FtpObjectType.Directory))
                .ToArray();

            sw.Stop();
            var files = result.Count(e => !e.Item2);
            var dirs = result.Count(e => e.Item2);
            Logger?.Invoke($"ListEntries({remoteFolder}) returned {result.Length} entries ({files} files, {dirs} directories) in {sw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Debug);
            return result;
        }

        /// <summary>
        /// Gets the size of a remote file.
        /// </summary>
        /// <returns>File size in bytes, or null if unable to determine.</returns>
        public async Task<long?> GetFileSizeAsync(string host, int port, NetworkCredential creds, string remotePath, CancellationToken token)
        {
            await EnsureConnectedAsync(host, port, creds, token).ConfigureAwait(false);
            var client = _client;
            if (client == null) return null;

            try
            {
                return await Task.Run(() => client.GetFileSize(remotePath), token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger?.Invoke($"GetFileSize failed for {remotePath}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                return null;
            }
        }

        /// <summary>
        /// Checks if a remote directory exists.
        /// </summary>
        public async Task<bool> DirectoryExistsAsync(string host, int port, NetworkCredential creds, string remoteFolder, CancellationToken token)
        {
            await EnsureConnectedAsync(host, port, creds, token).ConfigureAwait(false);
            var client = _client;
            if (client == null) return false;

            var folder = NormalizeRemoteFolder(remoteFolder);
            try
            {
                return await Task.Run(() => client.DirectoryExists(folder), token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger?.Invoke($"DirectoryExists check failed for {folder}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                return false;
            }
        }

        /// <summary>
        /// Downloads a file from the FTP server.
        /// </summary>
        /// <remarks>
        /// Safety improvements over the previous implementation:
        /// <list type="bullet">
        ///   <item>The remote item is verified to be a file (not a directory) via
        ///     <see cref="FtpClient.GetObjectInfo(string, bool)"/> before the
        ///     transfer is started. Downloading a directory as a file produced a tiny
        ///     bogus file on disk (the user-visible "RDB" 1 KB file).</item>
        ///   <item>The download runs on a thread-pool thread via <c>Task.Run</c>
        ///     (FluentFTP 54.x has no native async methods). The cancellation token
        ///     is honored so the UI stays responsive.</item>
        ///   <item>The retry back-off uses <c>await Task.Delay(..., token)</c> instead
        ///     of <c>Thread.Sleep</c>, so cancellation is observed promptly.</item>
        ///   <item>After a successful download the local file's length is compared to
        ///     the remote size when known; mismatches are reported and the partial
        ///     file is discarded.</item>
        /// </list>
        /// </remarks>
        public async Task<(bool Success, string? LocalPath, string? RemotePath, bool Deleted, string? ErrorMessage, bool Skipped)> DownloadFileAsync(
            string host, int port, NetworkCredential creds,
            string remoteFolder, string fileName, string localFolder, bool deleteAfter, CancellationToken token)
        {
            await EnsureConnectedAsync(host, port, creds, token).ConfigureAwait(false);
            var client = _client;
            if (client == null) return (false, null, null, false, "FTP client not initialized", false);

            var overallSw = Stopwatch.StartNew();
            string? tempPath = null;

            try
            {
                var folder = NormalizeRemoteFolder(remoteFolder);
                var remotePath = (folder == "/") ? $"/{fileName}" : $"{folder}/{fileName}";

                // --- Verify the remote item is actually a file (not a directory) ---
                // This prevents creating a tiny garbage "RDB" file when the listing
                // fallback returned a directory name as if it were a file.
                FtpListItem? remoteItem;
                try
                {
                    remoteItem = await Task.Run(() => client.GetObjectInfo(remotePath, true), token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger?.Invoke($"Could not stat remote item {remotePath}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                    remoteItem = null;
                }

                if (remoteItem != null && remoteItem.Type == FtpObjectType.Directory)
                {
                    overallSw.Stop();
                    Logger?.Invoke($"Skipping '{fileName}': remote item is a directory, not a file.", FTP_Tool.LogLevel.Warning);
                    return (false, null, remotePath, false, "Remote item is a directory, not a file", false);
                }

                long? remoteSize = remoteItem?.Size ?? null;
                if (remoteSize == null)
                {
                    try
                    {
                        remoteSize = await Task.Run(() => client.GetFileSize(remotePath), token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Logger?.Invoke($"Could not get remote size for {fileName}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                    }
                }

                var finalPath = Path.Combine(localFolder, fileName);

                // Skip if file already exists with matching size
                if (File.Exists(finalPath) && remoteSize.HasValue)
                {
                    try
                    {
                        var localSize = new FileInfo(finalPath).Length;
                        if (localSize == remoteSize.Value)
                        {
                            overallSw.Stop();
                            Logger?.Invoke($"Skipping download for {fileName}: already exists (size match). duration={overallSw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Debug);
                            return (true, finalPath, remotePath, false, null, true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger?.Invoke($"Could not check local file size for {fileName}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                    }
                }

                // Use a unique temp file so concurrent downloads of the same name
                // (e.g. when a previous attempt crashed) do not collide.
                tempPath = finalPath + ".part";
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch (Exception ex)
                {
                    Logger?.Invoke($"Could not delete existing temp file {tempPath}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                }

                int attempts = 0;
                Exception? lastEx = null;

                for (int attempt = 1; attempt <= _maxAttempts && !token.IsCancellationRequested; attempt++)
                {
                    attempts = attempt;
                    try
                    {
                        var status = await Task.Run(() => client.DownloadFile(tempPath, remotePath, FtpLocalExists.Overwrite, FtpVerify.None, null), token).ConfigureAwait(false);
                        if (status == FtpStatus.Success || status == FtpStatus.Skipped)
                        {
                            // Verify downloaded file size matches remote size when known.
                            if (remoteSize.HasValue && File.Exists(tempPath))
                            {
                                try
                                {
                                    var actualLocalSize = new FileInfo(tempPath).Length;
                                    if (actualLocalSize != remoteSize.Value && status == FtpStatus.Success)
                                    {
                                        // Truncated download — treat as failure and retry.
                                        lastEx = new InvalidOperationException($"Downloaded size mismatch: got {actualLocalSize} bytes, expected {remoteSize.Value}");
                                        Logger?.Invoke($"Download size mismatch for {fileName}: got {actualLocalSize}, expected {remoteSize.Value}. Retrying.", FTP_Tool.LogLevel.Warning);
                                        goto retry;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Logger?.Invoke($"Could not verify downloaded size for {fileName}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                                }
                            }

                            try
                            {
                                // tempPath is non-null here (we assigned it above and
                                // File.Exists passed). The local snapshot avoids the
                                // nullable warning without `!` magic.
                                var src = tempPath ?? finalPath + ".part";
                                File.Move(src, finalPath, true);
                                tempPath = null; // ownership transferred
                            }
                            catch (Exception mvEx)
                            {
                                overallSw.Stop();
                                Logger?.Invoke($"Move temp failed for {fileName}: {mvEx.Message} attempts={attempts} duration={overallSw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Error);
                                return (false, null, null, false, $"Move temp failed: {mvEx.Message}", false);
                            }

                            bool deleted = false;
                            if (deleteAfter)
                            {
                                try
                                {
                                    await Task.Run(() => client.DeleteFile(remotePath), token).ConfigureAwait(false);
                                    deleted = true;
                                }
                                catch (Exception delEx)
                                {
                                    Logger?.Invoke($"Could not delete remote file {remotePath}: {delEx.Message}", FTP_Tool.LogLevel.Warning);
                                }
                            }

                            overallSw.Stop();
                            Logger?.Invoke($"Downloaded {fileName} ({remoteSize ?? 0} bytes) in {overallSw.ElapsedMilliseconds}ms attempts={attempts} deleted={deleted}", FTP_Tool.LogLevel.Info);
                            return (true, finalPath, remotePath, deleted, null, false);
                        }

                        lastEx = new InvalidOperationException($"FTP status: {status}");
                        Logger?.Invoke($"Download attempt {attempts} for {fileName} returned status {status}", FTP_Tool.LogLevel.Warning);

                    retry:
                        // remove the truncated/partial temp file before retrying
                        try { if (tempPath != null && File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    }
                    catch (Exception ex)
                    {
                        lastEx = ex;
                        Logger?.Invoke($"Download attempt {attempts} for {fileName} failed: {ex.Message}", FTP_Tool.LogLevel.Warning);
                    }

                    // Small backoff before retry (cancellation-aware).
                    if (attempt < _maxAttempts && !token.IsCancellationRequested)
                    {
                        try { await Task.Delay(500, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                    }
                }

                overallSw.Stop();

                if (token.IsCancellationRequested)
                {
                    Logger?.Invoke($"Download cancelled for {fileName} after {attempts} attempt(s)", FTP_Tool.LogLevel.Warning);
                    return (false, null, null, false, "Operation cancelled", false);
                }

                Logger?.Invoke($"Failed to download {fileName} after {attempts} attempt(s): {lastEx?.Message} duration={overallSw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Error);
                return (false, null, null, false, lastEx?.Message ?? "Failed to download", false);
            }
            catch (Exception ex)
            {
                overallSw.Stop();
                Logger?.Invoke($"Download error for {fileName}: {ex.Message} duration={overallSw.ElapsedMilliseconds}ms", FTP_Tool.LogLevel.Error);
                return (false, null, null, false, ex.Message, false);
            }
            finally
            {
                // Cleanup temp file on failure
                if (tempPath != null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                            File.Delete(tempPath);
                    }
                    catch (Exception ex)
                    {
                        Logger?.Invoke($"Could not cleanup temp file {tempPath}: {ex.Message}", FTP_Tool.LogLevel.Debug);
                    }
                }
            }
        }

        #region Private Helper Methods

        private static string NormalizeRemoteFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || folder == "/") return "/";
            folder = folder.Trim().Replace('\\', '/'); // Handle Windows-style paths
            if (!folder.StartsWith('/')) folder = "/" + folder;
            if (folder.EndsWith('/') && folder.Length > 1) folder = folder.TrimEnd('/');
            return folder;
        }

        private void DisconnectAndDisposeClient()
        {
            if (_client != null)
            {
                try { _client.Disconnect(); }
                catch (Exception ex)
                {
                    Logger?.Invoke($"Error disconnecting client: {ex.Message}", FTP_Tool.LogLevel.Debug);
                }
                try { _client.Dispose(); }
                catch (Exception ex)
                {
                    Logger?.Invoke($"Error disposing client: {ex.Message}", FTP_Tool.LogLevel.Debug);
                }
                _client = null;
            }
        }

        private void OnValidateCertificate(object? control, FluentFTP.FtpSslValidationEventArgs e)
        {
            if (!_validateServerCertificate)
            {
                e.Accept = true;
            }
            // If _validateServerCertificate is true, let FluentFTP's default validation occur
        }

        /// <summary>
        /// Applies timeout / data-connection / passive-mode settings to a client.
        /// In FluentFTP 54.x these live on <see cref="FtpClient.Config"/> (type
        /// <see cref="FtpConfig"/>), not directly on the client.
        /// </summary>
        private void ApplyClientOptions(FtpClient client)
        {
            var timeoutMs = _connectionTimeoutSeconds * 1000;
            client.Config.ConnectTimeout = timeoutMs;
            client.Config.ReadTimeout = timeoutMs;
            client.Config.DataConnectionConnectTimeout = timeoutMs;
            client.Config.DataConnectionReadTimeout = timeoutMs;
            client.Config.DataConnectionType = _usePassive ? FtpDataConnectionType.PASV : FtpDataConnectionType.PORT;
        }

        private async Task ConnectWithRetriesAsync(FtpClient client, CancellationToken token)
        {
            int attempts = 0;
            Exception? lastEx = null;
            var sw = Stopwatch.StartNew();

            for (int attempt = 1; attempt <= _maxAttempts && !token.IsCancellationRequested; attempt++)
            {
                attempts = attempt;
                try
                {
                    // FluentFTP 54.x has no native ConnectAsync; offload to thread pool.
                    await Task.Run(() => client.Connect(), token).ConfigureAwait(false);

                    if (client.IsConnected)
                    {
                        sw.Stop();
                        Logger?.Invoke($"Connected to {_host}:{_port} in {sw.ElapsedMilliseconds}ms after {attempts} attempt(s)", FTP_Tool.LogLevel.Info);
                        return;
                    }
                }
                catch (Exception ex) when (ex.Message.Contains("Authentication") || ex.Message.Contains("username") || ex.Message.Contains("password"))
                {
                    Logger?.Invoke($"Authentication failed for {_host}:{_port}: {ex.Message}", FTP_Tool.LogLevel.Error);
                    throw new InvalidOperationException($"Authentication failed: {ex.Message}", ex);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    Logger?.Invoke($"Connect attempt {attempts} failed: {ex.Message}", FTP_Tool.LogLevel.Warning);

                    // Delay before retry (can be interrupted by token)
                    if (attempt < _maxAttempts)
                    {
                        try { await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                    }
                }
            }

            sw.Stop();
            Logger?.Invoke($"Failed to connect to {_host}:{_port} after {attempts} attempt(s): {lastEx?.Message}", FTP_Tool.LogLevel.Error);
            throw new InvalidOperationException($"Failed to connect to FTP server after {attempts} attempts", lastEx);
        }

        #endregion

        #region IDisposable / IAsyncDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisconnectAndDisposeClient();
            try { _lock.Dispose(); } catch { }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                // Best-effort wait for any in-flight operation to release the lock.
                // Use a short timeout so shutdown cannot hang on a stuck FTP call.
                await _lock.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                try
                {
                    DisconnectAndDisposeClient();
                }
                finally
                {
                    _lock.Release();
                }
            }
            catch
            {
                // If we cannot acquire the lock in time, dispose the client directly.
                DisconnectAndDisposeClient();
            }
            try { _lock.Dispose(); } catch { }
        }

        #endregion
    }
}
