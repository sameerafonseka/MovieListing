using System.Text;
using Microsoft.Extensions.Logging;

namespace MovieListing.Tray;

/// <summary>Small append-only log for the windowless tray host. Logging must never take the app down.</summary>
internal sealed class TrayLog : ILoggerProvider
{
    private readonly object _sync = new();

    public TrayLog(string logDirectory)
    {
        LogDirectory = logDirectory;
    }

    public string LogDirectory { get; }

    public string FilePath => Path.Combine(LogDirectory, $"tray-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new TrayLogger(this, categoryName);

    public void Info(string message) => Write("Information", "Tray", message, null);

    public void Error(string message, Exception? exception = null) => Write("Error", "Tray", message, exception);

    public void Dispose()
    {
    }

    internal void Write(string level, string category, string message, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var builder = new StringBuilder();
            builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(" [").Append(level).Append("] ")
                .Append(category).Append(": ")
                .AppendLine(message);

            if (exception is not null)
            {
                builder.AppendLine(exception.ToString());
            }

            lock (_sync)
            {
                File.AppendAllText(FilePath, builder.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // A full or read-only disk must not turn a logging call into a crash.
        }
    }

    private sealed class TrayLogger : ILogger
    {
        private readonly TrayLog _owner;
        private readonly string _category;

        public TrayLogger(TrayLog owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            if (logLevel == LogLevel.None)
            {
                return false;
            }

            if (_category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || _category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
            {
                return logLevel >= LogLevel.Warning;
            }

            return logLevel >= LogLevel.Information;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _owner.Write(logLevel.ToString(), _category, formatter(state, exception), exception);
        }
    }
}
