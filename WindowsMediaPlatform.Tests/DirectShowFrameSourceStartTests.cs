using ImageServer;
using System;
using System.Collections.Generic;
using System.IO;
using WindowsMediaPlatform.DirectShow;
using Xunit;

namespace WindowsMediaPlatform.Tests
{
    /// <summary>
    /// Connection state of <see cref="DirectShowFrameSource"/> after <see cref="DirectShowFrameSource.Start"/>.
    /// VideoManager only restarts sources that are not connected, so a failed start must leave the
    /// source disconnected.
    /// </summary>
    [Collection(LoggerCollection.Name)]
    public class DirectShowFrameSourceStartTests : IDisposable
    {
        private const int ERROR_SHARING_VIOLATION = unchecked((int)0x80070020);
        private const int ERROR_INSUFFICIENT_SYSTEM_RESOURCES = unchecked((int)0x800705AA);

        private readonly string directory;

        public DirectShowFrameSourceStartTests()
        {
            directory = Path.Combine(Path.GetTempPath(), "DirectShowFrameSourceStartTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            Tools.Logger.Init(new DirectoryInfo(directory));
        }

        public void Dispose()
        {
            Tools.Logger.CleanUp();
            Directory.Delete(directory, true);
        }

        /// <summary>
        /// Stands in for a capture device: the graph setup succeeds, then running the graph
        /// returns <see cref="RunResult"/>.
        /// </summary>
        private class FakeGraphFrameSource : DirectShowFrameSource
        {
            public int RunResult { get; set; }

            public FakeGraphFrameSource()
                : base(new VideoConfig())
            {
            }

            public override bool Setup()
            {
                Connected = true;
                return true;
            }

            protected override int RunGraph()
            {
                return RunResult;
            }

            public override IEnumerable<Mode> GetModes()
            {
                return new Mode[0];
            }
        }

        [Theory]
        [InlineData(ERROR_SHARING_VIOLATION)]
        [InlineData(ERROR_INSUFFICIENT_SYSTEM_RESOURCES)]
        public void FailedRunLeavesSourceDisconnected(int runResult)
        {
            FakeGraphFrameSource source = new FakeGraphFrameSource() { RunResult = runResult };

            Assert.False(source.Start());
            Assert.False(source.Connected);
        }
    }
}
