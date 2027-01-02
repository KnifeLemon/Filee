# Changelog

What changed in each version of Filee, for the people using it. The release workflow puts the section of the
version it publishes under "What's Changed" in the GitHub release notes, above the list of pull requests.

Add a `## <version>` section before tagging a release. Write what someone using Filee notices: what's new, where to
find it, what it does and doesn't do.

Start the section with an `<!-- update -->` block (hidden on GitHub). The app's update notice shows its level and its
one-line summaries in the user's language (any language Filee ships: `ko`, `en`, `zh`, `pl`, `pt-BR`, …; a line per
change, a language may repeat; a language without lines shows the English ones):

- `required`: wrong or lost results, security, Filee not starting. The card shows every time Filee starts.
- `recommended`: bug fixes. The card shows once per version.
- `optional`: new features only. No card, the sidebar button only.

## Unreleased

Rename this heading to the version number when you release it.

<!-- update
level: required
ko: 탐색기에서 Ctrl + Alt + Space로 도넛을 열 때 선택한 파일 하나가 빠지던 문제를 고쳤어요
ko: 변환이 끝나는 순간 기록 파일을 저장하지 못하면 다음 변환이 모두 멈춰 있던 문제를 고쳤어요
ko: 포토샵에서 레이어째 저장한 TIFF가 여러 장으로 나뉘지 않고 한 장으로 변환돼요
ko: 지도 TIFF의 축소본이나 미리보기, 마스크가 따로 한 장씩 변환되지 않아요
ko: PDF 압축이 도면과 벡터 그림이 많은 PDF도 더 작게 줄여요
ko: 셀을 넘치는 긴 글이나 이모지가 있어도 PDF의 표가 워드에서 표로 남아요
ko: 우르두어 PDF를 워드나 텍스트로 변환해도 단어 사이 띄어쓰기가 그대로 남아요
ko: 우르두어 PDF를 워드나 텍스트로 변환해도 글자 순서가 거꾸로 뒤집히지 않아요
ko: 나스탈리크 글꼴로 된 우르두어 PDF를 워드나 텍스트로 변환할 때 엉뚱한 기호와 흩어진 글자가 크게 줄었어요
ko: 인쇄용 PDF의 CMYK 색이 JPG와 TIFF에서 그대로 유지돼요
ko: 엑셀 파일에서 5로 끝나는 숫자를 엑셀과 똑같이 반올림해요 (2.5 → 3)
ko: 꽉 찬 PDF 쪽을 워드로 바꿀 때 마지막 부분이 다음 쪽으로 밀리는 일이 줄었어요
ko: DPX 이미지와 Y4M, IVF, NUT 동영상을 열고 저장하고, OpenRaster 그림(.ora)을 열 수 있어요
ko: 리눅스 Hyprland에서 Filee를 켠 뒤 처음 여는 도넛이 화면 구석이 아니라 커서 위치에 열려요
ko: 맥 파인더 메뉴로 도넛을 열 때 화면 왼쪽 위가 아니라 커서 위치에 열려요
ko: STEP 모델(.step, .stp)을 STL, 3MF, 이미지 등으로 변환해요 (윈도우나 리눅스에서 Mayo 설치 필요)
ko: Excalidraw 그림(.excalidraw)을 SVG, PDF와 이미지로 변환할 수 있어요
ko: 사진 프리셋에 로고 워터마크를 넣을 수 있어요. 사진이 밝은지 어두운지 보고 로고를 흰색이나 검은색으로 맞춰요
ko: PDF 모든 쪽에 머리말과 꼬리말을 넣고, 소책자 순서로 배치하고, 앞면과 뒷면을 따로 스캔한 PDF를 순서대로 합칠 수 있어요
ko: “깨끗한 스캔”이 비스듬히 찍은 사진에서 종이를 찾아 똑바로 펴요
ko: PDF 압축에 페이지를 그림으로 바꾸는 단계가 생겼어요 (글자는 선택할 수 없게 돼요)
ko: Audacity 프로젝트(.aup4, .aup3)를 MP3, M4A 등 오디오로 변환할 수 있어요 (실시간 효과는 적용되지 않아요)
ko: 참고문헌 파일(.ris)을 CSV와 엑셀 표로 변환할 수 있어요
ko: BibTeX 참고문헌(.bib)도 표로, 콜센터 통화 녹음(.gsm)은 MP3, WAV 등으로 변환할 수 있어요
ko: DVD에서 뽑은 그림 자막(.idx와 .sub)을 글자로 읽어 SRT 등으로 변환해요 (글자 인식 엔진 필요)
ko: 사진 한 장과 음악 파일을 합쳐 동영상으로 만들 수 있어요
ko: 변환 도중 Filee나 컴퓨터가 꺼지면, 홈에서 남은 파일을 이어서 변환할 수 있어요
ko: 전자 송장(XRechnung, Peppol의 .xml)을 PDF, 워드, 엑셀로 변환할 수 있어요
ko: MusicXML 악보(.musicxml, .mxl)를 MIDI로 변환할 수 있어요
ko: 윈도우에서도 복사한 파일이나 이미지를 단축키로 변환할 수 있어요 (설정의 단축키에서 켜세요)
ko: 선택한 파일 단축키를 RustyFiles, Total Commander 같은 다른 파일 관리자에서도 쓸 수 있어요 (윈도우, 설정에서 켜세요)
ko: 휴대폰 HDR 동영상을 H.264, GIF, WebP로 바꿔도 색이 흐려지지 않아요(zscale이 있는 FFmpeg 필요). 기존 프리셋에도 적용되고, 동영상 프리셋의 "동영상 색"에서 바꿀 수 있어요
ko: MP3, M4A, FLAC 노래의 앨범 커버를 태그, 가사, 챕터와 소리는 그대로 두고 바꾸거나 지울 수 있어요
en: In File Explorer, Ctrl + Alt + Space no longer leaves out one of the selected files
en: Conversions no longer wait forever after the history could not be saved
en: A TIFF saved with layers in Photoshop becomes one picture, not one per layer
en: Smaller copies and masks inside a TIFF, such as a map's overviews, no longer become extra pictures or pages
en: Compress PDF makes PDFs full of vector drawings smaller
en: Tables in a PDF stay tables in Word when a cell holds emoji or text too long for it
en: Urdu PDFs keep the spaces between words when converted to Word or text
en: Urdu PDFs no longer come out backwards when converted to Word or text
en: Urdu PDFs in Nastaleeq fonts convert to Word or text with far fewer stray symbols and scattered letters
en: CMYK colours of print PDFs stay as they are in JPG and TIFF
en: Numbers in Excel files that end in 5 are rounded as Excel shows them, no longer one too low
en: The end of a full PDF page slips onto the next page in Word less often
en: Opens and saves DPX pictures and Y4M, IVF and NUT videos, and opens OpenRaster art (.ora)
en: On Linux with Hyprland, the first donut after Filee starts opens at the cursor, not in the corner of the screen
en: On Macs, the donut from Finder's menu opens at the pointer, not in the corner of the screen
en: STEP models (.step, .stp) convert to STL, 3MF, pictures and more, with Mayo installed on Windows or Linux
en: Excalidraw drawings (.excalidraw) convert to SVG, PDF and pictures
en: Picture presets can put your logo on every picture, white or black to stand out where it lands
en: PDFs can get a header and footer on every page, booklet order, and fronts and backs merged from a one-sided scanner
en: Clean scan finds the page in a photo taken at an angle and straightens it
en: Compress PDF can turn pages into pictures when nothing else makes the file smaller (text can't be selected then)
en: Audacity projects (.aup4, .aup3) convert to MP3, M4A and other audio; realtime effects aren't applied
en: Reference files (.ris) convert to CSV and Excel tables
en: BibTeX references (.bib) become tables too, and call recordings (.gsm) convert to MP3, WAV and more
en: Picture subtitles of DVD rips (.idx with .sub) are read as text and convert to SRT and more (with a text recognition engine)
en: One picture and one audio file become a video
en: After a crash in the middle of a batch, Home offers to convert the files that were left
en: Electronic invoices (XRechnung and Peppol .xml) convert to PDF, Word and Excel
en: MusicXML sheet music (.musicxml, .mxl) converts to MIDI
en: On Windows too, a shortcut can convert the files or picture you copied (turn it on in Settings → Shortcuts)
en: Embroidery designs convert between 52 machine formats, with six popular formats in the Embroidery folder
en: The shortcut for selected files works in other file managers such as RustyFiles and Total Commander (Windows, turn it on in Settings)
en: Phone HDR videos keep their colours as H.264, GIF or WebP, if your FFmpeg has zscale. Existing presets do this too; video presets have a choice under Video colour
en: Cover art changes or removes the cover picture of MP3, M4A and FLAC songs without touching tags, lyrics, chapters or the sound
en: Geotag from a track places photos on a GPX route by their capture time, draws the route locally without a map, and writes their GPS tags
zh: 在资源管理器中按 Ctrl + Alt + Space 打开圆环时，不再漏掉一个选中的文件
zh: 历史记录无法保存后，后续转换不再一直等待
zh: Photoshop 保存的分层 TIFF 会转换成一张图片，不再每个图层一张
zh: TIFF 内的缩小副本和蒙版（如地图的概览图）不再各自变成单独的图片或页面
zh: “压缩 PDF”能把含大量矢量图形的 PDF 压得更小
zh: 单元格里有表情符号或过长文字时，PDF 中的表格转换到 Word 后仍是表格
zh: 乌尔都语 PDF 转换为 Word 或文本时会保留词语之间的空格
zh: 乌尔都语 PDF 转换为 Word 或文本时，文字顺序不再颠倒
zh: 使用波斯体（Nastaleeq）字体的乌尔都语 PDF 转换为 Word 或文本时，多余符号和字母错位大幅减少
zh: 印刷用 PDF 的 CMYK 颜色在 JPG 和 TIFF 中保持不变
zh: Excel 文件中以 5 结尾的数字按 Excel 的方式四舍五入，不再偏小
zh: 排满的 PDF 页面转换为 Word 后，末尾内容滑到下一页的情况减少了
zh: 可打开和保存 DPX 图片以及 Y4M、IVF、NUT 视频，并可打开 OpenRaster 图画（.ora）
zh: 在 Linux 的 Hyprland 上，启动 Filee 后第一次打开的圆环会出现在光标处，而不是屏幕角落
zh: 在 Mac 上，从访达菜单打开的圆环会出现在光标处，而不是屏幕左上角
zh: STEP 模型（.step、.stp）可转换为 STL、3MF、图片等（Windows 或 Linux 上需安装 Mayo）
zh: Excalidraw 绘图（.excalidraw）可转换为 SVG、PDF 和图片
zh: 图片预设可以在每张图片上加上你的标志，并按所在位置的明暗自动用白色或黑色
zh: PDF 可在每页加页眉和页脚、按小册子顺序排版，并可合并单面扫描的正面和背面
zh: “清晰扫描”会在斜着拍的照片中找到纸张并拉正
zh: “压缩 PDF”新增把页面转为图片的级别（之后无法选择文字）
zh: Audacity 项目（.aup4、.aup3）可转换为 MP3、M4A 等音频（不应用实时效果）
zh: 参考文献文件（.ris）可转换为 CSV 和 Excel 表格
zh: BibTeX 参考文献（.bib）也可转换为表格，电话录音（.gsm）可转换为 MP3、WAV 等
zh: DVD 图形字幕（.idx 和 .sub）可识别为文字并转换为 SRT 等格式（需要文字识别引擎）
zh: 可把一张图片和一个音频文件合成视频
zh: 如果批量转换中途 Filee 或电脑意外关闭，可在“首页”继续转换剩下的文件
zh: 电子发票（XRechnung、Peppol 的 .xml）可转换为 PDF、Word 和 Excel
zh: MusicXML 乐谱（.musicxml、.mxl）可转换为 MIDI
zh: Windows 上也可以用快捷键转换已复制的文件或图片（在“设置 → 快捷操作”中开启）
zh: 选中文件的快捷键也可用于 RustyFiles、Total Commander 等其他文件管理器（Windows，需在设置中开启）
zh: 手机 HDR 视频转换为 H.264、GIF 或 WebP 时不再发灰（需要带 zscale 的 FFmpeg）。现有预设也会生效，可在视频预设的"视频颜色"中更改
zh: 封面工具可更换或移除 MP3、M4A 和 FLAC 歌曲的封面图片，同时保持标签、歌词、章节和音频不变
-->

### New formats

- **Embroidery designs convert between 52 machine formats** (by @Fahad090NP, #397). On top of DST, JEF and PES,
  Filee now reads and writes 49 more embroidery formats, including DSB, DSZ, EXP, HUS, PEC, SEW, TBF, U01, VP3,
  VP4 and XXX. The Embroidery donut has an **Embroidery Formats** folder with nine popular targets (DST, JEF, PES,
  EXP, VP3, HUS, PEC, XXX, SEW); hold the modifier key and move outward to choose one. The folder is called
  **Embroidery** on the donut. When every selected file is already in one format, that format is left out of the donut.
  If you already use Filee, your donut stays as it is; add the folder from the palette.

- **OpenRaster layered art (`.ora`)** (by @clean99, #2057). Layered artwork saved by Krita, MyPaint or GIMP opens as
  its merged picture (`mergedimage.png`), so it converts to PNG, JPG, PDF and the other image formats as its editor
  shows it. A file without a merged picture gives a clear error; Filee doesn't compose the layers itself.

- **DPX pictures (`.dpx`)** (by @YusufMntm, #2057). Film frames of scanners and colour grading programs open and save
  like any other picture. They are in the Design & print field.

- **Y4M, IVF and NUT videos** (by @YusufMntm, #2057). Raw YUV4MPEG2 frames, VP9 in IVF and FFV1 with PCM sound in NUT,
  read and written, in the Video production field. Y4M and IVF hold no sound, so it is left out.

- **Patches (`.patch`, `.diff`) and VBScript (`.vbs`) convert like text** (#2500, #2510): to TXT, PDF, Word and the
  other text targets. Scripts are read as their source and never run.

- **Tekla Structures reports (`.xsr`) convert like text** (by @clean99, #2603): to TXT, PDF, Word and the other text targets.

- **Excalidraw drawings** (`.excalidraw`, by @HarryHeYu, #2480). `.excalidraw` files convert to SVG, PDF, PNG and the
  other vector targets. Filee draws rectangles, ellipses, diamonds, sticky notes, lines,
  arrows, freehand strokes, text and embedded pictures in their saved order, keeping rotation, colours, opacity,
  dashes, text alignment and picture crops; clean strokes and flat fills replace the rough.js hand-drawn look. Frame
  children are clipped to their frame and take its opacity; unknown elements and missing or damaged pictures are left
  out with a notice.

- **Audacity projects convert to audio** (by @YusufMntm, #1767). Drop an `.aup4` or `.aup3` and get an MP3, M4A,
  FLAC, WAV or any other audio format, without opening Audacity. Clips, volume, envelopes, pan, mute and solo are mixed
  down. Realtime effects aren't applied and stretched clips are left out, and the result says so.

- **Sheet music to MIDI** (by @HarryHeYu, #2236). MusicXML (`.musicxml`) and compressed MXL (`.mxl`), which MuseScore
  and other notation programs save, become a `.mid` file. Repeats and numbered endings are played out, and transposing
  instruments sound at the right pitch. Percussion without a pitch, D.C. and D.S. jumps, dynamics and instrument sounds
  aren't in the MIDI, and the result says so. Add "MIDI" to a donut in Settings; the format belongs to the Pro audio
  field.

- **References (`.ris`) become a table** (by @luis3698, #2386). Files exported by Zotero, EndNote and library databases
  convert to CSV, Excel and the other table formats, one row per reference, with its title, authors, year, publication,
  DOI, abstract and more.

- **BibTeX references (`.bib`, `.bibtex`) become a table too** (by @tamdt131005, #2560): CSV, Excel and the other
  spreadsheets, one row per reference. LaTeX accents such as `\"{o}` become letters, and `@string` names are filled in.

- **Electronic invoices (XRechnung, Peppol) become a page or a table** (by @clean99, #2555). Invoices that companies in
  the EU send as XML alone convert to PDF, Word, HTML and text as a page to read, and to CSV and Excel with one row per
  item. Amounts stay as the file has them. The page is a copy in English; the XML stays the actual invoice.

- **YouTube captions (`.sbv`)** (by @tamdt131005, #2057) convert to SRT, VTT and the other subtitle formats.

- **DVD rips' subtitles (`.idx` with `.sub`)** (by @clean99, #2057). VobSub subtitles are pictures; Filee reads them
  with text recognition (OCR) and writes SRT, ASS, VTT and the other subtitle formats. Drop the `.idx`, with the `.sub`
  of the same name next to it.

- **Camera previews (`.lrv`)** (#2570). The small videos GoPro and Insta360 cameras save next to each recording open
  like MP4.

- **Phone recordings in GSM 06.10 (`.gsm`)** (by @clean99, #2595). Raw `.gsm` files from call centres and Asterisk
  convert to MP3, WAV, M4A and other audio.

### New tools and features

- **The update shows its progress inside the main window** (by @adnan-bhaldar), as a card instead of a window of its
  own.

- **Cover art** (by @kaandgnsh, #2260). A new tool that adds, replaces or removes the cover picture of MP3, M4A and
  FLAC songs, one song or a whole album at once. The window shows the cover the songs have now; drop a picture in or
  choose one (JPG, PNG, WebP, BMP, GIF or TIFF). A picture larger than 1500 px is saved as a smaller JPG. Tags, lyrics,
  chapters and the sound stay as they are, and you get new files unless you tick **Replace the original**. **Remove
  cover** takes out every picture; a new cover replaces the front cover only. It is on the back of the audio donut in a
  new installation; in an existing one, add it from the palette's Edit tab.

- **Convert what you copied, on Windows too** (by @YusufMntm, #2504). Copy files in any file manager, press a shortcut
  with **Convert what's on the clipboard** turned on, and the donut opens with them. A copied picture, such as a
  screenshot, works too. The results go back on the clipboard. No shortcut does this until you turn it on in
  Settings → Shortcuts.

- **The shortcut for selected files works in other file managers** (by @YusufMntm, #2504). Turn on **Copy the
  selection in other file managers** in Settings → Shortcuts. Where Filee knows the file manager (RustyFiles, Files,
  Total Commander and others), the shortcut then sends Ctrl + C, opens the donut with the copied files and puts your
  clipboard back. Windows only, off by default.

- **Logo watermark for pictures** (by @lightscape-jm, #2093). Picture presets have a **Watermark** card: choose a
  PNG, WebP or SVG logo and its place (nine spots, with the arrow keys too), size and margin (as parts of each
  picture's shorter side, so a logo looks the same on tall and wide pictures), opacity and colour. **Automatic** makes
  a white, grey or black logo white or black, whichever stands out on the part of each picture it lands on; a logo in
  colour stays as it is, also on a black-and-white preset. Filee keeps its own copy of the logo, so the preset works
  from the donut, watch folders and the command line. A preset shared in the gallery comes without the logo, and
  you choose your own. PDFs keep their own text watermark.

- **Picture + audio to video** (by @YusufMntm, #2562). Drop one picture and one audio file on the new preset, and get a
  video as long as the sound, for a song or a podcast on a video site. In a new installation it's on the donut for
  mixed files; in an existing one, add it from the palette.

- **Convert STEP models (.step, .stp)** (by @thegr8dooma, #793) to STL, 3MF, OBJ, PLY, GLB, glTF, SMD, a picture or
  PDF. Install Mayo under Settings → Engines on Windows x64, Windows 11 on ARM, or Linux x64 and ARM64.
  To use an existing copy, choose **Use my copy…** there. A preset's new **Mesh quality** sets how closely curves
  are followed. A STEP file that refers to other files is refused.

- **Booklets from a PDF** (by @cre8ive-marketing, #2298). In a **Pages per sheet** preset, the page order **Booklet**
  puts two pages side by side so that the sheets, printed on both sides and folded in the middle, read in order. Blank
  pages are added at the end when the number of pages isn't a multiple of 4.

- **`filee agent`** (by @Fahad090NP, #2582) prints a short guide to the command line for AI agents and scripts: how to
  find formats and presets, convert many files and read the results as JSON.

- **Pick up an interrupted batch** (by @itzsaad09, #2399). When Filee or the computer stopped in the middle of a batch,
  **Home** shows a card with the files that weren't converted yet. **Resume** converts them, or dismiss the card.

- **Compress PDF can turn pages into pictures** (by @cre8ive-marketing, #2405). The new level *Pages as pictures* makes
  each page one picture at 100 dpi, for brochures and drawings the other levels hardly shrink: a 12.4 MB brochure
  became 2.0 MB. The text can't be selected or searched afterwards, and links and form fields are gone.

- **Fronts and backs from a one-sided scanner** (by @cre8ive-marketing, #2298). A switch in **Merge PDF** puts two
  scans, the fronts and then the backs of the turned-over stack, together in page order. It needs exactly two files with
  the same number of pages and says so when they don't match.

- **Header and footer on every page of a PDF** (by @cre8ive-marketing, #2298). A preset that makes PDFs can put a text at
  the left, centre and right of the top and bottom of each page. `{page}`, `{pages}`, `{date}` and `{file}` are filled
  in.

- **Clean scan finds the page** (by @cre8ive-marketing, #1603). **Clean scan** now finds the four corners of the
  paper in a photo taken at an angle and makes the page a straight rectangle before it trims and cleans it, so the
  same photo can give a different result than before. In **Crop**, **Perspective** has an **Auto** button that puts
  the four corners on the page; you can still move them. When no clear page is found (paper that fills the photo or
  runs past its edge, white paper on a white table, a hard shadow across the page, a second bright sheet or window),
  Clean scan works as before and Auto leaves the corners where they are and says so. One page per photo.

- **3D files in inches, centimetres or metres** (by @cre8ive-marketing, #2303). STL, OBJ, PLY and 3DS files don't say
  their unit, and Filee reads them as millimetres. A 3D preset now has **Unitless files are in**: with inches, an STL
  made in inches comes out the right size in 3MF, GLB and the other formats.

- **HDR videos keep their colours when they become ordinary ones** (by @lightscape-jm, #2090). An iPhone's or a camera's
  HDR video converted to H.264, WebM, GIF or WebP looked grey and pale. **Your existing presets change too:** they now
  turn HDR into SDR wherever the format can't keep it, which takes longer. GIF, animated PNG and WebP always do. A video
  copied into MP4, MOV or MKV as it is stays HDR, and so do HEVC and AV1, unless you merge clips of different kinds.
  **Video colour** in a video preset can also make every HDR video SDR, for apps that show HDR wrong (such videos are
  then encoded again instead of copied), or keep HDR as before. This needs an FFmpeg with the zscale filter: Filee's
  downloads for Windows and Linux, Debian's and Ubuntu's packages, and `ffmpeg-full` from Homebrew on a Mac. With
  another FFmpeg the video converts as before and the log says so.

- **A disc icon for your slices** (by @Jayant8-crypto, #2616). Search for `iso`, `disc`, `cd` or `dvd` in a preset's icon
  picker, for example for **ISO image**. The icons of existing presets stay as they are.

- **Callouts in Markdown stand out in the HTML** (by @yanglqangela, #2643). Notes, tips and warnings (`> [!NOTE]`,
  `> [!WARNING]` …) now have a coloured border, a light background and an icon in the same colour.

- **Our first sponsor: OneMira.** Its logo is on the About page and in the Sponsor window, marked **Device provided**,
  because OneMira gave us a recorder, not money. The logo opens the [sponsors page](https://filee.sh/sponsors/).

### Fixes

- **Fewer wrong warnings about missing fonts** (#2607). On Windows, Filee said that fonts such as **Arial Narrow** were
  missing although they were installed, because Word uses another name for them than Windows' font settings. The warning
  is gone for documents LibreOffice converts, such as those in Arabic. In other documents, Filee still draws these
  fonts with a similar one, so there it stays.

- **The preview of Cut a clip keeps the sound in place after a gap** (by @clean99, #2096). In a video whose sound skips
  ahead, such as a recording that lost sound frames, the sound after the gap played too early. The preview now has
  silence in place of the lost sound.

- **The shortcut takes every selected file** (#2509). In File Explorer, **Ctrl + Alt + Space** also deselected the
  file with the focus, the first one after **Ctrl + A**, so the donut opened with one file fewer: merging four PDFs
  gave a PDF of three.

- **The log says what the selection shortcut read** (by @cre8ive-marketing, #2432). After each press it notes how many
  selected items Explorer gave, how many were files, and whether they came from the active tab, the window or the
  desktop, without paths. When the shortcut picks up fewer files than were selected, the log now shows why.

- **The donut opens over Arke with a version in its name** (#2394). Arke started from its download is called `arke-0.13.2`, and Filee only
  knew `arke`. File managers with a version in their file name now count under **File managers and desktop**.

- **Conversions no longer stop until Filee is restarted**. When a program such as a virus scanner held Filee's history
  file, or the disk was full, just as a conversion ended, every conversion after it waited forever. They now run, and
  only that one entry is missing from the history.

- **Numbers in XLSX and XLS files are rounded as Excel shows them** (by @MaxUaLLM). A number ending in 5 often came out
  one too low in CSV, PDF, Word and the other outputs: 2.5 without decimals became 2 and 1.005 with two decimals became
  1.00, where Excel shows 3 and 1.01. Formats that hide negative numbers or zeros (`0.00;;`) now hide them, too.

- **A full PDF page keeps to one page in Word more often** (by @zl2237, #2624). Every line could take a little more room in Word than in
  the PDF, so on a page filled to the bottom the last table or paragraph slipped onto the next page. On such pages,
  lines now keep the PDF's exact distance. Lines with letters that need more room, such as accented capitals set
  tight, Arabic or Thai, stay flexible, so nothing is cut off, and pages with room at the bottom are unchanged.

- **Vietnamese: more natural texts** (by @ngan18030700-cpu). About 250 texts are reworded, and one word is used for
  each term.

- **Compress PDF makes drawings smaller** (by @cre8ive-marketing, #2405). Design programs write the curves of a
  drawing with up to 6 decimals, which is most of the size of a brochure of vector art, and Compress PDF left them as
  they were. They now keep 2 decimals of a point (3 at High quality, more where a drawing is shown enlarged), far
  below what a printer can show: a 12.4 MB brochure became 8.9 MB with no visible change. Text, matrices and pictures
  keep their numbers.

- **Compress PDF makes more pictures smaller** (by @cre8ive-marketing, #2405). Scans saved as colour JPEGs that only
  look gray, JPEGs stored packed a second time, CMYK photos from print PDFs, photos stored with a palette and JPEG 2000
  pictures stayed as they were. They are now scaled down and compressed like other photos, each only when the result
  is smaller. CMYK photos stay CMYK.

- **A layered TIFF from Photoshop becomes one picture** (by @cre8ive-marketing, #2508). A TIFF saved with its layers
  became one JPG (or PNG, …) per layer, and a PDF a page per layer. It now becomes one picture of the whole image, as
  Photoshop shows it; the pages of a multi-page TIFF are still converted one by one.

- **Smaller copies inside a TIFF are no longer pages** (by @clean99). Map programs (GDAL) keep reduced copies of a
  map in its TIFF, and some other programs a preview. Each became one more picture or PDF page, and so did a transparency
  mask; Crop and Pixelate / blur refused the file. Only the pages are read now, also when the preview comes first. A
  TIFF saved as TIFF no longer has the copies.

- **Word text with a phonetic guide no longer disappears**. Words with small letters over them, such as Japanese kanji
  with furigana, went missing when Filee converted a DOCX. The words are there now; the small letters over them are still
  left out.

- **PDF tables with emoji or long text stay tables** (by @HarryHeYu, #1311). Text running over the edge of its cell
  made Filee drop the whole table and write its words as paragraphs. It now stays in the cell it starts in.

- **PDF forms keep their look in Word** (by @zl2237, #1311). Words whose letters have different colours keep them,
  text running across a column line goes to its own cells, a single row of fields stays on one line, a line under a
  name becomes its underline, and text that is invisible in the PDF stays so in Word.

- **PDF forms with open tables and stamps come closer in Word** (by @zl2237, #1311). A form whose lines hang above an
  open box is one table, pictures that words are printed on lie behind the text, and a stamp across several cells keeps
  its place.

- **PDF text keeps its order around tall letters** (by @abhinaba75, #1829). A letter or symbol that rises above its line
  no longer moves a paragraph in front of the one before it.

- **Pictures in a PDF no longer change colour**. A picture with a palette whose first colour is nearly white (red 255,
  green 254) came out in wrong colours after a change to the PDF, such as compressing, merging or rotating it.

- **Urdu PDFs keep the spaces between words** (by @thegr8dooma, #1657). Word and text output preserve spaces even where
  the words touch in the PDF. English abbreviations in parentheses stay with their surrounding English text.

- **Urdu PDFs read in the right order** (by @thegr8dooma, #2569). Some Urdu PDFs came out backwards when converted
  to Word or text. Filee uses Urdu word endings to tell which way to read the page.

- **Nastaleeq PDFs come out much cleaner** (by @thegr8dooma, #1657). Urdu, Persian and Arabic text in a Nastaleeq
  font came out with stray symbols, such as `فر>اہم` for `فراہم`, or with letters torn from their words, because the
  font draws dots and letters above the line.

- **CMYK colours of print PDFs stay as they are** (by @HarryHeYu, #1027). A PDF whose colours name an embedded CMYK
  profile, without an output intent, had its ink values converted on the way to CMYK JPG and TIFF.

- **CSV files with semicolons and decimal commas open right** (by @jusbenny0). `1,5;2,5`, as Excel writes it in much of
  Europe, was split at the commas.

- **Markdown lists keep their shape**. Nested lists are indented in TXT (by @clean99), and items of a task list have
  their checkbox without a bullet beside it (by @tadatrolai).

- **macOS 27.3: Filee names the right permission** (#2554). Apple moved the permission that shortcuts and dragging with
  ⌥ Option need from **Accessibility** to **System & App Protection Override**, and Filee still sent you to the old
  place. The texts on **Home** and **Shortcuts** now name both.

- **Mac: Convert with Filee opens the donut at the pointer** (#2554). Without the permission for shortcuts, the donut from
  Finder's menu, or from a shortcut given to it in System Settings, opened in the top left corner of the screen.

- **Linux: the first donut opens at the cursor** (by @hemanthexe, #1905). On Hyprland, the
  first donut after Filee started could open in the top left corner of the screen.

- **Mac: the key hints go by Mac names** (by @lightscape-jm, #2450). The key hints of Hide, Clip, Annotate, Metadata,
  Merge, the Home list, the **Donut toolbar** page's profile order and the PDF page editor, the Undo and Redo tips of
  Hide, Clip and Annotate, and Clip's Remove silence tip name the keys a Mac uses, such as ⌘Z, ⇧⌘Z and ⌥↑, in every
  language. On the **Shortcuts** page the modifier buttons stay on one row with their Mac names. On every system,
  Backspace (the delete key of a Mac keyboard) now removes the selected file in Merge and in the Home list too, as it
  already removes the selected item in Hide, Clip and Annotate.

- **Mac: a warning when a drag gesture uses ⌘** (by @lightscape-jm, #2449). Finder hands over a file dragged with ⌘
  held in a way Filee can't take yet, so the donut opens but letting go converts nothing. On the **Shortcuts** page a
  drag gesture with ⌘ now says so under its modifier keys and suggests ⌥ Option, the Mac default, in its place; the
  gesture itself is left as it is.

- **NUT keeps the source's pixel format** (by @clean99, #2057). A 10-bit, 4:2:2 or 4:4:4 video, or a QuickTime video
  with transparency, converted to NUT was written as 8-bit 4:2:0, losing bit depth, colour detail and alpha. FFV1 now
  keeps the source's pixel format where it supports it. A transparent WebM still loses its alpha, and an HDR video
  becomes an ordinary one unless **Video colour** is set to keep HDR.

## 2.8.0

<!-- update
level: required
ko: 시계가 틀린 카메라로 찍은 사진들의 날짜를 한 번에 옮기는 새 도구 '날짜 이동'
ko: 새 PDF 프리셋: 작성자·메모·첨부·스크립트를 지우는 'PDF 정리'와 쪽을 그림으로 바꾸는 'PDF 이미지화'
ko: 사진을 원형으로 자르고, PDF 서명 창에서 페이지를 확대하고, 사진 속 서명의 색을 그대로 둘 수 있어요
ko: 자수 파일(.dst, .jef, .pes)을 서로 변환하고, 실의 광택과 스팽글을 살려 그려요
ko: 블루레이·DVD 그림 자막을 MP4, MOV, WebM으로 변환할 때 빼지 않고 글자로 읽어 넣어요
ko: 앱 설정(테마, 단축키, 언어, 엔진 우선순위 등)도 파일로 내보내고 가져올 수 있어요
ko: 새 형식: Aseprite, SnapGene(.dna), Deluxe Paint(.lbm, .iff), DWFx, 글꼴 모음(.ttc), .tsx
ko: 엑셀 시트의 그림이 PDF와 워드에 함께 나오고, 워드에서 숨긴 번호 문단이 PDF에 "1."로 남지 않아요
ko: 아랍어·페르시아어 화면에서 그린 PDF 서명이 좌우로 뒤집혀 저장되던 문제를 고쳤어요
ko: 병합·분할이나 워드 변환이 오류로 끝나던 일부 PDF(전자 청구서, 암호화된 PDF 등)가 이제 잘 처리돼요
ko: 맥에서 앱 안의 업데이트가 다시 바로 설치되고, ⌘W로 창을 닫을 수 있어요
en: Shift dates, a new tool, fixes the dates of photos from a camera set to the wrong time
en: New PDF presets: Clean up PDF removes the author, comments, attachments and scripts, Rasterize PDF turns pages into pictures
en: Crop pictures to a circle, zoom in the Sign PDF window, and keep the colours of a photographed signature
en: Embroidery designs (.dst, .jef, .pes) convert to each other and render with shaded threads and sequins
en: Blu-ray and DVD picture subtitles go into MP4, MOV and WebM, read as text, instead of being left out
en: Export and import your app settings too: theme, shortcuts, language, engine priority and more
en: New formats: Aseprite, SnapGene (.dna), Deluxe Paint (.lbm, .iff), DWFx, font collections (.ttc) and .tsx
en: Pictures on a spreadsheet come along to PDF and Word, and paragraphs hidden in Word leave no stray "1." in the PDF
en: A PDF signature drawn with Filee in Arabic or Persian is no longer saved mirrored
en: Some PDFs, such as e-invoices and encrypted ones, no longer fail to merge, split or convert to Word
en: On a Mac, updates install in the app again, and ⌘W closes the window
zh: 新工具“调整日期”可一次修正时钟设错的相机所拍照片的日期
zh: 新 PDF 预设：“清理 PDF”移除作者、批注、附件和脚本，“PDF 转为图片页”把页面变成图片
zh: 图片可裁剪成圆形，PDF 签名窗口可放大页面，拍照的签名可保留原来的颜色
zh: 绣花文件（.dst、.jef、.pes）现可相互转换，并带有光泽线迹和亮片渲染效果
zh: 转换为 MP4、MOV 和 WebM 时，蓝光和 DVD 的图形字幕会识别为文字并保留，不再丢弃
zh: 现在还能导出和导入应用设置（主题、快捷键、语言、引擎优先级等）
zh: 新格式：Aseprite、SnapGene（.dna）、Deluxe Paint（.lbm、.iff）、DWFx、字体集合（.ttc）和 .tsx
zh: 表格中的图片会一起转换到 PDF 和 Word，在 Word 中隐藏的编号段落不再在 PDF 里留下“1.”
zh: 修复界面为阿拉伯语或波斯语时，手绘的 PDF 签名保存后左右颠倒的问题
zh: 部分 PDF（如电子发票、加密的 PDF）合并、拆分或转换为 Word 时不再出错
zh: 在 Mac 上，应用内更新可再次直接安装，并可用 ⌘W 关闭窗口
-->

### New tools and features

- **Embroidery designs convert between DST, JEF and PES, and render with shaded threads** (by @Fahad090NP, #397). Tajima
  DST, Janome JEF and Brother PES can now be written as well as read, on their own Embroidery donut. Threads get the
  nearest colour of Janome's or Brother's chart; DST stores no colours, and the result says so. Pictures, PDF and SVG
  of designs up to about 5,000 stitches have glossy threads and golden sequins; larger ones stay plain, so they are
  still fast. DXF gets each thread as a line, as before. (#2364)

- **Export and import your app settings** (by @adnan-bhaldar, #2334). **Export…** and **Import…** on the General page
  now ask what to take: presets and toolbars, app settings, or both. The settings are the theme, donut look, shortcuts,
  language, engine priority, turned-off fields and excluded apps. Importing replaces yours, and adds the excluded apps
  to the ones you have. Folders, the proxy, window places and anything else tied to one PC stay out of the file.
  (#2367)

- **Crop to a circle** (by @thegr8dooma, #2262). **Circle** in Crop's toolbar, next to Perspective, keeps the frame
  square and draws it as a circle. The saved picture is transparent outside the circle, with a smooth edge. A format
  that can't keep transparency, such as JPG, is saved as PNG instead, and the window says so before you save. Hold
  Ctrl or Alt while dragging a handle to resize the circle about its centre. For pictures only, not PDF pages.

- **Picture subtitles kept in MP4, MOV and WebM** (by @Ugoyo). These formats can't hold Blu-ray or DVD subtitles,
  which are pictures, so they were left out. With Tesseract (or Apple Vision on a Mac) they are now read as text after
  the video is converted and added as subtitle tracks with their languages: the tracks in the preset's OCR language, or
  else the first. A language the video already has as a text track (an English SRT next to an English PGS) isn't read
  again. For a DVD, **Choose the DVD title** lets you tick the tracks to read and says it takes longer. A video made to
  fit a size limit is kept without them if they would take it over. **Read Blu-ray and DVD subtitles as text** in the
  video options turns it off, for a quick MKV → MP4 copy. MKV still keeps them as they are, and is faster. Without
  Tesseract, or if reading them fails, they are left out as before. (#2320)

- **Zoom in the Sign PDF window** (by @diegoorta4, #2339). To put a signature exactly on a line or in a small box,
  zoom in on the page: Ctrl + mouse wheel or a touchpad pinch towards the pointer, Ctrl + plus / minus / 0, or the
  buttons above the page. Then scroll, or drag an empty part of the page. (#2403)

- **Linux: "Convert with Filee" in Favnyr** (by @IbrahimMohamedAbouHalima). The file manager's right-click menu gets
  the entry, next to your own commands, which stay as they are. (#2413)

- **Translate subtitles and documents into Estonian** (by @YusufMntm, #2435). **Eesti** is the last entry of the
  target languages in a Translate preset. (#2439)

- **Rasterize PDF** (by @HarryHeYu, #2417). **Flatten PDF** keeps the text selectable; this new preset turns every page
  into one picture and saves them as a PDF of the same page sizes, so nothing on it can be selected or copied. Raise
  the DPI in the preset for sharper pages. The file is usually larger, and text recognition (OCR) can still read it.

- **Clean up PDF** (by @sharaj-shreyas, #2091). A new built-in **Clean up PDF** preset, in the library and the palette
  (on no donut), takes out what a PDF holds that isn't drawn on its pages: author, title and the rest of its document
  information, XMP, attachments, JavaScript and other actions, links, comments, form values and earlier saved
  versions. Form fields stay, empty, and bookmarks that jump inside the document stay. Filee then reads the copy back,
  and if any of it is still there, nothing is written and the file says so. Cleaning breaks a digital signature, so
  Filee asks before it cleans a signed PDF; watch folders and the command line refuse one. A PDF locked against
  changes is cleaned, and the file says the copy isn't locked any more. It doesn't cover hidden layers, or text
  hidden on the page itself.

- **Geotag from a track** (#2094). A new tool next to *Shift dates* in the palette's Edit tab, for photos taken with a
  camera without GPS while a phone, watch or GPS logger recorded the route. Drop the photos together with a GPX file
  (or choose GPX in the window) and Filee places each photo on the track by its capture time, interpolating between
  the two surrounding track points and never drawing a line across a gap in the track. A photo farther than 30 minutes
  (adjustable) from a point gets no position, and the window says so in words, as it does for photos with no date or
  an unsupported format. Photos are grouped by camera: a photo storing its own time zone is placed by that moment,
  otherwise you set the camera's time zone and clock error (which can be read from a photograph of a phone showing
  the time), with an optional zone hint from the track's longitude. *Also correct the photos' dates to local time*
  shifts the dates and writes the zone in the same step, and *Replace positions* overwrites photos that already have
  a position. The track and the photo dots are drawn locally with a north arrow and a scale bar: no online map and
  nothing leaves the computer. ExifTool writes only the GPS and date values into a copy in the photo's own format,
  with the picture untouched, through the queue, the toast and the output rules (*Replace the original* sends the
  original to the Recycle Bin / Trash). GPX and KML conversions now also keep per-point times. Needs ExifTool, which
  the window offers; photos only (videos are not included).

- **Shift dates** (by @lightscape-jm, #2094). A new tool in the palette's Edit tab, for photos taken with a camera
  set to the wrong time: move every photo's dates by an amount (forward or back, in days, hours, minutes and
  seconds), set the first photo's time and move the others with it, or change the time zone only. It changes the date
  taken, digitised and modified with their XMP and IPTC copies, all together, can write the time zone, and with
  **Replace the original** can set the file's dates on disk to the new date taken. GPS dates, which the receiver
  gives in UTC, are left as they are. Dates run from year 1 to 9999. The window lists every photo with its date now
  and after; videos, kinds ExifTool can't write, photos without a date and photos ExifTool can't read are listed with
  why they are left as they are. A photo something else changed after its dates were read is left as it is, even with
  its size and file dates put back. Amounts and times can be typed in any script's digits. Needs ExifTool, which the
  window offers.

### New formats

- **SnapGene `.dna` to FASTA and GenBank** (by @YusufMntm, #2259). FASTA holds the sequence. GenBank (`.gb`) also holds
  its features with their names, direction and notes, and whether the sequence is circular. Add **FASTA** or
  **GenBank** to the data donut to use them. (#2342)

- **Deluxe Paint pictures (`.lbm`, `.ilbm`, `.iff`)** (by @YusufMntm, #2264). Amiga ILBM pictures, with Extra
  Half-Brite, HAM6 and HAM8, and MS-DOS PBM ones convert to PNG, JPG and the other image formats, with their
  transparency and exact pixels. Other IFF files, such as `8SVX` sounds and `ANIM` animations, are refused with a
  message. (#2344)

- **Aseprite sprites (`.aseprite`)** (by @HarryHeYu, #2351). Aseprite and LibreSprite sprites convert to PNG, JPG and
  the other image formats, with their layers, blend modes and palettes. Animations become GIF, WebP or APNG and keep
  each frame's own time. Hidden layers and reference layers are left out, and sprites with tilemap layers are refused
  with a message. (#2357)

- **TypeScript React components (`.tsx`) convert like text** (by @adnan-bhaldar). A `.tsx` file is read as its source
  code, like `.jsx`, and becomes TXT, PDF, DOCX and the other text formats. Nothing in it runs. (#2349)

- **Font collections (`.ttc`, `.otc`)** (#2385). A collection, such as Microsoft YaHei's `msyh.ttc`, becomes one TTF,
  OTF, WOFF, WOFF2 or EOT file for each font in it, named after the font.

- **DWFx drawings to PDF** (by @cre8ive-marketing, #999). A `.dwfx` from AutoCAD or Design Review is an XPS package,
  so the built-in XPS reader draws each 2D sheet as a PDF page, and PNG, JPG and the other pictures come from that PDF.
  It opens from the office donut. 3D models in a DWFx, and old binary `.dwf` files, aren't read. (#2440)

### Fixes

- **A photographed signature can keep its colours** (by @tadatrolai, #2472). In the **Sign PDF** window, **Keep the
  picture's colours** leaves a signature or stamp as it was photographed instead of drawing it in one ink colour.

- **Mac: the gesture buttons have their Mac names** (by @tadatrolai, #2450). **⌃ Control** and **⌥ Option** instead of
  Ctrl and Alt.

- **Mac: QSpace counts as a file manager** (by @YusufMntm, #2463). A drag gesture limited to file managers also starts
  over QSpace and QSpace Pro. (#2469)

- **Pictures on a spreadsheet come along to PDF and Word** (by @cre8ive-marketing, #2461). An XLSX that held only
  a picture, or a picture pasted into a shape, became a blank page. Its pictures now follow the table, at their size.

- **Encrypted PDFs made by Aspose convert to Word again** (by @cre8ive-marketing, #2470). A PDF locked with RC4 that
  opens without a password, with its objects packed in object streams, stopped with "Unable to cast object of type
  OperatorToken". Filee now reads it from an unlocked copy of its pages.

- **No stray "1." lines in Word documents** (by @cre8ive-marketing, #2481). A numbered paragraph hidden in Word,
  text and paragraph mark alike, came out in the PDF as its number alone. Filee now leaves it out, as Word does.

- **Calendar files and EPUBs have the right year everywhere.** With a Thai, Saudi or Iranian regional format, a
  calendar (.ics) made from a CSV or Excel table had its events in that calendar's year, such as 2569 instead of 2026,
  and an EPUB said it was changed in that year.

- **PDF signatures drawn in Arabic or Persian aren't mirrored.** With Filee in one of these languages, a signature
  drawn in the **Sign PDF** window of 2.7.0 was saved the wrong way round. Please check PDFs you signed that way.
  (#2433)

- **Merging and splitting more PDFs** (by @kaandgnsh, #2406). Some PDFs, such as e-invoices, name notes or form fields
  that aren't in the file, and failed with "The given key '47 0' was not present in the dictionary". They now merge,
  split and convert like the others. (#2409)

- **Mac: updates install in place again** (by @ameencaslam, #2381). The update button opened filee.sh in the browser on
  a Mac where Filee is installed. It now downloads and installs the update itself. A portable copy still opens the
  website. (#2389)

- **PDF to Word: light text stays visible** (by @zl2237). White text on a dark band or page became white text on white
  paper, because the background doesn't come along. It is now written in Word's automatic colour. Table cells that keep
  their fill keep their text colour too. White text hidden on a white page also becomes visible. (#2347)

- **GIFs with broken colour numbers open** (by @kaandgnsh). Some GIFs name colours past the end of their palette.
  Browsers show them, but converting them failed. (#2411)

- **Linux: no more boxes instead of Chinese, Japanese or Korean text** (by @kaandgnsh). With some old bitmap fonts
  installed, labels, watermarks, page numbers, drawings and typed signatures could use a font without the letter.
  (#2412)

- **Presets for Discord fit its new limit.** Discord's free plan takes files of up to 20 MB since August 2026, so
  **Video for Discord** and the Discord size when shrinking files now aim for 20 MB instead of 10. Presets you
  added before keep 10 MB until you change them.

- **AAC files keep their tags** (by @cre8ive-marketing, #2404). Title, artist, album and track number were lost when a
  song became an `.aac` file; they now stay, also when you cut a clip. Very long ones, such as lyrics, are left out,
  because Windows can't open an AAC file with a long tag. Album art isn't kept in `.aac` either: M4A holds the same AAC
  sound and keeps it. (#2431)

- **⌘W closes the window on macOS** (by @cre8ive-marketing, #2434). The main window does what its close button does
  (tray, quit or ask), other windows close as by their close button, and with a dialog open ⌘W closes the dialog. The
  donut and the crop overlay are left alone.

- **Raw video streams are cut on the frame chosen** (by @lightscape-jm, #2030). A Live Photo of a raw `.h264` stream
  failed, and Live Photos of raw `.m2v` and `.m4v` streams, like clips of the MPEG-1 and MPEG-2 streams the clip window
  opens, started 4 frames early. Such a stream has no index to seek by, so Filee now reads it from its start. Raw
  streams converted to MP4, MOV, MKV or WebM also keep each frame's own timing, so 3:2 film from a DVD and 120 fps
  H.264 keep every frame. (#2360)

- **A clip starts at once when the video's sound ends early** (by @lightscape-jm, #2096). Cutting a clip from after the
  end of a long video's sound decoded the whole rest of the video first, which took seconds and gigabytes of memory, or
  failed for lack of memory. It now decodes only the part you cut. An MKV or MPEG-TS video is still read to its end to
  find where the sound stops, so a long one on a slow drive can take a while to start.

- **Searchable PDFs keep their bookmarks** (by @itzsaad09). Recognizing a scanned PDF dropped its bookmarks; they now
  come along, with their levels, and open the right page. With a page range, bookmarks to pages that aren't in the new
  PDF are left out. Form fields still don't come along. (#2354)

- **Page ranges typed with other digits work in presets** (by @thegr8dooma, #2352). A PDF preset whose **Pages** was
  typed as `١-٣` or `1，3` converted every page. It now converts the pages you typed. (#2353)

- **Bold Chinese text looks bold in PDFs** (#2346). Fonts without a bold style of their own, such as SimSun, SimHei,
  KaiTi and FangSong, get an imitated one in documents converted to PDF or pictures, and it was too thin to see. It is
  now clearly heavier. Spreadsheets aren't covered yet.

- **PDF to Word: Chinese forms keep their rows and notes** (#1311). Two rows of fields above a table became one
  paragraph, numbered notes ran together, and text came out slanted when a PDF called its upright font "italic". Rows
  and notes now stay apart, the text stays upright, and Microsoft YaHei keeps its name, so Word uses that font.

- **The donut's animation stops when the donut closes** (#2374). It could go on behind the hidden window; someone saw
  Filee keep one processor core busy after a Ctrl+drag that brought no files.

- **French: the names of the built-in engines are translated** (by @Ugoyo). (#2355)

- **DWG to DXF keeps pictures and says what it left out** (by @cre8ive-marketing, #2387). A picture stays a link to its file, with its
  path as it was, also where the DWG lacked the parts ACadSharp needs to write it. An OLE object of a DWG can't be
  written back as it was, so it is left out, and the notice names what was left out and how many ("OLE objects (1)").

- **HWP to TXT keeps the blank lines** (by @cre8ive-marketing, #2384). Empty paragraphs between text were lost in text
  from an HWP: they come out as blank lines now, as many as there were, as in text from an HWPX. In both, the empty
  paragraphs at the start and end of a table cell add no blank lines between the rows. (#2437)

- **Turkish: corrected translations** (by @kaandgnsh). Wrong meanings are fixed, and one word is used for each term.
  (#2410)

- **Home: long file names no longer run under the buttons** (by @pube1). In **Recent conversions**, a long name now
  ends in "…", the date stays visible, and the full name shows when you point at it. (#2425)

- **The sidebar update button has more room for the version number** (by @gokaygurcan, #2372). Hover over it to see the
  update level. (#2383)

- **A clearer donut icon in the sidebar** (by @adnan-bhaldar). It is a ring of slices now, like the donut itself.
  (#2392)

- **Keep dates holds for files from the internet** (#2094). On Windows, a file converted from a download lost the
  dates **Keep dates** gave it, because the Mark of the Web was written after them; it is now written first.

## 2.7.0

<!-- update
level: required
ko: PDF 서명: 손으로 그리거나 입력하거나 사진에서 가져온 서명을 PDF 사본에 넣어요
ko: 카메라 RAW 사진을 미리 보면서 화이트 밸런스, 노출, 그림자 등을 조절하는 RAW 현상 창
ko: 사진 속 이메일 주소, 전화번호, 카드 번호를 찾아 가려 주는 개인정보 가리기 도구
ko: PDF를 PPTX로 바꾸면 글자와 그림을 파워포인트에서 고칠 수 있어요. 직접 만들거나 바꾼 프리셋은 예전처럼 쪽을 그림으로 넣어요
ko: DVD를 드라이브에서 바로 변환하고, DVD와 영상의 그림 자막을 OCR로 읽어 SRT나 TXT로 꺼내요
ko: 새 형식: Outlook 편지함(.pst), XMind, draw.io, Access(.mdb), GeoPackage, XPS, Final Cut Pro(.fcpxml), 악보로 바꾸는 MIDI, 선박 항로(.rtz), 자수(.pes) 등
ko: PDF 페이지 범위에 odd(홀수), even(짝수), reverse(역순)를 쓸 수 있고, 범위마다 파일을 나누고, 합칠 때 빈 페이지를 넣을 수 있어요
ko: 리눅스 포터블 버전도 앱 안에서 바로 업데이트하고, 진행 카드를 접을 수 있고, 설정 화면이 더 짧아졌어요
ko: 설치 프로그램, PDF, RTF의 보안 문제를 고쳤어요. ExifTool과 H2Orestart에도 보안 수정이 있으니 설정 → 엔진에서 업데이트해 주세요
ko: 음악의 가사·표지·태그, PDF를 합칠 때의 첨부 파일, HWPX의 표 안의 표, 한국어 HTML과 Shapefile 글자가 빠지거나 깨지지 않아요
en: Sign PDF puts a drawn, typed or photographed signature on a copy of a PDF
en: Develop camera RAW files with a live preview: white balance, exposure, shadows and more
en: Clean finds e-mail addresses, phone numbers and card numbers on a picture and covers them
en: PDF to PPTX makes slides you can edit in PowerPoint. Presets you made or changed keep a picture of each page
en: DVDs convert straight from the drive, and picture subtitles of DVDs and videos become SRT or TXT with OCR
en: New formats: Outlook mailboxes (.pst), XMind, draw.io, Access (.mdb), GeoPackage, XPS, Final Cut Pro (.fcpxml), MIDI to sheet music, ship routes (.rtz), embroidery (.pes) and more
en: PDF page ranges take odd, even and reverse, Split PDF makes a file per range, and merged PDFs can have blank pages between files
en: Portable copies on Linux update themselves, progress cards fold, and the settings pages are shorter
en: Security fixes for Setup, PDF and RTF files. ExifTool and H2Orestart have some too: update them under Settings → Engines
en: Fixes: music keeps its lyrics, cover and tags, merged PDFs their attachments, HWPX its nested tables, and Korean HTML pages and Shapefiles their text
zh: "签署 PDF"可以把手绘、输入或从照片中提取的签名放到 PDF 副本上
zh: 相机 RAW 显影窗口：一边预览一边调整白平衡、曝光、阴影等
zh: "清理"工具会找出图片上的邮箱地址、电话号码和银行卡号并遮住
zh: PDF 转 PPTX 现在生成可在 PowerPoint 中编辑的幻灯片。您自己创建或修改过的预设仍把每页存为图片
zh: 可以直接转换光驱中的 DVD，并用 OCR 把 DVD 和视频的图形字幕转成 SRT 或 TXT
zh: 新格式：Outlook 邮箱（.pst）、XMind、draw.io、Access（.mdb）、GeoPackage、XPS、Final Cut Pro（.fcpxml）、MIDI 转乐谱、船舶航线（.rtz）、刺绣（.pes）等
zh: PDF 页面范围支持 odd（奇数页）、even（偶数页）和 reverse（倒序），可以按范围拆分成多个文件，合并时可以添加空白页
zh: Linux 便携版可以在应用内直接更新，进度卡片可以折叠，设置页面更短
zh: 修复了安装程序、PDF 和 RTF 的安全问题。ExifTool 和 H2Orestart 也有安全修复，请在"设置 → 引擎"中更新
zh: 修复：音乐保留歌词、封面和标签，合并 PDF 保留附件，HWPX 保留嵌套表格，韩文网页和 Shapefile 不再乱码
-->

### Security

Fixes for three advisories. Please update.

- **RTF files can't pull in a picture from your computer**
  ([GHSA-q3g2-h838-2fgj](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-q3g2-h838-2fgj),
  reported by @zachariah-mithani, thank you). Filee removes links to local pictures from an RTF file before
  LibreOffice opens it; a field written in an unusual way got past that. Fields are now read the way an RTF reader
  reads them.
- **Setup with admin rights**
  ([GHSA-7h9x-pc2w-r3ww](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-7h9x-pc2w-r3ww),
  found in our own review). When Setup asks for admin rights to install for all users, it now continues from a folder
  only administrators can change, so it doesn't load a library that another program left in Downloads or in the update
  folder. Start Setup normally and let it ask, not with *Run as administrator*.
- **PDFs built to use up memory or end a conversion**
  ([GHSA-56ww-5426-m46r](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-56ww-5426-m46r),
  found in our own review). Filee checks a PDF's structure before opening it and refuses one that is nested too deeply
  or unpacks to far too much, with a clear message.

### New tools and features

- **Sign PDF** (by @diegoorta4, #2290). A new tool in the preset library (it isn't on a donut until you put it
  there) opens a window to sign a PDF: draw the signature with the mouse, a pen or a finger, type your name in a
  handwriting font installed on your computer, or take it from a photo of your signature on paper. Place it on any
  page, move and resize it, and save. The signed copy is a new file (`_signed`): the original is never changed,
  whatever the preset's output settings say. Drawn and typed signatures stay sharp at any zoom, and the page's text
  stays text. The signature isn't kept anywhere. This is a picture of a signature, not a digital signature with a
  certificate, and the window says so. A PDF that already has a certificate signature asks first, as the copy
  wouldn't keep it valid; a PDF that needs a password to open can't be signed.

- **Develop camera RAW files with a live preview** (by @lightscape-jm, #1551). Image presets have a **Camera RAW**
  card: white balance, exposure, contrast, highlights, shadows, whites, blacks, saturation, sharpening and noise
  reduction, or the JPEG the camera stored in the file. **Adjust with a preview…** opens the new **Develop RAW**
  window, which shows your photo before, after or split while you move the sliders. Tick **Adjust each picture before
  converting** to see it for the RAW files you drop on the donut. Watch folders and the command line use the preset's
  settings. Other pictures aren't affected. (#2069)

- **Clean: hide personal info before you share a picture** (by @sharaj-shreyas, #2123). The new **Clean** tool reads
  the text on a picture and boxes e-mail addresses, phone numbers, IP addresses, the user name in a folder path, API
  keys and card numbers. Every box can be turned off, and you can draw your own. Metadata such as the GPS location
  always goes, and **Shrink to** fits the copy under a size you type ("200 KB") or a preset for Discord, Gmail or
  WhatsApp. It saves a copy; the original stays. Open it from the donut (add it from the palette), with **Clean with
  Filee** in Explorer, or with a keyboard shortcut that can also clean a copied screenshot. The text is read on this
  computer, by Windows, macOS or Tesseract. PDFs only lose their metadata.

- **Your own upscaling models** (by @cre8ive-marketing, #1869). The Upscale window and the preset editor have an **Add
  model…** button: pick an NCNN model's `.param` file (its `.bin` of the same name beside it) and say once whether it
  upscales 2×, 3× or 4×. The model is copied into Filee's engines folder and listed after the built-in ones, under its
  file name. Filee records its checksum and checks it before each run, so a file changed afterwards is refused; add it
  again to use the new one. A preset naming a model that isn't added on this computer is greyed out with the reason.
  The trash button removes a model of your own. Also new in the built-in list: **RealESRGAN Anime Video v3**
  (`realesr-animevideov3-x4`, BSD-3-Clause), a small, fast model for anime and cartoon pictures. (#2006)

- **Flatten PDF** (by @cre8ive-marketing, #2210). A new built-in **Flatten PDF** preset, in the library and the
  palette (on no donut), draws the stamps, signatures, notes and filled-in form fields a PDF shows into its pages, so
  they can't be moved or edited any more and look the same in every viewer. Text stays text. The same choice,
  **Flatten annotations and form fields**, is in every PDF preset, before compression and grayscale. Hidden notes,
  popups and links are removed. (#2140)

- **Double size for pictures** (by @YusufMntm, #2143). A new built-in **Double size** preset makes a picture twice as
  wide and high. It's plain resizing, without AI. Find it in the palette of the toolbar editor and drag it onto a
  donut. (#2150)

- **Several songs in Cut a clip** (by @YusufMntm, #1432). The music track of **Cut a clip** takes more than one song.
  They play one after another; the **Music** button opens the list, where you can change the order, remove songs or
  add more. **Loop music** repeats the whole list. In the list, keyboard focus stays on the song you move.
  (#2185, #2322)

- **Extra arguments for Whisper** (by @YusufMntm, #2234). **Settings → Engines → Whisper** has an *Extra arguments*
  box. What you type (for example `--vad -vm "C:\models\silero.bin" -sns`) is added to the next transcriptions. The
  model, the sound file and the output format stay Filee's.

- **Longer answers from the AI server** (by @YusufMntm, #2222). The AI server window sets how long a translation waits
  for each answer (1 to 60 minutes, 2 by default), so a slow local model is no longer cut off. (#2226)

- **IT admins can turn the AI features off with Group Policy (Windows)** (by @cre8ive-marketing, #1592). A DWORD
  `DisableAiFeatures` = 1 under `HKLM\SOFTWARE\Policies\Filee` (or `HKCU`, where the machine value wins) turns off
  Whisper, the upscaler and Translate: they can't be downloaded, an installed copy doesn't run, their presets don't
  appear, and Settings → Engines is hidden. Text recognition (OCR) stays on. A Group Policy template is in
  `installer/windows/policy`, and [For IT admins](docs/FOR-IT-ADMINS.md) explains it. Without the policy nothing
  changes. (#2209)

- **FFmpeg, Tesseract and Whisper from MSYS2** (by @YusufMntm, #1216). On Windows, Filee also finds these engines in
  an MSYS2 installed with its installer (`ucrt64`, `clang64`, `mingw64`; `clangarm64` first on ARM64). It looks there
  last, after `PATH` and the usual folders. An MSYS2 unpacked from the archive still needs `PATH` or *Use my copy…*.
  (#2177)

### New formats

- **Outlook mailboxes (`.pst`)** (by @YusufMntm, #1056). A `.pst` opens in Filee: every message becomes an EML file,
  in the mailbox's own folders, as a folder or a ZIP. Password-protected mailboxes and `.ost` caches are refused with
  a message. Korean mail that Outlook marked as `euc-kr` keeps all its syllables (by @RionHwang0, #2225). Add **Extract**
  or **ZIP** to the documents donut to use it.

- **XMind mind maps** (by @YusufMntm, #1004). `.xmind` files (XMind Zen/2020+ and XMind 8) convert to PDF, PNG, SVG
  and other images; Filee lays out the map itself. A PDF has a page for each sheet. Pictures inside topics show as
  placeholders, and password-protected files can't be opened. (#2204, #2317)

- **draw.io diagrams** (by @YusufMntm, #1220). `.drawio` and `.dio` files convert to PDF (every page), SVG, PNG and
  other images (the first page), without a browser. Common shapes, connectors, labels and embedded pictures are drawn;
  special icon sets come out as plain boxes. When only the first of several pages was converted, Filee says so.
  (#2195, #2321)

- **Access databases (`.mdb`)** (by @YusufMntm, #1467). Access 2000-2003 databases convert to one JSON file, each
  table under its own name, and from there to YAML, TOML and XML. Access 97, `.accdb`, encoded and password-protected
  files are refused with a message. (#2187)

- **GeoPackage (`.gpkg`) vector layers** (by @YusufMntm, #1007). A GeoPackage's feature and attribute tables convert
  to GeoJSON, Shapefile, KML, KMZ, GPX and CSV, read with Filee's own code. Several tables come out together, with a
  `layer` column naming each one. Raster tiles are not read. (#2223, #2324)

- **MIDI to sheet music** (by @YusufMntm, #382). `.mid` and `.midi` files become MusicXML, which MuseScore and other
  notation programs open. Filee works out note lengths (to a 16th), chords, staves and ties; the key and time
  signature come from the file. Triplets aren't recognized, and no audio is made. Add "MusicXML" to the audio donut to
  use it. (#2205)

- **XPS and OpenXPS documents** (by @cre8ive-marketing, #613). `.xps` and `.oxps` files, which Windows writes when you
  print to the Microsoft XPS Document Writer, now convert to PDF and, through the PDF, to PNG, JPG and the other image
  formats. Filee draws them itself: page sizes, text in the document's own fonts (so it stays text you can select and
  search in the PDF), shapes, gradients, transparency and pictures. A shape filled with another drawing (VisualBrush),
  an opacity mask and JPEG XR pictures aren't drawn yet; the file gets a notice that says so. Filee reads XPS but
  doesn't write it. (#2012)

- **Final Cut Pro X timelines to Premiere Pro** (by @YusufMntm, #588). `.fcpxml` converts to the Final Cut Pro 7 XML
  that Premiere Pro imports, with clips, gaps, connected clips, synchronized clips and linked sound. Titles, generators
  and multicam clips are left out, with a notice, and effects aren't carried over. Add "FCP7 XML" to the data donut to
  use it. (#2193, #2330)

- **ECDIS routes (RTZ)** (by @YusufMntm, #1998). IEC 61174 route files (`.rtz`, versions 1.0 to 1.2) convert to and
  from GPX, KML, KMZ, GeoJSON, Shapefile and CSV, with the route and waypoint names, turn radii and leg types. RTZ is
  written as version 1.0, one route per file. A CSV has one row per waypoint, with longitude and latitude columns. GPX
  route points now keep their names too. (#2179, #2327)

- **MOL chemical structures** (by @YusufMntm, #954). `.mol` files (V2000), as KingDraw and other editors export them,
  become PNG, SVG, PDF and other pictures, with bonds, stereo wedges, charges and isotopes. V3000 files are refused
  with a message.

- **Brother embroidery designs (`.pes`)** (by @cre8ive-marketing, #2116). They turn into PNG, JPG, PDF and SVG the way
  DST and JEF do: the stitches at real size, each thread in its colour from Brother's chart. Filee reads PES but
  doesn't write it, and it doesn't turn pictures into embroidery. PES is in the Design field. (#2117)

- **Satellite receiver recordings (`.trp`)** (by @cre8ive-marketing, #1649). A `.trp` is an MPEG transport stream, the
  same as a `.ts` under another name. It now opens on the video donut and converts to MP4, MKV, MP3 and the rest
  without renaming. (#2037)

- **CALS raster drawings (`.cal`, `.cals`)** (by @YusufMntm, #2175). Black-and-white scans from engineering and
  defence archives (MIL-PRF-28002 Type 1) convert to PDF and TIFF with the scan kept as it is, and to PNG, JPG and the
  other pictures, turned the way the file says. Tiled files (Types 2 and 3) are refused. (#2188)

- **Backup files (`.bak`)** (by @YusufMntm, #1085). A `.bak` is converted as the format its contents show: PDF,
  pictures, AutoCAD drawings, Word, Excel and PowerPoint (old and new), OpenDocument, EPUB, audio, video and archives.
  `report.pdf.bak` comes out named after `report.pdf`; a `.bak` Filee can't recognise is refused with a message. A
  camera RAW is told by the name before `.bak` (`photo.cr2.bak`). Watch folders take `.bak` files only when the rule's
  include pattern names them. (#2180, #2326)

- **Sogou Pinyin dictionaries (`.scel`)** (by @YusufMntm, #2211). Sogou cell dictionaries convert to a word list (TXT,
  one word per line) or to a Rime dictionary (YAML, with each word's pinyin and weight). For Rime, rename the YAML
  file to `<name>.dict.yaml`, with the name from its header. (#2235)

- **Local HLS playlists (`.m3u8`)** (by @YusufMntm, #689). A playlist whose segments are on the computer (MPEG-TS, or
  fragmented MP4 with an init segment) converts to one video or sound: the segments are joined in order, then
  converted as usual. Playlists that point to the internet, encrypted ones and master playlists are refused with a
  message saying why. (#2183, #2329)

- **React components (`.jsx`) convert like text** (by @HarryHeYu, #2233). A `.jsx` file is read as its source code,
  never run or rendered, so it becomes a PDF, DOCX, HTML, Markdown or the other text formats, like Java and the other
  source files.

### Video and subtitles

- **HAP video for live visuals** (by @YusufMntm). MOV presets offer **HAP**, **HAP Alpha** (with transparency) and
  **HAP Q** (higher quality) under *Video codec*, for software such as Resolume and TouchDesigner. The picture's width
  and height are rounded to multiples of 4 and the sound is 16-bit PCM. The files are large: quality, bitrate, size
  limit and hardware acceleration don't apply. Filee's FFmpeg download can write HAP; on macOS it needs Homebrew's
  `ffmpeg-full`. (#2331)

- **A DVD straight from the drive** (by @Ugoyo, #1606). Drag the DVD drive itself (`D:` in File Explorer) onto the
  donut: it opens as for a DVD folder, and MKV, MP4 or any video or audio slot shows **Choose the DVD title**. The
  film is named after the disc (`MY_FILM.mkv`, not `VIDEO_TS.mkv`) and, as a disc can't be written, saved in
  Downloads unless the preset saves elsewhere. Other files on the disc (`autorun.inf`, a PC folder) don't get in the
  way. On the command line, `filee convert D:\ --to mkv` does the same and saves in the current folder. Copy-protected
  (CSS) discs are refused, also when the drive won't let Filee read them. (#2313)

- **DVD folders convert like disc images** (by @YusufMntm, #2173). Drop a VIDEO_TS folder or its `VIDEO_TS.IFO` and
  choose the title, sound and subtitles as with an ISO. Copy-protected discs are still refused. (#2192)

- **A DVD's subtitles to SRT or TXT** (by @Ugoyo, #1606). Drop a DVD's ISO on SRT, TXT or another subtitle format:
  **Choose the DVD title** opens with the title's subtitle tracks, those in the preset's OCR language ticked. Each
  ticked track becomes its own file (`Film.eng.srt`, `Film.fre.srt`), its pictures read with Tesseract (or Apple
  Vision on a Mac) in the track's own language, as Blu-ray `.sup` subtitles already are. The command line reads the
  tracks in the preset's OCR language, or the first one. Copy-protected discs are still refused. (#2203) A DVD folder
  (`VIDEO_TS.IFO`) does the same. (#2316)

- **A video's picture subtitles to SRT or TXT** (by @Ugoyo). A Blu-ray or DVD rip (MKV, TS, M2TS, VOB …) whose
  subtitles are pictures used to fail on **Extract subtitles**, SRT or TXT ("can't be turned into text without
  OCR"). Its subtitle track is now read with Tesseract (or Apple Vision on a Mac), the track in the preset's OCR
  language or else the first, in the track's own language. It takes longer than a text track: the whole video is read
  once, then every caption. Without Tesseract Filee says to install it; DVB subtitles are still not read. (#2318)

- **Crop position for Crop video** (by @YusufMntm, #1602). A Crop video preset that crops to a ratio can keep the
  left, right, top, bottom or a corner of the frame instead of the centre, the same for every video of a batch.
  (#2232)

- **Custom maximum height for videos** (by @YusufMntm, #2103). **Maximum height** in a video preset, and on the Live
  Photo card, has **Custom**: type any height from 16 to 8640 px. The width follows the video's shape, and a smaller
  video is never enlarged. (#2149)

- **HEVC videos convert faster on NVIDIA cards** (by @bitgineer, #2156). With **Hardware acceleration** on, the
  graphics chip now also decodes HEVC (H.265) videos, such as phone recordings, not only encodes. The author measured
  about 2.4 times the speed. When the chip can't decode a file, the processor does, as before.

- **Three videos at once on fast PCs** (by @bitgineer, #2171). With 16 or more logical processors, Filee converts
  three videos or sounds at the same time instead of two.

### Documents and PDF

- **Editable slides from a PDF** (by @Ugoyo, #1150). PDF → PPTX puts the text in text boxes and the pictures on their
  own, over the rest of the page, so you can change them in PowerPoint. What can't be moved without losing something,
  such as a faint watermark and the photo under it, stays in the background; a page that can't be taken apart at all
  stays a picture. PPTX presets you made or changed keep their picture slides; turn on **Editable slides** there to
  switch. (#2292, #2315)

- **Odd, even and reverse in page ranges** (by @cre8ive-marketing, #2298). Next to page numbers, a page range takes
  `odd` and `even` (alone: those pages of the PDF; after a span, `1-10 odd`: of the span) and `reverse` (last page
  first: `20-1 reverse`, `odd reverse`, or `reverse` alone for every page), in a preset's *Page range*, the *Choose
  pages* window and `--pages`.
  The words are the same in every language; the box's tooltip explains them in yours. `reverse` turns the pages of a
  PDF made from a PDF (also split into parts) and of pages per sheet; pictures and other files named by page keep the
  page order. A shared preset that uses a word needs this Filee in the gallery, since an older one would take every
  page.

- **Split a PDF into one file per range** (by @thegr8dooma, #1832). **Split PDF** has **one file per range** under
  **Several pages per file**: `1-3, 4-10, 11-21` makes three PDFs, in the order typed. It's in **Choose pages** and
  the preset editor. The hint now also says that commas alone only pick pages. (#2201)

- **A blank page between merged files** (by @Harsha754-ml). A preset that merges into one PDF has a new option, **Add
  a blank page between source files**, for example as a separator when printing. The blank page has the size and
  direction of the page before it, and page labels stay on their own pages. Off by default. (#2279)

- **PDF to EPUB keeps the bookmarks** (by @YusufMntm, #622). The table of contents of the e-book comes from the PDF's
  bookmarks, with their levels, and chapters start at the top-level ones. (#2194, #2323)

- **One PDF page per sheet frame in model space** (by @cre8ive-marketing, #535). A DWG or DXF drawn only in model
  space, with several title-block frames side by side, used to become one PDF page holding all of them. When the
  drawing has no layouts of its own, each frame is now a page, top row first and left to right. A frame is a closed
  rectangle, or a title block inserted as a block, the size of an ISO (A4–A0) or ANSI (A–E) sheet in the drawing's
  units, at 1:1 or a usual drawing scale. Rectangles that hold only part of the drawing don't count, and with fewer
  than two frames model space stays one page as before. Pages use the preset's paper size, like layout pages. (#2008)

- **Traced SVGs that laser software can open** (by @Marouane-elfadli, #1920). Some laser programs refuse an SVG with
  very many path commands (#1917). Presets that trace a picture into SVG have a new option that keeps the number of
  commands under that limit, with a little less detail. It is off by default.

### Look and settings

- **Linux: portable copies update themselves** (by @Feraris20, #1605). **Update now** replaces the files of a portable
  copy in place and starts it again, as on Windows. Your settings in `data` stay, and if the new version can't be
  started, the old one comes back. (#2078)

- **Fold the progress cards** (by @thegr8dooma, #1522). From two progress cards, the arrow on the line under them
  folds them into that line, which counts the conversions still running and those that failed (in red), then says
  **Done** or **Cancelled**. Conversions that finish without errors leave after their usual few seconds, so the line
  goes away by itself; failed ones wait until the cards are shown again. New conversions only add to the count, and
  the next batch starts unfolded.

- **A more compact preset editor** (by @adnan-bhaldar). On the Presets page, the name, icon and target, the image
  settings and the PDF settings share rows when there's room, so there's less to scroll. The preset dialog keeps its
  two columns. (#2240)

- **Two columns on the General page** (by @adnan-bhaldar). In **Settings → General**, the *General* and *Default save
  location* cards have the dropdowns and folders on the left and the toggles on the right. A narrow window still shows
  one column. (#2047)

- **Shorter cards on the Shortcuts page** (by @adnan-bhaldar). The fields of a gesture sit side by side, and so do
  the settings under them; a narrow window has fewer columns. The long notes are behind the (i) next to each title:
  point at it or click it. (#2333)

- **The Metadata window opens where it was last time** (by @YusufMntm, #2139). It keeps its size and position (and
  whether it was maximized) between uses and restarts, as the main window does. A screen that's gone opens it centred
  on the main one, and a size larger than the screen is fitted to it.

- **The Metadata window follows the file's order** (by @lightscape-jm, #1817). Groups without a name of their own
  came sorted as text, so a TIFF of 12 pages, for example, listed IFD1, IFD10, IFD11, IFD2 …, with every page's colour
  profile before the second page's fields, and a video's Track10 came before Track2. They now come in the order they
  are in the file: each page followed by its own profile, tracks 1 to 10. Location, Camera, Exposure, Description,
  Keywords and Document stay first, and File last. (#2319)

- **Large picture batches no longer fill the memory** (by @YusufMntm, #2102). Filee looks at the free memory and the
  size of the pictures before it starts another conversion, and waits when there's too little. **Settings → General →
  Pictures converted at once** sets a fixed number instead. (#2152)

### Fixes

- **HWPX to TXT, Markdown and HTML keeps all its text** (by @StatTark, #2081). A table inside a table cell was dropped,
  and so was the rest of a sentence after a picture with a caption. Both are kept now. Ordinary text of many Hangul
  documents is also no longer struck through in Markdown and HTML. (#2097)

- **The sidebar update button keeps its text clear of the pill** (by @cre8ive-marketing, #2186). While an update downloaded, "Downloading…
  45%" ran under the **Required** pill, and a long "Update to …" in German or Russian did the same next to
  **Optional**. The text now takes only the room left beside the pill and ends in "…" when it doesn't fit, and the
  pill steps aside while the update downloads or installs, so the progress shows in full.

- **JPEG XL pictures in Add background** (#2166). The picture picker of **Add background** didn't list `.jxl`, and a
  JPEG XL picked anyway was refused, though Filee reads JPEG XL everywhere else. It now goes behind like a PNG or JPG,
  also when it was saved under another picture's extension.

- **Attachments kept when merging PDFs and in the page editor** (by @SeoJCalive, #965). Merge PDFs and the page
  editor's Save dropped the files attached to a PDF. They are now kept, with their names and descriptions.

- **Korean HTML pages with no charset read right on any PC** (by @RionHwang0, #2158). A Korean page saved without a
  charset (CP949) came out as Latin letters in HWPX, PDF and e-books on a PC not set to Korean. It's now recognised as
  Korean, as subtitles and TXT files already were. Pages in other languages are read as before.

- **Shapefiles whose `.cpg` says EUC-KR keep all their Korean text** (by @RionHwang0, #2159). Such a Shapefile was
  read as strict EUC-KR, so syllables outside its 2,350 (똠, 뷁 and many place names) came out wrong in GeoJSON, KML,
  CSV and the other outputs. It's now read as CP949, as browsers read EUC-KR.

- **Markdown tables a row per line in TXT** (by @RionHwang0, #2133). Markdown → TXT ran every cell of a table into
  one line. Each row is now a line, with its cells separated by tabs, as e-books → TXT already write tables.

- **Linux: a relative `XDG_DATA_HOME` is ignored** (by @cre8ive-marketing, #2125). The updater, `install.sh`,
  `uninstall.sh` and the Yazi plugin took a relative `XDG_DATA_HOME` as it was, so Filee's folders went under the
  folder Filee was started from. Like the rest of Filee, they now use `~/.local/share` then, as the XDG rules ask.

- **Linux: the Meta key is called Super** (by @cre8ive-marketing, #2126). Gestures in the tray tooltip, the home page
  and **Settings → Triggers**, and the modifier button there, said "Win" on Linux. They now say "Super", as Linux
  desktops do. Windows keeps "Win" and macOS "⌘".

- **Out of graphics memory while upscaling** (by @YusufMntm, #2104). When the graphics card runs out of memory for a
  model, Upscale now says so and suggests a smaller **Tile size** (256 or 128 on Automatic) or a lighter model,
  instead of showing the upscaler's crash output. Three messages about the AI server showed a bare `{0}`; they're
  filled in now. (#2178)

- **Subtitles keep `<` and `>` that aren't tags** (by @RionHwang0, #2242). `a < b && c > d`, `<3` or a title like
  `<기생충>` in an SRT or SAMI subtitle lost text, as if it were formatting. It's now kept; real tags work as before.

- **Markdown lists and footnotes keep their numbers in TXT** (by @RionHwang0). Every ordered list started again at 1
  or lost its style; now it keeps its first number, letters, Roman numerals and bracket (#2168, #2243). Footnotes are
  written as `[1]`, in the text and before each footnote (#2237).

- **Markdown tables keep their column alignment in Word and Hangul files** (by @RionHwang0, #2238). Columns centred or
  right-aligned with `:---:` and `---:` came out left-aligned in DOCX and HWPX.

- **Watch folders don't move a file that changed while it was converting** (by @HarryHeYu, #2274). With **Move to
  originals**, a file saved again during its conversion was moved away and the new version never converted. It now
  stays and is converted on its own turn.

- **Overwrite doesn't leave a name taken** (by @HarryHeYu, #2289). When one conversion asked for the same output
  twice, its name could stay taken until Filee was restarted, and the next conversion wrote "name (2)" though nothing
  was there.

- **`watch --settle` refuses a number it can't wait for** (by @HarryHeYu, #2265). `--settle Infinity`, or a number
  past what a time span holds, ended the command with a crash and no JSON event. It's now the usual usage error (exit
  code 2).

- **Lyrics kept when converting music** (by @cre8ive-marketing, #2077). FFmpeg wrote an MP3's lyrics as a custom text
  frame that players don't show, so FLAC to MP3 looked like it dropped them. MP3s now get a real lyrics (USLT) frame,
  and lyrics saved as `UNSYNCEDLYRICS` (foobar2000, MusicBee) or read from an MP3 carry over to M4A, FLAC, Ogg and
  Opus as well. (#2083)

- **Album art kept from more FLAC files** (by @YusufMntm, #2046). Some files leave the picture's type empty, and
  FFmpeg then skips the picture, so the converted file had no cover. Filee now reads it itself. Clips cut to OGG, OPUS
  and MKA keep the cover too.

- **Music with a wrongly labelled cover converts** (by @YusufMntm, #2197). A WAV, AIFF or MP3 whose album art says PNG
  but is a JPEG (or the other way round) failed to convert. It now converts and keeps the art; a picture that can't be
  read is left out.

- **Opus and Ogg music keeps its tags in other formats** (by @BravoSignal, #2273). Artist, title, album and track
  number were lost when Opus or Ogg Vorbis became MP3, M4A, FLAC, WAV or WMA. They're now copied.

- **Newer engines** (by @adnan-bhaldar, #2109). Pandoc 3.14, 7-Zip 26.06 (macOS stays on 25.01), ExifTool 13.68,
  H2Orestart 0.8.1, and calibre 9.20.0 on Windows (macOS and Linux stay on 9.17.0). ExifTool and H2Orestart include
  security fixes, so update them under **Settings → Engines**.

- **More conversions are found** (by @HarryHeYu, #2283). Filee goes through at most three steps to reach a format.
  When the cheapest way to the format before the last one had used them all, a longer-priced way that still had a step
  left was overlooked, and the result was "No engine can do this conversion". With every engine installed, some 600
  pairs of formats work that didn't before, such as a Kindle book (`.azw`) to HEIC.

- **No `.DS_Store` in archives** (#2266). ZIP, 7Z, TAR, ISO and the other archives made from a folder, or from another
  archive, leave out the hidden files macOS keeps there for Finder.

- **A clearer reason for a dimmed slice** (#2257). A JSON file over **JSON** said "No engine can do this conversion", as
  if something were missing. It now says "Already JSON", and the same for every other format.

- **No missing-font notice for Courier, Helvetica and Times** (#2247). These old names are drawn with Courier New,
  Arial and Times New Roman, so there's nothing to download for them.

- **Data with control characters converts to XML.** XML can't hold them, and the conversion stopped with an error. Filee
  now leaves them out.

- **The Donut Toolbar page scrolls while you drag** (by @SeoJCalive, #2190). Holding a preset near the top or bottom
  edge of the page now scrolls it, so a preset from the bottom of the list reaches the donut in one go. (#2299)

## 2.6.0

<!-- update
level: required
ko: 번역에 이 컴퓨터의 OpenAI 호환 서버(llama.cpp, LM Studio 등)를 쓸 수 있고, 자막을 만들면서 바로 다른 언어로 번역해요
ko: 비밀번호가 걸린 압축 파일을 풀 때 비밀번호를 물어보고, "그대로 저장" 프리셋은 브라우저에서 끌어온 파일을 바꾸지 않고 저장해요
ko: 업데이트 알림에 '나중에'와 '이 버전 건너뛰기'가 생겼고 전체 화면 게임 중에는 기다려요. GitHub가 응답하지 않으면 dl.filee.sh에서 받고, 포터블 버전과 macOS도 스스로 업데이트해요
ko: 영상 프리셋에서 비트레이트를 정하고 휴대폰 세로 영상을 똑바로 세울 수 있어요. 영상은 움직이는 WebP로, DVD 이미지(ISO)는 영상으로 바뀌어요
ko: 클립 자르기에서 프레임에 표시와 메모를 남겨 PDF나 PNG로 내보내고, 보이는 프레임에서 정확히 자르고, 음악을 반복할 수 있어요
ko: PDF 흑백 변환, 크기 조정 방식 선택, 표를 Excel로 바꿀 때 똑똑한 셀 병합, 고화질 확대의 JPEG XL 저장과 타일 크기 선택
ko: 새 형식: Zstandard(.zst), Windows Installer(.msi), MSIX·AppX, OCR로 읽는 Blu-ray 자막(.sup), Source 게임의 GMA·VPK·BSP·MDL, BIN/CUE, jamovi .omv, Excel .xlsb, 3DS, .ait, .ppsm, .wbk, .blp, .jef, .hgt, 색상 팔레트 등
ko: 도넛 가운데에 놓으면 취소된다는 표시, 눈금 진행 링, 주석의 흰색, 트레이 아이콘 숨기기 스위치가 생겼어요
ko: 메타데이터 창이 필드가 많은 파일(최대 10만 개)도 열고, GeoTIFF 밴드를 나누거나 쌓을 수 있어요
ko: 휴대폰으로 찍은 종이 사진을 반듯하게 펴고 그림자를 없애 스캔한 것 같은 PDF로 만드는 "깨끗한 스캔" 프리셋
ko: 새 언어: 우크라이나어
ko: HTML·Word의 PDF 변환, PDF/A 양식 값, PDF 페이지 편집의 책갈피, Excel 날짜, CSV 코드, 다른 달력의 PDF 날짜 문제를 고쳤고, macOS에서 시스템 설정의 "백그라운드에서 허용"에서 Filee를 끄면 로그인 시 시작 스위치도 꺼져요
en: Translate with a local OpenAI-compatible server (llama.cpp, LM Studio), and generate subtitles translated into another language in one step
en: Password-protected archives unpack (Filee asks for the password), and a "Save as it is" preset keeps files from the browser unchanged
en: Update notices have Later and Skip this version and wait out full-screen games; updates come from dl.filee.sh when GitHub doesn't answer, and portable copies and macOS update themselves
en: Video presets can set a bitrate and turn phone videos upright; videos become animated WebP, and DVD images (ISO) convert to video
en: Cut a clip marks frames with notes and exports them as PDF or PNG, cuts at the frame shown and loops its music
en: Grayscale PDFs, a choice of resize filter, smart merged cells for tables in Excel, and Upscale to JPEG XL with a tile size for smaller GPUs
en: New formats: Zstandard (.zst), Windows Installer (.msi), MSIX/AppX, Blu-ray subtitles (.sup) with OCR, GMA/VPK/BSP and MDL from Source games, BIN/CUE, jamovi .omv, Excel .xlsb, 3DS, .ait, .ppsm, .wbk, .blp, .jef, .hgt, palettes and more
en: The donut's centre shows when a drop cancels, a progress ring with ticks, white in Annotate, and a switch to hide the tray icon
en: The Metadata window opens files with up to 100,000 fields, and GeoTIFF bands split and stack
en: A Clean scan preset turns phone photos of paper pages into a straight, evenly lit PDF that looks scanned
en: New language: Ukrainian
en: Fixes for HTML and Word to PDF, PDF/A form fields, bookmarks in the PDF page editor, Excel dates, CSV codes and PDF dates under other calendars; on macOS, turning Filee off under Allow in the Background now turns off its sign-in switch too
zh: 翻译可以使用本机上兼容 OpenAI 的服务器（llama.cpp、LM Studio 等），生成字幕时也能直接翻译成其他语言
zh: 解压有密码的压缩文件时会询问密码，新的"原样保存"预设把从浏览器拖来的文件原样保存
zh: 更新通知新增"稍后"和"跳过此版本"，全屏游戏时会等待；GitHub 没有响应时改从 dl.filee.sh 下载，便携版和 macOS 也能自行更新
zh: 视频预设可以设置码率，并在不降低画质的情况下把手机竖拍视频转正；视频可以转为动态 WebP，DVD 镜像（ISO）可以转为视频
zh: 剪切片段可以标记帧并添加备注，导出为 PDF 或 PNG，在显示的那一帧精确剪切，并循环播放音乐
zh: PDF 灰度转换、可选择缩放算法、表格转 Excel 时智能合并单元格，以及超分辨率放大保存为 JPEG XL 和选择分块大小
zh: 新格式：Zstandard（.zst）、Windows Installer（.msi）、MSIX/AppX、用 OCR 读取的蓝光字幕（.sup）、Source 游戏的 GMA/VPK/BSP/MDL、BIN/CUE、jamovi .omv、Excel .xlsb、3DS、.ait、.ppsm、.wbk、.blp、.jef、.hgt、调色板等
zh: 圆环中心会提示放下即取消，新增带刻度的进度环、批注的白色和隐藏托盘图标的开关
zh: 元数据窗口可以打开字段很多的文件（最多 10 万个），GeoTIFF 波段可以拆分和合并
zh: 新的"清晰扫描"预设把手机拍的纸页照片拉直、去掉阴影，做成像扫描件一样的 PDF
zh: 新语言：乌克兰语
zh: 修复了 HTML 和 Word 转 PDF、PDF/A 表单值、PDF 页面编辑的书签、Excel 日期、CSV 编码和其他历法下的 PDF 日期等问题；在 macOS 上，在"允许在后台"中关闭 Filee 后，登录时启动的开关也会关闭
-->

### New tools and features

- **Clean scan** (by @cre8ive-marketing, #1512). A new built-in **Clean scan** preset, in the library and the palette
  (on no donut), turns phone photos of paper pages into a PDF that looks scanned: each page is straightened, a dark
  border around it (a table) is trimmed, and shadows and uneven light are evened out so the paper is white. Several
  photos go into one PDF in the order window, like **Merge PDF**. Pages are grey by default, on A4 paper at 200 dpi
  (at most 2339 px, never enlarged). The same choice, **Clean up as a scan**, is in every picture preset: **Colour**
  (stamps, blue ink), **Grey**, or **Black & white** (1 bit, smallest; coloured stamps turn black). Searchable text is
  off; turned on, Tesseract reads the cleaned page, and without Tesseract the PDF is still made, with a notice. Page
  corners (perspective) and two-page spreads are not handled yet.

- **Frames to video** (by @YusufMntm, #2033). A new built-in **Frames to video** tool, in the library and the
  command palette and on no donut: numbered pictures dropped together (`render_0000.png`, `render_0001.png`, …)
  become one video per sequence, grouped by folder, name and extension, at 25 fps (1–120). MP4 by default; MOV,
  MKV and WebM in the preset editor. Missing frame numbers are reported when it finishes.

- **Translate with an OpenAI-compatible local server** (by @cre8ive-marketing, #1722). Settings → Engines → Translator
  → **AI server** switches translation from Ollama to a server with an OpenAI-compatible API (`/v1`), such as
  llama.cpp, LM Studio or vLLM, at an address like `http://localhost:8080/v1`. Only an address on this computer is
  used, so documents stay here. A server that needs a key gets it from the `FILEE_AI_API_KEY` environment variable,
  read when Filee starts and passed to no other program. Ollama stays the default, and nothing changes until you
  switch.

- **Password-protected archives unpack** (by @cre8ive-marketing, #1791). A ZIP, 7Z, RAR or other archive with a
  password no longer just fails: Filee asks for its password in a small window, and asks again when it is wrong.
  **Cancel** leaves the file failed as before. The password that worked is tried first on the other archives of the
  same conversion, so a batch locked with one password asks once. It is kept only until the conversion ends: never in
  the preset, the history or the log, and it is handed to 7-Zip without appearing on its command line. Watched folders
  don't ask. The command line takes `--password <password>`, or `--password -` to read it from the input. ALZ and EGG
  archives with a password still can't be unpacked.

- **Save a file from the browser as it is** (by @cre8ive-marketing, #1617). A new built-in **Save as it is** preset
  copies the file, unchanged, into the folder set under Settings → General → Files dragged from a browser → Save to
  (Downloads when none is set). Any "Copy to folder" preset can do the same with the new **Into the folder for files
  from a browser** box.

- **Choose the resampling filter** (by @cre8ive-marketing, #1601). An image preset that resizes now has a
  **Resampling** box under **Resize**: Automatic (as before: ImageMagick picks Lanczos for shrinking and Mitchell for
  enlarging), Lanczos, Mitchell, Catmull-Rom (the sharp bicubic), Bilinear, Box, or Nearest neighbour for pixel art.
  The same filter is used when a picture is scaled to fit a format's size limit or a maximum file size, and for icons
  and cursors (ICO, CUR and ICNS).

- **Merged cells in spreadsheets made from tables (PDF, DOCX, HTML → XLSX, ODS, CSV)** (by @Frotart, #1016). A new
  *Merged cells* choice in the preset: **Smart** keeps the merges that help reading (the header rows, including
  two-level headings and an empty corner, cells across columns such as a title or a "Grand total" label, and numbers
  merged down the rows, such as a group total, so a column adds up as before) and fills the ones that get in the way
  of working: text spanning rows below the header, such as a category beside its items, is unmerged and written into
  every row, so each row reads whole for filters and pivot tables. The header rows of a PDF table are frozen. **Keep
  all merged** is the earlier behaviour; **Unmerge and fill** leaves no merged cell. New presets (and `--to` on the
  command line) start as Smart; the presets you already have stay on Keep all merged, so they convert as before until
  you pick another choice. A merge whose text would be repeated more than 33,554,432 characters in all on one sheet
  stays merged. On the command line: `--merged-cells smart|keep|fill`.

- **Upscale saves JPEG XL** (#1956). **JPEG XL (.jxl)** is in the Upscale window's *Format* list, after AVIF, with
  transparency kept. *Same format as the source* now keeps `.jxl` pictures as JPEG XL instead of writing PNG.

- **A quality slider for JPEG XL** (by @YusufMntm, #2045). JPEG XL presets, *Edit pictures*, *Compress image* and
  *Ask every time* now offer the 1–100 **Quality** slider and the file size range, as JPG does; 100 is lossless. The
  built-in JPEG XL preset keeps its quality of 85.

- **Upscale tile size** (by @YusufMntm, #1896). Both the Upscale window and the preset editor now offer a **Tile
  size** choice under the scale slider (**Automatic**, or 512, 256, 128, 64, 32 px). Automatic leaves `upscayl-bin` to
  pick its own tile size as before; smaller tiles pass `-t` so large images use less GPU memory at the cost of speed,
  and the choice is saved with the Upscale preset.

- **Annotate offers white** (by @YusufMntm, #1855). A seventh colour after black, for arrows, boxes, numbers and text
  that stand out on dark pictures and screenshots; a white text gets dark letters, like yellow. The colour circles in
  the bar have a thin outline in both themes, so the white one stays visible on the light bar.

- **Keep Ctrl for copying during a drag** (#1863). A drag gesture also opens the donut when its modifier keys are
  pressed after the drag started, so pressing Ctrl in the middle of a drag to copy in File Explorer opened the donut
  instead. In **Settings → Shortcuts**, turn off **Also open when the keys are pressed during a drag** on that
  gesture: it then opens only when the keys are already held as you press the mouse button, and a key pressed during
  the drag goes to the file manager as usual. On by default, so nothing changes until you turn it off.

- **Hide the system tray icon on Windows and Linux** (by @YusufMntm, #1867). **Settings → General → Show Filee in the
  system tray** hides Filee's tray icon while Filee keeps running in the background, like macOS's menu bar switch
  already does. Open Filee again from the Start menu or your app launcher whenever you want its window back.

- **Remove one conversion from Recent conversions** (by @XXingmfy, #1678). Each card on Home has an × (*Remove from
  history*) that forgets only that entry; its files stay where they are. **Clear** still empties the whole list.

- **ISO volume labels** (by @Feraris20, #1492). An ISO image's volume label (the disc name a file manager shows) now
  comes from the folder or archive it's made from, fitted to the file system's limit, with `FILEE` when nothing usable
  is left. The ISO preset has a **Volume label** field for a name of your own, and the command line `--iso-label`.
  With **Ask every time** on, Filee asks for the label of each folder or archive before converting, filled in with the
  saved label or the source name; watch folders and the command line don't ask. A label that doesn't fit Joliet or UDF
  shows an error instead of being changed. Joliet labels with non-English letters are written correctly too.

- **Command line: `needsEngines` and JSON errors** (by @yavuzmeteafsar, #1710, #1711). `filee formats <format> --json`
  names the engines each optional target needs (`"needsEngines": { "pptx": ["pandoc"] }`), and with `--json` a command
  line error is one JSON document with `error` and `errorKey` (`cli.usage`, `cli.not_found`, …); exit codes are
  unchanged.

- **Command line options** (by @yavuzmeteafsar, #1709). A long option takes its value after `=` too (`--to=jpg`,
  `--iso-label=My disc`); a flag without a value, such as `--json=x`, is an unknown option. An option followed by
  another option instead of its value, such as `-o --json`, now says it needs a value instead of saving into a folder
  named `--json`. Everything after `--` is a file to convert, even if it starts with `-`. The examples in
  `filee help` use Windows paths on Windows and `~/` paths on macOS and Linux.

- **A shortcut's results are saved next to the shortcut** (by @YusufMntm, #1706). Converting a desktop shortcut
  (`.lnk`, or a Finder alias on macOS) converts the file it points to, as before, but "next to the original" now means
  next to the shortcut: a program's icon taken from its desktop shortcut lands on the desktop, not in the program's
  folder. The same file dropped as itself is still saved next to itself.

- **rustyfiles** counts as a file manager for gestures (#1714): with the default *File managers and desktop* scope, a
  Ctrl + drag out of rustyfiles opens the donut, as in Explorer (Windows).

- **ROX-Filer** counts as a file manager for gestures (by @MANICX100): with the default *File managers and desktop*
  scope, a Ctrl + drag out of ROX-Filer (or its pinboard) opens the donut on Linux X11.

- **Linux:** [Flea](https://github.com/thisisgm/flea) counts as a file manager for gestures, and *Add "Convert with
  Filee" to the file manager* puts a Filee script in Flea's scripts (by @manish0467). On GNOME, a copy installed with
  `install.sh` shows Filee's icon in the taskbar and dock instead of a gear (by @lBRAHIM8323). INSTALL.txt tells
  packagers to delete `filee.portable` from an installed copy, and the error Filee shows when its portable data
  folder can't be written is readable in every language and says on the terminal which folder and why (#1590).

- **macOS:** the menu bar icon has no tooltip, which on macOS 27.2 could stay on screen far from the icon (#1193).
  Finder's right-click item and the permission explanations are in Arabic too (by @collodev21).

- **The Metadata window opens files with thousands of fields** (by @lightscape-jm, #1289). It used to refuse a file
  with more than 3,000 fields or 256 KB of text, such as a 200-page TIFF with a colour profile on every page. It now
  lays out only the rows on screen and opens files with up to 100,000 fields and 4 million characters of text.
  Search, Tab and screen readers work as before.

- **Arke counts as a file manager** (#1790). With the default *File managers and desktop* scope, a Ctrl + drag out
  of Arke opens the donut, as in Explorer, without setting **Active in** to **Everywhere** first (Windows).

### Updates

- **Updating from Settings → About works when GitHub's downloads don't answer** (#1593). The in-app update on Windows
  gave up when GitHub's download link didn't answer within 20 seconds, which some networks hit every time. Filee now
  takes the same file from its own download server (`dl.filee.sh`) instead, and the rest of that update goes there
  first. Every file is still checked as before: the signed checksum list, the installer's checksum and its publisher,
  so the server can only hand out the real installer. The log says where each file came from.
  It helps from the update after this version on: on such a network, this version itself still comes from
  [filee.sh](https://filee.sh/).

- **No update notice over full-screen games** (#1897). The "new version" card in the bottom-right corner could appear
  on top of a full-screen game, where it looked like something that didn't belong there. While a full-screen game or
  video, or a presentation, is in front, the card (and the one for newer engines) now waits until you next use Filee:
  open its window, open the donut, or finish a conversion you started. It then shows once, and if you quit Filee
  before that, it shows at the next start. The **new version** button in the sidebar and the tray menu still appears
  right away. Windows and Linux on X11 can tell; on Wayland and macOS the card shows as before.

  The card also gives clear choices now (#1903). **Later** (or its X) brings a recommended update back after 3 days,
  also while Filee keeps running in the tray, and a required one at the next start, as before. **Skip this version**
  keeps that version's card away for good; a newer version shows as usual, and the sidebar and tray button stays. The
  first-run window now says up front that Filee lets you know when a new version is out, with a switch to turn that
  off (also in **Settings → About**).

- **Skip any update, and no Beta as an update** (#1970). **Skip this version** is now on every update card,
  required updates (security or wrong results) included. Filee 2.x never offers a test version, such as the coming
  3.0.0 Beta, as an update: a release marked as a pre-release on GitHub, or one whose version carries a suffix such as
  `-beta.1` or `-rc.1`, is left out of the update check and of the list of changes on the card.

- **Portable copies on Windows update themselves** (by @PramudithaN, #1605). **Update** in Settings → About now
  downloads the new portable zip, checks it against the signed checksum list like the Setup update, and replaces the
  app files in place. The `data` folder and `filee.portable` stay as they are, and the old files are kept in
  `.backup-<pid>` until the new version has started.

- **macOS: updates install themselves** (by @ashishpavan1819). **Update** in Settings → About on a Mac now downloads
  the `osx-arm64` or `osx-x64` package, checks it against the signed checksum list, and replaces Filee in
  `~/Applications` or `/Applications` after it quits, instead of opening the release page.

### New formats

- **Zstandard archives open: `.tar.zst` / `.tzst` and `.zst`** (by @YusufMntm, #1646). Extract unpacks a `.tar.zst`
  straight into its files (no `.tar` left to open again), and it converts to ZIP, 7Z, TAR and the other archive
  formats like a `.tar.xz`. A single `.zst` unpacks to the file inside, or becomes a `.gz`, `.bz2` or `.xz`. Filee
  reads Zstandard but doesn't write it. The formats are in the Developer field, which is on by default.

- **Windows Installer packages** (by @YusufMntm, #1960). `.msi` files extract to a folder or convert to ZIP, 7Z,
  TAR and the other archive formats with their real names and folders: Filee reads the package's tables itself and
  unpacks its embedded or neighbouring cabinets with 7-Zip. Nothing is run.

- **AI agent skill packages (`.skill`) open as ZIP** (by @YusufMntm, #2014). A `.skill` file is a ZIP of the skill's
  folder with its `SKILL.md`, so it now extracts or converts to the other archive formats without being renamed first.

- **Windows app packages extract (MSIX, AppX)** (by @Stamina9, #1521). `.msix`, `.appx`, `.msixbundle` and
  `.appxbundle` files extract or convert to ZIP, 7Z and the other archive formats; the packages inside a bundle stay
  files. What comes out isn't an installer, and encrypted packages (`.emsix`, `.eappx`) aren't read. The formats are
  in the Developer field.

- **Garry's Mod addons, Valve paks and Source maps unpack (GMA, VPK, BSP)** (by @ltsammy, #1526). A `.gma` unpacks
  to a folder or converts to another archive, with an `addon.json` beside the files that gmad reads to pack them
  again. A `_dir.vpk` unpacks with the `_000.vpk`… parts next to it; a part dropped on its own is refused with the
  name of the `_dir.vpk` to drop instead. A `.bsp` map gives the textures, models and sounds packed into it. Every
  file's checksum is checked. The formats are in the Games field.

- **Folders pack into a Garry's Mod addon (GMA)** (by @ltsammy, #1526). The **GMA** preset in the palette turns a
  folder, or a ZIP of one, into a `.gma` the way gmad makes it, with the title and tags from its `addon.json` (else
  the folder's name as the title). Only the files Garry's Mod loads go in: a `.psd` or `readme.txt` beside them is
  left out. The preset isn't on the folders donut.

- **Source engine models (MDL) to 3D formats, and SMD both ways** (by @ltsammy, #1526). A `.mdl` with its `.vvd`
  and `.vtx` beside it converts to GLB, glTF, OBJ, STL, 3MF and PLY, or a PNG preview, in its bind pose (default
  body groups, first skin, most detailed level); in an addon's `models` folder it takes its textures from
  `materials`. Studiomdl data (`.smd`) is read and written: the **SMD** preset makes one from any model, and from an
  MDL it keeps the skeleton and bone weights. The **QC + SMD** preset decompiles a model into the folder studiomdl
  builds it from: a `.qc` with its sequences, body groups and collision model, and SMDs of the meshes, their levels
  of detail, the physics and every animation. Flexes, eyeballs and IK rules aren't written, and compiling back to
  MDL still needs Valve's studiomdl. Both formats are in the Games field.

- **A VTF preset** (by @ltsammy): **VTF** in the palette (Games field) turns any picture into a Valve texture.
  Before, making one needed a preset of your own.

- **BIN/CUE disc images to ISO** (by @YusufMntm, #1680). Drop a `.cue` sheet with its `.bin` beside it to copy a
  single data track (`MODE1/2048`, `MODE1/2352`, `MODE2/2352` or `MODE2/2336`) straight into an ISO 9660 image without
  re-mastering, or extract and repack its files through ISO. Multi-track discs (such as PlayStation 1 images with
  audio tracks), Mode 2 Form 2 sectors and non-ISO payloads are refused with a clear reason. CHD and CSO are not
  supported.

- **Excel binary workbooks (`.xlsb`)** (by @YusufMntm, #1535). An XLSB file converts to XLSX, ODS, CSV and TSV, and
  on to PDF, HWPX, DOCX and everything else a spreadsheet reaches, without Office or LibreOffice. Values (formulas as
  their saved results), number formats, merges, alignment and visible sheets are kept; fonts, fills, borders and
  column widths are not. A password-protected workbook stops with a clear message, and an XLS or XLSX saved with an
  `.xlsb` name is read as what it is. XLSB is read only; it belongs to the General field, and existing libraries
  learn it on the spreadsheets donut.

- **jamovi data files (`.omv`)** (by @YusufMntm, #1818). The data table of a jamovi file converts to XLSX, ODS, CSV
  and TSV, and on to everything a spreadsheet reaches (PDF, JSON, HTML, …). Numbers stay numbers, text columns show
  their labels, and active filter columns are left out (every row is kept). Analyses and results in the file are
  not read, and a file from a newer jamovi archive version is refused. The format belongs to the Science field.

- **3D Studio models** (by @YusufMntm, #1895). Legacy `.3ds` meshes now open on the 3D models donut and convert to
  OBJ, GLB, glTF, STL, 3MF, PLY, SMD and preview pictures. Filee reads named objects, triangle meshes, UVs, smoothing
  groups (for hard-edge normals), diffuse colours, transparency and diffuse texture files next to the model, turning
  Z-up scenes upright; keyframer animations, cameras and lights are skipped, and non-3DS files (such as Nintendo 3DS
  ROMs) or damaged chunks are refused. Filee reads `.3ds` only and does not write it.

- **Adobe Illustrator templates (.ait)** (by @YusufMntm, #1726). An `.ait` template is an Illustrator file inside, so
  it now opens on the vector donut and converts as an `.ai` does: PDF-compatible ones straight to PDF, PNG and the
  other images, PostScript-based ones through Ghostscript. Filee reads `.ait` only and does not write it.

- **Macro-enabled PowerPoint slide shows (.ppsm)** (by @YusufMntm, #1950). `.ppsm` files now open on the presentations
  donut and convert like `.pptm` and `.ppsx`: to PDF, pictures, DOCX, HWPX, Markdown and the other PowerPoint
  variants. Macros are never run; converting to a macro-free type such as PPTX removes them, and PPTM keeps them.

- **Read Word backup copies (.wbk)** (by @YusufMntm, #1840). Word backup files (`.wbk`, written when "Always create
  backup copy" is on) now open on the documents donut. Filee checks the first bytes to tell a DOCX backup (ZIP
  containing `word/document.xml`) from a Word 97–2003 DOC backup (OLE) and passes the unchanged copy on under that
  format, so DOCX backups convert out of the box and DOC backups convert through LibreOffice. Files that don't hold a
  Word document are refused with a clear reason.

- **JavaServer Pages (`.jsp`) convert like text** (by @YusufMntm, #1789). A `.jsp` page is read as its source code,
  never run, so it becomes a PDF, DOCX, HTML, Markdown or the other text formats, like Java and the other source
  files.

- **CrossOver logs (`.cxlog`)** convert like any `.log`, to PDF, DOCX, HTML, Markdown and the other text targets
  (#1383).

- **NEXUS, FASTA and PHYLIP alignments** (by @YusufMntm, #1798). Sequence alignments in NEXUS (`.nex`, `.nxs`,
  `.nexus`), FASTA (`.fasta`, `.fa`, `.fas`, `.fna`, `.faa`) and PHYLIP (`.phy`, `.phylip`) convert between each other
  in the built-in data engine, supporting sequential and interleaved layouts, nested NEXUS comments, quoted taxon
  names and `MATCHCHAR`. Unaligned FASTA files with unequal sequence lengths are refused when targeting PHYLIP or
  NEXUS. The formats belong to the Science & medical field (off by default in Settings → Fields). The **FASTA**,
  **PHYLIP** and **NEXUS** presets in the palette make each one.

- **SRTM elevation tiles (`.hgt`) convert to GeoTIFF and pictures** (by @YusufMntm, #1793). Headerless NASA SRTM / DEM
  `.hgt` grids (big-endian signed 16-bit metres) convert straight to single-channel signed 16-bit TIFFs that keep the
  exact elevations, `-32768` voids (`GDAL_NODATA`), and WGS 84 GeoTIFF placement tags when the file name encodes a
  tile corner such as `N37W122.hgt` or `S12E045.hgt`. Converting to PNG, JPG or other picture formats stretches the
  valid elevations to grayscale with voids in black. The format is read-only and belongs to the Maps field.

- **16-bit and floating-point GeoTIFF rasters convert to pictures** (by @YusufMntm, #155). GeoTIFF elevation and
  satellite rasters (16- and 32-bit integers, 32- and 64-bit floats, striped or tiled, uncompressed, LZW, Deflate or
  PackBits, with horizontal or floating-point predictors) are now read directly and stretched linearly per band to
  grayscale (1–2 bands) or RGB (3+ bands), with `GDAL_NODATA` and NaN cells drawn black instead of coming out nearly
  black or clipped white. Ordinary 8-bit TIFFs and non-GeoTIFFs stay on ImageMagick unchanged.

- **Colour previews of elevation and index rasters** (by @YusufMntm, #155). Drop a single-band GeoTIFF (including
  8-bit classified or index rasters) or an SRTM `.hgt` elevation tile onto **Elevation colours** or **Value colours**
  to get a colour-mapped PNG stretched across its valid data range, with `GDAL_NODATA`, NaN and SRTM void cells left
  transparent. Both presets belong to the Maps field (off by default in Settings → Fields), and any PNG preset can
  pick the colour ramp in its editor while Maps is on.

- **Color palettes: PAL, GIMP GPL and Adobe ACT** (by @YusufMntm, #1615). A `.pal` (a raw 256-colour palette from DOS
  and retro games, Paint Shop Pro's JASC-PAL or Microsoft's RIFF PAL), a GIMP `.gpl` or a Photoshop `.act` turns into
  the others (GPL, ACT), a list of HEX codes (TXT, JSON) or a swatch picture (PNG, SVG, PDF, …). VGA palettes with 6
  bits per channel are scaled to full colour. A `.pal` in a layout of its own, which some old programs wrote, isn't
  read. The formats are in the Design and Games fields.

- **Janome embroidery designs (`.jef`) turn into PNG, JPG, PDF and SVG** (by @YusufMntm, #1716), like Tajima `.dst`
  designs already do: the stitches drawn as lines at the design's real size, each thread in its colour from Janome's
  thread chart. Filee reads JEF but doesn't write it, and it doesn't make Wilcom `.emb` files. JEF is in the Design
  field.

- **Blizzard textures (`.blp`)** (by @YusufMntm, #644). Warcraft III (BLP1: JPEG and palette) and World of Warcraft
  (BLP2: palette, DXT1/DXT3/DXT5 and uncompressed BGRA) textures now open on the images donut and convert to PNG, JPG,
  TGA, DDS and the other image formats. Filee reads the largest mipmap and does not write BLP files; Warcraft III beta
  BLP0 files with separate mipmap files are not supported.

- **A ZIP of pictures becomes a CBZ, a RAR a CBR, as it is** (#1482). A comic in a ZIP or RAR is the same file as a
  CBZ or CBR under another name, so the **CBZ** preset now takes a ZIP and the new **CBR** preset (in the palette)
  takes a RAR, and both copy the file byte for byte with the comic extension: nothing is unpacked or packed again, and
  the original stays. An archive with no pictures in it, or one protected with a password, is refused with a reason.
  Other files next to the pictures (`ComicInfo.xml`, a readme) are kept. Filee still doesn't write RAR: a CBR comes
  only from your own RAR. CB7 and CBT become CBZ as before.

- **Split and stack GeoTIFF bands** (by @YusufMntm, #155). Two presets in the Maps field: **Split bands** writes one
  single-band GeoTIFF per band (`name_b1.tiff`, `name_b2.tiff`, …) into a subfolder, and **Stack bands** puts two or
  more GeoTIFFs of the same size, sample type, grid and no-data value into one multi-band GeoTIFF, in the order picked
  when they are dropped. Samples are copied bit for bit and the georeferencing tags are kept; GDAL_METADATA is dropped
  because its items are numbered by band.

### Video and subtitles

- **Video → translated subtitles in one step** (by @cre8ive-marketing, #1743). The **Generate subtitles (Whisper)**
  option has a new **Translate the subtitles** box: Whisper writes the subtitles, then the local AI (Ollama)
  translates their text into the chosen language, keeping the times. The file is named like `video.ar.srt` (a preset's
  own name pattern still wins); **Also keep the subtitles in the spoken language** saves both. TXT works too. Without
  Ollama the subtitles are saved untranslated, with a note saying why.

- **Whisper subtitles on Linux and macOS, with a `whisper-cli` you installed** (by @eric-gpu, #1629). *Generate
  subtitles (Whisper)* was greyed out with "Not available on this platform" everywhere but Windows. Filee still
  downloads Whisper only on Windows, but on Linux and macOS a folder holding `whisper-cli` (from whisper.cpp, e.g.
  Homebrew's `whisper-cpp`) and a `ggml-*.bin` model can now be picked with *Use my copy…* in Settings → Engines, and
  video and audio turn into SRT subtitles or a TXT transcript as on Windows. Tested on Linux; macOS not yet.

- **Whisper transcribes with the largest model it finds** (#1568, Windows). Filee used the `ggml-base.bin` it
  downloads even when a larger model, such as `ggml-small.bin` or `ggml-medium.bin`, was next to it. Now the largest
  model file in Whisper's folders is used, multilingual models before English-only (`.en`) ones.

- **Set a video bitrate** (by @cre8ive-marketing, #1616). A video preset has a **Video bitrate (Mbps)** box next to
  the size limit. With a value, the video is encoded at that average bitrate instead of at the Quality level;
  **Constant bitrate (CBR)** keeps it constant, for H.264 and HEVC for now. The video is then always encoded, in
  software. A size limit that needs a lower bitrate wins, and the file says so. Splitting into parts copies the video,
  so the box is greyed there; DVD (VOB) and DV keep their fixed rates.

- **Turn phone videos upright** (by @YusufMntm, #1586). A video preset can now turn vertical phone videos upright
  without lowering their quality (*Turn phone videos upright* in the video card, off by default). Videos saved with a
  rotation note are encoded again so the picture itself stands upright on TVs and players that ignore the note: at
  High quality (Small stays Small), and an HEVC video stays HEVC with the default codec, so an iPhone's 10-bit HDR
  video keeps its 10 bits and colour tags. Videos without a rotation note are still copied as usual.

- **Same format as the audio** (by @cre8ive-marketing, #1490). A new choice in **Convert to** copies a video's sound
  track out as it is, without encoding it again: AAC becomes `.m4a`, MP3 `.mp3`, FLAC `.flac`, Opus `.opus`, Vorbis
  `.ogg`, little-endian PCM `.wav`, and anything else (AC-3, DTS, TrueHD, …) `.mka`. It takes the default track, else
  the first. A file without sound fails with "The file has no sound track". The command line has `--to same-audio`.
  The built-in **Extract audio** still makes M4A.

- **Videos to animated WebP** (by @adnan-bhaldar). Converting a video to WebP made a single still picture; it now
  makes a looping animation through FFmpeg, at the preset's playback speed. The picture quality sets its quality, and
  **Lossless WEBP** keeps every frame lossless (up to 30 fps). A lossy WebP is at most 1920, 1280 or 854 px wide,
  depending on the video quality, and never larger than the video. *Ask every time* for the compression asks here too.

- **Crop video offers 4:5 and 5:4** (#1602), next to 4:3 and 3:4 in *Crop the frame* of a Crop video preset. 4:5 is
  the portrait post size of Instagram and Facebook.

- **Mark this frame in Cut a clip** (by @lightscape-jm, #1205). **Mark this frame** under the picture, or F, opens
  the frame shown in Annotate; a playing clip pauses first. Saving writes `<video> <time> Annotated.png` next to the
  video. Cut a clip stays open, and a frame marked while Annotate is open becomes its next picture. The time beside
  Play now shows the time of the frame in the picture, and the label that covered the picture is gone.

- **Marked frames in Cut a clip, with a note and an export** (by @lightscape-jm, #1205). In Annotate, a marked frame
  shows its time and frame number and takes an optional note. **Marked frames** in Cut a clip lists a video's marked
  frames in time order with their notes; a row moves the playhead there, and ticks on the timelines show where they
  are. **Export … frames** saves them next to the video as one PDF (a page per frame) or a folder of PNGs, with the
  time, the frame number and the note under each picture. A marked copy carries its note as PNG text. With Annotate
  set to remove metadata, it doesn't name its video: only a one-way key the list uses to match it is kept.

- **Cut a clip cuts at the frame shown** (by @lightscape-jm, #1205). The picture, the timeline pictures, playback,
  exact and copied clips and Live / Motion Photos now start and end at the frame shown for the time chosen. Before,
  they could be a frame late in most MP4s and a whole group of pictures late in MPEG-TS, M2TS and MPEG-PS files, and
  a copied clip could start a group early or late.

- **Cut a clip can loop its music** (#1432). With music on A2, **Loop music** next to **Music** plays the song again
  from its start each time it ends, until the clip ends, and fades it out with the clip. Off, the music stops when the
  song ends, as before. Several songs one after another on A2 are not there yet.

- **DVD-Video disc images (`.iso`) convert to video** (by @Ugoyo, #1606). Drop a DVD's ISO on MKV, MP4 or any other
  video or audio slot: a window lists the disc's titles (length and chapters; type a number to pick one) with the
  film, the longest, chosen, and the title's audio and subtitle tracks by language, all ticked. Enter converts the
  film with every track and the chapters; MKV keeps the DVD subtitles, which are pictures, and the window says so for
  the other targets. The command line converts the longest title with every track and says when other titles are left
  out. Copy-protected (CSS) discs are refused, as are ISOs without a `VIDEO_TS` folder, which still extract as before.
  It needs FFmpeg's `dvdvideo` demuxer: Filee's FFmpeg download for Windows and Linux has it, Homebrew's FFmpeg on
  macOS does not.

- **Blu-ray picture subtitles to text** (by @YusufMntm, #1872). `.sup` (Blu-ray PGS) files are read by Filee and their
  pictures recognized with Tesseract (or Apple Vision on a Mac) into SRT, ASS, WebVTT, TTML, SAMI, LRC, MicroDVD or
  text, in the preset's OCR language. Subtitle presets show the OCR language picker.

- **Video codec tooltip** (#1482): it now says which videos are only rewrapped. With H.264 (VP9 for WebM), any video
  the new format can hold as it is; with HEVC or AV1, only a video already in that codec.

- **FFmpeg 9.1** (by @adnan-bhaldar): the FFmpeg engine Filee downloads on Windows and Linux is now version 9.1.

- **FFmpeg blocked by Smart App Control is named** (by @Marouane-elfadli, #1847). When Smart App Control or another
  Windows security policy blocks the FFmpeg files Filee downloads, the Engines page shows *Blocked by Windows* and a
  failed conversion says why, instead of a raw "Bad Image" error. FFmpeg still can't run while Windows blocks it.

### Documents and PDF

- **Grayscale PDFs** (by @cre8ive-marketing, #1930). The **Grayscale** preset on a PDF used to give back the PDF in
  colour. It now comes out gray: text stays text you can select, shapes stay sharp, pictures become gray and notes
  stay notes, with no page turned into a picture. Page ranges, splitting, compression and PDF/A work on the gray file.
  This needs Ghostscript (**Settings → Engines**); without it the file fails with that reason instead of staying in
  colour. A PDF locked with a password still fails with the "password-protected" message. **Merge PDFs** with
  Grayscale still gives a merged PDF in colour; that is left for later.

- **HTML pages to PDF with Turkish and similar text** (#1957). When LibreOffice was installed, an HTML page whose text
  Filee's own PDF engine can't draw (Turkish, Arabic, Indic scripts, …) went through LibreOffice's HTML import: it
  ignored most of the page's stylesheet, printed text the page hides, and cut wide tables off at the page edge, so an
  e-invoice lost its amounts column. Such a page now goes through Filee's HTML reader to a DOCX, with tables fitted
  to the page, and LibreOffice makes the PDF from that. Merging several of them into one PDF gets the same pages.

- **Word files with pictures Filee can't read** (#1923). On macOS and Linux, a Word document with an EMF or WMF
  picture failed as a whole with "no decode delegate for this image format", because those systems have no decoder
  for these formats. Converting to HWPX, PDF or DOCX now goes on without such a picture: a light grey box of the same
  size takes its place, the rest of the document comes out as before, and the log names the picture. A damaged
  picture is handled the same way. On Windows, EMF and WMF pictures still come through.

- **Word → PDF keeps more paragraph lines** (by @AkshatPal2007, #1700). In a DOCX, a bottom border on a paragraph in
  the page header (the rule under a résumé's contact details) was missing from the PDF, and so was the line Word draws
  between paragraphs that share one border (a "between" border). Both now come out in their colors, and the space Word
  keeps between a paragraph and its bottom border is kept too, so headings with a rule are spaced as in Word.

- **HEIC photos make small PDFs** (#1873). Converting HEIC (or HEIF) photos to PDF, or putting them into one with
  **Merge PDF**, stored each photo losslessly, so a 1.7 MB phone photo made a PDF of about 13 MB that looked no
  better. HEIC photos now go into the PDF as JPEG at high quality, like JPG photos already did, so the PDF stays close
  to the photos' own size. A photo with transparency is still stored losslessly; AVIF and WebP pictures go in as
  before.

- **Searchable PDFs of pages scanned at an angle convert to text** (by @YusufMntm, #1538). A PDF made with Searchable
  PDF from a page scanned or photographed a few degrees askew failed to convert to TXT with "The PDF contains no
  text", although other PDF readers select its text: Tesseract writes each line along its slanted baseline, and Filee
  only read level text. The recognized text now comes out line by line, also in Markdown without pictures and in a
  DOCX or HWPX made with "Recognize text". PDFs with visible text read as before.

- **PDF/A with highlights and notes that carry no appearance** (by @YusufMntm, #1566). Some editors save markup
  (highlights, rectangles, typed notes) without an appearance stream, which PDF/A requires, so the PDF/A preset's
  output was marked PDF/A-2b but failed a validator such as veraPDF. Ghostscript now draws such markup into the page:
  it looks the same but is no longer a separate annotation. Links stay clickable, and markup saved with an appearance
  stays an annotation unless another one of its kind in the file has none.

- **PDF/A keeps filled-in form fields visible** (by @SeoJCalive, #1496). Values typed into a form's fields
  disappeared when the PDF was made PDF/A. They now stay on the page. The fields can't be filled in anymore, and the
  job card says so when the file had any.

- **The PDF page editor keeps bookmarks, links and form fields** (by @SeoJCalive, #1379). Saving after deleting,
  reordering, rotating, duplicating or adding pages dropped every bookmark and form field, and links could point at
  the wrong page. Now bookmarks and links follow their page to its new place, fields keep their values, and the ones
  pointing at deleted pages are gone. Extracting pages keeps them too.

- **Drop PDFs into the page editor** (#1596). In *Edit PDF pages*, PDFs dragged in from Explorer, Finder or a Linux
  file manager can be dropped between two pages to insert their pages there; a line shows where. Other files in the
  drop are left out, and the status line says so.

- **Push buttons that jump to a page keep working in merged PDFs** (by @SeoJCalive, #965). After Merge PDF or the
  page editor, such a button in the second file jumped to a page of the first; it now goes to its own page, as
  links already did.

- **PDF page labels survive a merge** (by @SeoJCalive, #965). Merge PDF and the PDF page editor keep each file's page
  labels (`i, ii, 1, 2` or `A-1, A-2`); pages from a file without labels keep their own numbers.

- **PDF dates under other calendars** (by @lightscape-jm, #1972). Under a regional format whose calendar isn't
  Gregorian (Thailand, Saudi Arabia, Iran), every PDF Filee saved was dated with that calendar's year read as a
  Gregorian one (2569, 1448, 1405 in 2026), and in Saudi Arabia and Iran watermark, page numbers, password, rotate,
  crop, remove blank pages, compression and Remove metadata could fail with "Specified time is not supported in this
  calendar". Every PDF tool now writes the dates in the Gregorian calendar, as the PDF format wants. A PDF keeps the
  dates it already has.

- **PDFs with a missing document-info entry** (by @YusufMntm, #1945). Merging or converting PDFs whose trailer `/Info`
  points at an object the file never defines (such as some Chinese railway e-invoices) failed with a null-value error.
  Filee now ignores the dangling `/Info` reference in memory while opening the file, leaving the original untouched on
  disk.

- **Merging into one PDF or a multi-page TIFF** (by @Marouane-elfadli): cancelling the merge marks the files as
  cancelled instead of failing the job, and an error during it (a full disk, a locked output file) now shows on each
  file instead of leaving them without a message.

- **PowerPoint → Markdown keeps the slides, ready for reveal.js** (by @YusufMntm, #1702). A presentation converted to
  Markdown now has one section per slide with `---` between them, the slide titles as headings, bullet and numbered
  lists at their levels, links, bold and italic, tables, the pictures next to the file and the speaker notes after
  `Note:`, which is what [reveal.js](https://revealjs.com/markdown/) reads. Before, the text of all slides ran
  together with titles as plain paragraphs. Charts, SmartArt and equations aren't converted.

- **Excel dates in the system long date and the East Asian built-in formats** (#1795). A cell formatted as Excel's
  *Long Date* (`[$-F800]`) or *Long Time* (`[$-F400]`) now follows the system's region format, as in Excel:
  `2026年11月23日` with a Chinese region format, instead of the English `Monday, November 23, 2026` the file keeps
  as a fallback. The built-in date and time formats of Chinese, Japanese and Korean Excel (ids 27–36 and 50–58)
  came out as serial numbers such as `46349`; they now show as in that locale's Excel, with Japanese eras
  (`令和8年11月23日`), Minguo years and 上午/下午. Their locale is the system's region format when it is Chinese,
  Japanese or Korean, else the workbook's (from its fonts), else Simplified Chinese. XLSX and XLS files get both,
  in every output (PDF, HWPX, CSV, ...).

- **CSV cells that only look like numbers stay text** (by @trungduc22). Converting a CSV or TSV to XLSX or ODS turned
  `NaN`, `Infinity`, a value too large to hold (`1e309`), a number with spaces around it (` 007`) and a code like
  `+007` into numbers, so the leading zeros and the `+` were lost and the non-numbers came out broken. These cells are
  now text, as written.

### Look and settings

- **The donut's centre shows "cancel"** (by @cre8ive-marketing, #1446). While a dragged file is over the centre, the
  centre now turns red with a red ring, a red ✕ appears above its text, and **Drop here to cancel** is bold. The tint
  and the ring fade in and out (at once with animations off); the ✕ and the bold text switch at once. The ⊘ cursor
  stays as before.

- **A progress ring with ticks** (by @adnan-bhaldar, #1747). *Settings → Theme → Progress ring* can show the ring
  while a file converts as ticks that light up one by one around the percentage. *Arc*, the ring so far, stays the
  default. In the middle of the ticks, under the percentage, the source format and the preset show, like `MP4 → WEBP`
  (by @adnan-bhaldar, #1848); with files of different kinds, only the preset.

- **Choose how long the progress ring stays** (by @adnan-bhaldar, #1884). After a drop, the ring at your cursor used
  to give way to the progress card at the bottom right after 5 seconds. In **Settings → Theme**, the *Progress ring*
  card now has **Show the ring for**, four buttons: **5 seconds** (as before, and still the default), **10 seconds**,
  **15 seconds** and **Always**. With *Always* the ring stays until the conversion ends and the card doesn't open for
  that job. A failed conversion, Esc, a click elsewhere or a new drag still hand the job to the progress card.

- **Theme page** (by @adnan-bhaldar): *Appearance* is three buttons, System, Light and Dark, instead of a list. The
  preview's Save and Cancel buttons react to the mouse like real ones, and still save nothing. *System font*, *Reduce
  animations* and *Window size* sit together in a *Display* card (#1828).

- **Smooth scrolling** (by @adnan-bhaldar). Pages glide when scrolled with a mouse wheel or touchpad instead of
  jumping a notch at a time. It's off with *Reduce animations*. On macOS only mouse-wheel notches are smoothed, since
  the system already glides trackpads.

- **Look** (by @adnan-bhaldar): the move up / down buttons are thin chevrons everywhere, like those of the number
  boxes. Flyouts (the icon picker, *Pick a running app*) take the theme's surface colour instead of grey, and so do
  the chip inputs under Material You. On the Toolbar page, the focus ring after Edit Donut Size or Done shows only
  when you use the keyboard. Clicking outside a text box takes the focus off it (#1883).

- **About page** (by @adnan-bhaldar): *Help Filee grow* has four tiles, Star, Report, Suggest and Sponsor. Report and
  Suggest open the bug report and the feature request form straight away.

- **Network and History side by side on General** (by @adnan-bhaldar, #1915). In **Settings → General**, *Network* and
  *Conversion history* now sit in two equal columns, like *Filee information* and *Updates* in About, instead of one
  above the other with the right half empty. The proxy box fills its card. In a narrow window (under about 760 px
  wide) the cards stack as before and the proxy box keeps its old width.

- **Edit Donut Size shows the donut the first time** (by @lightscape-jm, #1630). The donut on screen was placed for
  the wrong size the first time it opened, and on macOS its window stayed empty.

- **Turkish** (by @YusufMntm): one word each for install, original and metadata throughout, so buttons and the
  messages that name them agree.

- **New language:** Українська (Ukrainian, by @prodbysanya, #1771), in the app and in Setup.

### Fixes

- **Large TIFFs that ImageMagick can't read convert on Windows** (by @wskakuj, #1598). Some TIFFs, such as
  high-resolution forestry maps, have strips that ImageMagick's TIFF reader rejects ("Read error on strip",
  `TIFFFillStrip`), so they failed to convert to PDF or JPG. On Windows, Filee now reads such a TIFF with Windows' own
  codec instead: every page, in order, with its resolution, as 8-bit RGB. TIFFs that read normally take the usual
  path, and a TIFF whose pages together hold more than 268 million pixels (256 × 1024 × 1024) is refused before
  anything is decoded. Linux and macOS are unchanged.

- **16-bit pictures no longer make oversized files** (by @mohamedelghazali, #1547). A 16-bit PNG, TIFF or Camera RAW
  converted to TIFF, PSD, PSB, PPM, PAM, MIFF, JPEG XL, JPEG 2000 or AVIF came out as a 16-bit (AVIF 12-bit) file
  holding only 8 bits of detail, so it was larger for nothing. These are now 8-bit, with the same detail.

- **Camera RAW photos keep their EXIF** (by @lightscape-jm, #1545). With ExifTool installed (the optional download, or
  one on the computer) and Keep metadata (EXIF) on, a RAW converted to JPG, PNG, WebP, AVIF, JPEG XL or HEIC, or
  upscaled, now carries the camera's EXIF as a JPEG source does: exposure, lens, dates, GPS location, serial numbers,
  Artist and Copyright. Before, these were lost. Maker notes and embedded previews are left out. Turn Keep metadata
  off to leave the EXIF out, GPS included. Without ExifTool nothing changes; when ExifTool can't copy it, the picture
  still converts and the file shows a note.

- **Icons (ICO) are much smaller** (#1783). Filee stored every size of an `.ico` as an uncompressed bitmap, so a 10 KB
  PNG became a 362 KB icon. The 256 px size is now stored as PNG, as Windows does it since Vista; the smaller sizes
  stay bitmaps, which every program that reads icons opens. The same icon is now about a third of that size, most of
  it the 128 px size. Cursors (CUR) are written as before.

- **Web downloads named after a Windows device** (by @lingyicute): a dropped web file called `NUL.tar.gz` or
  `aux.backup.zip` gets a `_` in front, like `NUL.zip` already did, so Windows can save it.

- **Merge videos with a line break in a file name** (by @mohamedelghazali): such a name (possible on Linux and macOS)
  could add instructions to the list FFmpeg joins the videos from. Those videos are now joined by encoding them;
  other names are copied as before.

- **The macOS sign-in switch follows System Settings** (by @YusufMntm, #1940). Turning Filee off under Login Items &
  Extensions > Allow in the Background now shows in Settings > General, and turning the switch on while macOS blocks
  Filee says where to allow it.

- **Filee Connect keeps a message the PC refused** (by @RubberDuck-OpenSourceTeam, #2017). A message sent from the
  phone while the connection was coming back was cleared even when the PC turned it down, with no error. It now
  stays in the box and the phone says the request failed.

- **Fonts installed while Filee runs are found** (by @adgjmptw2, #2041). Filee read the installed fonts once, when it
  started, so a font installed after the missing-fonts warning stayed on the warning until Filee was restarted. When a
  document names a missing font, Filee now reads the installed fonts again once and checks it before warning.

- **Cut a clip saves clips of many parts on Windows** (#2031). A clip of about 85 parts or more failed on Windows
  before it started, because the instructions for FFmpeg were longer than Windows allows on a command line. Filee now
  hands FFmpeg a long clip's instructions in a file, as Merge videos already does, so a clip of any number of parts
  saves and plays in the preview. Only Windows needs the file: Linux and macOS keep the instructions on the command
  line, where an FFmpeg older than 7.0 (Ubuntu 24.04 and 22.04 ship 6.1 and 4.4) reads them too, and on Windows such
  an FFmpeg is handed the file the way it reads one (#2054). Long Merge videos jobs on those FFmpeg versions now work
  as well.

- **Cut a clip past the end of a video's sound** (by @lightscape-jm, #2029). A clip whose parts came after the video's
  sound had ended failed ("at least one of its streams received no packets") when its volume or speed was changed,
  it was muted or faded, music was added or it had several parts; with some sound, the clip's sound stopped early.
  Such a clip is now made, silent where the video has no sound, to its end.

- **Album art kept when a file has several pictures** (by @YusufMntm, #2046). Converting audio took the first picture
  in the file, so a FLAC with a small icon before its 1200×1200 front cover came out with only the icon, and WebP, BMP,
  GIF and TIFF covers were dropped. Filee now keeps the front cover (or the largest picture), and turns covers that
  aren't JPEG or PNG into JPEG.

- **Dots before the extension stay in the name** (#2051). With the usual `{name}` file name, `test.....m4a` converted
  to WAV came out as `test.wav`; it is `test.....wav` now. Only a folder (an unpacked archive) still drops dots at the
  end of its name, which Windows doesn't allow.

- **Picture captions kept from HWP and HWPX** (by @RionHwang0, #2080). A caption under a picture that floats beside
  the text was dropped when converting to DOCX and the other formats. It now comes right after the paragraph the
  picture sits in, as its own paragraphs.

- **Long batches of camera RAW files no longer run out of memory** (#2076). Each RAW photo read left one full picture
  behind in ImageMagick's memory, so after a few hundred files every conversion failed with "cache resources
  exhausted" until Filee was restarted. The memory is given back after each picture now.

- **Table captions kept in TXT and Markdown** (by @RionHwang0, #2105). HTML to TXT, and e-books to TXT or Markdown,
  dropped the caption of a table. It is now written right before the table.

- **Tables inside table cells kept in TXT and Markdown** (by @RionHwang0, #2106). HTML to TXT, and e-books to TXT or
  Markdown, dropped a table nested in a cell with all its text. Its text now stays in that cell, on one line.

- **Captions of text boxes and grouped objects kept from HWPX** (by @RionHwang0, #2107). Converting HWPX to DOCX,
  HTML, EPUB and the other formats dropped the caption of a text box, a shape or an object in a group. It now comes
  after the paragraph the object sits in, like a picture's caption.

- **Korean files labelled EUC-KR keep every syllable** (by @RionHwang0, #2111). HTML, MHTML web archives, SAMI
  subtitles and vCards that declare EUC-KR were read with only the 2,350 common Hangul syllables, so rarer ones such
  as "똠" or "뷁" came out as junk. They are read as CP949 now, the way browsers read them.

- **Korean mail labelled EUC-KR keeps every syllable** (by @RionHwang0, #2112). E-mails marked EUC-KR or
  ks_c_5601-1987, as Korean Outlook sends them, lost the rarer Hangul syllables in the body, the subject, the senders
  and attachment names. They are read as CP949 now, and attached mails saved to a ZIP keep their own labels.

- **Korean XML labelled EUC-KR keeps every syllable** (by @RionHwang0, #2130). XML data, FB2 e-books, GPX, KML and
  OpenStreetMap files and XML plists that declare EUC-KR lost the rarer Hangul syllables. They are read as CP949 now.

- **Korean cue sheets work on any PC** (by @RionHwang0, #2131). BIN/CUE → ISO stopped with "the BIN file is missing"
  when a cue sheet saved by a Korean ripping tool was opened on a PC set to another language: the BIN name came out
  garbled. A sheet that looks like Korean is read as CP949 now.

- **No HTML tags in TXT from Markdown** (by @RionHwang0, #2132). Markdown to TXT wrote `<dl>`, `<figure>` and the SVG
  icon of a GitHub alert (`> [!NOTE]`) into the text. Definition lists, figures and alerts are plain lines now, an
  alert starting with its title ("Note", "Tip", "Warning").

- **Tables inside text boxes kept in TXT and Markdown** (by @RionHwang0, #2113). Translated documents saved as TXT or
  Markdown, and e-books to TXT or Markdown, dropped a table inside a text box. Its text now follows the box's
  paragraphs, on one line.

- **Music plays to the end of merged videos** (by @StatTark, #2095, #2114). Merge videos with background music
  stopped the music where the last video's own sound ended, even when its picture went on. The music now runs to the
  end of the picture.

- **Letters in other scripts on Linux** (#2128). The Linux package shipped a Skia graphics library without
  fontconfig, so Filee couldn't find a font for a letter the chosen font lacks: Chinese, Japanese or Korean text in
  CAD drawings, PDF watermarks and labels could show as empty boxes even with Noto CJK installed. Filee now uses
  the system's fontconfig to find one.

- **Han in Setup takes the interface language's shapes** (#2129). Filee's installer drew every Han character in the
  same font, whatever its language: on a Korean Windows, Japanese and Chinese Setup showed Korean shapes, and on other
  Windows, Korean and Chinese showed Japanese ones. Setup now uses the interface language's font for Han, as the app
  does since 2.4.0.

## 2.5.0

<!-- update
level: required
ko: 보안 수정: 설치 프로그램의 권한 문제, 조작된 문서·압축 파일로 메모리·디스크를 고갈시키는 문제를 막았어요
ko: 프리셋 갤러리: 다른 사람이 공유한 프리셋을 둘러보고 설치하거나 내 프리셋을 공유해요 (설정 → 프리셋)
ko: Windows ARM64(Snapdragon 등)용 설치 파일과 포터블 ZIP이 따로 나와요
ko: 새 형식: VTF, Gerber, JSON Canvas, G-code, Wisenet .nov, KuGou .krc, .nupkg·.apks·.aab, GIMP .xcf, Paint.NET .pdn, .ani, .xm, .osm, .ino·.pde 등
ko: 새 언어: 몽골어
ko: 변환한 뒤 원본을 휴지통으로 옮기는 옵션, 압축 정도를 매번 고르기, PDF/A 프리셋, PDF·동영상을 여러 개로 나누기
ko: 소리 파일 자르기와 아이폰 벨소리(M4R), 동영상 합치기에 음악 넣기, 이미지 도넛에 PDF 합치기
ko: 폴더를 다시 ZIP으로 묶고, 포터블 모드, 다운로드 프록시, Filee Connect(휴대폰과 주고받기)가 생겼어요
ko: HWPX 줄바꿈, PPTX 제목 위치, Word 표 스타일, PDF/A 링크 등 여러 문제를 고쳤어요
en: Security fixes: the installer no longer lets other programs abuse its admin rights, and crafted documents and archives can no longer exhaust memory or disk
en: Preset gallery: browse and install presets other people shared, or share your own (Settings → Presets)
en: Native Windows on ARM64 Setup and Portable ZIP
en: New formats: VTF, Gerber, JSON Canvas, G-code, Wisenet .nov, KuGou .krc, .nupkg/.apks/.aab, GIMP .xcf, Paint.NET .pdn, .ani, .xm, .osm, .ino/.pde and more
en: New language: Mongolian
en: Move the original to the Trash after converting, choose the compression each time, a PDF/A preset, and splitting PDFs and videos into parts
en: Cut sounds and make iPhone ringtones (M4R), music under Merge videos, and Merge PDF on the images donut
en: Folders zip again, plus portable mode, a proxy for Filee's downloads and Filee Connect for your phone
en: Fixes for HWPX line breaks, PPTX titles, Word table styles, PDF/A links and more
zh: 安全修复：安装程序不再能被其他程序利用其管理员权限，构造的文档和压缩包也无法再耗尽内存或磁盘
zh: 预设库：浏览并安装别人分享的预设，也可以分享自己的预设（设置 → 预设）
zh: 提供原生 Windows ARM64 安装程序和便携版 ZIP
zh: 新格式：VTF、Gerber、JSON Canvas、G-code、Wisenet .nov、酷狗 .krc、.nupkg/.apks/.aab、GIMP .xcf、Paint.NET .pdn、.ani、.xm、.osm、.ino/.pde 等
zh: 新语言：蒙古语
zh: 转换后把原文件移到回收站、每次选择压缩程度、PDF/A 预设，以及把 PDF 和视频拆分成多个部分
zh: 剪辑音频并制作 iPhone 铃声（M4R），合并视频时加入音乐，图片圆环上也有合并 PDF
zh: 文件夹可以重新压缩为 ZIP，并新增便携模式、下载代理和 Filee Connect（与手机互传）
zh: 修复了 HWPX 换行、PPTX 标题位置、Word 表格样式、PDF/A 链接等问题
-->

### Security

Fixes for three advisories: [GHSA-x2fp-2ch7-5fvx](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-x2fp-2ch7-5fvx) and [GHSA-vq2m-qq38-mxx3](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-vq2m-qq38-mxx3) (reported by @1ceS1amese, thank you), and [GHSA-vcp3-99h4-v3wx](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-vcp3-99h4-v3wx) (found in our own review). Please update.

- **Setup and uninstall with admin rights:** when Setup or the uninstaller removes folders in your user profile, it no longer follows links or junctions placed there, so it can't be made to delete files elsewhere. The uninstaller now asks for admin rights before copying itself, and runs that copy only from a folder ordinary programs can't write to. The graphics libraries Setup loads are unpacked to a fresh folder each run and loaded by their full path.
- **Files built to use up memory, disk or time:** spreadsheets, HWPX documents, MOBI e-books, deeply nested archives, re-zipped office files and PDF page contents that expand to far too much are now refused with a clear message instead of slowing Filee down or ending it. Pictures are read only by the image formats Filee needs.

### Preset gallery

- **Presets other people made, ready to install** (#1530): **Settings → Presets → Preset gallery** shows presets shared on [filee.sh/presets](https://filee.sh/presets), each with pictures of what it does. Sort them by Hot, Best (today, this week, … all time) or New, and filter by kind, format and tag. Presets written in your language come first, and *Only in my language* hides the rest.
- **Installing only adds.** A preset from the gallery comes in as a new preset next to yours and never replaces one. A shared donut opens only for files none of your donuts takes. Filee contacts filee.sh only while the gallery window is open.
- **Warnings before you install:** a preset that replaces your originals, moves them or sends them to the Trash, overwrites files, writes or removes metadata, copies into a folder or needs a particular translation model says so first. One that replaces, moves or trashes your originals waits until you tick that you understand.
- **Share your own:** **Export for the gallery…** on the same page checks the presets you tick the way the gallery checks them and saves a `preset.json`. Send it with 1 to 4 pictures through the submission form it opens. Passwords, folders, your own pictures and sounds, and names or places written into metadata are never part of a shared preset. Everything in the gallery is CC0: free to use, change and share, and the gallery still shows who shared it.

### Windows on ARM

- **Native ARM64 downloads** (#236): the release page now has `Filee-2.5.0-win-arm64-Setup.exe` and `Filee-2.5.0-win-arm64-Portable.zip` next to the x64 files. They run natively on Snapdragon and other ARM PCs instead of under x64 emulation. An ARM64 install updates itself with the ARM64 Setup. An x64 install on an ARM PC stays x64: install the ARM64 Setup once to switch.

### New tools and features

- **Move the original to the Trash** (preset editor, output card; by @adnan-bhaldar, #1387): after a conversion to another format is complete, the original goes to the Recycle Bin / Trash, where you can restore it. It's off by default and never deletes for good. If the Trash refuses (a network drive, a file in use), the original stays and the result says so.
- **Choose the compression each time** (by @Ugoyo, #1353): the four Compress tools can ask for the level when you drop files, with the size the files will roughly come to ("About 30.0 MB (70% smaller)"). It's on for them in new installs; elsewhere turn on *Ask every time* under the setting in the preset editor.
- **PDF/A (archival)** (#1367): a new preset in the palette makes a PDF/A-2b of a PDF, or of anything Filee turns into PDF. The PDF/A box of a preset now works on every route, not only when LibreOffice writes the PDF. It needs Ghostscript; without it the result says the PDF isn't PDF/A. Links and markup that only lack the print flag are kept (by @SeoJCalive).
- **Split PDFs and videos into parts** (#1259): *Choose pages* and the PDF card have *Several pages per file*, every N pages or N equal parts. A video can be saved as *Several parts*, every N seconds or minutes or N equal parts, by stream copy, so it takes seconds and nothing is re-encoded (a part ends at a key frame). The command line has `--split-every` and `--split-parts`.
- **Merge PDF:** *Use one paper size for all merged pages* fits every page to A4, Letter, A3 or the first page's size, centred and still vector (by @SeoJCalive). *Add a bookmark per source file* puts each file's bookmarks under its name (by @SeoJCalive). **Merge PDF** is back on the images donut's front, next to PDF, for new installs and *Reset to default* (#1413).
- **PDF to XLSX on the PDF donut** (#1187, #1343): new installs and *Reset to default* get **XLSX** next to DOCX. Existing libraries can drag the XLSX chip onto the PDF donut in *Settings → Donut toolbar*.
- **Edit PDF pages** (#860): select several pages with Ctrl or Shift, drag them, *Insert PDF* before or after the selection and *Replace with PDF*.
- **Word and web page tables to XLSX, ODS and CSV:** each table of a DOCX, HTML or MHTML file becomes its own sheet, with merged cells, borders and real numbers and dates (part of #1016).
- **Spreadsheet Print Studio:** *One PDF per sheet* writes a PDF for each sheet instead of one combined file (#1249).
- **Cut a clip on sounds** (by @adnan-bhaldar, #1291): MP3, WAV, FLAC, M4A and other sound files open in Cut a clip with their waveform, with pieces, volume, speed, fades and music as for video.
- **iPhone ringtones** (by @adnan-bhaldar, #1291): an **iPhone ringtone** preset in the palette makes an M4R of at most 40 seconds, and it opens Cut a clip to choose the part.
- **Music in Merge videos** (#1402): drop songs with the videos, or use *Add music…* in the merge order window. They play one after another under the videos, and *Loop music* repeats them until the video ends.
- **Subtitles stay in converted videos** (#789): embedded subtitle tracks come along into MKV, MP4, MOV and WebM, with their language tags. Picture subtitles (Blu-ray, DVD) that MP4, MOV or WebM can't hold are left out with a note.
- **Picture sizes** (#1270): *Never enlarge* makes width × height a maximum box, one side can be left empty with *Keep aspect ratio*, and *Keep the size, lower only the quality* fits a size limit without scaling the picture down.
- **Folders zip again** (by @Feraris20, #1345): the folders donut offers ZIP and One ZIP next to ISO again, and the folder preset editor 7Z and the TAR formats. A folders donut you changed is left as it is.
- **UDF 2.01 for ISO images** (by @Feraris20, #1443): a choice next to Joliet in the ISO preset and `--iso-filesystem udf201`, for long names and files over 4 GB.
- **Portable mode** (by @Feraris20, #1196): the portable ZIP, and a copy made with Setup's `/PORTABLE=1`, keep settings, presets, history, engines and logs in a `data` folder next to Filee. On its first start it offers to copy your existing data and leaves the original alone.
- **Proxy for Filee's downloads** (*Settings → General → Network*, #879): engine downloads, update checks, OCR languages and links dragged from a browser go through it, and other programs keep their own connection. `http`, `https`, `socks4` and `socks5` work, with a user name and password if needed.
- **Engines without internet** (#447): every engine card Filee can download has *Offline*, with *Install from downloaded files…*, *Save the files for another computer…* and *Copy download links*, and the command line has `filee engines download` and `filee engines install --from`.
- **Engines page** (by @lightscape-jm, #867, and @adnan-bhaldar): every working engine is **Ready**, with a line saying which copy Filee uses and where, and status pills and dots have colours.
- **WeasyPrint** (Windows; by @Ugoyo, #1403): an optional engine in *Settings → Engines* that prints HTML, Markdown and e-mails to PDF as a browser does. It loads only pictures beside the document.
- **Filee Connect** (by @rohitLovesKrishna): send text and files between Filee and a phone on the same Wi-Fi, through a QR code or a PIN, with nothing going through the internet. New installs open it with Ctrl + Alt + click where there is no file (Option + Shift + click on macOS); others add the gesture *Modifier + mouse click (Filee Connect)* in *Settings → Shortcuts*.
- **Donut labels** (by @lightscape-jm, #870, #871, #872): names stay inside their slice and are shortened with "…" rather than run over. Slices can show icons (*Show*: Auto, Icon & text, Text only, Icon only), a group's ring grows with the donut, and its names follow the curve.
- **Donut toolbar editor** (by @lightscape-jm, #873): *Edit Donut Size* shows the real donut on screen while you move the sliders, the sliders no longer stick, and groups open like folders.
- **A gesture per face** (#195): each gesture in *Settings → Shortcuts* can open the donut on its front or its back (*Opens on*), for example Ctrl + drag for the front and Ctrl + Shift + drag for the back.
- **Use the system font** (*Settings → Theme*, #1065): draw Filee in Segoe UI, San Francisco or your Linux desktop's font.
- **Translate:** Ukrainian, Persian, Vietnamese and Bengali are target languages (#1344).
- **Save button feedback** (*Settings → Presets*; by @Feraris20, #1505): a green tick after saving or a red cross when it fails, with the reason beside it.
- **Notifications** (by @Feraris20): error messages can be selected, scrolled and copied with a Copy button. Notifications that don't fit wait their turn with an "N more" count.
- **Extraction presets** (by @SeoJCalive, #1091): the donut centre and the Available presets tooltip say when a preset will only do an ordinary conversion for these files.
- **New language:** Монгол (Mongolian, by @xGARIDx), in the app and in Setup.
- **macOS:** the menu bar icon is one colour that follows the menu bar, like the system icons; *Show the menu bar icon in colour* brings the old one back (#724). The disk image window shows where to drag Filee (by @SeoJCalive).
- **Linux:** a [Yazi](https://github.com/sxyazi/yazi) plugin in `installer/linux/yazi` converts from the terminal file manager (by @manish0467). INSTALL.txt lists the Arch Linux packages (by @manish0467).
- **xplorer²** counts as a file manager for gestures (#1424).

### New formats

- **Valve textures (VTF)** (by @ltsammy, #1478): read and write the textures of Source engine games (Garry's Mod, Counter-Strike: Source, Team Fortress 2), so a PNG becomes a texture with a drag.
- **Gerber PCB layers** (by @Ugoyo): copper, mask, silkscreen and outline layers become SVG, vector PDF, pictures and DXF/DWG at their real size.
- **JSON Canvas** (Obsidian `.canvas`; by @Ugoyo): boards become SVG, PDF and pictures in Obsidian's look, and Markdown of their text.
- **G-code** (`.gcode`, `.gco`, `.ngc`; by @Ugoyo): the toolpath of a 3D print or CNC job from above or isometric, or the slicer's preview picture.
- **GIMP `.xcf` and Paint.NET `.pdn`** (by @Ugoyo): read and written by Filee itself, merged as GIMP and Paint.NET show them, with layers kept between XCF, PDN and PSD.
- **Windows animated cursors (`.ani`)** (by @Ugoyo, #1365) become animated GIF, APNG or WebP, or their first frame.
- **Security camera recordings** (by @Ugoyo): Wisenet WAVE / Nx Witness exports (`.nov`; password-protected ones are refused with a clear message) and Hikvision SD-card recordings with mu-law sound.
- **KuGou lyrics (`.krc`)** (by @cre8ive-marketing, #1296) convert to LRC, SRT and the other subtitle formats.
- **Packages read like ZIP:** NuGet (`.nupkg`, `.snupkg`), Android split APKs (`.apks`, `.xapk`, `.apkm`) and App Bundles (`.aab`) (#1464, #1465), and Adobe extensions (`.zxp`, #1382). They extract or convert to other archives.
- **Tracker music** (`.xm`, `.it`, `.s3m`, #1376) converts to every audio format through FFmpeg.
- **OpenStreetMap XML (`.osm`, #713)** becomes KML, KMZ, Shapefile, GeoJSON, GPX and CSV, with areas and multipolygons.
- **Program icons** (#1188): a Windows `.exe` or `.dll` converts to its icon (ICO with every size, or PNG and the other pictures). Programs are only read, never run.
- **Arduino and Processing sketches (`.ino`, `.pde`)** (by @Ugoyo) convert like text.
- **Other names:** `.quicktime` opens as MOV (#1283), `.mpg4` as MP4 (#1397), and Insta360 `.insp` photos as JPEG (#711).

### Word, HWPX, PowerPoint and PDF

- **HWPX to TXT, Markdown and HTML** (#1416): line breaks inside a paragraph are kept, with their indentation, so code no longer ends up on one line.
- **PowerPoint to PDF without LibreOffice** (#1352): titles aligned to the bottom or the middle of their box (the Title Slide layout) stay in it instead of dropping onto the subtitle.
- **Word to PDF and HWPX with table styles** (#1152): cells take the table style's spacing, so rows are no longer twice as tall, and banded-row lines and the bottom line of merged cells appear.
- **RTF to TXT** (by @yavuzmeteafsar, #1204): with LibreOffice installed it goes straight through LibreOffice, so code keeps its indentation and blank lines.
- **Missing fonts** (#1422, #1423): *Get fonts* opens Microsoft's pages for Aptos and DengXian instead of a Google Fonts search that finds nothing.
- **Merge PDF** (by @SeoJCalive): links whose target leaves out trailing values are kept, and a long destination name is written once instead of at every link.

### Fixes

- **LibreOffice downloads and the engine mirror** from 2.4.1 are in this version too (#1474).
- **Ollama for Translate** (#1364): an Ollama started with `OLLAMA_HOST` on another local port is found, and a busy Ollama no longer shows as not available. An `OLLAMA_HOST` on another computer is ignored on purpose, since documents stay on this one.
- **CUR files** (by @Ugoyo): every picture converted to CUR is now a real cursor with its hotspot, not an icon named `.cur`.
- **Metadata** (#1288): a field of an XMP list that ExifTool read only partly is no longer offered for editing, and the location notice says Remove location can't check the unread entries.
- **Donut** (by @Stamina9, #1374): a donut whose front has only unavailable slices can flip back to it from the back.
- **Settings pages** (#1327): a page that fails to open shows a short note instead of leaving the previous page on screen, and the log has the details.
- **Sidebar** (by @dal1wg, #1453): collapsing it no longer overshoots and shakes.
- **Camera RAW** (by @Marouane-elfadli, #1545): mid and dark tones are no longer too dark; LibRaw's tone curve is turned into sRGB when the file is read.

## 2.4.1

<!-- update
level: recommended
ko: LibreOffice 엔진을 받을 때 "404 (Not Found)"로 실패하던 문제를 고쳤어요
ko: 엔진 다운로드 주소가 사라져도 Filee 미러에서 받아요
en: Fixed the LibreOffice engine download failing with "404 (Not Found)"
en: Engine downloads now come from Filee's mirror when their own link stops working
zh: 修复了下载 LibreOffice 引擎时出现 "404 (Not Found)" 的问题
zh: 引擎的下载链接失效时，改从 Filee 的镜像下载
-->

A fix for engine downloads, on top of 2.4.0.

- **LibreOffice downloads again** (#1474). LibreOffice took version 26.2.6 out of its "stable" download folder when 26.2.7 came out, so installing LibreOffice in **Settings → Engines** failed with *"Response status code does not indicate success: 404 (Not Found)"* on Windows and macOS. Filee now downloads the same 26.2.6 build from LibreOffice's permanent archive.
- **A backup for every engine download.** When an engine's own download link stops working, times out or serves a different file, Filee now takes the same file from its own mirror (`dl.filee.sh`). Every file is still checked against the checksum Filee was built with, so the mirror can only ever hand out that exact file.

## 2.4.0

<!-- update
level: required
ko: 보안 수정: 업데이트 서명 확인, 문서가 PC·네트워크의 파일을 읽는 문제, 크기를 부풀린 파일 등을 막았어요
ko: Calibre 엔진 설치·업데이트가 실패하던 문제를 고쳤어요
ko: 업그레이드한 사용자에게 번역 프리셋이 보이지 않던 문제를 고쳤어요
ko: 배경 넣기: 사진에 그라데이션, 색, 그림 배경과 여백, 둥근 모서리, 그림자를 더해요
ko: 홈 화면에서 파일을 목록으로 모아 순서를 정한 뒤 변환해요
ko: PDF 나누기: 끌어다 놓을 때마다 페이지 범위를 물어요
ko: Word → PDF·HWPX: 머리글, 그림 자르기, 줄 간격, 각주 번호, 수식 번호 등 레이아웃을 많이 고쳤어요
ko: 새 형식: 서명된 .p7m, FLIC 애니메이션, DBML, Krita 백업(.kra~), 속성 목록(.plist), .java, .jif
ko: 새 도구: 오프라인 AI 이미지 확대(최대 4배), 폴더·압축 파일로 ISO 만들기, 메타데이터 보고 남길 항목 고르기
ko: PDF 합치기: 책갈피, 문서 안 링크, 양식 필드를 지켜요
ko: 새 언어: 벵골어, 페르시아어
en: Security fixes: update signatures are checked, documents can't read other files on the PC or network, and inflated files are refused
en: Installing or updating the Calibre engine no longer fails
en: The Translate preset now reaches libraries upgraded from 2.2 or earlier
en: Add background: gradient, colour or picture backgrounds with padding, rounded corners and a shadow
en: Home page: collect files in a list and set their order before converting
en: Split PDF asks for the pages each time you drop a file
en: Word to PDF and HWPX: many layout fixes for headers, cropped pictures, line spacing, footnote and equation numbers
en: New formats: signed .p7m, FLIC animations, DBML, Krita backups (.kra~), property lists (.plist), .java, .jif
en: New tools: offline AI image upscaling (up to 4x), ISO images from folders and archives, and Metadata to see and choose what a file keeps
en: Merge PDF keeps bookmarks, internal links and form fields
en: New languages: Bengali and Persian
zh: 安全修复：校验更新签名，文档不能再读取电脑或网络上的其他文件，并拒绝解压后过大的文件
zh: 修复了 Calibre 引擎安装或更新失败的问题
zh: 修复了升级用户看不到翻译预设的问题
zh: 添加背景：为图片添加渐变、纯色或图片背景，以及边距、圆角和阴影
zh: 主页：先把文件收集到列表并排好顺序，再开始转换
zh: 拆分 PDF：每次拖入文件时询问页码范围
zh: Word 转 PDF、HWPX：大量版面修复，包括页眉、裁剪图片、行距、脚注和公式编号
zh: 新格式：签名的 .p7m、FLIC 动画、DBML、Krita 备份（.kra~）、属性列表（.plist）、.java、.jif
zh: 新工具：离线 AI 图片放大（最高 4 倍）、用文件夹或压缩包制作 ISO、查看元数据并选择要保留的内容
zh: 合并 PDF：保留书签、文档内链接和表单字段
zh: 新语言：孟加拉语、波斯语
-->

### Security

Fixes for two advisories, [GHSA-gw2f-hq9g-3jc2](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-gw2f-hq9g-3jc2) (reported by @indhuchocky-bit) and [GHSA-hfq7-46jj-38qw](https://github.com/KnifeLemon/Filee/security/advisories/GHSA-hfq7-46jj-38qw) (reported by @jojofox0815 and @indhuchocky-bit). Thank you both. Please update.

- **Updates:** from this version on, the updater checks a signature over the release's checksums with a key kept in Filee, and checks the publisher of the installer it downloaded.
- **Pictures and links in documents:** HTML, Markdown and Pandoc documents only take pictures and style sheets from their own folder, and network shares are refused. LibreOffice gets a copy without outside links, and its macro and link settings are fixed for each conversion. If a document has macros, you get a notice that they weren't run.
- **Links dropped from a browser:** downloads refuse this computer and the local network on every redirect. A new setting, *Allow links to this computer and the local network*, lifts this if you need it.
- **Downloaded files:** Mark of the Web now stays on downloads, unpacked files and converted results, and on an archive packed from marked files ("One ZIP" and the other pack-into-one presets).
- **Files built to do damage:** documents, e-books and archives that unpack to far too much, or are nested far too deep, are refused with a clear message instead of filling the disk or memory or ending Filee.
- **Links on disk:** watch folders don't follow or convert symbolic links and junctions, and folder deletes and merges don't write through them.

### New tools and features

- **Upscale** (pictures, palette; by @rohitLovesKrishna): enlarge pictures 2× to 4× with AI models that run on this computer, never online. Choose a model and a scale, and see the new size before you start. It needs the *Upscayl* engine from *Settings → Engines* and a Vulkan graphics device, and models download when you first pick them.
- **Create ISO images** (by @Feraris20): make an ISO (ISO 9660 with Joliet, or plain ISO 9660) from a folder or an archive. Folders can also become ZIP, 7Z, TAR, TAR.GZ, TAR.BZ2 or TAR.XZ. ISO isn't on the Archives donut by default; add it from the palette. If an ISO fails or is cancelled, a file already at that name is left as it was.
- **Metadata** (palette, Edit tab; by @lightscape-jm): see every metadata field of a picture, PDF, video or sound file, grouped by where it lives with the location first, and choose what to keep. The **Remove metadata** preset stays for removing it all in one go. Very large metadata is summed up instead of read whole, so a small file can't freeze the window.
- **Merge PDF keeps the document's structure** (by @SeoJCalive): bookmarks, links inside the document, named destinations and form fields come through, each pointing at its page in the merged file.
- **OCR in several languages:** a preset's OCR can read more than one language at once, for scans that mix them (Simplified Chinese and English, for example).
- **Subtitles and transcripts to TXT:** subtitle files (SRT, ASS, WebVTT, SAMI, LRC, TTML and more) convert to plain text with one line per cue and no times. With *Generate subtitles (Whisper)* turned on, a TXT preset turns speech in a video or sound file into text.
- **Animated AVIF:** animated GIF, WebP, APNG and MNG keep every frame in AVIF, and an animated AVIF converts as an animation. With the FFmpeg engine installed, writing is much faster and can be cancelled.
- **Show output format** (*Settings → Donut toolbar → Edit Donut Size*; by @lightscape-jm): turn it off to show only the slice names. It's on by default.
- **New languages:** বাংলা (Bengali, by @fluentmoheshwar) and فارسی (Persian, by @nimazerobit).
- **Engines page** (by @adnan-bhaldar): dragging an engine card is animated, with an outlined slot and a smaller copy that follows the pointer, and only the drag handle shows the move cursor. It follows *Reduce animations*.
- **Settings → General** (by @adnan-bhaldar): the Settings folder card says what Filee keeps there, and each button of the Presets and toolbars card has an icon and a short description. *Clear history* and *Clear* on the Triggers page use the danger style.
- **Add background** (pictures, palette; by @lightscape-jm): set pictures on a gradient, a colour or a picture of your own, with padding, rounded corners, a soft shadow and a canvas shape.
- **File list on the Home page** (by @arielsrossi): files dropped on the Home page collect in a list with previews. Drag them or use the keyboard to set their order, then choose an action. A merge started from the list keeps its order.
- **Split PDF asks for the pages:** drop a PDF and type a range like `1-3, 8, 12-`, then choose one PDF or one file per page. Other PDF presets can turn on "Ask every time" too, and the command line has `--pages`.
- **Group slices have a mark** (by @lightscape-jm): a small chevron at the outer edge shows which slices open up to more actions.
- **New formats:** signed `.p7m` files are read as the file inside them, FLIC animations (`.flc`, `.fli`) as video, and DBML database schemas as text. Krita's `.kra~` backups open like `.kra`. Property lists (`.plist`, XML and binary; by @senthan-07) convert to TXT, JSON, YAML, TOML, XML and CSV. Java source files (`.java`; by @adnan-bhaldar) convert like other code files, and `.jif` opens as JPEG (by @Stamina9).
- **Command line** (by @yavuzmeteafsar): `convert --json` streams progress and file events to stderr, and `watch` has `--json`. A wrapper that reads stdout to the end before stderr can stall on a long conversion; `--quiet` avoids that.
- **About page** (by @adnan-bhaldar): the version is now an accent-coloured pill.

### Word, HWPX and PDF

- **Word to PDF:** a header taller than the room above the body is no longer left out, and a floating picture in a header doesn't take the rest of the header with it.
- **Word to HWPX:** the header of a continuous section and a first-page-only header are kept. Cropped pictures stay cropped, and lines around paragraphs and line spacing follow the document.
- **Equations:** numbers sit at the right margin, and long equations break over several lines.
- **Word to PDF through LibreOffice:** a footnote's number stays inside its brackets.
- **HWPX:** spaces are as wide as the font makes them, and a section that restarts its page numbers restarts them in the PDF.
- **Spreadsheet PDFs:** pages are redrawn when characters would have been left out.
- **HWP and HWPX to PDF:** a picture alone in a header or footer paragraph is drawn, and the degree sign gets its full width in Chinese fonts.
- **PDF reading:** right-to-left text keeps its brackets and letter forms. Pictures inside a table stay in their cell when converting to HWPX or DOCX.
- **Markdown:** block quotes have a bar and a background. Without Pandoc or LibreOffice, English inside Chinese or Japanese text is set in a Latin font, so its letters are spaced right in the PDF (by @SeoJCalive).
- **Word lists** (by @Marouane-elfadli): paragraphs of the same list style no longer keep the gap Word takes out between them, so lists are as long as in Word.
- **HTML** (by @Marouane-elfadli): colours and backgrounds from `<style>` rules are used, not only from `style=""`, and an `@import` no longer makes the next rule get lost. Code coloured for a dark theme turns dark where it would be too pale to read.
- **Damaged PDFs** (by @Marouane-elfadli, issue #1175): PDFs with broken internal structure are repaired before converting, merging or splitting.
- **OCR:** small pictures such as screenshots are read from an enlarged copy, so small text comes through.

### Fixes

- **Transparent video to WebM** (issue #1198): a ProRes 4444 or QuickTime Animation video, an APNG or a GIF with a transparent background keeps its transparency in WebM (VP9). Other videos are encoded as before.
- **Cyrillic, Greek and Central European text to PDF** (issue #1262): a TXT, Markdown, HTML or DOCX file with Russian, Greek, Polish, Turkish or Vietnamese text no longer comes out with its letters stuck together when LibreOffice isn't installed. Each letter now gets the width its font really gives it.
- **Calibre:** installing or updating the engine no longer fails on its read-only files. Folders left behind by failed 2.3.0 installs (`~` and six characters, about 660 MB each, in the engines folder) can be deleted by hand.
- **Translate** (by @SeoJCalive): the preset now reaches libraries upgraded from 2.2 or earlier, in *Settings → Presets* and in the Donut toolbar's Available presets. No donut gets a slot.
- **Cut a clip** (by @SeoJCalive): a clip with music plays its preview again.
- **Accent colours:** text on an accent fill now takes the colour with the better contrast, in every control and state. The default lavender and most accents now have dark text on buttons and checks.
- **Donut toolbar** (by @lightscape-jm): changing profile or resetting while holding a slice can no longer remove or move the wrong preset.
- **Selecting many files in Explorer:** the launches of one selection make one donut, and none of them are lost, also on macOS and Linux. On macOS and Linux one error can no longer lose the launches waiting in line or stop Filee from taking new ones (by @lightscape-jm).
- **Donut toolbar editor** (by @lightscape-jm): a drag whose release got lost ends instead of staying on screen and acting on the next press.
- **Points to CSV** (by @mertkayacs): an attribute named like a geometry column (`wkt`, `shape`, …) no longer takes over the points' position when the CSV is read back.
- **Logs** are kept for 14 days instead of 7, so a log is still there when you report a problem a week later.
- **Theme** (by @adnan-bhaldar): the number box's up and down buttons have a rounded hover, and the toggle switch track stays round at any Softness.
- **Windows on ARM64:** Filee draws with the graphics card by default, so it scrolls smoothly. Set `FILEE_RENDERING=auto` to go back to the old choice.
- **Watch folders:** a file is converted once its data has arrived, and a file that failed gets one more try.
- **Uninstaller:** it reaches the signed-in user's Filee and never reports success with Filee left behind.
- **Fonts:** Han text is drawn in the font of the interface language, and Filee uses less memory while it waits in the tray, because fonts now load when needed.
- **macOS:** a move after the release no longer starts a second drag. The *Ask every time* save dialog opens on the full-screen Space you're in instead of switching to the desktop, and Option+drag no longer ends Show Desktop (by @AzrielTheHellrazor).
- **Linux:** Fedora 45 and GNOME 51 are supported (by @yanscholze). Hyprland window rules for the donut come with the package, and INSTALL.txt shows how to turn them on (by @manish0467).

## 2.3.0

<!-- update
level: recommended
ko: 주석 달기: 사진에 화살표, 상자, 강조, 글자, 번호를 넣어요
ko: 동영상 자르기: 검은 여백을 없애거나 원하는 비율로 잘라요
ko: 모아찍기: PDF 2·4·6·8·9쪽을 한 장에 모아요
ko: 설정 → 분야: 쓰지 않는 분야(CAD, 3D, 글꼴 등)의 형식을 목록과 원형 툴바에서 숨겨요
ko: 문서·전자책·자막(SRT, WebVTT)을 내 PC의 AI로 번역하고, 동영상·음성에서 자막(SRT)을 만들어요
ko: 인쇄용 CMYK 파일: PSD·TIFF·JPG → PDF, AI·PDF → JPG·TIFF가 CMYK 그대로 나와요
ko: 폴더로 복사·이동, 이미지·동영상 크기 제한, 원근 보정 자르기, 합치기 전에 순서 정렬, 접히는 사이드바
ko: 새 형식: Krita, 마인크래프트 팩, Modrinth 모드팩, Dart·HiveQL, 음성 메모(.qta), Bink, 사진 → 3D 부조, 이탈리아어·인도네시아어·베트남어
ko: Ubuntu 22.04에서 OCR → PDF가 실패하던 문제, DOCX → PDF가 멈추던 문제, 움직이는 GIF → JXL이 한 장만 나오던 문제 등을 고쳤어요
en: Annotate: arrows, boxes, highlights, text and numbers on a picture
en: Crop video: remove black bars, or crop to a ratio
en: Pages per sheet: 2, 4, 6, 8 or 9 PDF pages on each sheet
en: Settings → Fields: hide the formats of fields you don't work in (CAD, 3D, fonts …)
en: Translate documents, e-books and SRT / WebVTT subtitles with a local AI, and make captions (SRT) from video and audio
en: CMYK print files stay CMYK: PSD, TIFF, JPG → PDF, and AI, PDF → JPG, TIFF
en: Copy or move to a folder, size limits for pictures and videos, perspective crop, sort files before merging, a collapsible sidebar
en: New formats: Krita, Minecraft packs, Modrinth modpacks, Dart and HiveQL, Voice Memos (.qta), Bink, pictures → 3D relief; Italian, Indonesian and Vietnamese
en: Fixed OCR to PDF on Ubuntu 22.04, DOCX → PDF hanging, animated GIF → JPEG XL keeping one frame, and more
zh: 标注：在图片上添加箭头、方框、高亮、文字和编号
zh: 视频裁剪：去掉黑边，或按比例裁剪
zh: 多页合一：每张纸放 2、4、6、8 或 9 页 PDF
zh: 设置 → 领域：隐藏你不用的领域（CAD、3D、字体等）的格式
zh: 用本机 AI 翻译文档、电子书和 SRT / WebVTT 字幕，并从视频和音频生成字幕（SRT）
zh: 印刷用 CMYK 文件保持 CMYK：PSD、TIFF、JPG → PDF，以及 AI、PDF → JPG、TIFF
zh: 复制或移动到文件夹、图片和视频大小限制、透视校正裁剪、合并前排序、可折叠侧边栏
zh: 新格式：Krita、Minecraft 资源包、Modrinth 整合包、Dart 和 HiveQL、语音备忘录（.qta）、Bink、图片 → 3D 浮雕；新增意大利语、印度尼西亚语和越南语
zh: 修复了 Ubuntu 22.04 上 OCR → PDF 失败、DOCX → PDF 卡住、动图 GIF → JPEG XL 只剩一帧等问题
-->

### New tools

- **Annotate** (pictures, palette): arrows, boxes, highlights, freehand lines, text and numbered markers, drawn as you see them, in the picture's own colours (also CMYK and greyscale), with right-to-left and complex scripts shaped properly.
- **Crop video** (video back face): remove black bars found automatically, or crop to 16:9, 9:16, 4:3, 1:1 or 21:9. HDR and 10-bit sources stay HDR and 10-bit.
- **Pages per sheet** (PDF, palette): 2, 4, 6, 8 or 9 pages on each sheet, on A4, Letter, A3 or the first page's size, with margins, gaps, order and thin borders. Pages stay vector, so text stays text.
- **Copy to folder / Move to folder** (back faces): send files to a folder you choose, as they are.
- **Pixelate / blur**: a Black box style for each area.
- **Pictures → 3D relief**: GLB, glTF, STL, OBJ, 3MF and PLY for printing or viewing.

### Translation and captions (local AI)

- Translate **documents, e-books and SRT / WebVTT subtitles** into 12 languages with a local model (Ollama). Nothing leaves the PC; timings of subtitles stay as they are.
- Runs a model drops are asked for again, in order, and a model can be deleted from the model window.
- **Captions**: SRT subtitles from a video or a recording, with Whisper.

### Print work: CMYK

- CMYK pictures (PSD, TIFF, JPG) → PDF stay **CMYK**, with their ICC profile. A CMYK JPEG → PDF no longer fails.
- CMYK **Illustrator and PDF** files → JPG or TIFF keep their CMYK ink values, through Ghostscript (Settings → Engines). Without it the result is RGB and says why.

### Settings

- **Settings → Fields**: turn off fields you don't work in (CAD, 3D models, maps, fonts, games, design, science, video and audio production, old formats). Their formats leave the donut and the lists; a file you drop still offers its own field's formats. A new install starts with only Developer on.
- Size limits: pictures as a range in KB or MB, videos in MB or as a percentage.
- Edit pictures: width × height in px, cm, mm or inches. Crop: a perspective mode that straightens a tilted picture.
- Merge: sort files by name or date first. The sidebar collapses to icons.
- Delete and remove buttons turn red on hover.

### Formats

- New: Krita (.kra), Minecraft packs, add-ons, worlds and templates, Modrinth modpacks (.mrpack, in the Games field), Dart and HiveQL as text, C / C++ / C# source, Apple Voice Memos (.qta), Bink video (.bik), FreeMASTER oscilloscope text → CSV, standalone SVG text dropped from a browser.
- Animated GIF, WebP, APNG and MNG → JPEG XL stay animated.
- Languages: Italian, Indonesian and Vietnamese (by @dinhkarate).

### Command line

- `filee engines` lists, installs and removes the optional engines; `formats` and `presets` take `--json`.

### Fixes

- OCR to PDF failed with the Tesseract that Ubuntu 20.04 / 22.04 install (4.x).
- DOCX → PDF could wait until its time limit when LibreOffice didn't exit.
- Removing an engine in use no longer leaves it half deleted; interrupted downloads leave no partial files.
- PDF → Word keeps ruled tables whose text runs past a cell, table-of-contents leaders and line spacing.
- macOS: the donut opens and flips while another app holds Secure Input; the donut window class is restored.
- Windows on ARM: `FILEE_RENDERING=gpu`, `vulkan` or `wgl` to try the GPU on Snapdragon PCs.
- The installer shows the new rounded logo, and its "What's new" pictures as still images.

## 2.2.0

<!-- update
level: recommended
ko: 이미지 편집: 크기·형식·회전을 그때그때 창에서 골라 변환해요
ko: 모자이크·흐림: 사진을 공유하기 전에 이름, 얼굴, 전화번호를 가릴 수 있어요
ko: 이미지 합치기: 신분증 앞뒷면처럼 여러 장을 위아래나 옆으로 이어 한 장으로 만들어요
ko: 4:5나 직접 입력한 비율로 자를 수 있고, 고른 비율은 여러 장을 자르는 동안 그대로 유지돼요
ko: 너비와 높이를 정확히 맞추거나, 짧은 변이 정한 길이가 될 때까지 키울 수 있어요
ko: 결과 크기 제한(MB)을 정하고, 이메일·디스코드·왓츠앱·인스타그램용 프리셋을 바로 추가할 수 있어요
ko: 홈에서 변환을 되돌리고 저장할 곳을 매번 고를 수 있으며, 창 크기와 위치를 기억해요
ko: 분할 압축 파일(.001), .dav·.m4s 동영상, .fon 글꼴, 가민 FIT, .ini·.sql 파일까지 모두 268가지 형식을 지원해요
ko: DWG·DXF를 흑백이나 회색조로 바꿀 수 있고, 독일어를 지원해요
ko: calibre 변환이 10분 만에 멈추던 문제, 변환 중 마우스가 끊기던 문제, OCR한 중국어 글자 사이에 공백이 생기던 문제를 고쳤어요
ko: AppData를 다른 드라이브로 옮기면 엔진이 설치되지 않던 문제, macOS 전체 화면 앱 위에 원형 툴바가 뜨지 않던 문제 등을 고쳤어요
en: Edit pictures: choose the size, format and rotation in a window each time
en: Pixelate / blur: hide names, faces and phone numbers in a picture before you share it
en: Merge images: pictures one under another or side by side, like both sides of an ID card
en: Crop at 4:5 or a ratio you type, kept for the whole batch
en: Resize to an exact width and height, or enlarge pictures to a minimum short edge
en: A size limit in MB, and ready-made presets for email, Discord, WhatsApp and Instagram
en: Undo a conversion on Home, choose where to save each time, and the window remembers its size and place
en: Split archives (.001), .dav and .m4s videos, .fon fonts, Garmin FIT, .ini and .sql files: 268 formats in all
en: DWG and DXF in black and white or grayscale, and Filee in German
en: Fixed long calibre conversions stopping after 10 minutes, a stuttering mouse while converting, and spaces in Chinese OCR text
en: Fixed engines not installing when AppData is on another drive, the donut missing over full-screen apps on macOS, and more
zh: 编辑图片：每次在窗口中选择尺寸、格式和旋转方向
zh: 马赛克/模糊：分享前遮住图片中的姓名、面孔和电话号码
zh: 合并图片：把多张图片上下或左右拼成一张，比如身份证的正反面
zh: 可按 4:5 或自己输入的比例裁剪，整批图片沿用同一比例
zh: 可以缩放到指定的宽度和高度，或把图片放大到短边达到设定的最小值
zh: 可设置大小上限（MB），并提供适用于电子邮件、Discord、WhatsApp 和 Instagram 的现成预设
zh: 可在首页撤销转换、每次选择保存位置，窗口也会记住大小和位置
zh: 支持分卷压缩包（.001）、.dav 和 .m4s 视频、.fon 字体、Garmin FIT、.ini 和 .sql 文件，共 268 种格式
zh: DWG 和 DXF 可转为黑白或灰度，新增德语界面
zh: 修复了 calibre 长时间转换 10 分钟后被中止、转换时鼠标卡顿、OCR 识别的中文字之间多出空格等问题
zh: 修复了 AppData 移到其他驱动器后引擎无法安装、macOS 上环形工具栏不显示在全屏应用上方等问题
pl: Edytuj obrazy: rozmiar, format i obrót wybierasz za każdym razem w oknie
pl: Pikselizacja / rozmycie: ukryj nazwiska, twarze i numery telefonów na obrazie, zanim go udostępnisz
pl: Połącz obrazy: zdjęcia jedno pod drugim lub obok siebie, np. obie strony dowodu osobistego
pl: Kadrowanie w proporcjach 4:5 lub wpisanych przez siebie, zachowanych dla całej partii
pl: Zmiana rozmiaru na dokładną szerokość i wysokość albo powiększenie do minimalnego krótszego boku
pl: Limit rozmiaru w MB i gotowe ustawienia do e-maila, Discorda, WhatsAppa i Instagrama
pl: Cofanie konwersji na stronie Start, wybór miejsca zapisu za każdym razem, a okno pamięta swój rozmiar i położenie
pl: Archiwa dzielone (.001), wideo .dav i .m4s, czcionki .fon, Garmin FIT, pliki .ini i .sql: łącznie 268 formatów
pl: DWG i DXF w czerni i bieli lub w skali szarości oraz język niemiecki
pl: Poprawiono przerywanie długich konwersji calibre po 10 minutach, zacinanie się myszy podczas konwersji i spacje w chińskim tekście z OCR
pl: Poprawiono instalację silników, gdy AppData jest na innym dysku, brak paska-pierścienia nad aplikacjami pełnoekranowymi w macOS i więcej
es: Editar imágenes: elige el tamaño, el formato y el giro en una ventana cada vez
es: Pixelar / difuminar: oculta nombres, caras y números de teléfono de una imagen antes de compartirla
es: Unir imágenes: fotos una debajo de otra o una al lado de otra, como las dos caras de un documento de identidad
es: Recorta en 4:5 o en la proporción que escribas, y se mantiene para todo el lote
es: Cambia el tamaño a un ancho y un alto exactos, o amplía las imágenes hasta un lado corto mínimo
es: Un límite de tamaño en MB y ajustes listos para correo, Discord, WhatsApp e Instagram
es: Deshaz una conversión desde Inicio, elige dónde guardar cada vez, y la ventana recuerda su tamaño y posición
es: Archivos divididos (.001), vídeos .dav y .m4s, fuentes .fon, Garmin FIT, archivos .ini y .sql: 268 formatos en total
es: DWG y DXF en blanco y negro o escala de grises, y Filee en alemán
es: Corregidas las conversiones largas de calibre que se cortaban a los 10 minutos, los tirones del ratón al convertir y los espacios en el texto chino del OCR
es: Corregidos los motores que no se instalaban con AppData en otra unidad, el menú circular que no salía sobre apps a pantalla completa en macOS, y más
hi: इमेज संपादित करें: हर बार एक विंडो में आकार, फ़ॉर्मैट और घुमाव चुनें
hi: पिक्सलेट / धुंधला: शेयर करने से पहले तस्वीर में नाम, चेहरे और फ़ोन नंबर छिपाएँ
hi: तस्वीरें जोड़ें: कई तस्वीरें ऊपर-नीचे या अगल-बगल एक में, जैसे पहचान पत्र के दोनों तरफ़
hi: 4:5 या अपने लिखे अनुपात में क्रॉप करें, जो पूरे बैच में बना रहता है
hi: ठीक-ठीक चौड़ाई और ऊँचाई पर आकार बदलें, या छोटी भुजा को न्यूनतम लंबाई तक बड़ा करें
hi: MB में आकार सीमा, और ईमेल, Discord, WhatsApp और Instagram के लिए तैयार प्रीसेट
hi: होम पर रूपांतरण पूर्ववत करें, हर बार सहेजने की जगह चुनें, और विंडो अपना आकार और जगह याद रखती है
hi: स्प्लिट आर्काइव (.001), .dav और .m4s वीडियो, .fon फ़ॉन्ट, Garmin FIT, .ini और .sql फ़ाइलें: कुल 268 फ़ॉर्मैट
hi: DWG और DXF श्वेत-श्याम या ग्रेस्केल में, और जर्मन भाषा
hi: calibre के लंबे रूपांतरण का 10 मिनट में रुक जाना, रूपांतरण के दौरान माउस का अटकना और OCR के चीनी टेक्स्ट में खाली जगहें ठीक की गईं
hi: AppData दूसरी ड्राइव पर होने पर इंजन इंस्टॉल न होना, macOS पर फ़ुल-स्क्रीन ऐप के ऊपर डोनट न दिखना और कई गड़बड़ियाँ ठीक की गईं
ja: 画像を編集：サイズ・形式・回転をその都度ウィンドウで選べます
ja: モザイク・ぼかし：共有する前に、画像の名前や顔、電話番号を隠せます
ja: 画像を結合：身分証の表と裏のように、複数の画像を縦や横につないで 1 枚にできます
ja: 4:5 や自分で入力した比率でトリミングでき、選んだ比率はまとめて処理する間ずっと保たれます
ja: 幅と高さを指定してサイズを変えたり、短辺が指定の長さになるまで拡大したりできます
ja: サイズ上限（MB）を設定でき、メール・Discord・WhatsApp・Instagram 向けのプリセットもすぐ追加できます
ja: ホームで変換を元に戻せ、保存先を毎回選べるほか、ウィンドウのサイズと位置も記憶されます
ja: 分割アーカイブ（.001）、.dav・.m4s 動画、.fon フォント、Garmin FIT、.ini・.sql ファイルなど、全部で 268 形式に対応しました
ja: DWG・DXF を白黒やグレースケールで出力でき、ドイツ語に対応しました
ja: calibre の長い変換が 10 分で止まる問題、変換中にマウスが引っかかる問題、OCR した中国語の文字の間に空白が入る問題を修正しました
ja: AppData を別のドライブに移すとエンジンをインストールできない問題、macOS で全画面アプリの上にドーナツメニューが出ない問題などを修正しました
ru: Изменить изображения: размер, формат и поворот выбираются в окне каждый раз
ru: Пикселизация / размытие: скройте имена, лица и номера телефонов на картинке, прежде чем ею поделиться
ru: Объединить изображения: картинки одна под другой или рядом, например обе стороны удостоверения
ru: Обрезка в 4:5 или в своём соотношении, которое сохраняется для всей пачки файлов
ru: Точные ширина и высота или увеличение до минимальной короткой стороны
ru: Предел размера в МБ и готовые пресеты для почты, Discord, WhatsApp и Instagram
ru: Отмена конвертации на Главной, выбор места сохранения каждый раз, а окно запоминает свой размер и положение
ru: Многотомные архивы (.001), видео .dav и .m4s, шрифты .fon, Garmin FIT, файлы .ini и .sql: всего 268 форматов
ru: DWG и DXF в чёрно-белом виде или в оттенках серого, а также немецкий язык
ru: Исправлены остановка долгих конвертаций calibre через 10 минут, подёргивание мыши во время конвертации и пробелы в китайском тексте после OCR
ru: Исправлены установка движков, когда AppData на другом диске, круговое меню поверх полноэкранных приложений в macOS и другое
ar: تعديل الصور: اختر الحجم والصيغة والتدوير في نافذة في كل مرة
ar: بكسلة / تمويه: أخفِ الأسماء والوجوه وأرقام الهواتف في الصورة قبل مشاركتها
ar: دمج الصور: صور فوق بعضها أو جنبًا إلى جنب، مثل وجهَي بطاقة الهوية
ar: الاقتصاص بنسبة 4:5 أو بنسبة تكتبها بنفسك، وتبقى النسبة للدفعة كلها
ar: تغيير الحجم إلى عرض وارتفاع محددين، أو تكبير الصور حتى حد أدنى للضلع الأقصر
ar: حد للحجم بالميغابايت، وإعدادات جاهزة للبريد الإلكتروني وDiscord وWhatsApp وInstagram
ar: التراجع عن تحويل من الرئيسية، واختيار مكان الحفظ في كل مرة، وتتذكر النافذة حجمها وموضعها
ar: الأرشيفات المجزأة (.001) وفيديو .dav و.m4s وخطوط .fon وGarmin FIT وملفات .ini و.sql: 268 صيغة في المجموع
ar: DWG وDXF بالأبيض والأسود أو بتدرّج رمادي، واللغة الألمانية
ar: إصلاح توقف تحويلات calibre الطويلة بعد 10 دقائق، وتقطّع حركة الفأرة أثناء التحويل، والمسافات في النص الصيني بعد OCR
ar: إصلاح تعذّر تثبيت المحركات عندما يكون AppData على محرك أقراص آخر، وعدم ظهور الشريط الدائري فوق التطبيقات بملء الشاشة في macOS، وغير ذلك
pt-BR: Editar imagens: escolha o tamanho, o formato e a rotação em uma janela toda vez
pt-BR: Pixelizar / desfocar: esconda nomes, rostos e números de telefone de uma imagem antes de compartilhá-la
pt-BR: Juntar imagens: fotos uma embaixo da outra ou lado a lado, como a frente e o verso de um documento
pt-BR: Recorte em 4:5 ou na proporção que você digitar, mantida para o lote inteiro
pt-BR: Redimensione para largura e altura exatas, ou amplie imagens até um lado menor mínimo
pt-BR: Um limite de tamanho em MB e predefinições prontas para e-mail, Discord, WhatsApp e Instagram
pt-BR: Desfaça uma conversão no Início, escolha onde salvar toda vez, e a janela lembra o tamanho e a posição
pt-BR: Arquivos divididos (.001), vídeos .dav e .m4s, fontes .fon, Garmin FIT, arquivos .ini e .sql: 268 formatos no total
pt-BR: DWG e DXF em preto e branco ou tons de cinza, e o Filee em alemão
pt-BR: Corrigidos conversões longas do calibre interrompidas após 10 minutos, o mouse travando durante a conversão e espaços no texto chinês do OCR
pt-BR: Corrigidos motores que não instalavam com o AppData em outra unidade, o menu circular sumido sobre apps em tela cheia no macOS, e mais
de: Bilder bearbeiten: Größe, Format und Drehung jedes Mal in einem Fenster wählen
de: Verpixeln / Weichzeichnen: Namen, Gesichter und Telefonnummern in einem Bild verdecken, bevor du es teilst
de: Bilder zusammenführen: Bilder unter- oder nebeneinander, etwa Vorder- und Rückseite eines Ausweises
de: Zuschneiden im Verhältnis 4:5 oder einem eigenen, das für den ganzen Stapel gilt
de: Auf genaue Breite und Höhe skalieren oder Bilder bis zu einer Mindestlänge der kurzen Kante vergrößern
de: Ein Größenlimit in MB und fertige Vorlagen für E-Mail, Discord, WhatsApp und Instagram
de: Konvertierungen auf der Startseite rückgängig machen, den Speicherort jedes Mal wählen, und das Fenster merkt sich Größe und Position
de: Geteilte Archive (.001), .dav- und .m4s-Videos, .fon-Schriften, Garmin FIT, .ini- und .sql-Dateien: insgesamt 268 Formate
de: DWG und DXF in Schwarzweiß oder Graustufen, und Filee spricht jetzt Deutsch
de: Behoben: lange calibre-Konvertierungen brachen nach 10 Minuten ab, die Maus ruckelte beim Konvertieren, Leerzeichen in chinesischem OCR-Text
de: Behoben: Module ließen sich nicht installieren, wenn AppData auf einem anderen Laufwerk liegt, das Ringmenü fehlte über Vollbild-Apps unter macOS, und mehr
th: แก้ไขรูปภาพ: เลือกขนาด ฟอร์แมต และการหมุนในหน้าต่างได้ทุกครั้ง
th: โมเสก / เบลอ: ซ่อนชื่อ ใบหน้า และเบอร์โทรศัพท์ในรูปก่อนแชร์
th: รวมรูปภาพ: ต่อหลายรูปเป็นรูปเดียวแบบบนลงล่างหรือเรียงข้างกัน เช่น ด้านหน้าและด้านหลังของบัตรประชาชน
th: ครอบตัดในอัตราส่วน 4:5 หรืออัตราส่วนที่พิมพ์เอง และใช้อัตราส่วนเดิมกับรูปทั้งชุด
th: ปรับขนาดเป็นความกว้างและความสูงที่ระบุ หรือขยายรูปจนด้านที่สั้นที่สุดยาวถึงค่าขั้นต่ำ
th: กำหนดขนาดสูงสุดเป็น MB และมีพรีเซ็ตสำเร็จรูปสำหรับอีเมล Discord WhatsApp และ Instagram
th: เลิกทำการแปลงได้จากหน้าแรก เลือกที่บันทึกได้ทุกครั้ง และหน้าต่างจำขนาดและตำแหน่งไว้
th: ไฟล์บีบอัดแบบแบ่งส่วน (.001) วิดีโอ .dav และ .m4s ฟอนต์ .fon ไฟล์ Garmin FIT ไฟล์ .ini และ .sql รวมทั้งหมด 268 ฟอร์แมต
th: แปลง DWG และ DXF เป็นขาวดำหรือระดับสีเทาได้ และรองรับภาษาเยอรมัน
th: แก้ปัญหาการแปลงด้วย calibre ที่ใช้เวลานานถูกหยุดหลัง 10 นาที เมาส์กระตุกระหว่างแปลง และมีช่องว่างแทรกในข้อความภาษาจีนจาก OCR
th: แก้ปัญหาติดตั้งเครื่องมือแปลงไฟล์ไม่ได้เมื่อ AppData อยู่บนไดรฟ์อื่น แถบโดนัทไม่แสดงเหนือแอปแบบเต็มจอบน macOS และอื่น ๆ
tr: Görselleri düzenle: boyutu, biçimi ve döndürmeyi her seferinde bir pencerede seçin
tr: Pikselleştir / bulanıklaştır: paylaşmadan önce görseldeki adları, yüzleri ve telefon numaralarını gizleyin
tr: Görselleri birleştir: kimlik kartının iki yüzü gibi görselleri alt alta ya da yan yana tek görselde toplayın
tr: 4:5 ya da kendi yazdığınız bir oranla kırpın; seçtiğiniz oran tüm toplu işlem boyunca korunur
tr: Tam bir genişlik ve yüksekliğe boyutlandırın ya da görselleri kısa kenar alt sınırına kadar büyütün
tr: MB cinsinden boyut sınırı ve e-posta, Discord, WhatsApp ve Instagram için hazır ön ayarlar
tr: Ana sayfada bir dönüştürmeyi geri alın, kayıt yerini her seferinde seçin; pencere de boyutunu ve konumunu hatırlar
tr: Parçalı arşivler (.001), .dav ve .m4s videolar, .fon yazı tipleri, Garmin FIT, .ini ve .sql dosyaları: toplam 268 biçim
tr: DWG ve DXF siyah beyaz ya da gri tonlamalı dönüştürülebilir, Almanca dil desteği eklendi
tr: calibre'nin uzun dönüştürmelerinin 10 dakikada durması, dönüştürme sırasında farenin takılması ve OCR'li Çince metindeki boşluklar düzeltildi
tr: AppData başka bir sürücüdeyken dönüştürme motorlarının kurulamaması, macOS'ta tam ekran uygulamaların üstünde halka araç çubuğunun görünmemesi ve daha fazlası düzeltildi
-->

### New

- **Edit pictures** (issue #584). A new slice on the front of the images donut, after Half size, opens the pictures you
  drop on it in a small window: **Convert to** (the same format, PNG, JPG, WEBP, AVIF, HEIC once FFmpeg is downloaded,
  GIF, BMP, TIFF or ICO), **Resize** (original size, percent, long edge or width, with the first picture's size before
  and after), **Rotate**, **Flip**, **Grayscale**, and **Quality** for JPG, WEBP, AVIF and HEIC. Enter converts, Esc
  closes. The results are ordinary conversions named `{name}_edited`, and the window opens with your last choices next
  time. Kept in the same format, a picture Filee can only read (camera RAW, DICOM …) is written as PNG. The window
  doesn't offer the new exact width × height or minimum short edge; those are in the preset editor. An updated library
  gets the slice after Half size when that slice is still on the front and the front has room.
- **Pixelate / blur.** The slice after Edit pictures covers parts of a picture (names, faces, phone numbers in a
  screenshot) before you share it. Drag on the picture to draw a frame, as many as you need, and move or size them as
  in the Crop window. Choose **Pixelate** or **Blur** and a strength. **Enter** saves, **Esc** closes, **Delete**
  removes the selected frame, **R** clears them all, **P** / **B** switch the cover, **+** / **−** change the strength,
  and Ctrl+Z / Ctrl+Y undo and redo. With several pictures, **Hide & Next** and **Skip** go through them, and the
  frames carry on to the next picture. Each picture is saved as `{name}_hidden` in its own format (PNG for one Filee can
  only read). The covered parts can't be brought back from the result: pixelate averages squares and blur averages
  before it blurs, both at least 2 % of the picture's shorter side, and the small previews a file keeps of the original
  (EXIF thumbnail, Photoshop and XMP previews) are removed. Animated and multi-page pictures can't be opened. An
  updated library gets it on the front when there's room, else at the end of the back face.
- **Merge images** (issue #645). Several pictures become one, one under another or side by side: the front and back of
  an ID card as one JPG to upload. Drop two or more pictures on the slice and the merge order window opens with a
  layout card: **Top to bottom** or **Side by side**, **Same width** (**Same height**) so the edges line up, a **Gap**
  in pixels, and a **Background** colour or **Transparent** (white for JPG). Your choices are kept in the preset. The
  result is named after the first picture, `{name}_merged`, in its format (PNG when Filee can only read it), and the
  preset's resize, quality and size limit apply to it. A merge over 200 megapixels is refused with its size. The slice
  is on the back of the images donut before Merge PDF, in GIF's place; GIF stays in the preset list and on the video
  donut. An updated library gets it in a free slot of that face, else in GIF's place, unless you laid the face out
  without GIF.
- **Crop** (issue #542, by @cre8ive-marketing). The aspect dial has a **5:4** slice, which is **4:5** (Instagram's
  portrait size) on an upright picture, and a **custom** slice after 16:9: type W and H beside the ratio button
  (`1080` × `1350` shows as 4:5; only the ratio counts, not the pixels). The ratio you pick now carries on to the next
  pictures of the batch, as large as it fits and centred; **R** goes back to Free.
- **Exact size and minimum short edge.** The resize list in the preset editor has two more choices:
  - **Set width and height** (issue #576, by @choksi2212), 16 to 16384 px each. Without *Keep aspect ratio* the picture
    is stretched to exactly that size; with it, each picture keeps its shape and is scaled up or down to the largest
    size that fits.
  - **Set a minimum short edge** (issue #652): a picture whose shorter side is under the number (1080 by default) is
    enlarged in proportion until it reaches it. Larger pictures are left as they are; it never shrinks anything.
- **Size limit and ready-made presets** (issue #553, by @cre8ive-marketing). Presets have a **Size limit (MB)** for
  pictures (next to Quality) and for videos. A picture over it is saved again at a lower quality, then with fewer
  pixels; a video is encoded again at the bitrate its length allows (with FFmpeg). When it can't fit, the file fails
  with the sizes instead of breaking the limit. Settings → Presets → **New** is now a menu: an empty preset, or a copy
  of a ready-made one: *Video for email* (MP4, under 18 MB), *Video for Discord* (under 10 MB), *Video for WhatsApp*
  (720p, under 16 MB) and *Photo for Instagram* (JPG, 1080 px wide). They aren't on a donut; add them in Settings →
  Donut toolbar.
- **Undo** (issue #553, by @cre8ive-marketing). A recent conversion on Home has an **Undo** button that moves its
  results to the Recycle Bin / Trash. It shows only while the results are as the conversion left them, so a file
  edited or overwritten since is never moved. With *Replace the original*, the originals are already in the Recycle
  Bin / Trash and stay there. Conversions from before 2.2.0, and results that are a folder, have no Undo.
- **Ask every time** (issue #521, by @cre8ive-marketing). A preset's **Save to** can be *Ask every time*. From the
  donut, Filee then asks for a file name (one result) or a folder (several results, once for the whole batch),
  starting in the source's folder; Cancel converts nothing. Watch folders and the command line save next to the source,
  and files dragged from a browser still go to the download folder.
- **Profile order** (issue #522). Settings → Donut toolbar has **Move up** / **Move down** arrows under the profile
  list (Alt+↑ / Alt+↓ in the list). When two profiles take the same extension, the higher one opens, so a profile of
  your own with `.jpg` can now come before Images. *Reset to default* keeps a profile's place.
- **More formats**, 268 in all.
  - **Split archives** (`.001`, `.7z.001`, `.zip.001`, `.tar.001`; issue #653, by @Armone0): drop the first part on the
    archives donut, with the other parts next to it, and 7-Zip joins them to extract or repack what's inside.
  - **Dahua DVR recordings** (`.dav`; issue #594) to MP4 and the other video and audio formats, with FFmpeg.
  - **Fragmented MP4** (`.m4s`; issue #354) that carries its own start, with FFmpeg. A piece of a streamed video that
    needs a separate init segment stops with a message saying so.
  - **Windows bitmap fonts** (`.fon`; issue #177, by @SeoJCalive) to TTF, OTF, WOFF, WOFF2 and EOT with their pixel
    look. A file with several sizes gives a font per size (`Name-13px.ttf`). Vector `.fon` and Chinese, Japanese or
    Korean bitmap fonts are refused with the reason.
  - **Garmin FIT** activities (`.fit`; issue #451, by @SeoJCalive) from a watch or bike computer, on the geospatial
    donut: to GPX, KML / KMZ, GeoJSON, Shapefile and CSV (a row per record, with heart rate, cadence, power, speed and
    distance), and through CSV to XLSX and JSON. The points keep their time and height. An activity without positions
    converts to the table formats only; other FIT files (courses, settings …) are refused.
  - **AutoHotkey, INI, MikroTik and batch files** (`.ahk`, `.ini`, `.rsc`, `.cmd`; issues #536, #660, #661) and **SQL**
    (`.sql`; issue #607, by @adnan-bhaldar) become text like the other scripts: read, never run.

  Your donuts learn the new extensions, unless one of your own donuts already takes them.
- **CAD drawings in black and white** (issue #411). Presets that make a PDF, SVG or picture have a **CAD drawing** card
  with **Colours**: *As drawn* (as before), *Black and white*, like a monochrome plot, or *Grayscale*. In black and
  white every line and text is black, and filled areas become the grey of their brightness, so a light fill doesn't
  turn into a black block. Grayscale darkens light lines, such as yellow, enough to read. PDF and SVG stay vector.
- **What a preset takes** (issue #548, by @SeoJCalive). In Settings → Donut toolbar, hovering a chip under *Available
  presets* shows what it makes and which formats it takes, by kind; hold Shift for the whole list.
- **German** (by @deinzooshop). Filee and Setup speak German, and pick it when Windows, macOS or Linux is set to German
  (Germany, Austria, Switzerland …). A language picked in Settings stays as it is.

### Improved

- **The window keeps its place** (issue #586, by @cre8ive-marketing). The main window opens at the size and position
  it had when it closed, maximized or not, also after closing to the tray, quitting or signing out. It always fits the
  screen, and opens centred when the screen it was on is gone.
- **Keyboard and screen readers** (issue #524, by @cre8ive-marketing). Icon buttons and the fields of the preset
  editor and the settings pages have names a screen reader reads. The chips under *Available presets* in Settings →
  Donut toolbar can be reached with Tab: Enter adds one to the donut, Shift+F10 or the menu key edits it. Plain buttons
  (Browse…, Revert …) are drawn on the card's colour with a border, so they no longer look like a disabled box.
- **File Pilot** (issue #633). With the default scope, *File managers and desktop*, a Ctrl + drag out of File Pilot
  opens the donut, as in Explorer (Windows).
- **Lists and dropdowns** (by @adnan-bhaldar). The highlight of a selected or hovered row stops before the scrollbar,
  and dropdown rows stay inside their rounded corners.
- **European Portuguese** (by @Blackspirits) reads more naturally in a few places.

### Fixed

- Chinese and Japanese text recognized with OCR had a space between most words ("本 书 是 作者") in the DOCX, TXT or
  other text made from it (issue #691). The words of Chinese or Japanese text read from a PDF now join without a
  space; spaces next to Latin letters and digits stay, and Korean keeps its spaces.
- A long calibre conversion (a 300 MB CHM → PDF) was stopped after 10 minutes (issue #651). calibre now runs as long as
  it shows progress, and is stopped only after 10 minutes without any, with a message saying so.
- On Windows, the mouse could stutter or freeze while Filee converted, and Filee could crash when quitting (issues
  #511, #528, by @cre8ive-marketing). The gesture hook now answers first, and every engine runs at a lower priority.
- LibreOffice and calibre failed to install when a folder on the way, such as `AppData\Local`, was moved to another
  drive through a link (Windows Installer error 1620; issue #527, by @cre8ive-marketing). When Windows Installer still
  refuses, or another installation is running, the Engines card says why.
- Black-and-white and 16-bit pictures (scans, fax TIFFs, 1-bit PNGs) failed to go into a PDF with "Unsupported image
  format", also as comic pages and in Apple Vision OCR (issue #605).
- Uncompressed DDS textures stored as R, G, B, A, common in games, came out with red and blue swapped (issue #621, by
  @SeoJCalive).
- Half size, Grayscale, Trim transparent borders and Compress image were offered for MP3, ZIP and other files that
  aren't pictures (issue #565, by @SeoJCalive). They're greyed out with "Works on images only"; in a mixed selection the
  pictures count.
- A picture resized small and saved as ICO held larger sizes blown up from it. It now holds that size and the smaller
  ones.
- A Setup file cut short by an unfinished download said "Filee is not installed in …" as if it were the uninstaller
  (issue #599). It now says the file is incomplete and to download it again from filee.sh.
- On Windows, apps that cover the desktop with their own icon layer hid the desktop from Filee, so the drag gesture
  and the selection shortcut did nothing there (by @Cafunw). Windows that belong to the desktop now count as the
  desktop.
- On macOS, a Finder alias dropped on the donut or selected in Finder was refused; Filee converts the file it points
  to, as it does with Windows shortcuts (by @mendax-iitm).
- On macOS, the donut didn't show when dragging over a full-screen window, such as full-screen Finder (issue #251, by
  @mendax-iitm).
- On Linux, Filee crashed at start with `FILEE_USE_WAYLAND=1` (native Wayland) (by @mahaveergurjar).
- On KDE Plasma with Wayland, the donut opened from the file manager's menu could appear on another Activity or
  virtual desktop and switch to it (issue #557, by @cre8ive-marketing). After updating Filee, upgrade the KWin script
  as installer/linux/INSTALL.txt says (`--upgrade` instead of `--install`), then turn "Filee donut" off and on again in
  System Settings → Window Management → KWin Scripts.
- On Linux, the flip arrow in the donut's hub hint showed as a box. The donut draws it now, the same on every system
  (issue #554, by @cre8ive-marketing).
- iCalendar: an event given by a start and a duration that crossed a daylight saving change ended an hour off, and a
  calendar whose time zones have offsets in seconds failed to convert (by @Stamina9).
- vCard: a name with a long run of combining accents was written with a line over the 75-byte limit (by @Stamina9).
- In Watch folders, a rule that was off read "On Off" beside its switch (issue #524, by @cre8ive-marketing).
- `filee watch --help` gave 2 seconds as the default settle time everywhere; on Linux and macOS it's 5 (by
  @Blackspirits).

## 2.1.0

<!-- update
level: recommended
ko: Windows용 파일에 코드 서명이 들어가서 스마트 앱 컨트롤이나 백신이 Filee를 막는 일이 줄어요
ko: 스캔본과 그림의 글자를 인식(OCR)해서 검색되는 PDF와 편집할 수 있는 문서로 만들어요
ko: 사진·동영상·오디오를 압축하고 합치고 정보를 지울 수 있고, 동영상에서 클립을 잘라 낼 수 있어요
ko: PDF 페이지를 편집하고, 어떤 PDF에든 워터마크·쪽 번호·암호를 넣을 수 있어요
ko: PDF의 표가 엑셀 시트가 되고, 큰 엑셀 파일을 훨씬 빨리 PDF로 바꿔요
ko: PDF로 저장하기 전에 스프레드시트 페이지를 배치하고, 저장할 AutoCAD 버전을 고를 수 있어요
ko: 원본 바꾸기를 켜면 결과가 원본 자리에 들어가고 원본은 휴지통으로 가요
ko: FITS 천체 사진, iCalendar, HAR, USM 게임 동영상, 자수·플로터 파일을 지원하고 CAD 레이아웃마다 PDF 한 쪽을 만들어요
ko: 프랑스어, 번체 중국어, 네팔어, 태국어, 튀르키예어, 유럽 포르투갈어와 Material You 테마, 창 크기 조절을 지원해요
ko: Linux에서는 Filee 안에서 업데이트하고, GNOME·Hyprland Wayland에서 끌기 제스처를 쓸 수 있어요(실험 기능)
ko: 중국어 텍스트가 한글로 읽히던 문제, Word 기호가 빠지던 문제, 트레이에서 창이 두 개 뜨던 문제 등을 고쳤어요
en: Windows files are now code-signed, so Smart App Control and antivirus programs block Filee less often
en: Recognize text in scans and pictures (OCR): searchable PDFs and documents you can edit
en: Compress, merge and clean up photos, videos and audio, and cut a clip out of a video
en: Edit PDF pages, and add a watermark, page numbers or a password to any PDF
en: Tables in PDFs become Excel sheets, and large Excel files turn into PDFs much faster
en: Lay out spreadsheet pages before saving a PDF, and choose the AutoCAD version to save in
en: Replace the original: the result takes its place and the original goes to the Recycle Bin
en: FITS astrophotos, iCalendar, HAR, USM game videos, embroidery and plotter files, and a PDF page per CAD layout
en: French, Traditional Chinese, Nepali, Thai, Turkish and European Portuguese, a Material You theme and window zoom
en: Linux: updates from inside Filee, and drag gestures on GNOME and Hyprland Wayland (experimental)
en: Fixed Chinese text read as Korean, missing Word symbols, a second window from the tray and more
zh: Windows 文件现已带有代码签名，智能应用控制和杀毒软件拦截 Filee 的情况会更少
zh: 识别扫描件和图片中的文字（OCR），生成可搜索的 PDF 和可编辑的文档
zh: 可以压缩、合并照片、视频和音频并清除其元数据，还能从视频中剪出片段
zh: 可以编辑 PDF 页面，并为任意 PDF 添加水印、页码或密码
zh: PDF 中的表格可转为 Excel 工作表，大型 Excel 文件转 PDF 也快得多
zh: 保存为 PDF 前可以排版电子表格页面，还可以选择保存的 AutoCAD 版本
zh: 替换原文件：结果放到原文件的位置，原文件移到回收站
zh: 支持 FITS 天文照片、iCalendar、HAR、USM 游戏视频、刺绣和绘图仪文件，CAD 的每个布局各成一页 PDF
zh: 新增法语、繁体中文、尼泊尔语、泰语、土耳其语和欧洲葡萄牙语界面，以及 Material You 主题和窗口缩放
zh: Linux：可在 Filee 内直接更新，并支持 GNOME 和 Hyprland Wayland 上的拖动手势（实验性）
zh: 修复了中文文本被读成韩文、Word 符号丢失、从托盘打开两个窗口等问题
pl: Pliki dla Windows są teraz podpisane cyfrowo, więc Inteligentna kontrola aplikacji i antywirusy rzadziej blokują Filee
pl: Rozpoznawanie tekstu w skanach i obrazach (OCR): przeszukiwalne pliki PDF i dokumenty do edycji
pl: Kompresja, łączenie i czyszczenie zdjęć, wideo i dźwięku oraz wycinanie klipu z wideo
pl: Edycja stron PDF oraz znak wodny, numery stron lub hasło w każdym pliku PDF
pl: Tabele z PDF stają się arkuszami Excela, a duże pliki Excela znacznie szybciej zamieniają się w PDF
pl: Układ stron arkusza przed zapisem do PDF i wybór wersji AutoCAD przy zapisie
pl: Zastąp oryginał: wynik zajmuje jego miejsce, a oryginał trafia do Kosza
pl: Zdjęcia astronomiczne FITS, iCalendar, HAR, filmy z gier USM, pliki hafciarskie i plotterowe oraz strona PDF na każdy układ CAD
pl: Język francuski, chiński tradycyjny, nepalski, tajski, turecki i portugalski europejski, motyw Material You i powiększanie okien
pl: Linux: aktualizacje z poziomu Filee i gesty przeciągania w GNOME i Hyprland na Wayland (eksperymentalne)
pl: Poprawiono chiński tekst odczytywany jako koreański, znikające symbole z Worda, drugie okno z zasobnika i więcej
es: Los archivos de Windows ahora están firmados, así que Control inteligente de aplicaciones y los antivirus bloquean Filee con menos frecuencia
es: Reconoce el texto de escaneos e imágenes (OCR): PDF con búsqueda y documentos editables
es: Comprime, une y limpia fotos, vídeos y audio, y recorta un clip de un vídeo
es: Edita páginas de PDF y añade una marca de agua, números de página o una contraseña a cualquier PDF
es: Las tablas de los PDF pasan a hojas de Excel, y los Excel grandes pasan a PDF mucho más rápido
es: Prepara las páginas de una hoja de cálculo antes de guardarla en PDF, y elige la versión de AutoCAD al guardar
es: Reemplazar el original: el resultado ocupa su lugar y el original va a la Papelera
es: Astrofotos FITS, iCalendar, HAR, vídeos de juegos USM, archivos de bordado y de plóter, y una página de PDF por presentación de CAD
es: Francés, chino tradicional, nepalí, tailandés, turco y portugués europeo, un tema Material You y zoom de ventanas
es: Linux: actualizaciones desde Filee y gestos de arrastre en GNOME e Hyprland con Wayland (experimental)
es: Corregidos el texto chino leído como coreano, los símbolos de Word que faltaban, una segunda ventana desde la bandeja y más
hi: Windows की फ़ाइलें अब कोड-साइन की हुई हैं, इसलिए स्मार्ट ऐप कंट्रोल और एंटीवायरस Filee को कम रोकते हैं
hi: स्कैन और चित्रों का टेक्स्ट पहचानें (OCR): खोजने योग्य PDF और संपादन योग्य दस्तावेज़
hi: फ़ोटो, वीडियो और ऑडियो को कंप्रेस करें, जोड़ें और उनका मेटाडेटा हटाएँ, और वीडियो से क्लिप काटें
hi: PDF के पेज संपादित करें, और किसी भी PDF में वॉटरमार्क, पेज नंबर या पासवर्ड जोड़ें
hi: PDF की तालिकाएँ Excel शीट बनती हैं, और बड़ी Excel फ़ाइलें बहुत तेज़ी से PDF बनती हैं
hi: PDF सहेजने से पहले स्प्रेडशीट के पेज व्यवस्थित करें, और सहेजने के लिए AutoCAD संस्करण चुनें
hi: मूल फ़ाइल बदलें: परिणाम उसकी जगह लेता है और मूल फ़ाइल रीसायकल बिन में जाती है
hi: FITS खगोल फ़ोटो, iCalendar, HAR, USM गेम वीडियो, कढ़ाई और प्लॉटर फ़ाइलें, और हर CAD लेआउट का एक PDF पेज
hi: फ़्रेंच, पारंपरिक चीनी, नेपाली, थाई, तुर्की और यूरोपीय पुर्तगाली भाषाएँ, Material You थीम और विंडो ज़ूम
hi: Linux: Filee के अंदर से अपडेट, और GNOME व Hyprland Wayland पर ड्रैग जेस्चर (प्रायोगिक)
hi: चीनी टेक्स्ट का कोरियाई पढ़ा जाना, Word के गायब चिह्न, ट्रे से दूसरी विंडो खुलना और कई गड़बड़ियाँ ठीक की गईं
ja: Windows 版のファイルにコード署名が付き、スマート アプリ コントロールやウイルス対策ソフトに止められにくくなりました
ja: スキャンや画像の文字を認識（OCR）して、検索できる PDF や編集できる文書にできます
ja: 写真・動画・音声の圧縮、結合、メタデータの削除と、動画からのクリップの切り出しができます
ja: PDF のページを編集し、どの PDF にも透かし・ページ番号・パスワードを付けられます
ja: PDF の表が Excel のシートになり、大きな Excel ファイルもずっと速く PDF にできます
ja: PDF に保存する前に表計算のページをレイアウトでき、保存する AutoCAD のバージョンも選べます
ja: 元のファイルを置き換える：結果がその場所に入り、元のファイルはごみ箱へ移ります
ja: FITS の天体写真、iCalendar、HAR、USM のゲーム動画、刺しゅう・プロッターのファイルに対応し、CAD のレイアウトごとに PDF のページを作ります
ja: フランス語、繁体字中国語、ネパール語、タイ語、トルコ語、ヨーロッパ・ポルトガル語、Material You テーマ、ウィンドウの拡大・縮小に対応しました
ja: Linux：Filee の中から更新でき、GNOME と Hyprland の Wayland でドラッグ操作が使えます（試験的）
ja: 中国語のテキストが韓国語として読まれる問題、Word の記号が消える問題、タスクトレイから二つ目のウィンドウが開く問題などを修正しました
ru: Файлы для Windows теперь подписаны, поэтому Интеллектуальное управление приложениями и антивирусы реже блокируют Filee
ru: Распознавание текста на сканах и картинках (OCR): PDF с поиском и редактируемые документы
ru: Сжатие, объединение и очистка фото, видео и аудио, а также вырезание клипа из видео
ru: Редактирование страниц PDF, а также водяной знак, номера страниц или пароль для любого PDF
ru: Таблицы из PDF становятся листами Excel, а большие файлы Excel намного быстрее превращаются в PDF
ru: Разметка страниц таблицы перед сохранением в PDF и выбор версии AutoCAD для сохранения
ru: Заменить оригинал: результат занимает его место, а оригинал отправляется в Корзину
ru: Астрофото FITS, iCalendar, HAR, игровые видео USM, файлы вышивки и плоттера, а также страница PDF на каждый лист CAD
ru: Французский, традиционный китайский, непальский, тайский, турецкий и европейский португальский, тема Material You и масштаб окон
ru: Linux: обновления прямо из Filee и жесты перетаскивания в GNOME и Hyprland на Wayland (экспериментально)
ru: Исправлены чтение китайского текста как корейского, пропадающие символы Word, второе окно из трея и другое
ar: أصبحت ملفات Windows موقّعة رقميًا، فيقلّ حظر التحكم الذكي في التطبيقات وبرامج مكافحة الفيروسات لـ Filee
ar: التعرّف على النص في المستندات الممسوحة والصور (OCR): ملفات PDF قابلة للبحث ومستندات قابلة للتحرير
ar: ضغط الصور والفيديو والصوت ودمجها وتنظيفها، واقتطاع مقطع من فيديو
ar: تحرير صفحات PDF، وإضافة علامة مائية أو أرقام صفحات أو كلمة مرور إلى أي ملف PDF
ar: تتحول جداول PDF إلى أوراق Excel، وتتحول ملفات Excel الكبيرة إلى PDF بسرعة أكبر بكثير
ar: تنسيق صفحات جدول البيانات قبل حفظه بصيغة PDF، واختيار إصدار AutoCAD عند الحفظ
ar: استبدال الأصل: تأخذ النتيجة مكانه وينتقل الأصل إلى سلة المحذوفات
ar: صور الفلك FITS وiCalendar وHAR وفيديوهات الألعاب USM وملفات التطريز والراسمات، وصفحة PDF لكل تخطيط CAD
ar: الفرنسية والصينية التقليدية والنيبالية والتايلاندية والتركية والبرتغالية الأوروبية، ومظهر Material You وتكبير النوافذ
ar: Linux: التحديث من داخل Filee، وإيماءات السحب في GNOME وHyprland على Wayland (تجريبي)
ar: إصلاح قراءة النص الصيني كأنه كوري، واختفاء رموز Word، وفتح نافذة ثانية من منطقة الإعلام، وغير ذلك
pt-BR: Os arquivos para Windows agora são assinados, então o Controle Inteligente de Aplicativos e os antivírus bloqueiam o Filee com menos frequência
pt-BR: Reconheça o texto de digitalizações e imagens (OCR): PDFs pesquisáveis e documentos editáveis
pt-BR: Comprima, junte e limpe fotos, vídeos e áudio, e corte um trecho de um vídeo
pt-BR: Edite páginas de PDF e adicione marca d'água, números de página ou senha a qualquer PDF
pt-BR: Tabelas de PDF viram planilhas do Excel, e arquivos grandes do Excel viram PDF muito mais rápido
pt-BR: Organize as páginas de uma planilha antes de salvar em PDF e escolha a versão do AutoCAD ao salvar
pt-BR: Substituir o original: o resultado fica no lugar dele e o original vai para a Lixeira
pt-BR: Astrofotos FITS, iCalendar, HAR, vídeos de jogos USM, arquivos de bordado e de plotter, e uma página de PDF por layout de CAD
pt-BR: Francês, chinês tradicional, nepalês, tailandês, turco e português europeu, um tema Material You e zoom das janelas
pt-BR: Linux: atualizações dentro do Filee e gestos de arrastar no GNOME e no Hyprland com Wayland (experimental)
pt-BR: Corrigidos texto chinês lido como coreano, símbolos do Word que sumiam, uma segunda janela pela bandeja e mais
tr: Windows dosyaları artık kod imzalı; Akıllı Uygulama Denetimi ve antivirüs programları Filee'yi daha seyrek engeller
tr: Tarama ve görsellerdeki metinleri tanıyın (OCR): aranabilir PDF'ler ve düzenlenebilir belgeler oluşturun
tr: Fotoğraf, video ve sesleri sıkıştırın, birleştirin, üstverilerini temizleyin ve videodan klip kesin
tr: PDF sayfalarını düzenleyin; herhangi bir PDF'ye filigran, sayfa numarası veya parola ekleyin
tr: PDF'deki tablolar Excel çalışma sayfasına dönüşür ve büyük Excel dosyaları PDF'ye çok daha hızlı aktarılır
tr: PDF olarak kaydetmeden önce elektronik tablo sayfalarını yerleştirin ve kaydedilecek AutoCAD sürümünü seçin
tr: Orijinali değiştirin: sonuç dosya orijinalin yerini alır ve orijinal Geri Dönüşüm Kutusu'na gider
tr: FITS uzay fotoğrafları, iCalendar, HAR, USM oyun videoları, nakış ve çizici dosyaları ile CAD yerleşimi başına bir PDF sayfası
tr: Fransızca, Geleneksel Çince, Nepalce, Tayca, Türkçe ve Avrupa Portekizcesi dil desteği, Material You teması ve pencere yakınlaştırma
tr: Linux: Filee içinden doğrudan güncelleme ve GNOME ile Hyprland Wayland üzerinde sürükleme hareketleri (deneysel)
tr: Çince metnin Korece okunması, eksik Word simgeleri ve sistem tepsisinden iki pencere açılması gibi sorunlar düzeltildi
-->

### New

- **Signed for Windows** (issue #333). 2.1.0 is the first Filee whose Windows files are code-signed, with a Certum
  open source certificate issued to "Open Source Developer MYEONGGU KIM". `Filee-2.1.0-win-Setup.exe`, the portable
  zip's files, `Filee.exe`, `filee-cli.exe`, the uninstaller and the bundled programs and libraries that came unsigned
  (rhwp, 7-Zip and most libraries) carry that signature; files their makers signed (.NET, ImageMagick, the Microsoft
  C++ runtime …) keep their own. Smart App Control and other Application Control policies, which could refuse to load
  parts of an unsigned Filee, let it start, antivirus programs flag it less often, and Windows names the publisher
  instead of "Unknown publisher". SmartScreen can still warn about a new release until it has been downloaded enough
  ("More info" → "Run anyway"). macOS packages stay ad-hoc signed and not notarized.
- **Text recognition (OCR)** (issue #288, by @cre8ive-marketing; Apple Vision by @smjrifle). Scans and pictures become
  searchable PDFs, and their text goes into DOCX, TXT, Markdown and HWPX: a scanned PDF → DOCX gives text you can edit
  instead of pictures of the pages. Tick **Recognize text (OCR)** in the PDF card of the preset editor (for PDF, DOCX,
  TXT, Markdown and HWPX targets) and pick the language of the text: 69 languages, each downloaded the first time it's
  needed (0.4 to 10 MB). The new **Searchable PDF** preset does it in one step; it's in the preset list, not on a
  donut, so add it in Settings → Donut toolbar. Pages that already have text are copied as they are, and a PDF with
  text on every page is left as it is, with a note. Bookmarks and form fields of a scanned PDF don't come along.
  - On Windows, **Tesseract** is a new engine in Settings → Engines (offered, not installed for you). On Linux and
    macOS, Filee uses the system's Tesseract (`sudo apt install tesseract-ocr`, `brew install tesseract`).
  - On macOS, **Apple Vision** reads the text with nothing to download. Languages it can't read (Hindi, Nepali, Greek
    …) need Tesseract.
- **Everyday media tools** (by @cre8ive-marketing). Eight new presets:
  - **Compress image**: the same format, smaller (quality 75, never above a JPEG's own; PNG and TIFF losslessly).
  - **Compress video**: H.264 MP4 at the Small quality, at most 1080p. **Compress audio**: AAC M4A at 128 kbit/s.
  - **Extract audio**: a video's sound as M4A, copied without re-encoding when it's AAC or ALAC.
  - **Merge videos** and **Merge audio**: the files joined into one, in the order you set in the merge order window.
    Clips recorded the same way are copied as they are; others are fitted into the first clip's frame and encoded.
  - **Video from images**: the pictures as a 1080p MP4, 3 s each with 1 s crossfades (both can be changed in the
    preset editor), up to 300 pictures.
  - **Remove metadata**: a copy named `{name}_clean` without EXIF, location, comments, tags, chapters, or a PDF's
    document information. Videos and audio aren't re-encoded, and MKV subtitle fonts stay.

  A compressed result that isn't smaller is replaced by the original, with a note. A new library has them on the
  back faces of the image, video, audio and PDF donuts (Extract Live Photo video leaves the image donut's back face to
  make room, and stays in the preset list); an updated library gets them where a back face has room, and Extract audio
  takes the M4A slice's place on the video donut's back. Video from images is on no donut. All but Compress image, and
  Remove metadata for pictures and PDFs, need FFmpeg.
- **Cut a clip** (by @flexeykinDev). The first slice on the back of the video donut (in FLAC's place; FLAC stays in
  the preset list) opens your videos one after another in a clip window. Pick the start and end on an overview of the
  whole video, or press 15 s / 30 s / 60 s; **Space** plays the clip with its sound. **C** cuts at the playhead,
  **Delete** takes a piece out, and dragging a piece's edge trims it. Each piece can have its own volume, mute and
  speed (0.25× to 4×, the pitch kept), and the clip can get music from another file, *Remove silence*, fades in and
  out, and Ctrl+Z / Ctrl+Y. *Fast, no re-encoding* copies a plain clip in a moment but starts at the key frame before
  the start; cuts, speed, volume or fades are encoded with the preset's settings. Results are saved as `{name}_clip`.
  Needs FFmpeg.
- **Edit PDF pages** (by @Perricheno). **Edit**, the first slice on the back of the PDF donut, opens into Crop, Rotate left,
  Rotate right, Pages, Split and Add. Crop and rotate change only the page boxes and the rotation, so text and
  drawings stay sharp and bookmarks and forms stay. **Pages** opens a page editor with thumbnails and a large preview:
  reorder, rotate and delete pages, add pages from another PDF, or extract the selected page as its own file.
- **Watermark, page numbers and a password** (by @cre8ive-marketing). The PDF card of the preset editor has three new
  options for every PDF a preset writes, whatever it is made from: a **Watermark** text ("DRAFT"), large and light
  grey across each page; **Page numbers** ("3 / 10" at the bottom); and a **Password to open** (AES-256). With *Merge
  into one PDF* the pages are numbered through. The watermark and the numbers can't be selected or searched, and a
  PDF/A can't have a password. The password is saved with the preset in Filee's settings, but left out of the history
  and of Settings → General → Export.
- **PDF tables to Excel** (issue #267, by @cre8ive-marketing). The XLSX preset now takes PDFs: every table drawn with
  lines becomes its own sheet, with merged cells, borders, column widths, and numbers, amounts, percentages and dates
  as real values (codes with a leading zero stay text). A table that goes on over the next page stays one sheet,
  without its repeated header. Text outside the tables is left out, tables without lines aren't found, and a PDF
  without ruled tables (or a scan) stops with a message. ODS and CSV work the same way. The XLSX preset isn't on the
  PDF donut; add it in Settings → Donut toolbar.
- **Spreadsheet Print Studio** (by @Perricheno). **PDF + Edit**, the first slice on the back of the spreadsheets
  donut, opens an Excel workbook before it becomes a PDF: the sheets in output order on the left, the real PDF pages
  in the middle, and the page setup on the right (print area, paper, portrait or landscape, scale or fit to pages,
  margins, page order, hidden rows and columns, manual page breaks). A sheet can be split into regions with a page
  setup each. When a workbook asks for a tiny scale, or a very wide sheet has no print area, it offers a suggested
  layout. The preview is exactly what is exported, and your workbook isn't changed. Needs LibreOffice.
- **Replace the original** (issue #332, by @cre8ive-marketing). A new option in the preset editor's output card, off
  unless you tick it. When a file's result has the same format as the file (Compress image, Rotate, Trim transparent
  borders …), the original goes to the Recycle Bin / Trash and the result takes its name and place. When the original
  can't go there (a network drive, a file open in another program), both are kept and the notice says why. It never
  applies to watch folders, files from a browser, ZIP results, files that become several, or the command line.
- **Trim transparent borders** (issue #332, by @cre8ive-marketing). A new preset on the image donut's back face, after
  Remove background: a copy named `name_trimmed`, cropped to the pixels that aren't fully transparent. Pictures without
  transparency and animations stay as they are.
- **More formats**, 263 in all.
  - **FITS** astrophotos (`.fits`, `.fts`; issue #460) from telescope cameras and capture or stacking programs such as
    N.I.N.A., on the image donut. To PNG, JPG and the other picture formats they're stretched automatically, like a
    capture program's preview, and a raw frame from a colour camera is debayered with the Bayer pattern in its header
    (*Debayer FITS from a colour camera* in the preset editor, on unless you turn it off). To TIFF they keep their
    data: *FITS (astronomy) to TIFF* is *Linear: the data as it is* (8 and 16 bits stay as they are, 32-bit and
    floating-point data become 32-bit floating point, never debayered) or *Stretched, like a preview*. PNG and JPG are
    8-bit. Tile-compressed files (fpack, `.fz`) stop with a message asking to `funpack` them, and `.fit` is left to
    Garmin FIT files.
  - **CRI USM** game videos (`.usm`; issue #485), used for the cutscenes of many games, to MP4 and the other video and
    audio formats, with FFmpeg. Encrypted USM files can't be read.
  - **iCalendar** (`.ics`; issue #340, by @SeoJCalive): events and to-dos become CSV, one row each, and through it
    JSON and the other data formats; CSV goes back to `.ics`. The new "iCalendar" preset is on the back of the
    spreadsheets donut, after vCard. Recurring events keep their rule; they aren't expanded.
  - **HAR** network logs (issue #328): to JSON, YAML, XML, or a table with one request per row (CSV, spreadsheets,
    PDF).
  - **Raw H.265 / H.264 streams** (`.h265`, `.265`, `.hevc`, `.h264`, `.264`; issue #301) to MP4 and the other video
    formats, with FFmpeg.
  - **Tajima DST embroidery** (issue #397): the stitches at real size as PNG, JPG, PDF or SVG, a colour per thread
    (DST stores none). AutoCAD sheet sets, which also use `.dst`, are refused with the reason.
  - **HP-GL plot files** (`.plt`, `.hpgl`, `.hpg`, `.hgl`; issue #410), also AutoCAD's "plot to file", to PDF, PNG,
    JPG and SVG with their pen colours and widths. Text labels and fill patterns aren't drawn.
  - **Lua, CSS and PowerShell** (`.lua`, `.css`, `.ps1`; issues #388, #368, #442) become text like the other scripts:
    read, never run.
  - **`.png_large` / `.jpg_large`** downloads open as PNG and JPEG (issue #461, by @Nitjsefnie).

  Your donuts learn the new extensions, unless one of your own donuts already takes them.
- **CAD drawings.**
  - **One page per layout** (issue #172, by @cre8ive-marketing). DWG / DXF → PDF makes a page for each paper-space
    layout, in tab order, with model space drawn through each viewport at its scale. Drawings without layouts come
    out as before, and SVG and pictures are still one picture of model space. Twisted views, layers frozen per
    viewport, clipped viewports and the layout's paper size and plot scale aren't followed yet.
  - **AutoCAD version** (issue #489, by @cre8ive-marketing). DWG and DXF presets have a "CAD drawing" card: 2018 (as
    before), 2013, 2010, 2007, 2004, 2000 or *Same as the source*, and DWG → DWG or DXF → DXF just changes the
    version. Objects the version doesn't have (multileaders, meshes …) are left out with a note. Before 2007, Korean,
    Chinese or Japanese text is saved in the code page that fits it. A 2007 DWG is saved as 2004, which AutoCAD 2007
    opens.
- **Material You** (by @gtxPrime). Settings → Theme → *Theme style* has *Filee Soft* (as before) and *Material You*,
  with Material 3 surfaces toned from your accent colour. The accent colours come as vibrant swatches and pastel
  presets.
- **Window size** (by @flexeykinDev). Settings → Theme → *Window size* makes everything in Filee's windows larger or
  smaller (70 to 180 %), with Reset. In any window, Ctrl + mouse wheel and Ctrl + plus / minus do the same, and
  Ctrl + 0 goes back to 100 % (⌘ on a Mac). The donut and the toasts keep their size.
- **Preset tabs** (issue #343, by @SeoJCalive). *Available presets* in Settings → Donut toolbar is split into tabs:
  All, Image, Document, Video & audio, Edit, 3D & CAD, Geospatial, Archive and Font; tabs with nothing for the selected
  donut are hidden. A search looks through every tab and also shows, dimmed and with the reason, presets the donut's
  files can't use.
- **Missing fonts** (issue #413, by @Perricheno). When a DOCX, XLSX, PPTX or HWPX names fonts this computer doesn't
  have, the conversion still runs and its card lists them, with **Get fonts** opening each font's own page
  (Microsoft's, the project's, or Google Fonts). Nothing is downloaded or installed for you. Fonts embedded in the
  document, or with a look-alike installed (Calibri → Carlito), don't count. The command line reports them too.
- **Choose files on Home** (by @gtxPrime). Double-click the drop zone to pick files; the donut opens at the pointer.
- **Updates on Linux** (by @manish0467). A Filee installed with `install.sh` downloads and installs new versions
  itself, as on Windows: it checks the download against the release's checksums, closes, installs and starts again,
  and your settings, presets, history and engines stay. If the install fails, the previous version is put back and
  Filee says so. To get 2.1.0 over 2.0.0, unpack the package and run `./install.sh --upgrade`, which keeps the engines
  you downloaded (without `--upgrade`, an existing install is still never overwritten).
- **Wayland** (experimental).
  - **GNOME** (by @yanscholze). On GNOME Shell 45 to 50, `install.sh` adds the Shell extension "Filee donut at the
    cursor". Turn it on in Extensions (sign out and in again if it doesn't show), then hold Ctrl and drag a file in
    Files. No `input` group or root is needed. Selection shortcuts, Hold, and flipping the donut during a drag don't
    work there. `install.sh` and updates keep the extension current, and Settings → Shortcuts says when Filee is
    waiting for it or when the running extension belongs to another version (sign out and in again).
  - **Hyprland** (by @mahaveergurjar). The drag gesture 2.0.0 brought to KDE (`FILEE_WAYLAND_GESTURES=1` and the
    `input` group) works on Hyprland too, with a few window rules. `FILEE_USE_WAYLAND=1` runs Filee as a native Wayland
    app instead of through XWayland. installer/linux/INSTALL.txt has the steps.
- **macOS disk image** (issue #379). Next to the tar.gz, each macOS package comes as a `.dmg` too: open it and drag
  Filee to Applications. The `filee` command still comes with the tar.gz's `install.sh`, and the first start still
  goes through Privacy & Security → Open Anyway.
- **Languages.** Filee speaks French (by @devohmycode), Traditional Chinese, also for Hong Kong and Macau (by
  @LouisChen-TW), Nepali (by @smjrifle), Thai, with its own font (by @Sudo-Bannawat), Turkish, in Setup too (by
  @xmetropolicex), and European Portuguese, next to Brazilian Portuguese (by @Blackspirits). It picks them when
  Windows, macOS or Linux does: a PC set to Portugal gets European Portuguese, one set to Brazil Brazilian, and a
  language picked in Settings stays as it is.

### Improved

- **Large spreadsheets to PDF.** XLSX, XLS, ODS and CSV going to PDF or pictures through Filee's built-in route are
  drawn far faster: a 65-page workbook takes 25 seconds instead of 24 minutes, and the progress bar no longer stalls
  halfway.
- **Rows to repeat at top** (issue #407, by @cre8ive-marketing). XLSX → PDF repeats the rows a sheet sets in Page
  Layout → Print Titles on every page, not only frozen rows.
- **Every audio track** (issue #396, by @cre8ive-marketing). Video → video keeps all audio tracks (a film with several
  languages) with their language tags, not only the first. FLV and DV still hold one.
- **Cyrillic, Greek and Central European text to PDF** (by @anatolykoptev). Russian, Greek, Polish, Czech, Turkish,
  Vietnamese and other text with letters beyond Western European ones came out of DOCX, Markdown, TXT, HTML, XLSX,
  PPTX and HWPX → PDF with letters on top of each other. Such documents now go through LibreOffice when it's
  installed; without it they convert as before.
- **Arabic in `.xls`** (issue #345, by @cre8ive-marketing). Old Excel files with Arabic now take the route XLSX took
  in 2.0.0 (LibreOffice, or a message without it) instead of becoming PDFs with broken letters.
- **Word → Markdown** (issue #391). Tables with merged cells become plain Markdown tables instead of HTML, pictures are
  linked relative to the result, and EMF / WMF pictures become PNG on Windows.
- **Crop** (issue #369, by @cre8ive-marketing). The frame's centre snaps onto the picture's centre lines, with a dashed
  guide, while you drag it. The arrow keys still move it by a pixel.
- **The donut's flip** (issue #371, by @SeoJCalive). Each slice now turns over on its own, in a short wave that starts
  where you point and spreads both ways, and the whole flip still takes 0.2 s. The face switches the moment the flip
  starts, so a file dropped during the flip goes to the new face's slice. With "Reduce animations" the faces still
  swap at once.
- **Recent conversions** (by @gtxPrime) show thumbnails of videos too, with FFmpeg.
- **Installing an update** (Windows, by @gtxPrime) from the sidebar, About or the tray shows a window with the
  download's progress.

### Fixed

- A TXT, Markdown or CSV file saved as "ANSI" was always read as Korean, so Chinese, Japanese or Western text turned
  into Hangul (issue #491, by @cre8ive-marketing). It's now read in the computer's own code page, and as Korean when it
  looks Korean or on a Korean PC. A Chinese file on an English PC still can't be told apart.
- Check boxes, ticks, arrows and other symbols inserted from Wingdings, Webdings or Symbol came out of Word and
  PowerPoint → PDF or HWPX as black dots (issue #350). They're the right characters now.
- On Linux without Korean fonts, DOCX, XLSX and other documents converted to PDF through rhwp came out without their
  text (by @Perricheno).
- Spreadsheets converted to PDF through LibreOffice could get completely empty pages. They're removed, with a note;
  PDF/A results are left as LibreOffice wrote them (by @Perricheno).
- A file with a file name token in its own name had it filled in: `Minutes {date}.png` became `Minutes 20261022.jpg`
  (by @Bortlesboat). Only the tokens in your file name pattern are filled in now.
- *One ZIP* packed only the `.shp` of a Shapefile, and selecting a Shapefile with its `.dbf`, `.shx`, `.prj` … opened
  the donut for mixed files and failed once per companion. A Shapefile now goes into the ZIP with its companion files,
  and a selected set counts as one file (by @KAPPI1925).
- Double-clicking the tray icon could open two main windows (Windows).
- After quitting Filee from the tray, the mouse stuttered for about five seconds (issue #358).
- Shortcuts (issue #450): the recorder couldn't take Space or Enter, so even Ctrl+Alt+Space couldn't be recorded again.
  Hold and the keyboard shortcut didn't work on files selected on the desktop. Hold never fired when it used the same
  keys and button as Drag. A keyboard shortcut is now judged by the window in front, not by where the pointer is. When
  *Start at sign-in* doesn't stick (security software, for example), the switch says so.
- On macOS, the Accessibility alert showed at every start after an update or reinstall (issues #316, #426). It shows
  once, and the reminder says to remove Filee from the list with − and add it again with +. `install.sh` clears the
  download flag on Filee.app and replaces a `filee` link left behind by an app moved to the Trash.
- On KDE Plasma with Wayland, the donut could open behind the file manager (by @Perricheno). After updating Filee,
  upgrade the KWin script: the `kpackagetool6` line in installer/linux/INSTALL.txt with `--upgrade` instead of
  `--install`, then the reconfigure line (`qdbus6`, `qdbus-qt6` or `qdbus`, depending on the distribution).
- On macOS, one press of the flip key while dragging could flip the donut twice, back to the face it started on (issue
  #504, by @cre8ive-marketing). It flips once.
- A glTF model whose buffer or texture names are percent-encoded (`mesh%20data.bin`) failed to find those files (by
  @Stamina9).
- The sample switch in Settings → Theme's preview didn't react to clicks. It now flips on and off to show the
  theme's switch, with the mouse or Space, and still changes no setting (issue #363, by @Saad-elnagar).
- The engine setup window ran off small or scaled screens with its buttons out of reach (issue #370). The list
  scrolls now, the buttons stay in the window, and Esc closes it.
- A donut slice's small caption was cut off; it takes a second line where the slice has room (issue #361, by
  @devohmycode).
- In Settings → Donut toolbar, a donut's count showed only its front face, and the preset search had no clear button
  and stayed when you chose another donut (issues #425, #427, by @cre8ive-marketing). The count shows both faces
  (`10 · 9`), every search box has an ×, and the preset search empties when you switch donuts.
- **Security** (by @Bddgc): before the built-in updater runs a downloaded installer, it checks that Windows trusts its
  signature and that the publisher who signed the running Filee signed it too. From 2.1.0 on, an installer signed by
  anyone else, or not at all, is deleted and you're sent to the download page instead.

## 2.0.0

<!-- update
level: recommended
ko: Filee 전용 Windows 설치 프로그램으로 바뀌었어요. 설정, 프리셋, 변환 엔진은 그대로 남아요
ko: 브라우저의 그림이나 파일 링크를 원형 툴바로 바로 끌어 놓을 수 있어요
ko: 원형 툴바에 뒷면이 생겼어요. Tab 키나 마우스 휠로 뒤집어요
ko: 자르기가 새로워졌어요. 그림 위에서 A를 눌러 그 자리에서 비율을 골라요
ko: 라이브 포토·모션 포토에서 동영상을 꺼내고, 동영상으로 만들 수도 있어요(실험 기능)
ko: OFD, MHTML, POTM, FBX, JPEG XR, Shapefile·GeoJSON·KML·GPX 지도를 지원해요
ko: 강조색을 자유롭게 고르고 원형 툴바를 반투명하게 만들 수 있어요
ko: 스페인어, 힌디어, 일본어, 러시아어, 아랍어, 브라질 포르투갈어를 지원해요
ko: PDF의 표가 Word·한글 표로, Word 수식이 한글 수식으로 바뀌어요
ko: 전자책·SVG·3D 모델·이메일의 보안 문제와 여러 오류를 고쳤어요
en: Filee's own Windows installer; your settings, presets and engines stay as they are
en: Drag pictures and file links from a web browser straight onto the donut
en: The donut has a back face: press Tab or turn the mouse wheel to flip it
en: A new crop tool: press A over the picture to pick a ratio right there
en: Take the video out of Live and Motion Photos, or make one from a video (experimental)
en: OFD, MHTML, POTM, FBX, JPEG XR, and Shapefile, GeoJSON, KML and GPX maps
en: Any accent colour, and a see-through donut
en: Spanish, Hindi, Japanese, Russian, Arabic and Brazilian Portuguese
en: Tables in PDFs become real Word tables, and Arabic or Hindi documents become proper PDFs
en: Security fixes for e-books, SVG, 3D models and e-mails, and many bug fixes
zh: 改用 Filee 自己的 Windows 安装程序，设置、预设和转换引擎保持不变
zh: 可以把浏览器中的图片或文件链接直接拖到环形工具栏上
zh: 环形工具栏有了背面，按 Tab 键或滚动鼠标滚轮即可翻转
zh: 全新的裁剪工具，在图片上按 A 即可就地选择比例
zh: 可以从实况照片和动态照片中提取视频，也可以用视频制作（实验性）
zh: 支持 OFD、MHTML、POTM、FBX、JPEG XR 以及 Shapefile、GeoJSON、KML、GPX 地图
zh: 可以任选强调色，并让环形工具栏半透明
zh: 新增西班牙语、印地语、日语、俄语、阿拉伯语和巴西葡萄牙语界面
zh: PDF 中的表格可转为真正的 Word 表格，阿拉伯语和印地语文档也能正确转为 PDF
zh: 修复了电子书、SVG、3D 模型和电子邮件的安全问题以及许多错误
pl: Własny instalator Filee dla Windows; ustawienia, ustawienia wstępne i silniki zostają bez zmian
pl: Obrazy i linki do plików można przeciągać z przeglądarki prosto na pasek-pierścień
pl: Pasek-pierścień ma drugą stronę: obróć go klawiszem Tab lub kółkiem myszy
pl: Nowe kadrowanie: naciśnij A nad obrazem, aby wybrać proporcje na miejscu
pl: Wideo z Live Photo i Motion Photo oraz tworzenie ich z filmu (eksperymentalne)
pl: Nowe formaty: OFD, MHTML, POTM, FBX, JPEG XR oraz mapy Shapefile, GeoJSON, KML i GPX
pl: Dowolny kolor akcentu i półprzezroczysty pasek-pierścień
pl: Język hiszpański, hindi, japoński, rosyjski, arabski i portugalski brazylijski
pl: Tabele z PDF stają się prawdziwymi tabelami Worda, a dokumenty po arabsku i w hindi poprawnymi plikami PDF
pl: Poprawki bezpieczeństwa dla e-booków, SVG, modeli 3D i e-maili oraz wiele innych poprawek
es: Instalador propio de Filee para Windows; tu configuración, ajustes preestablecidos y motores se mantienen
es: Arrastra imágenes y enlaces a archivos desde el navegador directamente al menú circular
es: El menú circular tiene reverso: dale la vuelta con Tab o con la rueda del ratón
es: Nueva herramienta de recorte: pulsa A sobre la imagen para elegir la proporción ahí mismo
es: Extrae el vídeo de las Live Photos y Motion Photos, o créalas a partir de un vídeo (experimental)
es: Nuevos formatos: OFD, MHTML, POTM, FBX, JPEG XR y mapas Shapefile, GeoJSON, KML y GPX
es: Cualquier color de acento y un menú circular translúcido
es: Español, hindi, japonés, ruso, árabe y portugués de Brasil
es: Las tablas de los PDF pasan a ser tablas de Word, y los documentos en árabe o hindi salen bien en PDF
es: Correcciones de seguridad para libros electrónicos, SVG, modelos 3D y correos, y muchos errores corregidos
hi: Windows के लिए Filee का अपना इंस्टॉलर; आपकी सेटिंग, प्रीसेट और इंजन वैसे ही रहते हैं
hi: ब्राउज़र से चित्र या फ़ाइल के लिंक सीधे डोनट पर खींचें
hi: डोनट का अब पिछला हिस्सा भी है: Tab दबाएँ या माउस व्हील घुमाकर पलटें
hi: नया क्रॉप टूल: चित्र पर A दबाकर वहीं अनुपात चुनें
hi: लाइव / मोशन फ़ोटो से वीडियो निकालें, या वीडियो से बनाएँ (प्रायोगिक)
hi: नए फ़ॉर्मैट: OFD, MHTML, POTM, FBX, JPEG XR और Shapefile, GeoJSON, KML, GPX नक्शे
hi: कोई भी एक्सेंट रंग चुनें और डोनट को अर्ध-पारदर्शी बनाएँ
hi: स्पैनिश, हिन्दी, जापानी, रूसी, अरबी और ब्राज़ीलियाई पुर्तगाली भाषाएँ
hi: PDF की तालिकाएँ Word की असली तालिकाएँ बनती हैं, और हिन्दी या अरबी दस्तावेज़ सही PDF बनते हैं
hi: ई-बुक, SVG, 3D मॉडल और ईमेल की सुरक्षा समस्याएँ और कई गड़बड़ियाँ ठीक की गईं
ja: Filee 独自の Windows インストーラーになりました。設定・プリセット・変換エンジンはそのままです
ja: ブラウザーから画像やファイルへのリンクをドーナツメニューに直接ドラッグできます
ja: ドーナツメニューに裏面ができました。Tab キーかマウスホイールで裏返せます
ja: トリミングが新しくなりました。画像の上で A を押すとその場で比率を選べます
ja: Live Photo・モーションフォトから動画を取り出せます。動画から作ることもできます（試験的）
ja: OFD、MHTML、POTM、FBX、JPEG XR、Shapefile・GeoJSON・KML・GPX の地図に対応しました
ja: 好きなアクセントカラーを選び、ドーナツメニューを半透明にできます
ja: スペイン語、ヒンディー語、日本語、ロシア語、アラビア語、ブラジルポルトガル語に対応しました
ja: PDF の表が Word の表になり、アラビア語やヒンディー語の文書も正しく PDF にできます
ja: 電子書籍・SVG・3D モデル・メールのセキュリティ問題と多くの不具合を修正しました
ru: Собственный установщик Filee для Windows; настройки, пресеты и движки сохраняются
ru: Картинки и ссылки на файлы можно перетаскивать из браузера прямо на круговое меню
ru: У кругового меню есть обратная сторона: переверните его клавишей Tab или колесом мыши
ru: Новая обрезка: нажмите A над картинкой и выберите пропорции прямо там
ru: Видео из Live Photo и Motion Photo, а также их создание из видео (экспериментально)
ru: Новые форматы: OFD, MHTML, POTM, FBX, JPEG XR и карты Shapefile, GeoJSON, KML и GPX
ru: Любой акцентный цвет и полупрозрачное круговое меню
ru: Испанский, хинди, японский, русский, арабский и бразильский португальский
ru: Таблицы из PDF становятся настоящими таблицами Word, а документы на арабском и хинди правильно конвертируются в PDF
ru: Исправления безопасности для электронных книг, SVG, 3D-моделей и писем, а также много других исправлений
ar: مثبّت Filee الخاص لنظام Windows، مع بقاء إعداداتك والإعدادات المسبقة والمحركات كما هي
ar: اسحب الصور وروابط الملفات من المتصفح مباشرةً إلى القائمة الدائرية
ar: للقائمة الدائرية وجه آخر: اقلبها بمفتاح Tab أو بعجلة الفأرة
ar: أداة اقتصاص جديدة: اضغط A فوق الصورة لاختيار نسبة الأبعاد في مكانها
ar: استخراج الفيديو من Live Photo وMotion Photo، أو إنشاؤها من فيديو (تجريبي)
ar: صيغ جديدة: OFD وMHTML وPOTM وFBX وJPEG XR وخرائط Shapefile وGeoJSON وKML وGPX
ar: اختر أي لون مميّز واجعل القائمة الدائرية شبه شفافة
ar: الإسبانية والهندية واليابانية والروسية والعربية والبرتغالية البرازيلية
ar: تتحول جداول PDF إلى جداول Word حقيقية، وتُحوَّل المستندات العربية والهندية إلى PDF بشكل صحيح
ar: إصلاحات أمنية للكتب الإلكترونية وSVG والنماذج ثلاثية الأبعاد ورسائل البريد، وإصلاح أخطاء كثيرة
pt-BR: Instalador próprio do Filee para Windows; suas configurações, predefinições e motores continuam como estão
pt-BR: Arraste imagens e links de arquivos do navegador direto para o menu circular
pt-BR: O menu circular tem um verso: vire-o com Tab ou com a roda do mouse
pt-BR: Nova ferramenta de recorte: pressione A sobre a imagem para escolher a proporção ali mesmo
pt-BR: Extraia o vídeo de Live Photos e Motion Photos, ou crie-as a partir de um vídeo (experimental)
pt-BR: Novos formatos: OFD, MHTML, POTM, FBX, JPEG XR e mapas Shapefile, GeoJSON, KML e GPX
pt-BR: Qualquer cor de destaque e um menu circular translúcido
pt-BR: Espanhol, hindi, japonês, russo, árabe e português do Brasil
pt-BR: Tabelas de PDF viram tabelas de verdade no Word, e documentos em árabe ou hindi viram PDFs corretos
pt-BR: Correções de segurança para e-books, SVG, modelos 3D e e-mails, e muitos outros erros corrigidos
tr: Filee'nin kendi Windows yükleyicisi; ayarlarınız, ön ayarlarınız ve motorlarınız aynen korunur
tr: Web tarayıcısından resimleri ve dosya bağlantılarını doğrudan halkanın üzerine sürükleyin
tr: Halkanın bir arka yüzü var: çevirmek için Tab tuşuna basın veya fare tekerleğini döndürün
tr: Yeni bir kırpma aracı: tam oradayken oran seçmek için görselin üzerinde A tuşuna basın
tr: Live ve Motion Photo'lardan videoyu çıkarın veya bir videodan Live/Motion Photo oluşturun (deneysel)
tr: OFD, MHTML, POTM, FBX, JPEG XR ile Shapefile, GeoJSON, KML ve GPX harita desteği
tr: İstenen vurgu rengi ve yarı saydam halka menü
tr: İspanyolca, Hintçe, Japonca, Rusça, Arapça ve Brezilya Portekizcesi desteği
tr: PDF'deki tablolar gerçek Word tablolarına dönüşür; Arapça ve Hintçe belgeler düzgün PDF'lere aktarılır
tr: E-kitaplar, SVG, 3B modeller ve e-postalar için güvenlik düzeltmeleri ve birçok hata giderildi
-->

### New

- **Filee's own installer** (Windows). `Filee-<version>-win-Setup.exe` is now Filee's own installer instead of an Inno
  Setup one; the download names stay the same. It is one card in Filee's look, in every app language (Windows' display
  language first): **Install**, and **Options** for the language, folder, desktop icon, Explorer menu, starting at
  sign-in, `filee` on the PATH and the engines to download. While it installs, it shows this version's What's new
  slides. It installs over Filee 1.x, also from the built-in updater: same folder, your choices and one entry in Apps &
  Features, with settings, presets and engines kept. The uninstaller asks whether to delete your settings (kept unless
  you say so). Setup checks its files before changing anything and puts everything back if an install fails halfway.
  The usual switches still work (`/SILENT`, `/VERYSILENT`, `/SUPPRESSMSGBOXES`, `/NORESTART`, `/DIR=`, `/LANG=`,
  `/TASKS=`, `/MERGETASKS=`, `/NOICONS`, `/CURRENTUSER`, `/LOG`), and `/NOLAUNCH` doesn't start Filee at the end.
  Tools that unpacked the old Setup with innounp need the portable zip now.
- **What's new.** The first time Filee starts after an update, a small window shows the new features as short animated
  slides (Previous / Next, ← / →, Esc). About → "What's new in Filee 2.0" opens them again. With "Reduce animations"
  each slide is a still picture.
- **Files from a web browser.** Hold the shortcut key and drag a picture, a link to a file or a download out of
  Chrome, Edge, Firefox or Safari: the donut opens as it does for your own files, and dropping on a slice saves the
  file and converts it. The Home drop zone takes the same drags. Settings → General → "Files dragged from a browser"
  sets where they are saved (Downloads unless you choose another folder) and can keep only the converted file. A badge
  over the progress ring shows the download. Filee downloads a link itself, without your browser's sign-in, so a file
  behind a sign-in has to be saved from the browser first. Web pages, programs and scripts are refused, and nothing is
  run. Attachments dragged out of Outlook and files dragged out of a ZIP in Explorer open the donut too.
- **The donut's back face** (issue #195). Every donut has a second set of up to 12 slices. While the donut is open,
  press **Tab** or turn the **mouse wheel** to flip it; the hub shows the hint when the back has something for your
  files. Built-in donuts come with a back face: Crop, Rotate, Flip, Remove background and Live Photo video on the image
  donut, Compress PDF on the PDF donut, frame extraction and Live / Motion Photos on the video donut, One ZIP on most.
  The Front / Back switch in Settings → Donut toolbar edits it, and Settings → Shortcuts → "Flip the donut" changes the
  key or turns the wheel off.
- **Crop** (by @smjrifle). The Crop slice (on the back of the image donut) opens your pictures one after another in a
  crop window. Drag the frame or its corners, pick a ratio on the aspect dial (Free, Original, 1:1, 4:3, 3:2, 16:9,
  and their portrait forms; **A** over the picture opens it at the pointer), then **Crop & Next** (Enter) or Skip.
  The arrow keys move the frame by a pixel (Shift: 10), R resets and X swaps portrait and landscape. A strip shows the
  files, and a summary lists what was skipped or failed. The quality of the picture is kept; animated pictures aren't
  cropped.
- **Live Photos and Motion Photos** (issue #174, by @SunGang-pine). "Extract Live Photo video" takes the video out of
  an Android Motion Photo, or out of the MOV next to an iPhone Live Photo (LIVP packages too), as MP4 or MOV.
  **Experimental:** "Live Photo (iPhone)" and "Motion Photo (Android)" turn a short clip of a video (0.5 to 5 s) into
  an iPhone Live Photo (a JPG or HEIC plus a MOV with the same name; import both into Photos together) or an Android
  Motion Photo (one `NAME.MP.jpg`). They aren't confirmed on every phone yet. Both need FFmpeg.
- **More formats**, 255 in all.
  - **OFD** (by @MMNHHK): Chinese e-invoices and other OFD documents become DOCX, PDF, HWPX, TXT and the other document
    formats, with their seals. Built in.
  - **MHTML / MHT** web archives ("Webpage, Single File", issue #210) become HTML, PDF, DOCX, HWPX, TXT, Markdown or
    EPUB. Scripts and anything outside the archive are left out.
  - **POTM** (issue #213, by @ganeshmshetty): macro-enabled PowerPoint templates, to and from the other PowerPoint
    formats and to documents and PDF.
  - **Geospatial data** (by @KAPPI1925): Shapefile, GeoJSON, KML, KMZ, GPX and CSV with coordinates convert into
    each other on a donut of their own, built in. Results are in WGS 84 longitude / latitude; projected data is
    converted using its `.prj`. *Save the result as a ZIP* (a preset option, also for every geospatial result in
    Settings → General, and `--zip` on the command line) keeps a Shapefile's files together in one ZIP.
  - **FBX** 3D models (issue #148), read only: to GLB, glTF, STL, OBJ, 3MF, PLY and pictures.
  - **JPEG XR** (`.jxr`, `.wdp`, `.hdp`; issue #150), on Windows: HDR screenshots are tone-mapped instead of clipped.
  - **Scripts and logs as text** (issues #254, #273, #284, by @Mustafa1p): `.log`, `.py`, `.pac`, `.bat` and
    `.command` become UTF-8 TXT. They are read, never run.
  - **Video CD** `.dat` (issue #292) becomes MP4 or MKV with FFmpeg; other `.dat` files are refused.
  - **`.wbpz`** Workbench archives open as ZIP (issue #294).

  Your donuts learn the new extensions, unless one of your own donuts already takes them.
- **Playback speed** (issue #158). GIF, WebP, APNG and MNG presets can make animations play from 0.25× to 4× as fast,
  also for video → GIF or APNG.
- **Theme** (accent picker by @Mustafa1p, donut opacity by @gtxPrime, `theme.json` by @AkiVonAkira). Settings →
  Theme has a colour picker with a hex field next to the accent swatches, and *Donut toolbar opacity* (10 to 100 %,
  issue #276). Softness rounds the donut's slices too (issue #206). A `theme.json` next to `settings.json` can replace
  Filee's page, surface, text and status colours (docs/CUSTOM-THEMES.md).
- **Reset one donut** (issue #205). *Reset to default* next to *Delete profile* in Settings → Donut toolbar puts a
  built-in donut back as it came, front and back. Your other donuts and your presets stay as they are.
- **Recent conversions** (by @gtxPrime). Home has a search box over the list, thumbnails of pictures, and *Open file*
  and *Open with* next to the folder button. Settings → General → "Conversions to keep in the history" (50 to 2,000,
  200 unless you change it).
- **Folders into one ZIP** (issue #186, by @SonicaReddy and @gtxPrime). Dragged folders go into One ZIP with
  everything in them, and One ZIP is on the archives donut too. Other presets still don't take folders.
- **Watch folders that write into themselves** (issue #234, by @Mustafa1p). A watch folder's output may be the folder
  it watches; its own results aren't converted again.
- **Merge order** (issue #268, by @Mustafa1p). Merge PDF first shows the files in name order (2 before 10), with each
  file's folder. Move them up or down (Alt+↑ / Alt+↓) or cancel before anything starts.
- **AV1 on the graphics chip** (issue #196). *Use hardware acceleration (graphics chip)* encodes AV1 too, on NVIDIA
  RTX 40, Intel Arc and Core Ultra, AMD RDNA 3 and newer, and through VA-API on Linux. Other chips leave AV1 to the
  usual encoder, as before.
- **A subfolder only when needed** (issue #259, by @flexeykinDev). With "A subfolder", *Only when a file becomes
  several* saves a single result next to the original and keeps the subfolder for files that become several (a PDF
  split into pages).
- **Dock and menu bar** (macOS, issue #132, by @SeoJCalive). Settings → General → *Show Filee in the Dock* and *Show
  Filee in the menu bar*. With both off, opening Filee again brings up its window.
- **macOS 13** (by @yoamzil). Filee runs on macOS 13 Ventura, not only 14 and newer.
- **Linux** packages are no longer a preview.
- **KDE Plasma on Wayland** (experimental, by @IPedrax). With `FILEE_WAYLAND_GESTURES=1`, the drag gesture works on KDE
  Plasma 6 on Wayland. installer/linux/INSTALL.txt has the steps (the `input` group and a KWin script) and the limits.
- **Languages.** Filee speaks Spanish (by @danielcastro-dev), Hindi (by @adnan-bhaldar), Japanese (by @sh-ayu),
  Russian (by @allamitsamara-cmd), Arabic, right to left in every window and in Setup (by @Mustafa1p), and Brazilian
  Portuguese, also for Portuguese from Portugal (by @RaulSKKS). It picks them when Windows, macOS or Linux does. Hindi,
  Japanese and Arabic bring their own fonts, so they show on systems without one.

### Improved

- **Arabic, Hebrew and Indic text to PDF** (issues #185, #202). Documents with Arabic, Hebrew, Gujarati, Hindi, Thai
  or another script whose letters join or combine go to PDF through LibreOffice, whatever Settings → Engines picks.
  Without LibreOffice they stop with a message saying so instead of a PDF with broken letters. PDF → DOCX reads such
  text in its proper order, and right-to-left paragraphs stay right to left.
- **Ruled tables in PDF → DOCX / HWPX** (issue #138). Tables drawn with lines become real tables with merged cells,
  borders, shading and column widths. Tables without lines and nested tables still come out as text, and a table
  running over several pages becomes one per page.
- **Word equations** (issue #143). DOCX → HWPX, HWP and PDF keep fractions, sub- and superscripts, roots, sums,
  integrals, brackets and matrices as 한글 equations. HTML, EPUB, Markdown and TXT get them on one line, as
  `(a+b)/(2c)`.
- **PDF → Markdown** (issue #144). Pictures are saved in a `<name>_files` folder next to the Markdown file instead of
  being broken links (HWP and HWPX → Markdown too), and fewer running heads and page numbers come along. The new
  option *Leave out pictures (text only)* keeps just the text.
- **Chinese Word documents to PDF** (issue #237). WordArt titles, indents set in characters and full-width
  punctuation come out as in Word; quotation marks no longer sit on top of the next character.
- **DOCX → HWPX** (by @amebaleon). Cell padding and small bullets (•, ▪, –) are kept.
- **Remove background** (issue #139). On a coloured backdrop, a drawing keeps its own colours instead of turning half
  transparent.
- **Donut toolbar page** (issue #266, by @SeoJCalive). The list of presets shows only those the selected donut's files
  can use; those that need an engine are dimmed, with the reason when you point at them.
- **Engines without the Visual C++ Redistributable** (Windows, issue #248). rhwp, unhwp and LibreOffice now come with
  the runtime files they need, so HWP conversions no longer fail with "exit -1073741515" on a PC without them. When
  such a file is missing anyway, the message says what to install.
- **Automatic language** (by @flexeykinDev). Filee follows the display language you chose in Windows, not the
  language Windows was installed in.

### Fixed

- A failed or cancelled conversion left a half-written file where the result should be, and converting again gave
  `photo (2).png` (by @flexeykinDev). A file the preset was going to overwrite is never deleted.
- Work folders a crash or a shutdown left in the temp folder stayed there for good. They are deleted after a day (by
  @flexeykinDev).
- With several Explorer tabs open (Windows 11), the selection shortcut read the files of an older tab (issue #239).
- A Windows shortcut (`.lnk`) brought in the shortcut instead of the file it points to (issue #159).
- An empty file (0 bytes, such as a DOCX made with "New" in Explorer) failed with "Central Directory corrupt". The
  message now says the file is empty, and an empty PDF no longer breaks a merge (issue #157).
- Some DOCX files (from Tencent Docs, for example) failed with "source file could not be loaded" through LibreOffice.
  Filee tries again from a cleaned-up copy (issue #141).
- On macOS, Finder replacements such as QSpace Pro couldn't hand files to Filee, and a donut opened from another
  launch could close at once (issue #160).
- With FFmpeg installed, audio presets counted as available for pictures, which would have made silent files.
- The donut could sit on a frosted rectangle (issue #269). Filee now takes away a backdrop another program puts on its
  windows, and the log says how transparent windows are drawn.
- On Linux and macOS, converting a document to PDF that names a font that isn't installed could break other
  conversions running at the same time.
- **Security** (by @Stamina9): e-books (issue #167), SVG files (issue #191) and 3D models (issue #317) read pictures
  and styles only from their own package or folder, never from elsewhere on the disk or the web. E-mails converted to
  HTML (issue #165) lose scripts, forms, frames and remote pictures.

## 1.12.0

<!-- update
level: recommended
ko: PDF를 PowerPoint로, PDF를 더 작은 PDF로 바꿀 수 있어요
ko: 동영상의 모든 프레임을 그림으로 저장할 수 있어요
ko: 그래픽 칩으로 동영상을 더 빠르게 인코딩할 수 있어요
ko: 변환이 끝나면 메모리를 돌려줘서 트레이에서 훨씬 가벼워요
ko: 창을 닫을 때 트레이에 둘지 종료할지 고를 수 있어요
ko: 폴란드어를 지원해요
ko: 일부 SVG가 변환되지 않던 문제와 드롭다운 오류를 고쳤어요
en: Convert PDF to PowerPoint, or to a smaller PDF
en: Save every frame of a video as pictures
en: Encode video faster on the graphics chip
en: Filee gives memory back after conversions and stays light in the tray
en: Choose whether closing the window keeps Filee in the tray or quits
en: Polish translation
en: Fixed some SVGs that couldn't be converted and an error in dropdowns
zh: 可以将 PDF 转为 PowerPoint，或压缩为更小的 PDF
zh: 可以将视频的每一帧保存为图片
zh: 可以用显卡更快地编码视频
zh: 转换结束后会释放内存，在托盘中占用更少
zh: 关闭窗口时可以选择保留在托盘或退出
zh: 新增波兰语界面
zh: 修复了部分 SVG 无法转换的问题和下拉列表的错误
pl: Konwersja PDF do PowerPointa lub do mniejszego PDF
pl: Zapis każdej klatki wideo jako obrazów
pl: Szybsze kodowanie wideo na karcie graficznej
pl: Filee oddaje pamięć po konwersjach i mniej obciąża zasobnik
pl: Wybór, czy zamknięcie okna zostawia Filee w zasobniku, czy je zamyka
pl: Język polski
pl: Naprawiono niektóre pliki SVG, których nie dało się przekonwertować, i błąd w listach rozwijanych
-->

### New

- **PDF → PowerPoint** (issue #96). "PPTX (slides)" puts a picture of each PDF page on its own slide, at the page's
  size, with the page's text in the speaker notes. The slides look exactly like the PDF but aren't editable; PDF → DOCX
  is the editable route. It takes TIFF's place on the PDF donut when you never changed that donut.
- **Compress PDF** (issue #103). The new "Compress PDF" preset, and a *Compress* option on every PDF → PDF preset, make
  a PDF smaller while it stays a PDF: pictures shown larger than needed are scaled down (Smallest 72 dpi, Balanced
  150 dpi, High quality 300 dpi), photos are saved again as JPEG, and everything else is compressed losslessly. Text,
  fonts, links, bookmarks and forms stay. A PDF that can't be made smaller is left as it was, and the toast says so.
  With Ghostscript installed, *Also try Ghostscript* keeps the smaller of the two results.
- **Every frame of a video** (issue #63, by @pleguen). "Extract frames (PNG)" and "Extract frames (JPG)", or *Save
  every frame of a video* in a PNG or JPG preset, write each frame (or every Nth) into a folder next to the video. A
  video that would give more than 100,000 pictures or fill the disk is refused before it starts. Add the presets to a
  donut in Settings → Toolbar.
- **Hardware video encoding** (issue #100). *Use hardware acceleration (graphics chip)* in a video preset encodes
  H.264 and HEVC with NVENC, Quick Sync, AMF, VideoToolbox or VA-API: much faster and lighter on power, slightly larger
  at the same quality. Without a usable chip, the video is encoded as before. Off by default.
- **Closing the window** (issue #111). The first time you close the main window, Filee asks whether to keep running in
  the tray or quit, with "Don't ask again". Settings → General → "When I close the window" changes it later.
- **Request a format** (issue #117). When you bring files Filee can't read to the donut, or a conversion fails for
  that reason, *Request this format* opens a GitHub form with the extension filled in (only the extension, never a
  file name). Encrypted or copy-protected (DRM) files can't be converted, whatever their format.
- **Ubuntu 22.04** (issue #102). The Linux packages run on Ubuntu 22.04 and newer again, global gestures included.
- **Polish** (by @rafek1241). Filee speaks Polish, and picks it when Windows, macOS or Linux does.
- **Other file managers** (issue #124). Gestures set to "File managers and desktop" also start over Files, Directory
  Opus, Total Commander, XYplorer, OneCommander, Q-Dir and FreeCommander, not only Explorer.
- **calibre for e-book PDFs** (issue #127). With calibre installed and moved above the HWPX writer in Settings →
  Engines, EPUB, MOBI, AZW3 and other e-books become PDFs through calibre, much faster for long books.

### Improved

- **Memory** (issue #119). Half a minute after the last conversion Filee gives the memory back: Task Manager shows it
  at a few tens of MB in the tray instead of several hundred. Closing the main window releases it; it opens again where
  and on the page you left it.
- **Running as administrator** (issue #99). Explorer can't drop files on a Filee that runs as administrator or use its
  menu. Filee now notices it, says so on Home, and offers *Restart without administrator rights*. A second launch that
  can't reach the running Filee says why instead of quitting silently.

### Fixed

- SVGs with an unescaped "&" or HTML entities such as `&nbsp;` in their text (often from AI tools) failed with "An
  error occurred while parsing EntityName" (issue #120).
- Pressing Ctrl+Space twice in a dropdown, or Ctrl+clicking the selected item, showed an error (issue #107).
- Long e-books to PDF stopped at 95 % after two minutes (issue #127): the time limit now grows with the text, up to
  an hour.
- "Retry gestures" could leave gestures dead while Filee said they were running (by @leishifu666).
- calibre couldn't be downloaded on macOS and Linux: it now comes from calibre's own server.

## 1.11.0

<!-- update
level: recommended
ko: 지원 형식이 244가지로 늘었어요: 자막, JSON·YAML 같은 데이터, 3D 모델 등
ko: 그림을 SVG로 바꾸는 "벡터화"와 회전·반전 프리셋이 생겼어요
ko: 도넛 한 칸에 여러 프리셋을 묶어 두고 펼쳐서 고를 수 있어요
ko: HEVC·AV1 동영상, 무손실 오디오, 동영상 자막 추출을 지원해요
ko: 바탕화면 아이콘이 가끔 클릭되지 않던 문제를 고쳤어요
ko: HWP를 PDF로 바꿀 때 표 안의 표가 아래로 밀리던 문제를 고쳤어요
en: 244 formats now, including subtitles, data files (JSON, YAML…) and 3D models
en: "Trace to SVG" turns pictures into vectors, and new presets rotate and flip images
en: A donut slice can hold a group of presets that fans out
en: HEVC and AV1 video, lossless audio formats and subtitle extraction
en: Fixed desktop icons that sometimes stopped reacting to clicks
en: Fixed tables inside a table cell drawn too low in HWP → PDF
zh: 支持的格式增至 244 种，新增字幕、数据文件（JSON、YAML 等）和 3D 模型
zh: 新增"描摹为 SVG"可将图片转为矢量图，并新增旋转和翻转预设
zh: 圆环工具栏的一格可以放一组预设，展开后选择
zh: 支持 HEVC 和 AV1 视频、无损音频格式以及从视频提取字幕
zh: 修复了桌面图标有时点击无反应的问题
zh: 修复了 HWP 转 PDF 时表格内的表格位置偏下的问题
-->

### New

- **Subtitles.** A new category with its own donut: SRT, ASS, WebVTT, SAMI (SMI), LRC, TTML and MicroDVD convert into
  each other without any engine, and SSA and SCC are read. Korean SMI and SRT files saved in CP949 are detected and
  written as UTF-8. "Extract subtitles" on the video donut takes the first text subtitle track of an MKV, MP4, MOV or
  WebM out as SRT (needs FFmpeg).
- **Data files.** A new category for JSON, JSON Lines, YAML, TOML and XML, converting into each other and, when the data
  is a table, to and from CSV and Excel. Outlook `.msg` e-mails convert to EML, HTML, text or a ZIP of their
  attachments, and vCard contacts (also CP949 ones from old phones) to and from CSV.
- **3D models.** A new category for GLB, glTF, STL, OBJ, 3MF and PLY, converting into each other with colours,
  textures and materials where the format keeps them, and to a shaded PNG or JPG picture. Nothing to install.
- **Trace to SVG.** Two new image presets turn a picture into vector shapes: "Trace to SVG" in up to 64 colours and
  "Line art to SVG" in black for logos, signatures and scans. SVG drawings also convert to DXF and DWG for CAD.
- **Rotate and flip** (issue #71, by @SeoJCalive). Images can be turned left, right or 180° and mirrored, after the
  photo's own orientation, as a preset option and as ready-made presets.
- **Donut groups** (issue #74, by @SeoJCalive). A donut slice can hold up to six presets that fan out in an outer ring
  when you rest on it, drag outward or click it; the keyboard works too. Create one with "New group" in Settings →
  Toolbar. The ready-made "Rotate" and "Flip" groups are on the Presets page.
- **Video and audio.** Video presets can encode HEVC (H.265) or AV1 (MP4 HEVC is on the video donut), keeping 10-bit
  and HDR video. New audio targets WavPack, TTA, W64, E-AC3 and ALAC (in M4A), and APE, Musepack, TAK, DSD (DSF/DFF),
  DTS and Speex are read.
- **More formats.**
  - Images: APNG (animated PNG, without FFmpeg), QOI, DDS, PCX, CUR, XPM, XBM, WBMP, PAM, PFM, SGI, Sun Raster, MIFF
    and MNG; DICOM medical images, OpenEXR, Radiance HDR and Photo CD are read; Fujifilm `.hif` is read as HEIC.
  - Documents and text (with Pandoc): Org, AsciiDoc, Typst, MediaWiki, DocBook, Jupyter notebooks, Textile, man pages
    and OPML, and Markdown → PowerPoint slides.
  - With LibreOffice: ClarisWorks, MacWrite, T602, Pocket Word and flat OpenDocument files are read, OTT, OTS, OTP,
    FODT and XLT written, SVG → EMF/WMF and one PDF page → SVG.
  - E-books: KEPUB for Kobo readers, built in.
- **Sponsor.** "Sponsor" in the sidebar and the About page opens the ways to support Filee (GitHub Sponsors, Patreon,
  Ko-fi, PayPal, Fairy), and sponsors are thanked on the About page.

### Changed

- **Engines page.** LibreOffice's switches moved into a Settings window on its card, and engines are put in order by
  dragging their cards.
- **Shorter texts.** Long hints in the app are shorter and break after each sentence.

### Fixed

- **Desktop icons that stopped reacting to clicks.** After a conversion through the donut, a Ctrl+drag that brought no
  files (selecting icons on the desktop, dragging a folder) could leave Filee's invisible drag window over the desktop,
  catching clicks until Filee quit. A donut opened from Explorer's menu on Windows 10 also closes with Esc and clicks
  elsewhere again.
- **Tables inside a table cell in HWP → PDF** (issue #49). A table placed in a table cell was drawn too low, over the
  paragraph below it, when the file was HWP (HWPX was fine).
- **Korean e-mails after an Outlook message.** Converting an Outlook `.msg` first left later Korean (EUC-KR) e-mails of
  the same session garbled.

## 1.10.4

<!-- update
level: recommended
ko: 서명·도장·로고의 단색 배경을 투명하게 만드는 "배경 제거" 프리셋이 생겼어요
ko: 자동 변환 폴더에서 하위 폴더의 파일은 결과도 같은 하위 폴더에 저장돼요
ko: Filee가 켜지는 중에 연 파일이나 업데이트 요청이 사라지던 문제를 고쳤어요
ko: 보안 업데이트: PDF 처리에 쓰는 .NET 암호화 라이브러리를 최신 버전으로 바꿨어요
en: A "Remove background" preset makes the plain backdrop of signatures, stamps and logos transparent
en: Watch folders keep the subfolders of their files in the output folder
en: Files opened, or an update started, while Filee is still starting are no longer lost
en: Security update: the .NET cryptography library used for PDFs is updated
zh: 新增"去除背景"预设，可将签名、印章、标志的纯色背景变为透明
zh: 自动转换文件夹会在输出中保留文件所在的子文件夹
zh: 修复了 Filee 启动过程中打开的文件或更新请求丢失的问题
zh: 安全更新：处理 PDF 所用的 .NET 加密库已更新
-->

### New

- **Remove background** (issue #69, by @SeoJCalive). A new image option and built-in preset make a plain backdrop
  transparent: the paper behind a signature or stamp, the backdrop of a logo. Offline, with smooth edges and the ink
  colour kept, also on phone photos with uneven lighting. "Keep enclosed areas" keeps the inside of a logo. Formats
  without transparency (JPG) get the background colour instead. The preset is on the Presets page; add it to a donut
  in Settings → Toolbar.

### Changed

- **Watch folders keep subfolders** (issue #72, by @SeoJCalive). With "Include subfolders", files from
  `Inbox\2025\scans` now go to `converted\2025\scans` instead of all into `converted` (where files of the same name
  became `a (2).pdf`), the way originals are already moved. `filee watch` does the same.

### Fixed

- **Starting Filee again while it is still starting.** Files opened from the right-click menu or Send To, or the
  installer's request to close Filee for an update, were lost when Filee took more than a few seconds to start (a
  slow or busy computer). They now wait until Filee is ready.
- **Security update.** The .NET cryptography library PDFsharp uses (System.Security.Cryptography.Pkcs) is updated to
  10.0.13, which fixes two denial-of-service advisories (CVE-2026-84008, CVE-2026-70162).

## 1.10.3

<!-- update
level: recommended
ko: 엑셀에서 정한 페이지 나누기가 PDF에 반영돼요
ko: 중국어·일본어 등 여러 언어 문서를 PDF로 바꿀 때 그 언어의 글꼴을 써요
ko: 한글 문서의 보기 상자와 수식이 PDF에서 제대로 나와요
ko: Word·엑셀 → PDF를 LibreOffice로 변환하도록 고를 수 있어요
ko: 업데이트 알림에 중요도와 바뀐 내용이 나와요
en: Excel page breaks carry over to PDF
en: Chinese, Japanese and other languages get a font of their own in PDFs
en: Boxes and equations of 한글 documents come out right in PDFs
en: Word and Excel → PDF can go through LibreOffice
en: Update notices say how much an update matters and what it changes
zh: Excel 中设置的分页符会保留到 PDF 中
zh: 中文、日文等文档转为 PDF 时使用对应语言的字体
zh: 韩文 Hangul 文档中的框和公式在 PDF 中正确显示
zh: 可以选择用 LibreOffice 将 Word、Excel 转为 PDF
zh: 更新通知会显示重要程度和更新内容
-->

### New

- **Update notices say how much an update matters.** The card names the update required, recommended or optional and
  lists what it changes in one line each, in the app's language (for someone a few versions behind, every version in
  between). Optional updates no longer bring up the card, only the sidebar button; required ones show it every time
  Filee starts.
- **LibreOffice for Word and Excel → PDF** (issue #66). Settings → Engines → "When LibreOffice is installed" has two
  new switches, off by default: "Word documents → PDF" (DOCX, DOC, ODT, RTF, laid out as in Word, with Chinese and
  Japanese punctuation rules) and "Spreadsheets → PDF" (XLSX, XLS, ODS, CSV, with the workbook's print area and page
  setup).

### Fixed

- **Excel page breaks** (issue #67). XLSX → PDF starts a new page where a page break was set in Excel (Page Layout →
  Breaks), with frozen header rows repeated at the top. This works without LibreOffice.
- **Fonts for every language in PDFs** (issue #64). Markdown, text, HTML and other documents Filee turns into PDF used
  Korean fonts, so Chinese text mixed two fonts character by character. Chinese (Simplified or Traditional) and
  Japanese text now gets a Chinese or Japanese font already on the computer (e.g. Microsoft YaHei), and text in other
  scripts (Russian, Greek, Thai, Arabic, …) a font that has all its characters. Filee does not download or ship fonts.
- **한글 boxes and equations in PDFs** (issue #65). In HWP / HWPX → PDF:
  - Boxes inside a text box (the "보기" box of an exam paper) came out narrow, with their content clipped and pictures
    shrunk. They now have the size 한글 shows.
  - Equations written in 한글 2022 showed commands as text ("fCIRCf", "ASMALLINTERB", "lek", "rootx") and != or +-
    instead of ≠ and ±. They now show ∘, ∩, ⊂, ≤, √, ≠ and ±.
  - When the computer has no font with the equation symbols (∪, ∈, ⊂, …), Cambria Math, which comes with Windows,
    draws the equations.

## 1.10.2

### Fixed

- **One progress card per conversion** (issue #60). When a long conversion moved from the ring around the donut to
  the progress card in the bottom-right corner, the card appeared twice.
- **Blank PDF pages with variable fonts** (issue #61). A Word or 한글 document whose font is installed as a variable
  OpenType font with CFF2 outlines, such as Source Han Serif VF (思源宋体 VF), became a PDF without text. Such a font is
  now replaced by a similar font already on the computer (e.g. SimSun for Simplified Chinese serif text). Filee does
  not download or ship fonts.

## 1.10.1

### New

- **Long images: trim and split** (issue #50). Two options under "Stack the pages into one tall image" in the PDF
  part of a preset:
  - **Cut the blank space above and below each page.** The pages follow each other without wide white gaps; about
    4 mm stays around the content.
  - **Split into several images when the stack is too tall for the format.** JPG holds up to 65,500 px and WebP
    16,383 px. Instead of shrinking the long image to fit, Filee writes several (name_1, name_2, …), split between
    pages, at full size.
- **Resize to a width.** "Set the width" next to "Scale by percent" and "Limit the long edge" makes images, and long
  images, a given number of pixels wide (e.g. 800 or 1200). Smaller images are left as they are.

### Fixed

- Images taller or wider than a format holds (a long PNG → JPG, over 65,500 px) failed with "could not write the
  file". They are now scaled down to fit (issue #50).

## 1.10.0

### New

- **PDF → one long image** (issue #50). A multi-page PDF becomes a single tall image with the pages one under
  another, e.g. to post a whole document at once. Use **Long image** on the PDF donut (PNG), or tick "Stack the pages
  into one tall image" in any image preset. Pages of different widths are centred; a result taller than the format
  stores (JPG 65,500 px, WebP 16,383 px) or very large is scaled down to fit. TIFF and GIF keep one page per frame.
- **Photos → video in full colour.** HEIC, JPG, PNG, AVIF and other pictures → MP4, MOV or WEBM (with FFmpeg) used
  to pass through a GIF, which leaves 256 colours and bands skies and skin. They now go straight from a full-size PNG:
  a 5-second still video at the photo's own size, with its colours (Display P3 photos stay P3) and transparent areas
  in black. Only photos over about 36 megapixels (48 MP phone cameras) are scaled down, to the largest picture H.264
  and VP9 players decode. Animated GIF/WebP and PDF pages still become a moving video or a slideshow.
- **MOV ↔ MP4 without quality loss.** When the new format can hold the video and sound as they are, like an iPhone
  video (HEVC or H.264 with AAC) going from MOV to MP4, Filee now only rewraps them instead of re-encoding: nothing
  is lost, HDR and 10-bit colour stay, and it takes seconds. The same goes for MKV, WebM and TS. Choosing a smaller
  size (e.g. 720p), another audio bitrate or quality **Small** still re-encodes.
- **Save images as HEIC** (with FFmpeg). Any image Filee reads → HEIC, the format iPhones take photos in: about a
  quarter of a JPG's size at the same quality, stored in 512-pixel tiles like a phone photo, upright, with the colour
  profile and Exif kept. The **HEIC** preset is on the Presets page (quality 80); add it to a donut to use it.
  Transparent areas are filled with the preset's background colour.

## 1.9.0

### New

- **Engine updates.** When a Filee update brings a newer version of an engine you downloaded (FFmpeg, LibreOffice,
  Pandoc, Ghostscript, calibre), a card in the bottom-right corner says so once per version, and Settings → Engines
  shows "New version" with an **Update** button. Engines you never installed are left alone, and the card follows
  "Check for updates automatically".
- **When LibreOffice is installed** (Settings → Engines): presentations (PPTX, PPT, ODP) → PDF now go through
  LibreOffice, so slide backgrounds and shape positions come out as in PowerPoint; turn it off to use the built-in
  route. HWP·HWPX → PDF can go through LibreOffice too (off by default), for a document rhwp lays out wrong.

### Fixes

- **Update installed an older release.** A release found by an earlier check stayed the one Update downloaded, even
  after a newer one came out. Update now asks for the latest release first.
- **PPTX → PDF, HWPX, images: picture backgrounds were dropped** (issue #49). A slide whose background is a picture
  (Format Background → Picture) came out white, hiding white titles; the picture now covers the page.
- **HWP·HWPX → PDF: rhwp 0.8.7.** Among other layout fixes, the header table of two-column exam papers sits at the top
  of the page again instead of over the first questions (issue #51; another overlap in that file is reported to rhwp
  as edwardkim/rhwp#7826).

## 1.8.1

### New

- **Sponsor Filee.** Filee stays free; if it helps you, you can now support its development. **Sponsor** sits at the
  bottom of the navigation next to **GitHub**, above the version, and on the About page next to Star and Report. It
  opens Fairy when Filee is in Korean (Korean cards and easy-pay) and GitHub Sponsors in other languages.

## 1.8.0

### New

- **Failed files at a glance, and a retry.** When files of a conversion fail, Recent conversions on the Home page
  lists them with the reason (click "2 failed" to open the list; names and reasons can be selected and copied).
  **Retry** converts the files that failed again with the same settings and save location, even after the preset
  was changed or deleted. Files that are no longer there are left out. The progress card that pops up after a
  conversion has the same **Retry** button. A retried file from a watch folder is handled like the folder handles
  its files: when the folder moves originals to "originals", the original moves once it converts.
- **Watch folders: choose files and name them** (Settings → Watch folders → *More options*, all optional; empty
  fields change nothing):
  - *Files to convert*: patterns entered as tags. Typing `heic` adds `*.heic`, other text picks names that contain
    it, and `*` stands for any text, `?` for one character. Extensions are suggested while typing, and the card says
    how many files in the folder match. Other files in the folder are left alone.
  - *Names of converted files*: **Edit name rules** opens a window with the base name (typed, or built with buttons
    for the original name, date, time, number and preset name; empty keeps the preset's) and changes applied to it
    from top to bottom. Each change says what it does — replace text, remove text, add at the start or end, spaces
    to `_`, remove a copy number like "(2)", text in brackets, a leading number or symbols, all lowercase or
    uppercase — and asks only for the text it needs; a regular expression is there as the last, advanced kind.
    **Common replacements** on the left lists ready-made changes with an example of each; double-click one or press +
    to add it. The preview shows the name each file in the folder will get, and any name you type. Nothing changes
    until you save. The card shows the name in words ("[Original name]_scan") and the changes.
  - A **preview** on every watch folder shows a converted file as it will be saved (`IMG_0412.jpg →
    converted\Photo_0412.pdf`, using a file already in the folder when there is one), what happens when the name is
    taken and what happens to the original.
  - **Recent results** on every watch folder: how many files it converted and which failed, with the reason, and
    **Retry** right there. A file that converts on a retry or a later copy no longer counts as failed.

### Documentation

- docs/ENGINES.md said Filee never uses engines installed on the computer. It does, as the last choice after a copy
  you picked and Filee's own: that is how FFmpeg and Ghostscript are found on macOS. The order is now described.

## 1.7.2

### Fixes

- When the computer was busy (a screen recorder running, a slow graphics card), slices of the donut could stay lit
  after the pointer left them, pile up in the accent colour and fly apart as the donut closed. A late frame moved the
  highlight further than it should, and every following frame made it worse. The animations now stay steady however
  late the frames come. Turning on "Reduce animations" was the workaround until now.

## 1.7.1

### Fixes

- Moving the pointer from one slice of the donut to another no longer makes the slice it left flash in the accent
  colour as its highlight fades.
- After Filee sat unused for a long time, the donut could take seconds to appear or open without its animation. A
  frame the animation waited for could get lost; the donut now asks again and, if frames still don't come, shows
  itself fully open.
- With "Reduce animations" following Windows, a moment when Windows reported animations off (a remote session,
  waking from sleep) could switch them off in Filee until the setting was changed. Filee reads the Windows setting
  again whenever the donut or the main window opens.

## 1.7.0

### macOS and Linux (preview)

- Filee runs on macOS 14 or later (Apple silicon and Intel) and on Linux (x64 and ARM64). Download the package for
  your system from this release and run `install.sh` in it. These are previews: the macOS app isn't notarized yet,
  so macOS asks you to allow it once under System Settings → Privacy & Security.
- macOS: hold Option and drag files to open the donut. Filee asks for the Accessibility permission the gesture needs
  and starts it as soon as you switch Filee on. "Convert with Filee" is in Finder's right-click menu.
- Linux: the drag gesture works in an X11 session (on Ubuntu, "Ubuntu on Xorg" on the login screen). On Wayland, use
  the drop zone and the right-click action in Nautilus, Nemo, Thunar or Dolphin.
- FFmpeg and Ghostscript come from Homebrew on macOS and from your distribution's packages on Linux. Filee finds them
  by itself.

### New

- Search boxes above the profiles and the available presets (Donut toolbar) and above the preset list. A profile is
  also found by an extension it handles: type "png" to find the image donut.
- "Never trigger in these apps" (Shortcuts) holds the apps as tags. Type a name, with the running apps suggested, or
  pick one from the apps that have a window open.
- The update settings are on the About page now: the automatic check, Check now and the update button.
- The first-run engine choice starts with nothing ticked, so only what you pick is downloaded.

### Fixes

- On macOS and Linux, watch folders wait for a copy that pauses to finish instead of converting it half-written.

## 1.6.0

### New in the preset editor for audio

- Opus and the other lossy audio formats offer 32, 48 and 64 kbit/s as well, for speech and small files (#37).
- **Channels**: same as the source, mono or stereo, for every audio format except AMR (which is always mono).
- WAV gets a **sample rate** (8, 16, 22.05, 44.1 or 48 kHz, or the same as the source) and a **bit depth** (8, 16,
  24 or 32-bit, or 32-bit float). 16-bit stays the default.

### Fixes

- EPS and PS → PNG keep a transparent background where the drawing leaves the page empty, instead of white (#39).
  Ghostscript renders the PNG directly; JPG and other formats without transparency still get a white background.
- PDF → DOCX keeps rows laid out with tab stops, such as a numbered schedule with dates on the right ("1.  RFP
  Published   08/14/2026"): each row stays one paragraph with tabs at the PDF's positions, instead of the numbers,
  labels and dates coming out as separate paragraphs. Forms with a label and a value on each row come out the same
  way (#38).
- PDF → DOCX keeps the line breaks of address blocks and other short lines: "West Linn, Oregon 97068" no longer
  moves up onto the street line (#38). PDF → TXT has the tabs and line breaks too.

## 1.5.2

### Fixes

- Converting audio to Opus or Ogg Vorbis now keeps the album art. FFmpeg can't put a picture into those files, so
  Filee writes it the way they store pictures (a METADATA_BLOCK_PICTURE tag); title, artist and the other tags stay
  too. Matroska audio (MKA) gets the album art as a cover attachment.

## 1.5.1

### Fixes

- Sometimes, after Ctrl+drag opened the donut, the format under the dragged files didn't light up and dropping
  didn't pick it, until a while later. The donut's animation could wait forever for a frame that never came; it now
  starts again after a quarter of a second.
- Each drag over the donut writes one line to the log (`%APPDATA%\Filee\logs`), so if a donut ever ignores a drag
  again, the log shows whether the drag reached it.

## 1.5.0

### FFmpeg, calibre and the others you already have are used by themselves

- Filee now finds FFmpeg, calibre, Pandoc, Ghostscript and LibreOffice that are already on your PC, without asking
  you to download them: on the PATH (Scoop's shims included) or where their installers put them (LibreOffice,
  calibre and Ghostscript under Program Files). Settings → Engines shows "Found on this PC" and the folder.
- If that copy is older than the version Filee is tested with, Settings → Engines recommends an update. It keeps
  working; most conversions don't need the newest version.
- Order: a copy you chose with **Use my copy…**, then Filee's own download (if you installed it), then one found on
  the PC. **Install** is still there if you'd rather use Filee's tested copy. **Check again** searches again after
  you install something.

### One multi-page TIFF

- New option for TIFF presets: **Put every file into one multi-page TIFF**. Every image, every PDF page and every
  page of a TIFF becomes a page of one TIFF, in order, named after the first file. One PDF is enough: a 10-page PDF
  becomes one 10-page TIFF.
- Pages use the preset's compression and are marked as pages of a multi-page document, so older viewers (fax
  software, Microsoft Office Document Imaging) show them page by page. Transparent areas get the preset's background.

### Arranging the donut

- On the Donut toolbar page, dragging a preset (or a slice) over the donut opens a gap where it will land, with a
  see-through slice showing its name. The other slices slide aside, and a moved slice leaves its old place.

## 1.4.0

### Updates install themselves

- In an installed copy, **Update** (bottom of the menu, tray menu, the update notice, Settings → General) now
  downloads the new installer inside Filee, checks it against the release's SHA-256 file and runs it without the setup
  wizard. Setup closes Filee, updates it, keeps your settings and engines and starts Filee again. Windows asks for
  administrator rights once.
- The sidebar, tray menu, Settings → General and the notice show the download progress.
- If the download or the installer fails (no connection, a file that doesn't match its checksum, an installer
  that won't start), Filee tells you, and after OK it opens filee.sh so you can download the new version there.
- The portable copy still opens the release page: download the new ZIP and unpack it over the old folder.
- Updating **to** 1.4.0 from an older version still goes the old way. From 1.4.0 on, it's one click.

### Default save location

- Settings → General → **Default save location**: next to the original (as before), in a subfolder such as
  `converted`, or in one fixed folder.
- Every preset follows it unless you give the preset its own location (Presets → Output → Save to).
- Built-in presets, and your presets that saved next to the original, follow the default from now on. Since the
  default starts as "next to the original", nothing changes until you pick another one.

### Keep the original file dates for every conversion

- New switch in Settings → General: converted files get the created and modified dates of the original, with every
  preset (photos, videos, PDFs, archive conversions).
- Not when several files become one (merged PDF, several files packed into one ZIP): that file has no single original.
- The per-preset option from 1.3.1 stays, for keeping dates with some presets only.
- The `filee` command follows the default save location and this switch too.

### Use the engines you already have

- Settings → Engines → **Use my copy…** next to FFmpeg, calibre, Pandoc, Ghostscript and LibreOffice. Pick the
  program (`ffmpeg.exe`, `ebook-convert.exe`, `pandoc.exe`, `gswin64c.exe` or `soffice.exe`) and Filee uses it
  instead of downloading its own. **Stop using it** goes back.
- FFmpeg needs `ffprobe.exe` in the same folder (most builds have both). Picking a build's main folder finds its
  `bin` folder too.
- The `filee` command uses the same copies.

## 1.3.1

### Keep the original file dates

- Presets → Output → **Keep the original file dates**: converted files get the created and modified dates of the
  original, so converted photos still sort by when they were taken. On the command line: `--keep-dates`.

### Conversions that were there but hard to find

- New **HWP** preset (saved through HWPX). It is on the PDF, documents, HWP, spreadsheet, presentation, text and
  e-book donuts, so Word, PDF, Excel, PowerPoint, Markdown and EPUB files can be saved as `.hwp` directly.
- On the donuts now: PDF → Markdown and EPUB, Word → PNG, HWP → JPG and EPUB. These worked before through another
  format, but weren't on any donut.
- Existing donuts get the new entries once, unless a donut is full or already has them.

### Texts

- Plainer wording in English, Korean and Chinese.
- Fixed: the Korean shortcut button said "recording", and removing a watch folder read like deleting it in Chinese.

## 1.3.0

### The `filee` command line

- Setup can add the `filee` command to PATH. `filee convert` converts files, wildcards (`*.heic`) and folders with
  `--to <format>` or one of your presets; `filee watch` converts files that land in a folder; `filee formats` and
  `filee presets` list what's available.
- `--json` prints the result for scripts. Exit codes: 0 all converted, 1 some failed, 2 wrong arguments or a missing
  file, 3 nothing to convert. Guide: https://filee.sh/cli/

### Watch folders

- A new **Watch folders** page: files that land in a folder you choose are converted while Filee runs, once
  downloads and copies are complete. Keep the originals, or move them to an `originals` folder so the folder works
  like an inbox.

### History

- Settings → General: turn off the list of recent conversions, or clear it.

### Fixes

- Ctrl+drag stopped working after the Photos app had been opened, until Filee was restarted. The donut now stays on
  top of other windows.
