using System.Text;
using Lettuce.Log.Core;
using System;
using System.IO;

namespace Lettuce.Log.File {

    /// <summary>
    /// Logs messages to a file, with the option of rolling behavior at certain file sizes <br/>
    /// Flushing is NOT automatic, dispose of Logger before shutdown to ensure logs are written
    /// </summary>
    public sealed class FileDestination : ILogDestination, IDisposable {
        private readonly object _lock = new object();
        private readonly string _filePath;
        private readonly string _dirPath;
        private readonly ulong _rollingSize;
        private readonly uint _rollingCount;
        private readonly ulong _checkRollingSize;

        // null only when the file could not be reopened after a roll, the next log tries again
        private FileStream? _file;
        private StreamWriter? _fileWriter;
        private ulong _estimatedSize;
        private bool _disposed;
        // set by a failed roll, raised once the lock is released
        private Exception? _rollError;

        /// <summary>
        /// Raised when the log file could not be rolled, such as another program having it open <br/>
        /// The message being logged is already written, logging continues to the current file and the roll is tried again later <br/>
        /// Runs on the thread that was logging or disposing, avoid logging back to this destination from here
        /// </summary>
        public event Action<FileDestination, Exception>? RollError;

        /// <summary>
        /// Constructs the file writer
        /// </summary>
        /// <param name="absoluteFilePath">the absolute file path to log to</param>
        /// <param name="rollingCount">the number of log files to roll, set to 0 for no rolling, defaults to 0</param>
        /// <param name="rollingSizeKB">the size in kilobytes before rolling file, used only if <paramref name="rollingCount"/> is > 0, defaults to 1024</param>
        /// <exception cref="ArgumentException">throws if absolute file path if null, or if rolling settings are mis-configured</exception>
        public FileDestination(string absoluteFilePath, uint rollingCount = 0, uint rollingSizeKB = 1024) {
            if (string.IsNullOrEmpty(absoluteFilePath)) {
                throw new ArgumentException("File path is null", nameof(absoluteFilePath));
            }
            _dirPath = Path.GetDirectoryName(absoluteFilePath) ?? throw new ArgumentException("Provided path has no directory info", nameof(absoluteFilePath));

            _filePath = absoluteFilePath;
            if (rollingCount > 0 && rollingSizeKB == 0) {
                throw new ArgumentException("Rolling size must be non-zero if rolling count is non-zero", nameof(rollingSizeKB));
            }

            _rollingCount = rollingCount;
            _rollingSize = (ulong)rollingSizeKB * 1024;
            _checkRollingSize = _rollingSize / 4;

            OpenFile();
        }

        /// <summary>
        /// Logs a message to the underlying file, safe to call from multiple threads
        /// </summary>
        /// <param name="message">the message to log</param>
        /// <param name="level">the logging level of the message</param>
        public void LogMessage(string message, LogEventLevel level) {
            Exception? rollError;
            lock (_lock) {
                if (_disposed)
                    throw new ObjectDisposedException("File destination has been disposed");

                StreamWriter writer = _fileWriter ?? OpenFile();
                writer.WriteLine(message);
                writer.Flush();

                if (_rollingCount > 0) {
                    CheckFileRolling(message);
                }
                rollError = TakeRollError();
            }

            ReportRollError(rollError);
        }

        /// <summary>
        /// Disposes of the underlying file streams, ensuring writes are fully flushed
        /// </summary>
        public void Dispose() {
            Exception? rollError;
            lock (_lock) {
                if (_disposed) {
                    return;
                }
                _disposed = true;

                try {
                    _fileWriter?.Flush();
                    _file?.Flush(true);
                    if (_rollingCount > 0) {
                        CheckFileRolling();
                    }
                }
                finally {
                    CloseFile();
                }
                rollError = TakeRollError();
            }

            ReportRollError(rollError);
        }

        private Exception? TakeRollError() {
            Exception? error = _rollError;
            _rollError = null;
            return error;
        }

        private void ReportRollError(Exception? error) {
            if (error == null) {
                return;
            }

            try {
                RollError?.Invoke(this, error);
            }
            catch {
                // a broken error handler should not break logging
            }
        }

        private StreamWriter OpenFile() {
            if (!Directory.Exists(_dirPath)) {
                Directory.CreateDirectory(_dirPath);
            }
            _file = System.IO.File.Open(_filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            _fileWriter = new StreamWriter(_file, Encoding.UTF8);
            return _fileWriter;
        }

        private void CloseFile() {
            try {
                _fileWriter?.Dispose();
                _file?.Dispose();
            }
            finally {
                _fileWriter = null;
                _file = null;
            }
        }

        private void CheckFileRolling(string message) {
            _estimatedSize += (ulong)Encoding.UTF8.GetByteCount(message) + (ulong)Environment.NewLine.Length;
            if (_estimatedSize < _checkRollingSize) {
                return;
            }

            _file?.Flush(true);
            CheckFileRolling();
            _estimatedSize = 0;
        }

        private void CheckFileRolling() {
            if (_file != null && (ulong)_file.Length >= _rollingSize) {
                RollFile();
            }
        }

        private void RollFile() {
            CloseFile();

            // another program can have a log file open and block the move or the reopen
            // the message is already written, so keep using the current file and roll at a later check
            try {
                RollFileRecurse(_filePath, GetRollingFileName(this, 1), 1);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                _rollError = e;
            }

            try {
                OpenFile();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                _rollError ??= e;
            }
        }

        private void RollFileRecurse(string fileA, string fileB, int currentCount) {
            if (currentCount < _rollingCount && System.IO.File.Exists(fileB)) {
                RollFileRecurse(fileB, GetRollingFileName(this, ++currentCount), currentCount);
            }

            #if NET5_0_OR_GREATER
            System.IO.File.Move(fileA, fileB, true);
            #else
            // no overwriting Move here, and Copy + Delete would leave a duplicate if the delete is blocked
            if (System.IO.File.Exists(fileB)) {
                System.IO.File.Replace(fileA, fileB, null);
            }
            else {
                System.IO.File.Move(fileA, fileB);
            }
            #endif
        }

        private static string GetRollingFileName(FileDestination file, int rollCount) {
            string newFileName = Path.GetFileNameWithoutExtension(file._filePath) + $"__{rollCount}" + Path.GetExtension(file._filePath);
            return Path.Combine(file._dirPath, newFileName);
        }
    }

    /// <summary>
    /// Extension class to add a <see cref="FileDestination"/> to a <see cref="Logger"/>
    /// </summary>
    public static class FileExtension {

        /// <summary>
        /// Adds a <see cref="FileDestination"/> fluently to a <see cref="Logger"/>
        /// </summary>
        /// <param name="logger">the logger to add to</param>
        /// <param name="absoluteFilePath">the absolute file path to log to</param>
        /// <param name="rollingCount">the number of log files to roll, set to 0 for no rolling, defaults to 0</param>
        /// <param name="rollingSizeKB">the size in kilobytes before rolling file, used only if <paramref name="rollingCount"/> is > 0, defaults to 1024</param>
        /// <returns>the logger with the <see cref="FileDestination"/> added to it</returns>
        /// <seealso cref="FileDestination(string, uint, uint)"/>
        public static Logger AddFileDestination(this Logger logger, string absoluteFilePath, uint rollingCount = 0, uint rollingSizeKB = 1024) {
            FileDestination destination = new FileDestination(absoluteFilePath, rollingCount, rollingSizeKB);
            try {
                logger.AddDestination(destination);
            }
            catch {
                // the logger did not take it (it may be disposed), so nothing else would close the file
                destination.Dispose();
                throw;
            }
            return logger;
        }
    }
}