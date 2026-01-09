using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Teams_Meeting_status
{
    /// <summary>
    /// Simple file logger with automatic log rotation
    /// </summary>
    public static class Logger
    {
        private static readonly string LogDirectory;
        private static readonly string LogFilePath;
        private static readonly object LogLock = new object();
        private static readonly long MaxLogFileSize = 5 * 1024 * 1024; // 5 MB

        static Logger()
        {
            // Use LocalApplicationData folder for logs
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            LogDirectory = Path.Combine(appDataPath, "Teams Meeting Status", "Logs");

            // Create log directory if it doesn't exist
            Directory.CreateDirectory(LogDirectory);

            // Create log file name with date
            var logFileName = $"TeamsStatus_{DateTime.Now:yyyyMMdd}.log";
            LogFilePath = Path.Combine(LogDirectory, logFileName);

            // Log startup
            Info("=== Application Started ===");
            Info($"Log file: {LogFilePath}");
        }

        private static void WriteLog(string level, string message, Exception? exception = null)
        {
            try
            {
                lock (LogLock)
                {
                    // Check file size and rotate if needed
                    if (File.Exists(LogFilePath))
                    {
                        var fileInfo = new FileInfo(LogFilePath);
                        if (fileInfo.Length > MaxLogFileSize)
                        {
                            RotateLogFile();
                        }
                    }

                    var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                    var threadId = Thread.CurrentThread.ManagedThreadId;
                    var logEntry = $"[{timestamp}] [{level}] [T{threadId}] {message}";

                    // Write to file
                    File.AppendAllText(LogFilePath, logEntry + Environment.NewLine);

                    // If there's an exception, log it too
                    if (exception != null)
                    {
                        File.AppendAllText(LogFilePath, $"    Exception: {exception.Message}" + Environment.NewLine);
                        File.AppendAllText(LogFilePath, $"    StackTrace: {exception.StackTrace}" + Environment.NewLine);
                    }

                    // Also write to debug output
                    System.Diagnostics.Debug.WriteLine(logEntry);
                    if (exception != null)
                    {
                        System.Diagnostics.Debug.WriteLine($"    Exception: {exception.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                // Fallback to debug output if file writing fails
                System.Diagnostics.Debug.WriteLine($"Logger error: {ex.Message}");
            }
        }

        private static void RotateLogFile()
        {
            try
            {
                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var archiveFileName = $"TeamsStatus_{timestamp}.log";
                var archivePath = Path.Combine(LogDirectory, archiveFileName);
                
                File.Move(LogFilePath, archivePath);
                
                // Clean up old log files (keep last 10)
                CleanupOldLogs();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error rotating log file: {ex.Message}");
            }
        }

        private static void CleanupOldLogs()
        {
            try
            {
                var logFiles = Directory.GetFiles(LogDirectory, "TeamsStatus_*.log")
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.CreationTime)
                    .Skip(10)
                    .ToList();

                foreach (var file in logFiles)
                {
                    file.Delete();
                }

                if (logFiles.Count > 0)
                {
                    Info($"Cleaned up {logFiles.Count} old log file(s)");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error cleaning up old logs: {ex.Message}");
            }
        }

        /// <summary>
        /// Log an informational message
        /// </summary>
        public static void Info(string message)
        {
            WriteLog("INFO", message);
        }

        /// <summary>
        /// Log a warning message
        /// </summary>
        public static void Warning(string message)
        {
            WriteLog("WARN", message);
        }

        /// <summary>
        /// Log an error message
        /// </summary>
        public static void Error(string message, Exception? exception = null)
        {
            WriteLog("ERROR", message, exception);
        }

        /// <summary>
        /// Log a debug message
        /// </summary>
        public static void Debug(string message)
        {
            WriteLog("DEBUG", message);
        }

        /// <summary>
        /// Get the path to the log directory
        /// </summary>
        public static string GetLogDirectory()
        {
            return LogDirectory;
        }

        /// <summary>
        /// Get the path to the current log file
        /// </summary>
        public static string GetLogFilePath()
        {
            return LogFilePath;
        }
    }
}
