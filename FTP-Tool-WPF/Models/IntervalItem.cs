using System.ComponentModel;
using System.Globalization;

namespace FTP_Tool.Models
{
    /// <summary>
    /// Represents a daily time interval like "08:00-17:00" with simple validation.
    /// </summary>
    /// <remarks>
    /// Validation now uses <see cref="TimeSpan.TryParseExact(string, string, IFormatProvider, TimeSpanStyles, out TimeSpan)"/>
    /// with the format <c>hh\:mm</c>. The earlier <see cref="TimeSpan.TryParse(string, out TimeSpan)"/>
    /// accepted values like <c>"1.2:30:00"</c> (1d 2h 30m) and <c>"36:00"</c> which were
    /// never intended for a HH:mm shift editor.
    /// </remarks>
    public class IntervalItem : INotifyPropertyChanged, IDataErrorInfo
    {
        private const string TimeFormat = @"hh\:mm";

        private string _start = "00:00";
        private string _end = "00:00";

        public string Start
        {
            get => _start;
            set
            {
                if (_start == value) return;
                _start = value;
                OnPropertyChanged(nameof(Start));
                OnPropertyChanged(nameof(IntervalString));
            }
        }

        public string End
        {
            get => _end;
            set
            {
                if (_end == value) return;
                _end = value;
                OnPropertyChanged(nameof(End));
                OnPropertyChanged(nameof(IntervalString));
            }
        }

        public string IntervalString => $"{Start}-{End}";

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // IDataErrorInfo validation
        public string Error => string.Empty;

        public string this[string columnName]
        {
            get
            {
                if (columnName == nameof(Start))
                {
                    if (!IsValidTime(Start)) return "Invalid time (use HH:mm)";
                }
                else if (columnName == nameof(End))
                {
                    if (!IsValidTime(End)) return "Invalid time (use HH:mm)";
                }
                return string.Empty;
            }
        }

        private static bool IsValidTime(string s)
        {
            // Accept 24-hour HH:mm strictly. TimeSpan.TryParse never throws so
            // the old try/catch around it was dead defensive code — removed.
            return !string.IsNullOrWhiteSpace(s)
                   && TimeSpan.TryParseExact(s.Trim(), TimeFormat, CultureInfo.InvariantCulture, TimeSpanStyles.None, out _);
        }

        /// <summary>
        /// True if both endpoints parse to a valid HH:mm. We deliberately do NOT
        /// require End &gt; Start — overnight shifts ("22:00-06:00") are legitimate.
        /// </summary>
        public bool IsValid()
        {
            return IsValidTime(Start) && IsValidTime(End);
        }

        public static IntervalItem ParseFromString(string s)
        {
            var it = new IntervalItem();
            if (string.IsNullOrWhiteSpace(s)) return it;
            // Split on '-'. A valid interval has EXACTLY two parts ("HH:mm-HH:mm");
            // inputs like "08:00-17:00-20:00" (three parts) are rejected and the
            // item is left with default 00:00 values so the UI validation surfaces
            // the error.
            var range = s.Split('-');
            if (range.Length == 2)
            {
                it.Start = range[0].Trim();
                it.End = range[1].Trim();
            }
            else if (range.Length == 1 && IsValidTime(range[0].Trim()))
            {
                it.Start = range[0].Trim();
            }
            return it;
        }
    }
}
