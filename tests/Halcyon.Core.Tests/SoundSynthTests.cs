using System.Text;
using Halcyon.Core;
using Xunit;

namespace Halcyon.Core.Tests;

public class SoundSynthTests
{
    public static TheoryData<string> Sounds => ["chime", "swishOpen", "swishClose", "tick", "popSmall", "popBig"];

    private static byte[] Make(string name) => name switch
    {
        "chime" => SoundSynth.Chime(),
        "swishOpen" => SoundSynth.Swish(rising: true),
        "swishClose" => SoundSynth.Swish(rising: false),
        "tick" => SoundSynth.Tick(),
        "popSmall" => SoundSynth.Pop(0),
        "popBig" => SoundSynth.Pop(1),
        _ => throw new ArgumentException(name),
    };

    private static short[] Samples(byte[] wav)
    {
        var count = BitConverter.ToInt32(wav, 40) / 2;
        var s = new short[count];
        Buffer.BlockCopy(wav, 44, s, 0, count * 2);
        return s;
    }

    [Theory, MemberData(nameof(Sounds))]
    public void IsAValidMonoWav(string name)
    {
        var wav = Make(name);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        Assert.Equal(1, BitConverter.ToInt16(wav, 20));       // PCM
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));       // mono
        Assert.Equal(44100, BitConverter.ToInt32(wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
    }

    [Theory, MemberData(nameof(Sounds))]
    public void IsShortAndSoft(string name)
    {
        var s = Samples(Make(name));
        Assert.InRange(s.Length / 44100.0, 0.03, 0.7);
        var peak = s.Max(x => Math.Abs((int)x)) / 32767.0;
        Assert.InRange(peak, SoundSynth.Peak * 0.95, SoundSynth.Peak + 0.001);
    }

    [Theory, MemberData(nameof(Sounds))]
    public void StartsAndEndsSilently(string name)
    {
        var s = Samples(Make(name));
        Assert.True(Math.Abs((int)s[0]) < 50, $"first sample {s[0]}");
        Assert.True(Math.Abs((int)s[^1]) < 50, $"last sample {s[^1]}");
    }

    [Fact]
    public void SmallBubblesPopHigherThanBigOnes()
    {
        static int Crossings(short[] s) => s.Zip(s.Skip(1)).Count(p => p.First < 0 != p.Second < 0);
        Assert.True(Crossings(Samples(SoundSynth.Pop(0))) > Crossings(Samples(SoundSynth.Pop(1))));
    }

    [Fact]
    public void IsTheSameEveryTime() => Assert.Equal(SoundSynth.Swish(true), SoundSynth.Swish(true));
}
