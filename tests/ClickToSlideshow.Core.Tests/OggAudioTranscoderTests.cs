using ClickToSlideshow.Core.Audio;

namespace ClickToSlideshow.Core.Tests;

// Fixtures in TestData are 1-second 440 Hz mono tones encoded by ffmpeg. Checking pitch and length
// (not just "produced a file") is what proves the decoder returned the real audio rather than
// silence or noise of the right size.
public class OggAudioTranscoderTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), "ClickToSlideshowTests", Guid.NewGuid().ToString());

    public OggAudioTranscoderTests() => Directory.CreateDirectory(_tempDirectory);

    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    [Fact]
    public void DecodeToWav_VorbisFile_ProducesMonoWavOfTheSamePitchAndLength()
    {
        string wavPath = Path.Combine(_tempDirectory, "vorbis.wav");

        OggAudioTranscoder.DecodeToWav(Fixture("tone440.ogg"), wavPath);

        WavInfo wav = ReadWav(wavPath);
        Assert.Equal(44100, wav.SampleRate);
        Assert.Equal(1, wav.Channels);
        Assert.InRange(wav.Seconds, 0.95, 1.1);
        Assert.InRange(wav.DominantFrequencyHz, 430, 450);
    }

    [Theory]
    [InlineData("tone440.opus")]
    [InlineData("tone440-opus-in.ogg")]
    public void DecodeToWav_OpusFile_ProducesStereoWavOfTheSamePitchAndLength(string fixtureName)
    {
        // The second case is an Opus stream in an .ogg container: the Vorbis-first path for .ogg
        // has to fall back rather than fail.
        string wavPath = Path.Combine(_tempDirectory, "opus.wav");

        OggAudioTranscoder.DecodeToWav(Fixture(fixtureName), wavPath);

        WavInfo wav = ReadWav(wavPath);
        Assert.Equal(48000, wav.SampleRate);
        Assert.Equal(2, wav.Channels);
        Assert.InRange(wav.Seconds, 0.95, 1.1);
        Assert.InRange(wav.DominantFrequencyHz, 430, 450);
    }

    [Fact]
    public void DecodeToWav_CorruptFile_ThrowsAndLeavesNoWavBehind()
    {
        string corruptPath = Path.Combine(_tempDirectory, "corrupt.ogg");
        File.WriteAllBytes(corruptPath, Enumerable.Range(0, 2000).Select(i => (byte)(i * 31)).ToArray());
        string wavPath = Path.Combine(_tempDirectory, "corrupt.wav");

        Assert.ThrowsAny<Exception>(() => OggAudioTranscoder.DecodeToWav(corruptPath, wavPath));

        // A leftover file here would be served by the cache as a finished decode.
        Assert.Empty(Directory.GetFiles(_tempDirectory, "corrupt.wav*"));
    }

    [Fact]
    public async Task EnsurePlayablePathAsync_NonOggFile_ReturnsTheSourceUntouched()
    {
        string mp3Path = Path.Combine(_tempDirectory, "song.mp3");

        Assert.Equal(mp3Path, await OggAudioTranscoder.EnsurePlayablePathAsync(mp3Path));
    }

    [Fact]
    public async Task EnsurePlayablePathAsync_OggFile_ReturnsDecodedWavAndReusesItOnSecondCall()
    {
        string source = Path.Combine(_tempDirectory, "cached.ogg");
        File.Copy(Fixture("tone440.ogg"), source);

        string first = await OggAudioTranscoder.EnsurePlayablePathAsync(source);
        DateTime firstWrite = File.GetLastWriteTimeUtc(first);
        await Task.Delay(50);
        string second = await OggAudioTranscoder.EnsurePlayablePathAsync(source);

        try
        {
            Assert.Equal(first, second);
            Assert.EndsWith(".wav", first);
            Assert.InRange(ReadWav(first).Seconds, 0.95, 1.1);
            // Touched on a hit (so pruning spares it) but not rewritten: length is unchanged.
            Assert.True(File.GetLastWriteTimeUtc(second) >= firstWrite);
        }
        finally
        {
            File.Delete(first);
        }
    }

    private sealed record WavInfo(int SampleRate, int Channels, double Seconds, double DominantFrequencyHz);

    private static WavInfo ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int channels = BitConverter.ToInt16(bytes, 22);
        int sampleRate = BitConverter.ToInt32(bytes, 24);
        int dataBytes = BitConverter.ToInt32(bytes, 40);
        Assert.Equal(bytes.Length - 44, dataBytes);

        int frames = dataBytes / (2 * channels);
        double seconds = frames / (double)sampleRate;

        // First channel only, skipping the first and last tenth (codec ramp-up/padding): a pure
        // tone crosses zero twice per cycle.
        int start = frames / 10;
        int end = frames - frames / 10;
        int crossings = 0;
        short previous = BitConverter.ToInt16(bytes, 44 + start * channels * 2);
        for (int i = start + 1; i < end; i++)
        {
            short current = BitConverter.ToInt16(bytes, 44 + i * channels * 2);
            if ((previous < 0) != (current < 0))
            {
                crossings++;
            }

            previous = current;
        }

        double analysedSeconds = (end - start) / (double)sampleRate;
        return new WavInfo(sampleRate, channels, seconds, crossings / (2 * analysedSeconds));
    }
}
