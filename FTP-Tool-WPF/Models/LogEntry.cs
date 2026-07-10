namespace FTP_Tool.Models
{
    /// <summary>
    /// A single log entry rendered in the UI list box and persisted to the file log.
    /// </summary>
    /// <remarks>
    /// Made init-only so entries are effectively immutable once written — easier
    /// to reason about for the UI binding pipeline.
    /// </remarks>
    public class LogEntry
    {
        public DateTime Time { get; init; } = DateTime.Now;
        public LogLevel Level { get; init; } = LogLevel.Info;
        public string Message { get; init; } = string.Empty;

        public string Formatted => $"[{Time:yyyy-MM-dd HH:mm:ss}] [{Level}] {Message}";
    }
}
