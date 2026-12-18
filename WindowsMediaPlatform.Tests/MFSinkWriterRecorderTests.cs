using ImageServer;
using MediaFoundation;
using MediaFoundation.Misc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using WindowsMediaPlatform.MediaFoundation;
using Xunit;

namespace WindowsMediaPlatform.Tests
{
    /// <summary>
    /// Keyframe spacing of the files <see cref="MFSinkWriterRecorder"/> writes. Replay seeks land on
    /// the keyframe before the target and decode forward, so the spacing bounds the cost of a seek.
    /// </summary>
    [Collection(LoggerCollection.Name)]
    public class MFSinkWriterRecorderTests : IDisposable
    {
        private const int Width = 640;
        private const int Height = 360;
        private const int FrameRate = 60;

        private readonly string directory;

        public MFSinkWriterRecorderTests()
        {
            HResult hr = MFExtern.MFStartup(0x20070, MFStartup.Full);
            MFError.ThrowExceptionForHR(hr);

            directory = Path.Combine(Path.GetTempPath(), "MFSinkWriterRecorderTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            Tools.Logger.Init(new DirectoryInfo(Path.Combine(directory, "log")));
        }

        public void Dispose()
        {
            MFExtern.MFShutdown();
            Directory.Delete(directory, true);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void KeyframeEveryTenthOfASecond(bool hardwareAcceleration)
        {
            int frameCount = FrameRate * 2;
            int spacing = FrameRate / 10;

            string filename = Record(hardwareAcceleration, frameCount);

            IEnumerable<uint> expected = Enumerable.Range(0, frameCount / spacing).Select(i => (uint)(1 + i * spacing));
            Assert.Equal(expected, ReadSyncSamples(filename));
        }

        private string Record(bool hardwareAcceleration, int frameCount)
        {
            VideoConfig videoConfig = new VideoConfig()
            {
                RecordResolution = Height,
                RecordFrameRate = FrameRate,
                HardwareAcceleration = hardwareAcceleration,
                VideoMode = new Mode() { Width = Width, Height = Height, FrameRate = FrameRate }
            };

            MFSinkWriterRecorder recorder = new MFSinkWriterRecorder(videoConfig);
            Assert.True(recorder.StartRecording(Path.Combine(directory, "recording"), Width, Height));

            int length = Width * Height * 4;
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                byte[] pixels = new byte[length];
                for (int frame = 0; frame < frameCount; frame++)
                {
                    // A moving gradient, so the encoder has something to predict.
                    for (int i = 0; i < length; i++)
                    {
                        pixels[i] = (byte)(i / 4 % Width + frame * 4);
                    }
                    Marshal.Copy(pixels, 0, buffer, length);
                    recorder.WriteSampleFromBuffer(frame / (double)FrameRate, buffer, length);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            recorder.CleanUp();
            return recorder.Filename;
        }

        /// <summary>
        /// One-based sample numbers of the video track's sync samples (moov/trak/mdia/minf/stbl/stss).
        /// </summary>
        private static uint[] ReadSyncSamples(string filename)
        {
            byte[] data = File.ReadAllBytes(filename);
            string[] path = { "moov", "trak", "mdia", "minf", "stbl", "stss" };

            int start = 0;
            int end = data.Length;
            foreach (string type in path)
            {
                (start, end) = FindBox(data, start, end, type);
            }

            // Full box header (version and flags), then the entry count.
            uint count = ReadUInt32(data, start + 4);
            uint[] samples = new uint[count];
            for (int i = 0; i < count; i++)
            {
                samples[i] = ReadUInt32(data, start + 8 + i * 4);
            }
            return samples;
        }

        private static (int start, int end) FindBox(byte[] data, int start, int end, string type)
        {
            int position = start;
            while (position + 8 <= end)
            {
                int size = (int)ReadUInt32(data, position);
                string boxType = Encoding.ASCII.GetString(data, position + 4, 4);
                if (boxType == type)
                {
                    return (position + 8, position + size);
                }
                position += size;
            }
            throw new InvalidDataException("No " + type + " box");
        }

        private static uint ReadUInt32(byte[] data, int offset)
        {
            return (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);
        }
    }
}
