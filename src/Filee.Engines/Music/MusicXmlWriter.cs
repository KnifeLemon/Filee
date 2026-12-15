// MusicXML 4.0 partwise writer (#382).
//
// Emits UTF-8 (without BOM) uncompressed partwise MusicXML with the MusicXML 4.0 DOCTYPE, escaped metadata and
// atomic temp-then-move writes so a failed or cancelled conversion never overwrites or removes an existing file.

using System.Globalization;
using System.Text;
using System.Xml;

namespace Filee.Engines.Music;

/// <summary>Serializes a <see cref="Score"/> as uncompressed MusicXML 4.0 partwise.</summary>
internal static class MusicXmlWriter
{
    private const string PublicId = "-//Recordare//DTD MusicXML 4.0 Partwise//EN";
    private const string SystemId = "http://www.musicxml.org/dtds/partwise.dtd";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes <paramref name="score"/> to a temporary file beside <paramref name="outputPath"/> and moves it into place.</summary>
    public static void WriteAtomically(Score score, string outputPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Write(score, stream, ct);
                stream.Flush();
            }

            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Best-effort cleanup of the scratch file.
            }
            throw;
        }
    }

    /// <summary>Writes <paramref name="score"/> to <paramref name="stream"/> as UTF-8 without BOM.</summary>
    public static void Write(Score score, Stream stream, CancellationToken ct = default)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            CloseOutput = false,
        };

        using var writer = XmlWriter.Create(stream, settings);
        writer.WriteStartDocument();
        writer.WriteDocType("score-partwise", PublicId, SystemId, null);

        writer.WriteStartElement("score-partwise");
        writer.WriteAttributeString("version", "4.0");

        writer.WriteStartElement("work");
        writer.WriteElementString("work-title", SanitizeXmlText(score.Title));
        writer.WriteEndElement();

        writer.WriteStartElement("identification");
        writer.WriteStartElement("encoding");
        writer.WriteElementString("software", "Filee");
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteStartElement("part-list");
        foreach (var part in score.Parts)
        {
            writer.WriteStartElement("score-part");
            writer.WriteAttributeString("id", part.Id);
            writer.WriteElementString("part-name", SanitizeXmlText(part.Name));
            writer.WriteEndElement();
        }
        writer.WriteEndElement();

        foreach (var part in score.Parts)
        {
            ct.ThrowIfCancellationRequested();
            WritePart(writer, score.Divisions, part, ct);
        }

        writer.WriteEndElement(); // score-partwise
        writer.WriteEndDocument();
        writer.Flush();
    }

    private static void WritePart(XmlWriter writer, int divisions, ScorePart part, CancellationToken ct)
    {
        writer.WriteStartElement("part");
        writer.WriteAttributeString("id", part.Id);

        for (var mIdx = 0; mIdx < part.Measures.Count; mIdx++)
        {
            if ((mIdx & 0xFF) == 0)
                ct.ThrowIfCancellationRequested();

            var measure = part.Measures[mIdx];
            writer.WriteStartElement("measure");
            writer.WriteAttributeString("number", measure.Number.ToString(CultureInfo.InvariantCulture));

            var isFirst = mIdx == 0;
            if (isFirst || measure.TimeChange is not null || measure.KeyChange is not null)
                WriteAttributes(writer, divisions, part, measure, isFirst);

            if (measure.TempoBpm is { } bpm)
                WriteTempo(writer, bpm);

            for (var vIdx = 0; vIdx < measure.Voices.Count; vIdx++)
            {
                if (vIdx > 0)
                {
                    writer.WriteStartElement("backup");
                    writer.WriteElementString("duration", measure.Duration.ToString(CultureInfo.InvariantCulture));
                    writer.WriteEndElement();
                }

                foreach (var element in measure.Voices[vIdx])
                    WriteElement(writer, element, part.StaffCount > 1);
            }

            writer.WriteEndElement(); // measure
        }

        writer.WriteEndElement(); // part
    }

    private static void WriteAttributes(XmlWriter writer, int divisions, ScorePart part, ScoreMeasure measure, bool isFirst)
    {
        writer.WriteStartElement("attributes");

        if (isFirst)
            writer.WriteElementString("divisions", divisions.ToString(CultureInfo.InvariantCulture));

        if (measure.KeyChange is { } key)
        {
            writer.WriteStartElement("key");
            writer.WriteElementString("fifths", key.Fifths.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("mode", key.IsMinor ? "minor" : "major");
            writer.WriteEndElement();
        }

        if (measure.TimeChange is { } time)
        {
            writer.WriteStartElement("time");
            writer.WriteElementString("beats", time.Beats.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("beat-type", time.BeatType.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        if (isFirst && part.StaffCount > 1)
            writer.WriteElementString("staves", part.StaffCount.ToString(CultureInfo.InvariantCulture));

        if (isFirst)
        {
            WriteClef(writer, part.Staff1Clef, part.StaffCount > 1 ? 1 : null);
            if (part.StaffCount > 1 && part.Staff2Clef is { } clef2)
                WriteClef(writer, clef2, 2);
        }

        writer.WriteEndElement(); // attributes
    }

    private static void WriteClef(XmlWriter writer, ClefKind clef, int? staffNumber)
    {
        writer.WriteStartElement("clef");
        if (staffNumber is { } n)
            writer.WriteAttributeString("number", n.ToString(CultureInfo.InvariantCulture));

        switch (clef)
        {
            case ClefKind.Treble:
                writer.WriteElementString("sign", "G");
                writer.WriteElementString("line", "2");
                break;
            case ClefKind.Bass:
                writer.WriteElementString("sign", "F");
                writer.WriteElementString("line", "4");
                break;
            case ClefKind.Percussion:
                writer.WriteElementString("sign", "percussion");
                break;
        }

        writer.WriteEndElement();
    }

    private static void WriteTempo(XmlWriter writer, double bpm)
    {
        var tempoText = bpm.ToString("0.##", CultureInfo.InvariantCulture);
        writer.WriteStartElement("direction");
        writer.WriteAttributeString("placement", "above");
        writer.WriteStartElement("direction-type");
        writer.WriteStartElement("metronome");
        writer.WriteElementString("beat-unit", "quarter");
        writer.WriteElementString("per-minute", tempoText);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("sound");
        writer.WriteAttributeString("tempo", tempoText);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteElement(XmlWriter writer, ScoreElement element, bool multiStaff)
    {
        writer.WriteStartElement("note");

        if (element.IsChord)
        {
            writer.WriteStartElement("chord");
            writer.WriteEndElement();
        }

        if (element.IsRest)
        {
            writer.WriteStartElement("rest");
            if (element.IsWholeMeasureRest)
                writer.WriteAttributeString("measure", "yes");
            writer.WriteEndElement();
        }
        else if (element.IsPercussion)
        {
            writer.WriteStartElement("unpitched");
            writer.WriteElementString("display-step", element.Pitch.Step.ToString());
            writer.WriteElementString("display-octave", element.Pitch.Octave.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }
        else
        {
            writer.WriteStartElement("pitch");
            writer.WriteElementString("step", element.Pitch.Step.ToString());
            if (element.Pitch.Alter != 0)
                writer.WriteElementString("alter", element.Pitch.Alter.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("octave", element.Pitch.Octave.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        writer.WriteElementString("duration", element.Duration.ToString(CultureInfo.InvariantCulture));

        if (!element.IsRest)
        {
            if (element.TieStop)
            {
                writer.WriteStartElement("tie");
                writer.WriteAttributeString("type", "stop");
                writer.WriteEndElement();
            }
            if (element.TieStart)
            {
                writer.WriteStartElement("tie");
                writer.WriteAttributeString("type", "start");
                writer.WriteEndElement();
            }
        }

        writer.WriteElementString("voice", element.Voice.ToString(CultureInfo.InvariantCulture));

        if (element.Type is not null)
            writer.WriteElementString("type", element.Type);

        for (var d = 0; d < element.Dots; d++)
        {
            writer.WriteStartElement("dot");
            writer.WriteEndElement();
        }

        if (multiStaff)
            writer.WriteElementString("staff", element.Staff.ToString(CultureInfo.InvariantCulture));

        if (!element.IsRest && (element.TieStop || element.TieStart))
        {
            writer.WriteStartElement("notations");
            if (element.TieStop)
            {
                writer.WriteStartElement("tied");
                writer.WriteAttributeString("type", "stop");
                writer.WriteEndElement();
            }
            if (element.TieStart)
            {
                writer.WriteStartElement("tied");
                writer.WriteAttributeString("type", "start");
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        writer.WriteEndElement(); // note
    }

    /// <summary>Strips characters illegal in XML 1.0 so arbitrary MIDI track names cannot break serialization.</summary>
    private static string SanitizeXmlText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(ch);
                sb.Append(text[++i]);
                continue;
            }

            if (XmlConvert.IsXmlChar(ch))
                sb.Append(ch);
        }

        return sb.ToString();
    }
}
