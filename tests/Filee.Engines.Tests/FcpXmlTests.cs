// Final Cut Pro X XML (.fcpxml) → Final Cut Pro 7 XML (.xml, <xmeml version="4">) conversion tests (#588).
// All sample projects are built in memory so tests run anywhere without external media or sample files.

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public class FcpXmlTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private async Task<string> ConvertOkAsync(string name, string fcpxml)
    {
        var input = WriteFile(name, fcpxml);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "fcp7xml" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = job.Outputs.Single();
        Assert.Equal(".xml", Path.GetExtension(output), ignoreCase: true);
        var bytes = await File.ReadAllBytesAsync(output, Ct);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], "UTF-8 without BOM");
        return Encoding.UTF8.GetString(bytes);
    }

    private async Task<FileResult> ConvertFailAsync(string name, string content)
    {
        var input = WriteFile(name, content);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "fcp7xml" });
        Assert.Equal(JobState.Failed, job.State);
        return job.Files.Single();
    }

    private static XDocument ParseOutputXml(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }

    private static string BuildSampleProject2997() =>
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE fcpxml>
        <fcpxml version="1.10">
          <resources>
            <format id="r1" name="FFVideoFormat1080p2997" frameDuration="1001/30000s" width="1920" height="1080"/>
            <asset id="r2" name="Interview A" start="0s" duration="300300/30000s" hasVideo="1" format="r1" hasAudio="1" audioChannels="2" audioRate="48000">
              <media-rep kind="original-media" src="C:\Users\Şeyma\My Videos\interview café.mp4"/>
            </asset>
            <asset id="r3" name="B-Roll" start="0s" duration="150150/30000s" hasVideo="1" format="r1" hasAudio="1" audioChannels="2" audioRate="48000">
              <media-rep kind="original-media" src="file:///Users/alice/My%20Clips/broll.mov"/>
            </asset>
            <asset id="r4" name="Music Bed" start="0s" duration="300300/30000s" hasVideo="0" hasAudio="1" audioChannels="2" audioRate="48000" src="/Users/alice/Audio Files/müzik track.wav"/>
          </resources>
          <library>
            <event name="AutoCut Export">
              <project name="AutoCut Timeline">
                <sequence format="r1" duration="300300/30000s" tcStart="3600s" tcFormat="NDF" audioLayout="stereo" audioRate="48k">
                  <spine>
                    <asset-clip name="Clip 1" ref="r2" offset="3600s" start="10010/30000s" duration="60060/30000s">
                      <conform-rate srcFrameRate="29.97"/>
                      <asset-clip name="Overlay V2" ref="r3" lane="1" offset="20020/30000s" start="0s" duration="30030/30000s"/>
                      <asset-clip name="BGM" ref="r4" lane="-1" offset="10010/30000s" start="0s" duration="90090/30000s"/>
                    </asset-clip>
                    <transition name="Cross Dissolve" offset="3602s" duration="10010/30000s"/>
                    <gap name="Silence" offset="108060060/30000s" duration="30030/30000s"/>
                    <asset-clip name="Clip 2 Disabled" ref="r2" offset="108090090/30000s" start="100100/30000s" duration="60060/30000s" enabled="0"/>
                  </spine>
                </sequence>
              </project>
            </event>
          </library>
        </fcpxml>
        """;

    [Fact]
    public async Task Converts_2997_fcpxml_with_spine_gap_connected_clip_audio_only_disabled_and_linking()
    {
        var xml = await ConvertOkAsync("autocut.fcpxml", BuildSampleProject2997());
        Assert.Contains("<!DOCTYPE xmeml>", xml);

        var doc = ParseOutputXml(xml);
        var root = doc.Root!;
        Assert.Equal("xmeml", root.Name.LocalName);
        Assert.Equal("4", root.Attribute("version")?.Value);

        var seq = root.Element("sequence")!;
        Assert.Equal("AutoCut Timeline", seq.Element("name")?.Value);
        Assert.Equal("300", seq.Element("duration")?.Value);
        Assert.Equal("30", seq.Element("rate")?.Element("timebase")?.Value);
        Assert.Equal("TRUE", seq.Element("rate")?.Element("ntsc")?.Value);

        // tcStart = 3600s at 30000/1001 fps rounds to 107892 frames.
        var tc = seq.Element("timecode")!;
        Assert.Equal("107892", tc.Element("frame")?.Value);
        Assert.Equal("NDF", tc.Element("displayformat")?.Value);

        var video = seq.Element("media")!.Element("video")!;
        var sample = video.Element("format")!.Element("samplecharacteristics")!;
        Assert.Equal("1920", sample.Element("width")?.Value);
        Assert.Equal("1080", sample.Element("height")?.Value);

        var videoTracks = video.Elements("track").ToList();
        Assert.Equal(2, videoTracks.Count);

        // V1: Clip 1 (frames 0..60, in 10..70, enabled TRUE) + gap (60..90) + Clip 2 Disabled (90..150, in 100..160, enabled FALSE).
        var v1Clips = videoTracks[0].Elements("clipitem").ToList();
        Assert.Equal(2, v1Clips.Count);

        var c1 = v1Clips[0];
        Assert.Equal("Clip 1", c1.Element("name")?.Value);
        Assert.Equal("TRUE", c1.Element("enabled")?.Value);
        Assert.Equal("300", c1.Element("duration")?.Value);
        Assert.Equal("0", c1.Element("start")?.Value);
        Assert.Equal("60", c1.Element("end")?.Value);
        Assert.Equal("10", c1.Element("in")?.Value);
        Assert.Equal("70", c1.Element("out")?.Value);

        var c2 = v1Clips[1];
        Assert.Equal("Clip 2 Disabled", c2.Element("name")?.Value);
        Assert.Equal("FALSE", c2.Element("enabled")?.Value);
        Assert.Equal("90", c2.Element("start")?.Value);
        Assert.Equal("150", c2.Element("end")?.Value);
        Assert.Equal("100", c2.Element("in")?.Value);
        Assert.Equal("160", c2.Element("out")?.Value);

        // V2: Connected clip on lane="1" anchored at parent offset (0) + (20 - 10) = frame 10, duration 30 → 10..40.
        var v2Clips = videoTracks[1].Elements("clipitem").ToList();
        var overlay = Assert.Single(v2Clips);
        Assert.Equal("Overlay V2", overlay.Element("name")?.Value);
        Assert.Equal("10", overlay.Element("start")?.Value);
        Assert.Equal("40", overlay.Element("end")?.Value);
        Assert.Equal("0", overlay.Element("in")?.Value);
        Assert.Equal("30", overlay.Element("out")?.Value);

        // <file id="..."> defined ONCE per asset and referenced by id everywhere else.
        var allFiles = doc.Descendants("file").ToList();
        var fullFiles = allFiles.Where(f => f.HasElements).ToList();
        Assert.Equal(3, fullFiles.Count);
        Assert.Equal(fullFiles.Count, fullFiles.Select(f => f.Attribute("id")?.Value).Distinct().Count());
        // Clip 2 reuses r2 (file-1) as an empty <file id="file-1" /> reference.
        var c1FileId = c1.Element("file")!.Attribute("id")!.Value;
        Assert.True(c1.Element("file")!.HasElements);
        Assert.Equal(c1FileId, c2.Element("file")!.Attribute("id")!.Value);
        Assert.False(c2.Element("file")!.HasElements);

        // <pathurl> encoding: Windows path with spaces and non-ASCII, existing file:// URL kept as is, POSIX path with spaces and non-ASCII.
        var pathUrls = fullFiles.Select(f => f.Element("pathurl")?.Value).ToList();
        Assert.Contains("file://localhost/C:/Users/%C5%9Eeyma/My%20Videos/interview%20caf%C3%A9.mp4", pathUrls);
        Assert.Contains("file:///Users/alice/My%20Clips/broll.mov", pathUrls);
        Assert.Contains("file://localhost/Users/alice/Audio%20Files/m%C3%BCzik%20track.wav", pathUrls);

        // Audio tracks: stereo clips on paired mono tracks, linked to their video clipitems.
        var audioTracks = seq.Element("media")!.Element("audio")!.Elements("track").ToList();
        Assert.True(audioTracks.Count >= 4);

        var c1Id = c1.Attribute("id")!.Value;
        var c1Links = c1.Elements("link").ToList();
        Assert.Equal(3, c1Links.Count); // V1 + A1 + A2
        Assert.Contains(c1Links, l => l.Element("linkclipref")?.Value == c1Id && l.Element("mediatype")?.Value == "video");
        var linkedAudioIds = c1Links.Where(l => l.Element("mediatype")?.Value == "audio")
            .Select(l => l.Element("linkclipref")!.Value).ToList();
        Assert.Equal(2, linkedAudioIds.Count);

        var allAudioClipItems = audioTracks.SelectMany(t => t.Elements("clipitem")).ToDictionary(x => x.Attribute("id")!.Value);
        foreach (var audioId in linkedAudioIds)
        {
            var audioItem = allAudioClipItems[audioId];
            Assert.Equal("0", audioItem.Element("start")?.Value);
            Assert.Equal("60", audioItem.Element("end")?.Value);
            Assert.Contains(audioItem.Elements("link"), l => l.Element("linkclipref")?.Value == c1Id);
        }

        // Audio-only connected clip "BGM" appears only on audio tracks (stereo pair linked to each other, no video).
        var bgmClips = allAudioClipItems.Values.Where(x => x.Element("name")?.Value == "BGM").ToList();
        Assert.Equal(2, bgmClips.Count);
        Assert.All(bgmClips, b =>
        {
            Assert.Equal("0", b.Element("start")?.Value);
            Assert.Equal("90", b.Element("end")?.Value);
            Assert.DoesNotContain(b.Elements("link"), l => l.Element("mediatype")?.Value == "video");
        });
        Assert.DoesNotContain(videoTracks.SelectMany(t => t.Elements("clipitem")), v => v.Element("name")?.Value == "BGM");
    }

    [Fact]
    public async Task Converts_25fps_fcpxml_with_clip_nested_video_audio_and_ref_clip()
    {
        const string fcpxml25 = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.9">
              <resources>
                <format id="r1" name="FFVideoFormat1080p25" frameDuration="1/25s" width="1280" height="720"/>
                <asset id="r2" name="Shot 1" src="file:///media/shot%201.mov" start="0s" duration="10s" hasVideo="1" hasAudio="1" audioChannels="1" audioRate="48000"/>
                <media id="r3" name="Compound Intro">
                  <sequence format="r1" duration="2s"/>
                </media>
              </resources>
              <library>
                <event name="PAL Event">
                  <project name="PAL Project">
                    <sequence format="r1" tcStart="0s" duration="6s">
                      <spine>
                        <clip name="Nested Clip" offset="0s" start="1s" duration="4s">
                          <video ref="r2" offset="0s" start="0s" duration="10s"/>
                          <audio ref="r2" lane="-1" offset="0s" start="0s" duration="10s"/>
                        </clip>
                        <ref-clip name="Intro Compound" ref="r3" offset="4s" start="0s" duration="2s"/>
                      </spine>
                    </sequence>
                  </project>
                </event>
              </library>
            </fcpxml>
            """;

        var xml = await ConvertOkAsync("pal.fcpxml", fcpxml25);
        var doc = ParseOutputXml(xml);
        var seq = doc.Root!.Element("sequence")!;

        Assert.Equal("PAL Project", seq.Element("name")?.Value);
        Assert.Equal("150", seq.Element("duration")?.Value); // 6s * 25fps
        Assert.Equal("25", seq.Element("rate")?.Element("timebase")?.Value);
        Assert.Equal("FALSE", seq.Element("rate")?.Element("ntsc")?.Value);

        var sample = seq.Element("media")!.Element("video")!.Element("format")!.Element("samplecharacteristics")!;
        Assert.Equal("1280", sample.Element("width")?.Value);
        Assert.Equal("720", sample.Element("height")?.Value);

        var v1 = seq.Element("media")!.Element("video")!.Elements("track").First().Elements("clipitem").ToList();
        Assert.Equal(2, v1.Count);
        Assert.Equal("Nested Clip", v1[0].Element("name")?.Value);
        Assert.Equal(("0", "100", "25", "125"), (v1[0].Element("start")?.Value, v1[0].Element("end")?.Value, v1[0].Element("in")?.Value, v1[0].Element("out")?.Value));
        Assert.Equal("Intro Compound", v1[1].Element("name")?.Value);
        Assert.Equal(("100", "150", "0", "50"), (v1[1].Element("start")?.Value, v1[1].Element("end")?.Value, v1[1].Element("in")?.Value, v1[1].Element("out")?.Value));

        // Mono audio track linked to Nested Clip.
        var audioTracks = seq.Element("media")!.Element("audio")!.Elements("track").ToList();
        var a1 = Assert.Single(audioTracks);
        var audioItem = Assert.Single(a1.Elements("clipitem"));
        Assert.Equal(("0", "100", "25", "125"), (audioItem.Element("start")?.Value, audioItem.Element("end")?.Value, audioItem.Element("in")?.Value, audioItem.Element("out")?.Value));
        Assert.Contains(v1[0].Elements("link"), l => l.Element("linkclipref")?.Value == audioItem.Attribute("id")?.Value);
    }

    [Theory]
    [InlineData("1001/30000s", 1001, 30000, 1)]
    [InlineData("3600s", 3600, 1, 107892)]
    [InlineData("0s", 0, 1, 0)]
    [InlineData(null, 0, 1, 0)]
    [InlineData("", 0, 1, 0)]
    [InlineData("1.5s", 3, 2, 45)]
    public void Parses_rational_times_and_rounds_to_frames(string? raw, long expectedNum, long expectedDen, long framesAt2997)
    {
        var time = RationalTime.Parse(raw);
        Assert.Equal(expectedNum, time.Numerator);
        Assert.Equal(expectedDen, time.Denominator);
        Assert.Equal(framesAt2997, time.ToFrames(new RationalTime(1001, 30000)));
    }

    [Theory]
    [InlineData("1001/30000s", 30, true)]
    [InlineData("1/25s", 25, false)]
    [InlineData("1001/24000s", 24, true)]
    [InlineData("1/24s", 24, false)]
    [InlineData("1/30s", 30, false)]
    [InlineData("1/50s", 50, false)]
    [InlineData("1001/60000s", 60, true)]
    [InlineData("1/60s", 60, false)]
    public void Derives_fcp7_rate_from_frame_duration(string frameDuration, int expectedTimebase, bool expectedNtsc)
    {
        var rate = FcpRate.FromFrameDuration(RationalTime.Parse(frameDuration, required: true));
        Assert.Equal(expectedTimebase, rate.Timebase);
        Assert.Equal(expectedNtsc, rate.Ntsc);
    }

    [Fact]
    public void Rounding_to_frames_is_exact_at_half_frame_boundaries()
    {
        var fd = new RationalTime(1, 25); // 0.04s per frame
        Assert.Equal(1, new RationalTime(59, 1000).ToFrames(fd)); // 1.475 → 1
        Assert.Equal(2, new RationalTime(60, 1000).ToFrames(fd)); // 1.500 → 2 (away from zero)
        Assert.Equal(2, new RationalTime(61, 1000).ToFrames(fd)); // 1.525 → 2
    }

    [Fact]
    public async Task Refuses_plain_xml_that_is_not_fcpxml()
    {
        var file = await ConvertFailAsync("plain.fcpxml", "<root><item>hello</item></root>");
        Assert.Equal("error.fcpxml_not_fcpxml", file.ErrorKey);
    }

    [Fact]
    public async Task Refuses_fcpxml_with_no_sequence()
    {
        const string noSeq = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.10">
              <resources>
                <format id="r1" frameDuration="1/25s" width="1920" height="1080"/>
              </resources>
              <library><event name="Empty"/></library>
            </fcpxml>
            """;
        var file = await ConvertFailAsync("empty.fcpxml", noSeq);
        Assert.Equal("error.fcpxml_no_sequence", file.ErrorKey);
    }

    [Fact]
    public async Task Refuses_unsupported_version_1_5()
    {
        const string v15 = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.5">
              <resources><format id="r1" frameDuration="1/25s" width="1920" height="1080"/></resources>
              <library><event><project><sequence format="r1"><spine/></sequence></project></event></library>
            </fcpxml>
            """;
        var file = await ConvertFailAsync("old.fcpxml", v15);
        Assert.Equal("error.fcpxml_unsupported_version", file.ErrorKey);
        Assert.Equal("1.5", file.ErrorDetail);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("10/0s")]
    [InlineData("1/2/3s")]
    [InlineData("10")]
    public async Task Refuses_malformed_times(string badTime)
    {
        var xml = string.Create(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.10">
              <resources>
                <format id="r1" frameDuration="1/25s" width="1920" height="1080"/>
                <asset id="r2" name="A" src="file:///a.mp4" duration="10s" hasVideo="1"/>
              </resources>
              <library><event><project><sequence format="r1"><spine>
                <asset-clip ref="r2" offset="0s" duration="{badTime}"/>
              </spine></sequence></project></event></library>
            </fcpxml>
            """);
        var file = await ConvertFailAsync("badtime.fcpxml", xml);
        Assert.Equal("error.fcpxml_malformed_time", file.ErrorKey);
    }

    [Fact]
    public async Task Refuses_dtd_entity_expansion_safely()
    {
        var secret = WriteFile("secret.txt", "TOP_SECRET_VALUE");
        var secretUri = new Uri(secret).AbsoluteUri;
        var xxe = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE fcpxml [
              <!ENTITY xxe SYSTEM "{secretUri}">
            ]>
            <fcpxml version="1.10">
              <resources><format id="r1" frameDuration="1/25s" width="1920" height="1080"/></resources>
              <library><event><project name="&xxe;"><sequence format="r1"><spine/></sequence></project></event></library>
            </fcpxml>
            """;
        var file = await ConvertFailAsync("xxe.fcpxml", xxe);
        Assert.Equal("error.fcpxml_not_fcpxml", file.ErrorKey);
        Assert.DoesNotContain("TOP_SECRET_VALUE", file.ErrorDetail ?? "");
    }

    [Fact]
    public void Routes_fcpxml_to_fcp7xml_and_keeps_generic_xml_separate()
    {
        var planner = fx.Catalog.CreatePlanner();

        var toFcp7 = planner.Plan("fcpxml", "fcp7xml");
        Assert.NotNull(toFcp7);
        var step = Assert.Single(toFcp7.Steps);
        Assert.Equal("fcpxml", step.Converter.Id);

        // fcpxml must not accidentally route to generic XML, and generic xml must not route to fcp7xml.
        Assert.Null(planner.Plan("fcpxml", "xml"));
        Assert.Null(planner.Plan("xml", "fcp7xml"));

        // Generic XML data routes remain intact.
        var xmlToJson = planner.Plan("xml", "json");
        Assert.NotNull(xmlToJson);
        Assert.Equal("data", Assert.Single(xmlToJson.Steps).Converter.Id);
    }
}
