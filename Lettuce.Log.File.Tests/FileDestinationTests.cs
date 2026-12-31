namespace Lettuce.Log.File.Tests;

[TestClass]
public class FileDestinationTests {
    private const string FILE_NAME = "Lettuce.Log.File.Tests.log";
    private const string ROLLED_FILE_NAME_1 = "Lettuce.Log.File.Tests__1.log";
    private const string ROLLED_FILE_NAME_2 = "Lettuce.Log.File.Tests__2.log";
    private const string ROLLED_FILE_NAME_3 = "Lettuce.Log.File.Tests__3.log";

    private static string LogDir = Path.Combine(Directory.GetCurrentDirectory(), "TestLogs");
    private static string FileLogPath = Path.Combine(LogDir, FILE_NAME);
    private static string RolledLog1Path = Path.Combine(LogDir, ROLLED_FILE_NAME_1);
    private static string RolledLog2Path = Path.Combine(LogDir, ROLLED_FILE_NAME_2);
    private static string RolledLog3Path = Path.Combine(LogDir, ROLLED_FILE_NAME_3);
    private static string HUNDRED_BYTE_STRING = new string('A', 100);

    [TestCleanup]
    public void CleanLogFiles() {
        Directory.Delete(LogDir, true);
    }

    [TestMethod]
    public void TestRollingBehavior_ShouldNotRollLogs() {
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 1)) {
            destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
        }

        Assert.IsTrue(Path.Exists(FileLogPath));
        Assert.IsFalse(Path.Exists(RolledLog1Path));
        Assert.IsFalse(Path.Exists(RolledLog2Path));
        Assert.IsFalse(Path.Exists(RolledLog3Path));
    }

    [TestMethod]
    public void TestRollingBehavior_ShouldRollOneLog() {
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 1)) {
            int i = 0;
            while (i < 11) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
                i++;
            }
        }
        
        Assert.IsTrue(Path.Exists(FileLogPath));
        Assert.IsTrue(Path.Exists(RolledLog1Path));
        Assert.IsFalse(Path.Exists(RolledLog2Path));
        Assert.IsFalse(Path.Exists(RolledLog3Path));
    }

    [TestMethod]
    public void TestRollingBehavior_ShouldRollOneLog_IfMultipleRolls() {
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 1)) {
            int i = 0;
            while (i < 51) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
                i++;
            }
        }
        
        Assert.IsTrue(Path.Exists(FileLogPath));
        Assert.IsTrue(Path.Exists(RolledLog1Path));
        Assert.IsFalse(Path.Exists(RolledLog2Path));
        Assert.IsFalse(Path.Exists(RolledLog3Path));
    }

    [TestMethod]
    public void TestRollingBehavior_ShouldRollTwoLog() {
        using (FileDestination destination = new FileDestination(FileLogPath, 2, 1)) {
            int i = 0;
            while (i < 25) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
                i++;
            }
        }
        
        Assert.IsTrue(Path.Exists(FileLogPath));
        Assert.IsTrue(Path.Exists(RolledLog1Path));
        Assert.IsTrue(Path.Exists(RolledLog2Path));
        Assert.IsFalse(Path.Exists(RolledLog3Path));
    }

    [TestMethod]
    public void TestRollingBehavior_ShouldRollTwoLog_IfMultipleRolls() {
        using (FileDestination destination = new FileDestination(FileLogPath, 2, 1)) {
            int i = 0;
            while (i < 51) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
                i++;
            }
        }
        
        Assert.IsTrue(Path.Exists(FileLogPath));
        Assert.IsTrue(Path.Exists(RolledLog1Path));
        Assert.IsTrue(Path.Exists(RolledLog2Path));
        Assert.IsFalse(Path.Exists(RolledLog3Path));
    }

    [TestMethod]
    public void TestRollingDisabled_ShouldNotRollOnDispose() {
        string message = new string('A', 1024);
        using (FileDestination destination = new FileDestination(FileLogPath)) {
            for (int i = 0; i < 1100; i++) {
                destination.LogMessage(message, Core.LogEventLevel.VERBOSE);
            }
        }

        Assert.IsFalse(Path.Exists(RolledLog1Path));
        Assert.HasCount(1100, System.IO.File.ReadAllLines(FileLogPath));
    }

    [TestMethod]
    public void TestRollingSize_ShouldNotOverflow() {
        // 4194304 KB is 4 GB, one byte more than a uint can hold
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 4194304)) {
            for (int i = 0; i < 10; i++) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
            }
        }

        Assert.IsFalse(Path.Exists(RolledLog1Path));
        Assert.HasCount(10, System.IO.File.ReadAllLines(FileLogPath));
    }

    [TestMethod]
    [DataRow(0u, 1024u)]
    [DataRow(3u, 200u)]
    public void TestConcurrentLogging_ShouldKeepEveryMessage(uint rollingCount, uint rollingSizeKB) {
        const int THREADS = 8;
        const int MESSAGES = 500;
        using (FileDestination destination = new FileDestination(FileLogPath, rollingCount, rollingSizeKB)) {
            Parallel.For(0, THREADS, thread => {
                for (int i = 0; i < MESSAGES; i++) {
                    destination.LogMessage($"{thread}:{i}:{HUNDRED_BYTE_STRING}", Core.LogEventLevel.VERBOSE);
                }
            });
        }

        List<string> expected = new List<string>();
        for (int thread = 0; thread < THREADS; thread++) {
            for (int i = 0; i < MESSAGES; i++) {
                expected.Add($"{thread}:{i}:{HUNDRED_BYTE_STRING}");
            }
        }
        CollectionAssert.AreEquivalent(expected, ReadAllLogs());
        Assert.AreEqual(rollingCount > 0, Path.Exists(RolledLog1Path));
    }

    // Windows refuses to move a file that is open without FileShare.Delete, so the roll fails there
    // other platforms allow it, so the roll just succeeds
    [TestMethod]
    public void TestBlockedRoll_ShouldKeepLoggingAndRollLater() {
        List<string> expected = new List<string>();
        using (FileDestination destination = new FileDestination(FileLogPath, 3, 1)) {
            void Log(int count) {
                for (int i = 0; i < count; i++) {
                    string message = $"{expected.Count}:{HUNDRED_BYTE_STRING}";
                    destination.LogMessage(message, Core.LogEventLevel.VERBOSE);
                    expected.Add(message);
                }
            }

            Log(1);
            using (new FileStream(FileLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                Log(11);
            }
            Log(5);
            Assert.IsTrue(Path.Exists(RolledLog1Path));
        }

        CollectionAssert.AreEquivalent(expected, ReadAllLogs());
    }

    [TestMethod]
    public void TestBlockedRoll_ShouldNotThrowOnDispose() {
        FileDestination destination = new FileDestination(FileLogPath, 1, 1);
        // a single message below the check threshold is logged last, so only dispose tries to roll
        for (int i = 0; i < 9; i++) {
            destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
        }
        destination.LogMessage(new string('A', 200), Core.LogEventLevel.VERBOSE);

        using (new FileStream(FileLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
            destination.Dispose();
        }

        Assert.HasCount(10, ReadAllLogs());
        Assert.ThrowsExactly<ObjectDisposedException>(() => destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE));
    }

    // a directory in the way of the rolled file blocks the roll on every platform
    [TestMethod]
    public void TestBlockedRoll_ShouldReportErrorWhenLogging() {
        Directory.CreateDirectory(RolledLog1Path);
        List<Exception> errors = new List<Exception>();
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 1)) {
            destination.RollError += (source, exception) => {
                Assert.AreSame(destination, source);
                errors.Add(exception);
            };
            for (int i = 0; i < 12; i++) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
            }
            Assert.HasCount(1, errors);

            Directory.Delete(RolledLog1Path);
            for (int i = 0; i < 3; i++) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
            }
        }

        Assert.HasCount(1, errors);
        Assert.IsTrue(System.IO.File.Exists(RolledLog1Path));
        Assert.HasCount(15, ReadAllLogs());
    }

    [TestMethod]
    public void TestBlockedRoll_ShouldReportErrorOnDispose() {
        Directory.CreateDirectory(RolledLog1Path);
        System.IO.File.WriteAllText(FileLogPath, new string('A', 2048));
        int errors = 0;
        FileDestination destination = new FileDestination(FileLogPath, 1, 1);
        destination.RollError += (_, _) => errors++;

        destination.Dispose();
        destination.Dispose();

        Assert.AreEqual(1, errors);
    }

    [TestMethod]
    public void TestBlockedRoll_ShouldIgnoreThrowingErrorHandler() {
        Directory.CreateDirectory(RolledLog1Path);
        int errors = 0;
        using (FileDestination destination = new FileDestination(FileLogPath, 1, 1)) {
            destination.RollError += (_, _) => {
                errors++;
                throw new InvalidOperationException();
            };
            for (int i = 0; i < 12; i++) {
                destination.LogMessage(HUNDRED_BYTE_STRING, Core.LogEventLevel.VERBOSE);
            }
        }

        Assert.AreEqual(2, errors); // once when logging, once on dispose
        Assert.HasCount(12, ReadAllLogs());
    }

    [TestMethod]
    public void TestAddFileDestination_ShouldCloseFile_IfLoggerDisposed() {
        Core.Logger logger = new Core.Logger("{Message}");
        logger.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => logger.AddFileDestination(FileLogPath));

        // throws if the file is still open
        new FileDestination(FileLogPath).Dispose();
    }

    private static List<string> ReadAllLogs() {
        return Directory.GetFiles(LogDir).SelectMany(file => System.IO.File.ReadAllLines(file)).ToList();
    }
}
