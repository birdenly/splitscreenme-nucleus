using System;
using System.IO;
using Nucleus.Gaming;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Engine
{
    public sealed class DebugLogFileTests : IDisposable
    {
        private readonly string tempDir;
        private readonly string originalDir;

        public DebugLogFileTests()
        {
            originalDir = Directory.GetCurrentDirectory();
            tempDir = Path.Combine(Path.GetTempPath(), "nucleus-log-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            Directory.SetCurrentDirectory(tempDir);
        }

        public void Dispose()
        {
            Directory.SetCurrentDirectory(originalDir);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void Write_LogsAlways_AndResetClearsPreviousRun()
        {
            DebugLogFile.Write("HANDLER", "first run");
            string logPath = Path.Combine(tempDir, DebugLogFile.FileName);
            Assert.True(File.Exists(logPath));
            Assert.Contains("HANDLER: first run", File.ReadAllText(logPath));

            DebugLogFile.Reset(tempDir);
            Assert.False(File.Exists(logPath));

            DebugLogFile.Write("HANDLER", "second run");
            string content = File.ReadAllText(logPath);
            Assert.DoesNotContain("first run", content);
            Assert.Contains("HANDLER: second run", content);
        }
    }
}
