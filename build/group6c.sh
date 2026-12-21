#!/usr/bin/env bash
# Kelompok 6c: hapus Media, Metadata, Heic beserta UI video dan metadata.
# Prasyarat edit agen A-E sudah disiapkan sebagai .new dan edit langsung di PC.
set -u
cd ~/Filee2 || exit 1
echo "Branch: $(git branch --show-current)"

# Terapkan semua .new prasyarat di src dan tests.
find src tests -name '*.new' -print0 | while IFS= read -r -d '' f; do
  echo "Terapkan $f -> ${f%.new}"
  mv -f "$f" "${f%.new}"
done

# Penjaga file simpan: berhenti bila salah satu hilang.
for keep in \
  src/Filee.Engines/Archives/ArchiveSafety.cs \
  src/Filee.Engines/Archives/CompoundFile.cs \
  src/Filee.Engines/Archives/SevenZip.cs \
  src/Filee.Engines/EngineRegistry.cs \
  src/Filee.Engines/Infrastructure/SubtitleEncoding.cs; do
  if [ ! -f "$keep" ]; then
    echo "BERHENTI: file simpan hilang: $keep"
    git status --short
    exit 1
  fi
done
echo "File simpan lengkap: ArchiveSafety CompoundFile SevenZip EngineRegistry SubtitleEncoding"

git rm -r -q -- src/Filee.Engines/Media src/Filee.Engines/Metadata src/Filee.Engines/Heic

git rm -q -- \
  src/Filee.App/Views/ClipWindow.axaml \
  src/Filee.App/Views/ClipWindow.axaml.cs \
  src/Filee.App/ViewModels/ClipWindowViewModel.cs \
  src/Filee.App/ViewModels/ClipMusicItem.cs \
  src/Filee.App/Controls/ClipSequence.cs \
  src/Filee.App/Controls/ClipTimeline.cs \
  src/Filee.App/Views/MetadataWindow.axaml \
  src/Filee.App/Views/MetadataWindow.axaml.cs \
  src/Filee.App/ViewModels/MetadataViewModel.cs \
  src/Filee.App/Views/AskDvdWindow.axaml \
  src/Filee.App/Views/AskDvdWindow.axaml.cs \
  src/Filee.App/ViewModels/AskDvdViewModel.cs \
  src/Filee.App/Services/VideoFrameSource.cs \
  src/Filee.App/Services/MarkedFrames.cs \
  src/Filee.App/ViewModels/MarkedFrameItem.cs

cd tests/Filee.Engines.Tests && git rm -q -- \
  AudioCopyTests.cs AudioTracksTests.cs ClipTests.cs CoverArtTests.cs DashSegmentTests.cs \
  DvdVideoIsoTests.cs ExactSeekTests.cs ExifToolMemoryTests.cs FcpXmlTests.cs FrameExportJobTests.cs \
  FrameSequenceRealTests.cs HardwareEncodingTests.cs HeicTests.cs HikvisionRecording.cs HikvisionStreamTests.cs \
  HlsPlaylistTests.cs Id3LyricsTests.cs LivePhotoCreationTests.cs LivePhotoTests.cs MediaInputTests.cs \
  MediaJoiningTests.cs MediaTests.cs MediaToolRealTests.cs MetadataTests.cs NewExtensionsRealTests.cs \
  NovExportTests.cs NovFile.cs RingtoneConversionTests.cs RingtoneTests.cs VideoBitrateTests.cs \
  VideoSplitTests.cs WhisperTests.cs \
  FrameCaptionTests.cs FramePdfTests.cs FrameTagsWriteTests.cs RawExifMetadataTests.cs
cd ~/Filee2

cd tests/Filee.Core.Tests && git rm -q -- \
  CaptionRouteTests.cs CaptionTranslateTests.cs ClipCutterTests.cs ClipToolTests.cs MetadataToolTests.cs \
  VideoCropTests.cs AskedRingtoneTests.cs FrameExportTests.cs FrameSequencesTests.cs FrameTagsTests.cs \
  RingtonePresetTests.cs WhisperExtraArgumentsSettingsTests.cs BikFormatTests.cs DavFormatTests.cs \
  FcpXmlFormatTests.cs FlicFormatTests.cs HapCodecTests.cs IfoFormatTests.cs M3u8FormatTests.cs \
  M4sFormatTests.cs MidiFormatTests.cs Mpg4AliasTests.cs NovFormatTests.cs QtaFormatTests.cs \
  QuicktimeAliasTests.cs UsmFormatTests.cs DvdDriveTests.cs TrackerModuleFormatTests.cs
cd ~/Filee2

cd tests/Filee.App.Tests && git rm -q -- \
  AskDvdTests.cs ClipWindowTests.cs HapCodecEditorTests.cs MetadataWindowPlacementTests.cs \
  MetadataWindowTests.cs VideoBitrateEditorTests.cs VideoCropPositionEditorTests.cs \
  VideoMaxHeightEditorTests.cs VideoSplitEditorTests.cs \
  FrameSequenceEditorTests.cs MarkedFramesTests.cs OrdinaryConversionNoticeTests.cs
cd ~/Filee2

echo "Gerbang grep namespace Media/Metadata/Heic yang dihapus:"
grep -rnE "Filee\.Engines\.(Media|Metadata|Heic)" src tests --include='*.cs' --include='*.axaml' || true
echo "(akhir gerbang grep, lanjut build)"

"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A
  git commit -m "Juanvert: hapus Media/Metadata/Heic beserta UI video dan metadata"
  git status --short
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
fi
