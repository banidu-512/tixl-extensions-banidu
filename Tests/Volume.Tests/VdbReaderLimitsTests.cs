using System.IO;
using T3.Core.DataTypes.Volume;
using T3.Core.DataTypes.Volume.IO;
using Xunit;

namespace Lib.Tests.Volume;

/// <summary>
/// The .vdb reader buffers the whole file, so a hostile or accidental huge file must be refused
/// before it is read - and the seekable path must still parse a real file correctly.
/// </summary>
public class VdbReaderLimitsTests
{
    /// <summary>A stream that reports a huge length without allocating it.</summary>
    private sealed class OversizedSeekableStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 4L * 1024 * 1024 * 1024; // 4 GB
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("must not be read");

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void OversizedFileIsRefusedBeforeReading()
    {
        using var stream = new OversizedSeekableStream();
        var error = Assert.Throws<InvalidDataException>(() => VdbFile.Load(stream));
        Assert.Contains("reader limit", error.Message);
    }

    [Fact]
    public void RealFileStillParsesWithTheSingleCopyPath()
    {
        // The shipped example volume exercises the seekable single-allocation path end to end.
        var path = "D:/CrossTixlClaude/Operators/Examples/Assets/volumes/bunny.vdb";
        if (!File.Exists(path))
            return;

        using var stream = File.OpenRead(path);
        var volume = VdbFile.Load(stream);
        Assert.NotNull(volume);
        Assert.NotEmpty(volume.Grids);
    }

    [Fact]
    public void SmallStreamReachesTheParser()
    {
        // An empty stream is invalid content, not a refusal: the point is that a correctly sized
        // buffer reaches the parser at all, so any exception is a parse exception, not the limit.
        using var stream = new MemoryStream();
        var error = Record.Exception(() => VdbFile.Load(stream));
        Assert.NotNull(error);
        Assert.DoesNotContain("reader limit", error.Message);
    }
}
