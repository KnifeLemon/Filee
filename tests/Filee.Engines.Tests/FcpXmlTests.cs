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

    /// <summary>A 25 fps project with a film (r2, picture and stereo sound) and <paramref name="spine"/> on its timeline.</summary>
    private static string Project(string spine, string format = "frameDuration=\"1/25s\"", string src = "file:///film.mp4") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <fcpxml version="1.10">
          <resources>
            <format id="r1" {format} width="1920" height="1080"/>
            <asset id="r2" name="Film" src="{src}" duration="100s" hasVideo="1" hasAudio="1" audioChannels="2"/>
            <effect id="r9" name="Basic Title" uid=".../Titles.localized/Basic Title.moti"/>
          </resources>
          <library><event><project name="P"><sequence format="r1"><spine>{spine}</spine></sequence></project></event></library>
        </fcpxml>
        """;

    private static FcpXml.Timeline Read(string spine) => FcpXml.ParseDocument(XDocument.Parse(Project(spine)), "P", Ct);

    [Theory]
    [InlineData("", true, true)]
    [InlineData("srcEnable=\"all\"", true, true)]
    [InlineData("srcEnable=\"video\"", true, false)]
    [InlineData("srcEnable=\"audio\"", false, true)]
    public void A_clip_keeps_only_the_picture_or_the_sound_that_is_on(string enable, bool picture, bool sound)
    {
        var timeline = Read($"""
            <gap offset="0s" duration="10s" start="0s">
              <asset-clip ref="r2" lane="1" offset="2s" duration="4s" {enable}/>
            </gap>
            """);

        var clip = Assert.Single(timeline.Clips);
        Assert.Equal(picture, clip.VideoAsset is not null);
        Assert.Equal(sound, clip.AudioAsset is not null);
        Assert.Equal(sound ? 2 : 0, clip.AudioChannels);
        Assert.Equal((50L, 150L), (clip.StartFrame, clip.EndFrame));
        Assert.False(timeline.ClipsLeftOut);
    }

    [Theory]
    [InlineData("<title ref=\"r9\" offset=\"0s\" duration=\"5s\"/>")]
    [InlineData("<video ref=\"r9\" offset=\"0s\" duration=\"5s\"/>")]
    [InlineData("<mc-clip ref=\"r8\" offset=\"0s\" duration=\"5s\"><mc-source angleID=\"a\"/></mc-clip>")]
    [InlineData("<gap offset=\"0s\" duration=\"5s\"><title ref=\"r9\" lane=\"1\" offset=\"1s\" duration=\"2s\"/></gap>")]
    public async Task Clips_that_cannot_be_converted_are_left_out_with_a_notice(string leftOut)
    {
        var input = WriteFile("left.fcpxml", Project(leftOut + "<asset-clip ref=\"r2\" offset=\"5s\" duration=\"4s\"/>"));
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "fcp7xml" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("notice.fcpxml_clips_left_out", job.Files.Single().NoticeKey);
        var items = ParseOutputXml(await File.ReadAllTextAsync(job.Outputs.Single(), Ct)).Descendants("clipitem").ToList();
        Assert.Equal(3, items.Count); // the picture and both sound channels of the clip after it
        Assert.All(items, i => Assert.Equal("125", i.Element("start")!.Value));
    }

    [Fact]
    public async Task A_timeline_converted_whole_has_no_notice()
    {
        var job = await fx.ConvertAsync([WriteFile("sample.fcpxml", BuildSampleProject2997())], new Preset { TargetFormat = "fcp7xml" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Null(job.Files.Single().NoticeKey);
    }

    [Fact]
    public void What_is_connected_to_a_title_stays_on_the_timeline()
    {
        var timeline = Read("""
            <title ref="r9" offset="0s" start="10s" duration="5s">
              <asset-clip ref="r2" lane="1" offset="11s" duration="2s"/>
            </title>
            """);
        Assert.True(timeline.ClipsLeftOut);
        Assert.Equal((25L, 75L), (Assert.Single(timeline.Clips).StartFrame, timeline.Clips[0].EndFrame));
    }

    [Fact]
    public void An_audition_becomes_its_picked_clip_in_its_place()
    {
        var timeline = Read("""
            <audition offset="0s">
              <asset-clip name="Picked" ref="r2" duration="3s"/>
              <asset-clip name="Other" ref="r2" duration="9s"/>
            </audition>
            <gap duration="5s" start="0s">
              <audition lane="1" offset="1s"><asset-clip name="Above" ref="r2" duration="2s"/><asset-clip name="Other" ref="r2" duration="4s"/></audition>
            </gap>
            """);

        Assert.False(timeline.ClipsLeftOut);
        Assert.Equal([("Picked", 0, 0L, 75L), ("Above", 1, 100L, 150L)],
            timeline.Clips.Select(c => (c.Name, c.Lane, c.StartFrame, c.EndFrame)));
    }

    [Fact]
    public async Task Sync_clip_on_spine_emits_video_and_separate_lane_audio_at_expected_times()
    {
        const string fcpxml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.10">
              <resources>
                <format id="r1" name="FFVideoFormat1080p25" frameDuration="1/25s" width="1920" height="1080"/>
                <asset id="r2" name="Cam A" src="file:///media/camA.mov" start="0s" duration="30s" hasVideo="1" format="r1" hasAudio="0"/>
                <asset id="r3" name="Boom Mic" src="file:///media/boom.wav" start="0s" duration="60s" hasVideo="0" hasAudio="1" audioChannels="2" audioRate="48000"/>
              </resources>
              <library><event><project name="Sync Test"><sequence format="r1" tcStart="0s" duration="7s">
                <spine>
                  <gap offset="0s" duration="2s"/>
                  <sync-clip name="Take 1" offset="2s" start="0s" duration="5s">
                    <asset-clip name="Cam A" ref="r2" offset="0s" start="0s" duration="5s"/>
                    <asset-clip name="Boom Mic" ref="r3" lane="-1" offset="0s" start="0s" duration="5s"/>
                    <sync-source sourceID="storyline">
                      <audio-role-source role="dialogue.dialogue-1" active="0"/>
                    </sync-source>
                  </sync-clip>
                </spine>
              </sequence></project></event></library>
            </fcpxml>
            """;

        var input = WriteFile("sync-spine.fcpxml", fcpxml);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "fcp7xml" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Null(job.Files.Single().NoticeKey);

        var doc = ParseOutputXml(await File.ReadAllTextAsync(job.Outputs.Single(), Ct));
        var seq = doc.Root!.Element("sequence")!;
        Assert.Equal("175", seq.Element("duration")?.Value);

        var v1 = Assert.Single(seq.Element("media")!.Element("video")!.Elements("track"));
        var videoItem = Assert.Single(v1.Elements("clipitem"));
        Assert.Equal("Cam A", videoItem.Element("name")?.Value);
        Assert.Equal(("50", "175", "0", "125"),
            (videoItem.Element("start")?.Value, videoItem.Element("end")?.Value, videoItem.Element("in")?.Value, videoItem.Element("out")?.Value));

        var audioTracks = seq.Element("media")!.Element("audio")!.Elements("track").ToList();
        Assert.Equal(2, audioTracks.Count);
        var audioItems = audioTracks.Select(t => Assert.Single(t.Elements("clipitem"))).ToList();
        Assert.All(audioItems, a =>
        {
            Assert.Equal("Boom Mic", a.Element("name")?.Value);
            Assert.Equal(("50", "175", "0", "125"),
                (a.Element("start")?.Value, a.Element("end")?.Value, a.Element("in")?.Value, a.Element("out")?.Value));
        });

        var fileUrls = doc.Descendants("file").Where(f => f.HasElements).Select(f => f.Element("pathurl")?.Value).ToList();
        Assert.Contains("file:///media/camA.mov", fileUrls);
        Assert.Contains("file:///media/boom.wav", fileUrls);
    }

    [Fact]
    public void Sync_clip_with_trimmed_head_shifts_times_and_trims_overflowing_children()
    {
        const string fcpxml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.10">
              <resources>
                <format id="r1" name="FFVideoFormat1080p25" frameDuration="1/25s" width="1920" height="1080"/>
                <asset id="r2" name="Cam A" src="file:///camA.mov" start="0s" duration="30s" hasVideo="1" format="r1" hasAudio="0"/>
                <asset id="r3" name="Boom" src="file:///boom.wav" start="0s" duration="60s" hasVideo="0" hasAudio="1" audioChannels="2" audioRate="48000"/>
              </resources>
              <library><event><project name="Trimmed Sync"><sequence format="r1" tcStart="0s">
                <spine>
                  <sync-clip name="Trimmed" offset="4s" start="2s" duration="5s">
                    <asset-clip name="Cam A" ref="r2" offset="0s" start="1s" duration="10s"/>
                    <asset-clip name="Boom Full" ref="r3" lane="-1" offset="0s" start="0s" duration="50s"/>
                    <asset-clip name="Boom Late" ref="r3" lane="-2" offset="3s" start="0s" duration="20s"/>
                    <asset-clip name="Before Window" ref="r3" lane="-3" offset="0s" start="0s" duration="2s"/>
                  </sync-clip>
                </spine>
              </sequence></project></event></library>
            </fcpxml>
            """;

        var timeline = FcpXml.ParseDocument(XDocument.Parse(fcpxml), "Trimmed Sync", Ct);

        Assert.False(timeline.ClipsLeftOut);
        Assert.Equal(225L, timeline.DurationFrames);
        Assert.Equal(3, timeline.Clips.Count);

        var cam = timeline.Clips[0];
        Assert.Equal(("Cam A", 0, 100L, 225L, 75L, 200L),
            (cam.Name, cam.Lane, cam.StartFrame, cam.EndFrame, cam.InFrame, cam.OutFrame));
        Assert.NotNull(cam.VideoAsset);
        Assert.Null(cam.AudioAsset);

        var boomFull = timeline.Clips[1];
        Assert.Equal(("Boom Full", -1, 100L, 225L, 50L, 175L),
            (boomFull.Name, boomFull.Lane, boomFull.StartFrame, boomFull.EndFrame, boomFull.AudioInFrame, boomFull.AudioOutFrame));
        Assert.Null(boomFull.VideoAsset);
        Assert.NotNull(boomFull.AudioAsset);

        var boomLate = timeline.Clips[2];
        Assert.Equal(("Boom Late", -2, 125L, 225L, 0L, 100L),
            (boomLate.Name, boomLate.Lane, boomLate.StartFrame, boomLate.EndFrame, boomLate.AudioInFrame, boomLate.AudioOutFrame));
    }

    [Fact]
    public void Sync_clip_nested_in_connected_lane_inherits_lane_and_enabled_state()
    {
        const string fcpxml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fcpxml version="1.10">
              <resources>
                <format id="r1" name="FFVideoFormat1080p25" frameDuration="1/25s" width="1920" height="1080"/>
                <asset id="r2" name="Main" src="file:///main.mov" start="0s" duration="30s" hasVideo="1" format="r1" hasAudio="0"/>
                <asset id="r3" name="B-Roll" src="file:///broll.mov" start="0s" duration="30s" hasVideo="1" format="r1" hasAudio="0"/>
                <asset id="r4" name="Ext Mic" src="file:///mic.wav" start="0s" duration="30s" hasVideo="0" hasAudio="1" audioChannels="1" audioRate="48000"/>
              </resources>
              <library><event><project name="Connected Sync"><sequence format="r1" tcStart="0s">
                <spine>
                  <asset-clip name="Main" ref="r2" offset="0s" start="0s" duration="10s">
                    <sync-clip name="Connected Sync" lane="1" offset="2s" start="1s" duration="4s" enabled="0">
                      <asset-clip name="B-Roll" ref="r3" offset="0s" start="0s" duration="10s"/>
                      <audio name="Ext Mic" ref="r4" lane="-1" offset="0s" start="0s" duration="10s"/>
                    </sync-clip>
                  </asset-clip>
                </spine>
              </sequence></project></event></library>
            </fcpxml>
            """;

        var timeline = FcpXml.ParseDocument(XDocument.Parse(fcpxml), "Connected Sync", Ct);

        Assert.False(timeline.ClipsLeftOut);
        Assert.Equal(3, timeline.Clips.Count);

        Assert.Equal(("Main", 0, 0L, 250L, true),
            (timeline.Clips[0].Name, timeline.Clips[0].Lane, timeline.Clips[0].StartFrame, timeline.Clips[0].EndFrame, timeline.Clips[0].Enabled));
        Assert.Equal(("B-Roll", 1, 50L, 150L, 25L, 125L, false),
            (timeline.Clips[1].Name, timeline.Clips[1].Lane, timeline.Clips[1].StartFrame, timeline.Clips[1].EndFrame,
                timeline.Clips[1].InFrame, timeline.Clips[1].OutFrame, timeline.Clips[1].Enabled));
        Assert.Equal(("Ext Mic", -1, 50L, 150L, 25L, 125L, false),
            (timeline.Clips[2].Name, timeline.Clips[2].Lane, timeline.Clips[2].StartFrame, timeline.Clips[2].EndFrame,
                timeline.Clips[2].AudioInFrame, timeline.Clips[2].AudioOutFrame, timeline.Clips[2].Enabled));
    }

    [Fact]
    public async Task Sync_clip_with_unreadable_or_malformed_child_matches_clip_behavior()
    {
        // Unreadable child (<title>) is skipped with a notice while valid siblings stay, just like in <clip>.
        var syncWithTitle = Read("""
            <sync-clip offset="0s" duration="5s">
              <asset-clip name="Cam" ref="r2" offset="0s" duration="5s"/>
              <title ref="r9" lane="1" offset="1s" duration="2s"/>
            </sync-clip>
            """);
        var clipWithTitle = Read("""
            <clip name="Cam" offset="0s" duration="5s">
              <video ref="r2" offset="0s" start="0s" duration="5s"/>
              <audio ref="r2" lane="-1" offset="0s" start="0s" duration="5s"/>
              <title ref="r9" lane="1" offset="1s" duration="2s"/>
            </clip>
            """);

        Assert.Equal(clipWithTitle.ClipsLeftOut, syncWithTitle.ClipsLeftOut);
        Assert.True(syncWithTitle.ClipsLeftOut);
        var kept = Assert.Single(syncWithTitle.Clips);
        Assert.Equal(("Cam", 0, 0L, 125L), (kept.Name, kept.Lane, kept.StartFrame, kept.EndFrame));

        // Malformed time on a child inside <sync-clip> is refused with the same error key as in <clip>.
        var syncBadTime = await ConvertFailAsync("sync-bad-time.fcpxml", Project("""
            <sync-clip offset="0s" duration="5s">
              <asset-clip ref="r2" offset="0s" duration="not-a-time"/>
            </sync-clip>
            """));
        var clipBadTime = await ConvertFailAsync("clip-bad-time.fcpxml", Project("""
            <clip offset="0s" duration="5s">
              <video ref="r2" offset="0s" start="0s" duration="5s"/>
              <asset-clip ref="r2" lane="1" offset="0s" duration="not-a-time"/>
            </clip>
            """));
        Assert.Equal(clipBadTime.ErrorKey, syncBadTime.ErrorKey);
        Assert.Equal("error.fcpxml_malformed_time", syncBadTime.ErrorKey);

        // Missing required duration on a connected <sync-clip> is refused.
        var missingDuration = await ConvertFailAsync("sync-no-dur.fcpxml", Project("""
            <gap offset="0s" duration="5s">
              <sync-clip lane="1" offset="0s">
                <asset-clip ref="r2" offset="0s" duration="5s"/>
              </sync-clip>
            </gap>
            """));
        Assert.Equal("error.fcpxml_malformed_time", missingDuration.ErrorKey);
    }

    [Fact]
    public void Deeply_nested_clips_end_before_the_stack_does()
    {
        const int deep = 900; // BoundedXml allows 1000 levels
        var nested = string.Concat(Enumerable.Repeat("<asset-clip ref=\"r2\" lane=\"1\" offset=\"0s\" start=\"0s\" duration=\"1s\">", deep))
            + string.Concat(Enumerable.Repeat("</asset-clip>", deep));
        var timeline = FcpXml.ReadFile(WriteFile("deep.fcpxml", Project($"<gap offset=\"0s\" duration=\"1s\">{nested}</gap>")), Ct);

        Assert.True(timeline.ClipsLeftOut);
        Assert.Equal(64, timeline.Clips.Count);
    }

    [Theory]
    [InlineData("FFVideoFormat1080p25", 1, 25)]
    [InlineData("FFVideoFormat1080i50", 1, 25)]
    [InlineData("FFVideoFormat3840x2160p2398", 1001, 24000)]
    [InlineData("FFVideoFormatDV720x480i5994_16x9", 1001, 30000)]
    [InlineData("FFVideoFormat1080p60", 1, 60)]
    [InlineData("FFVideoFormatRateUndefined", 1, 30)]
    public void A_format_without_a_frame_duration_takes_it_from_its_name(string name, long numerator, long denominator)
    {
        var project = Project("<gap offset=\"0s\" duration=\"1s\"/>", $"name=\"{name}\"");
        Assert.Equal(new RationalTime(numerator, denominator), FcpXml.ParseDocument(XDocument.Parse(project), "P", Ct).Format.FrameDuration);
    }

    [Fact]
    public async Task A_control_character_in_a_file_name_is_dropped_instead_of_failing()
    {
        var project = Project("<asset-clip ref=\"r2\" offset=\"0s\" duration=\"1s\"/>", src: "file:///clip%01.mov").Replace("name=\"Film\"", "");
        var xml = await ConvertOkAsync("control.fcpxml", project);
        Assert.Contains("clip.mov", xml);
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
