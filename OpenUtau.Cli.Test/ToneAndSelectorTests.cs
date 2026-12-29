using OpenUtau.Cli.Cli;
using OpenUtau.Cli.Runtime;
using OpenUtau.Core.Ustx;
using Xunit;

namespace OpenUtau.Cli.Test {
    public class ToneAndSelectorTests {
        [Theory]
        [InlineData("60", 60)]
        [InlineData("0", 0)]
        [InlineData("127", 127)]
        [InlineData("C4", 60)]
        [InlineData("A4", 69)]
        [InlineData("F#3", 54)]
        [InlineData("Bb5", 82)]
        [InlineData("c-1", 0)]
        public void ParseTone_ValidInputsReturnExpectedMidi(string input, int expected) {
            Assert.Equal(expected, CliHost.ParseTone(input));
        }

        [Theory]
        [InlineData("128")]
        [InlineData("-1")]
        [InlineData("H4")]
        [InlineData("abc")]
        public void ParseTone_InvalidInputsThrowUsageException(string input) {
            Assert.Throws<CliUsageException>(() => CliHost.ParseTone(input));
        }

        [Fact]
        public void ResolveTrackAndPart_ByIndexNameAndQualifiedTrackPart() {
            var proj = Core.Format.Ustx.Create();
            proj.tracks[0].TrackName = "Lead";
            proj.tracks[0].TrackNo = 0;
            var t1 = new UTrack(proj) { TrackNo = 1, TrackName = "Harmony" };
            proj.tracks.Add(t1);

            var p0 = new UVoicePart { name = "Verse", trackNo = 0, position = 0 };
            var p1 = new UVoicePart { name = "Verse", trackNo = 1, position = 0 };
            proj.parts.Add(p0);
            proj.parts.Add(p1);

            Assert.Same(t1, CliHost.ResolveTrack(proj, "1"));
            Assert.Same(t1, CliHost.ResolveTrack(proj, "Harmony"));
            Assert.Same(p0, CliHost.ResolvePart(proj, "0"));
            Assert.Same(p1, CliHost.ResolvePart(proj, "1:Verse"));
            Assert.Same(p1, CliHost.ResolvePart(proj, "Harmony:0"));
            Assert.Throws<CliRuntimeException>(() => CliHost.ResolvePart(proj, "Verse"));
        }
    }
}
