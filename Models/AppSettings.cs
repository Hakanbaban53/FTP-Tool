namespace FTP_Tool.Models
{
    public class AppSettings
    {
        /// <summary>
        /// Schema version of the settings file. Bump when adding/renaming fields so
        /// SettingsService can run migrations. Currently informational — System.Text.Json
        /// uses default-on-missing for forward compatibility.
        /// </summary>
        public int SchemaVersion { get; set; } = 1;

        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 21;
        public string Username { get; set; } = string.Empty;
        public string RemoteFolder { get; set; } = "/";
        public string LocalFolder { get; set; } = string.Empty;
        public int IntervalSeconds { get; set; } = 30;
        public bool DeleteAfterDownload { get; set; } = false;
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public string? LastPage { get; set; }

        // New logging settings
        // If true, logs will be persisted to the activity log file
        public bool LogToFile { get; set; } = true;

        // Minimum log level to show/write. Valid values: "Debug", "Info", "Warning", "Error"
        public string MinimumLogLevel { get; set; } = "Info";

        // Maximum number of lines to keep in the UI log textbox. Older lines will be trimmed.
        public int MaxLogLines { get; set; } = 1000;

        // Start application with Windows (auto-start)
        public bool StartWithWindows { get; set; } = true;

        // When started by OS (via startup), start minimized to tray instead of showing window
        public bool StartMinimizedOnStartup { get; set; } = true;

        // Minimize to system tray when the window is closed
        public bool MinimizeToTray { get; set; } = true;

        // Automatically start monitoring when app launches
        public bool StartMonitoringOnLaunch { get; set; } = false;

        // --- Network & Performance settings ---
        // Connection timeout for FTP operations (seconds)
        public int ConnectionTimeoutSeconds { get; set; } = 30;

        // Number of retry attempts for FTP operations
        public int MaxRetryAttempts { get; set; } = 3;

        // Use passive FTP mode when true
        public bool UsePassiveMode { get; set; } = true;

        // How many days to keep log files (retained files count will be approx equal to days)
        public int LogRetentionDays { get; set; } = 30;

        // --- Email / Alert settings ---
        // SMTP server settings. Default port 587 (submission with STARTTLS)
        // instead of the deprecated plaintext port 25.
        public string SmtpHost { get; set; } = string.Empty;
        public int SmtpPort { get; set; } = 587;
        public bool SmtpEnableSsl { get; set; } = true;
        public string SmtpUsername { get; set; } = string.Empty;

        // Email addresses
        public string EmailFrom { get; set; } = string.Empty;
        // Recipients are stored as a single string separated by ';'
        public string EmailRecipients { get; set; } = string.Empty;

        // Editable templates for inactivity alert email
        // Placeholders supported: {threshold}, {status}, {host}, {remote}, {local}, {lastActivity}, {now}
        public string AlertEmailSubjectTemplate { get; set; } = "FTP Monitor - No downloads for {threshold} minutes";
        public string AlertEmailBodyTemplate { get; set; } = "No downloads detected for at least {threshold} minutes.\n\nStatus: {status}\nHost: {host}\nRemote folder: {remote}\nLocal folder: {local}\nLast activity: {lastActivity}\nNow: {now}";

        // --- What to send by email ---
        // Send periodic info summaries (downloads, runtime)
        public bool EmailOnInfo { get; set; } = false;
        // Send emails when warnings occur
        public bool EmailOnWarnings { get; set; } = true;
        // Send emails when errors occur
        public bool EmailOnErrors { get; set; } = true;
        // Interval (minutes) for sending periodic info summary emails
        public int EmailSummaryIntervalMinutes { get; set; } = 60;

        // Alert schedule
        // Comma separated list of enabled weekdays (e.g. "Mon,Tue,Wed") -- or empty for none
        public string AlertWeekdays { get; set; } = "Mon,Tue,Wed,Thu,Fri";

        // New: Send alerts all day on selected weekdays (ignore work hours and lunch)
        public bool AllDay { get; set; } = false;

        // Minutes to wait without any download before triggering alert
        public int AlertThresholdMinutes { get; set; } = 15;

        // Whether alerts are enabled at all (UI default: disabled to reduce noise)
        public bool AlertsEnabled { get; set; } = false;

        // If true, alerts are active at all times (ignore weekdays/work hours)
        public bool AlertAlways { get; set; } = false;

        // Whether to actually send download/no-activity alert emails when threshold is reached
        public bool SendDownloadAlerts { get; set; } = true;

        // When true, alerts will be sent even when monitoring is not running (requires SendDownloadAlerts to be true)
        public bool SendAlertsWhenNotMonitoring { get; set; } = false;

        // UI Theme preference: "Light" or "Dark"
        public string Theme { get; set; } = "Light";

        // Interface language: "tr" or "en". Null follows the system language
        // (English systems get English, everything else gets Turkish).
        public string? Language { get; set; }

        // --- Multi-Shift 24-Hour Support ---
        // When true, use WorkShifts and ExcludedIntervals for alert timing.
        // When false, use AllDay mode (alerts throughout the selected days).
        public bool UseMultiShift { get; set; } = false;

        // Comma/semicolon-separated list of daily excluded/break intervals in the form "HH:mm-HH:mm".
        // Example: "12:00-13:00;15:00-15:15" for lunch and afternoon break
        public string ExcludedIntervals { get; set; } = string.Empty;

        // Semicolon-separated list of work shift intervals in the form "HH:mm-HH:mm".
        // Example for single shift: "08:00-17:00"
        // Example for 3 shifts: "00:00-08:00;08:00-16:00;16:00-00:00"
        public string WorkShifts { get; set; } = string.Empty;
    }
}