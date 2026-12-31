# Supported formats in QuickLook

QuickLook chooses a built-in viewer by filename, extension or file contents. When no dedicated viewer matches, QuickLook can still show plain text or basic file and folder information. [Community plugins](https://github.com/QL-Win/QuickLook/wiki/Available-Plugins) add more formats.

- [Text and code](#text-and-code-files) · [Scripts and configuration](#scripts-and-configuration) · [Data and databases](#data-and-databases)
- [Documents and web pages](#documents-and-web-pages) · [Images](#image-files) · [Diagrams and 3D models](#diagrams-and-3d-models) · [Design thumbnails](#design-thumbnails)
- [Audio and video](#audio-and-video) · [Fonts](#font-files) · [Archives](#archive-files) · [Applications and packages](#applications-and-packages)
- [Certificates and signatures](#certificates-and-signatures) · [Binaries and system files](#binaries-and-system-files)

## Text and code files

TextViewer shows plain text (`.txt` and other files detected as text) and Rich Text Format (`.rtf`). Syntax highlighting is available for source files up to 512 KiB. Larger files open without highlighting, with up to 5 MiB of text shown.

### Programming languages

| Language | Extensions and filenames |
| --- | --- |
| ActionScript | `.as`, `.mx` |
| Ada | `.ada`, `.ads`, `.adb` |
| ANTLR grammars | `.g`, `.g3`, `.g4` |
| Assembly | `.asm` |
| Boo | `.boo` |
| C and C++ | `.c`, `.h`, `.cc`, `.cpp`, `.cxx`, `.hpp`, `.hxx` |
| C# | `.cs` |
| Ceylon | `.ceylon` |
| ChucK | `.ck` |
| Clojure | `.clj` |
| Coco/R attributed grammar | `.atg` |
| CoffeeScript | `.coffee`, `.litcoffee` |
| Cool | `.cl` |
| CSS, SCSS, Less and Sass | `.css`, `.scss`, `.less`, `.sass` |
| CUDA, HIP and Arduino (C++ highlighting) | `.cu`, `.cuh`, `.hip`, `.ino` |
| D | `.d` |
| Dart | `.dart` |
| Delphi | `.dpr` |
| Eiffel | `.e` |
| Elixir | `.ex`, `.exs` |
| Erlang | `.erl`, `.hrl` |
| F# | `.fs`, `.fsi`, `.fsx`, `.fsscript` |
| Falcon | `.fal` |
| Fantom | `.fan` |
| Fortran | `.f90`, `.f95`, `.f03` |
| GDScript | `.gd` |
| Go | `.go` |
| GraphQL | `.graphql`, `.gql`, `.gqls` |
| Groovy | `.groovy` |
| Gui4Cli | `.gui`, `.gc` |
| Haskell | `.hs`, `.lhs` |
| Haxe | `.hx` |
| HLSL | `.hlsl`, `.fx` |
| Icon | `.icn` |
| ILYC | `.ilc` |
| Io | `.io` |
| Java | `.java`, `.jav` |
| JavaScript and JSX | `.js`, `.jsx`, `.mjs`, `.cjs`, `.es6`, `.pac` |
| Julia | `.jl` |
| Just BASIC | `.bas` |
| KiXtart | `.kix` |
| Kotlin | `.kt`, `.kts` |
| Kusto Query Language | `.kql` |
| Lean | `.lean`, `.hlean` |
| Lisp | `.lisp`, `.lsp` |
| Lua | `.lua` |
| Moji | `.moji` |
| Nemerle | `.n` |
| Nim | `.nim` |
| Objective-C | `.m` |
| Objective-C++ | `.mm` |
| OCaml | `.ml`, `.mli` |
| ParaSail | `.psi`, `.psl` |
| Pascal | `.pas` |
| Perl | `.pm`, `.pod`, `.t`, `.psgi` |
| Perl or Prolog (shared extension) | `.pl` |
| PHP | `.php`, `.php3`, `.php4`, `.php5`, `.hh`, `.phtml`, `.ctp` |
| Pike | `.pike` |
| Prolog | `.pro`, `.prolog` |
| PromQL | `.promql` |
| Protocol Buffers | `.proto` |
| PureScript | `.purs` |
| Python, Cython and VapourSynth | `.py`, `.pyw`, `.pyx`, `.pyi`, `.vpy` |
| QML | `.qml` |
| R | `.r` |
| Rattle | `.rt` |
| Razor and Blazor | `.cshtml`, `.razor` |
| Rexx | `.rex` |
| Rhai | `.rhai` |
| Ruby | `.rb` |
| Rust | `.rs` |
| Scala | `.scala`, `.sc` |
| Scheme | `.scm`, `.ss` |
| Solidity | `.sol` |
| Spike | `.spk` |
| SQF | `.sqf`, `.sqs` |
| SQL and DSQL | `.sql`, `.dsql` |
| Svelte | `.svelte` |
| Swift | `.swift` |
| Tcl | `.tcl` |
| Thrift | `.thrift` |
| TypeScript, TSX and UTS | `.ts`, `.tsx`, `.uts` |
| Vala | `.vala` |
| VB.NET | `.vb` |
| Verilog | `.v`, `.vh` |
| VHDL | `.vhd`, `.vhdl` |
| Volt | `.volt` |
| Vue and nvue | `.vue`, `.nvue` |
| X10 | `.x10` |
| XC | `.xc` |
| Xtend | `.xtend` |
| Zig | `.zig` |

### Scripts and configuration

| Format | Extensions and filenames |
| --- | --- |
| AutoHotkey | `.ahk` |
| Batch | `.bat`, `.cmd`, `.dos` |
| PowerShell | `.ps1`, `.psd1`, `.psm1` |
| Shell scripts | `.sh`, `.csh`, `.fish`, `.nu` |
| Shell startup files | `.bashrc`, `.bash_profile`, `.bash_login`, `.profile`, `.bash_logout`, `.zshrc`, `.zprofile`, `.zlogin`, `.zlogout`, `.dashrc`, `.kshrc`, `.mkshrc`, `.ashrc`, `.shrc` |
| VBScript | `.vbs` |
| CMake | `.cmake`, `CMakeLists.txt` |
| Docker (shell highlighting) | `Dockerfile` |
| Make | `Makefile`, `.makefile`, `.mk`, `.mak` |
| Inno Setup | `.iss`, `.isl` |
| NSIS | `.nsi`, `.nsh` |
| Visual Studio solutions and deployment projects | `.sln`, `.vdproj` |
| Windows registry and resource scripts | `.reg`, `.rc` |
| Configuration | `.cfg`, `.conf` |
| Environment variables | `.env` |
| Git and Cursor | `.gitattributes`, `.gitignore`, `.cursorignore`, `.gitconfig`, `.gitmodules` |
| Hosts file | `hosts`, `.hosts` |
| INI and related settings | `.ini`, `.inf`, `.cnf`, `.wer`, `.dof`, `.toml`, `.editorconfig` |
| Java properties | `.properties` |
| HTTP requests | `.http`, `.rest` |
| Log files | `.log` |
| Diff and patch files | `.diff`, `.patch`, `.rej` |

With [format detection](OPTIONS.md#useformatdetector) enabled, TextViewer recognizes special names such as `CMakeLists.txt`, `Dockerfile`, `Makefile` and `hosts`. It can also identify extensionless shell scripts by their shebang and detect JSON or XML by content.

Both themes highlight `.diff` files. Only the dark theme also highlights `.patch` and `.rej`. Files such as `.env.local`, `.env.development`, `.env.production`, `.env.test` and `.env.example` may open as plain text because TextViewer looks up the final extension.

## Data and databases

| Format | Extensions and filenames |
| --- | --- |
| Delimited tables (table or text preview) | `.csv`, `.tsv`, `.psv` |
| JSON, JSON with comments and JSON-LD | `.json`, `.jsonc`, `.jsonld` |
| JSON Lines | `.jsonl`, `.ndjson` |
| ISON | `.ison` |
| YAML and related configuration | `.yaml`, `.yml`, `.clang-format`, `.rviz` |
| .NET binary resources (decoded as properties) | `.resources` |
| XML, schemas and transforms | `.xml`, `.xsl`, `.xslt`, `.xsd`, `.xfrm` |
| Project and build files (XML) | `.proj`, `.csproj`, `.vbproj`, `.ilproj`, `.booproj`, `.slnx`, `.props`, `.targets`, `.build`, `.user`, `.resx`, `.config`, `.manifest`, `.addin` |
| XAML and XML layouts | `.xaml`, `.axaml`, `.axml`, `.ascx` |
| WiX source, includes and localization | `.wxs`, `.wxi`, `.wxl` |
| Other XML-based files | `.syn`, `.lang`, `.xshd`, `.xpt`, `.xft`, `.map`, `.wsdl`, `.disco`, `.atom`, `.bpmn`, `.cpt`, `.csl`, `.dotsettings` |
| SQLite and LiteDB databases | `.sqlite`, `.sqlite3`, `.db`, `.db3`, `.sdb`, `.litedb`, `.lite` |

The database viewer checks the file header to distinguish SQLite from LiteDB. For an unrecognized header on `.sqlite`, `.sqlite3`, `.db`, `.db3` or `.sdb`, it can prompt for an encrypted SQLite database password.

## Documents and web pages

| Format | Extensions and filenames |
| --- | --- |
| PDF | `.pdf` |
| Markdown | `.md`, `.markdown`, `.mkd`, `.mdwn`, `.mdown`, `.mdtxt`, `.mdtext` |
| MDX, Cursor rules and API Blueprint | `.mdx`, `.mdc`, `.apib` |
| Quarto and R Markdown | `.qmd`, `.rmd`, `.rmarkdown` |
| MultiMarkdown or Mermaid, detected by content | `.mmd` |
| AsciiDoc | `.adoc`, `.asciidoc`, `.asc`, `.ad` |
| reStructuredText | `.rst`, `.restructuredtext` |
| Jupyter notebooks | `.ipynb` |
| roff manual pages (source highlighting) | `.ms`, `.man`, `.roff`, `.tmac`, `.me`, `.troff` |
| HTML and MHTML web archives | `.html`, `.htm`, `.mht`, `.mhtml` |
| Other HTML source highlighting | `.xhtml`, `.shtml`, `.shtm`, `.xht`, `.hta` |
| Internet shortcuts (HTTP and HTTPS) | `.url` |
| Compiled HTML Help | `.chm` |
| Email messages, including Outlook and Thunderbird | `.eml`, `.msg`, `.wdseml` |

QuickLook also recognizes PDF files by their `%PDF` header. Web-based previews such as Markdown and HTML use the Microsoft Edge WebView2 Runtime.

### Office files

These previews require a registered Windows preview handler for the file type.

| Format | Extensions and filenames |
| --- | --- |
| Word and OpenDocument Text | `.doc`, `.docx`, `.docm`, `.odt` |
| Excel and OpenDocument Spreadsheet | `.xls`, `.xlsx`, `.xlsm`, `.xlsb`, `.ods` |
| PowerPoint and OpenDocument Presentation | `.ppt`, `.pptx`, `.odp` |
| Visio | `.vsd`, `.vsdx` |

## Image files

| Format | Extensions and filenames |
| --- | --- |
| JPEG | `.jpg`, `.jpeg`, `.jfif` |
| JPEG 2000 and Motion JPEG 2000 | `.jp2`, `.j2k`, `.jpf`, `.jpx`, `.jpm`, `.mj2` |
| JPEG XL and JPEG XR | `.jxl`, `.jxr`, `.wdp` |
| PNG and animated PNG | `.png`, `.apng` |
| GIF, WebP and AVIF | `.gif`, `.webp`, `.avif` |
| HEIF and HEIC | `.heif`, `.heic` |
| Bitmap and TIFF | `.bmp`, `.tif`, `.tiff` |
| SVG and compressed SVG | `.svg`, `.svgz` |
| Windows metafiles | `.emf`, `.wmf` |
| Windows and macOS icons | `.ico`, `.icon`, `.icns` |
| Greenfish Icon Editor Pro | `.gfie`, `.gfi` |
| Static and animated cursors | `.cur`, `.ani` |
| Adobe Photoshop, GIMP and Clip Studio Paint | `.psd`, `.psb`, `.xcf`, `.clip` |
| OpenEXR and HDR | `.exr`, `.hdr` |
| DirectDraw Surface and Targa | `.dds`, `.tga` |
| Portable anymap | `.pbm`, `.pgm`, `.pnm`, `.ppm` |
| X11 bitmap and pixmap | `.xbm`, `.xpm` |
| PCX, Magick Image File Format and Quite OK Image | `.pcx`, `.miff`, `.qoi` |
| DICOM image preview | `.dcm`, `.dicom` |
| Lottie animations, including detected Lottie JSON | `.lottie`, `.lottie.json`, `.json` |
| SVGA animations and Telegram animated stickers | `.svga`, `.tgs` |

QuickLook can identify extensionless PNG, JPEG, GIF, BMP and WebP images by their file headers.

### Camera raw files

| Format or camera family | Extensions and filenames |
| --- | --- |
| Canon | `.cr2`, `.cr3`, `.crw` |
| Fujifilm | `.raf` |
| Kodak | `.dcr`, `.dcs`, `.drf`, `.k25`, `.kdc` |
| Minolta | `.mdc`, `.mrw` |
| Nikon | `.nef`, `.nrw` |
| Olympus | `.orf` |
| Panasonic and Leica | `.rw2`, `.rwl` |
| Pentax | `.pef`, `.ptx` |
| Phase One and Capture One | `.cap`, `.iiq`, `.eip` |
| Sony | `.arw`, `.sr2`, `.srf` |
| Digital Negative | `.dng` |
| Hasselblad, Mamiya and Leaf | `.fff`, `.mef`, `.mos` |
| Casio, Epson, Samsung and Sigma | `.bay`, `.erf`, `.srw`, `.x3f` |
| Other raw formats | `.ari`, `.obm`, `.pxn`, `.r3d`, `.raw`, `.rwz` |

QuickLook checks the contents of `.mdc` files to distinguish text-based Cursor rules from binary images.

## Diagrams and 3D models

| Format | Extensions and filenames |
| --- | --- |
| Graphviz | `.gv`, `.dot` |
| PlantUML diagrams | `.pu`, `.puml`, `.plantuml`, `.wsd`, `.iuml` |
| PlantUML source highlighting only | `.uml` |
| Mermaid diagrams | `.mermaid`, `.mmd` |
| draw.io | `.drawio`, `.dio` |
| Excalidraw | `.excalidraw` |
| SOLIDWORKS drawing sheets (WebView2) | `.slddrw` |
| Wavefront OBJ, STL and PLY | `.obj`, `.stl`, `.ply` |
| 3D Studio and LightWave objects | `.3ds`, `.lwo` |
| FBX, 3D Manufacturing Format and COLLADA | `.fbx`, `.3mf`, `.dae` |
| glTF and binary glTF | `.gltf`, `.glb` |
| Point Cloud Data (PointXYZ only) | `.pcd` |

PlantUML rendering sends the diagram source to `plantuml.com` with your consent. QuickLook checks the first ten lines of `.obj` files for Wavefront syntax. Blender files (`.blend`) go to the default model importer and may fail to render.

## Design thumbnails

| Format | Extensions and filenames |
| --- | --- |
| CorelDRAW | `.cdr` |
| Figma and Pixso | `.fig`, `.pip`, `.pix` |
| Krita and Paint.NET | `.kra`, `.pdn` |
| PhotoLine | `.pld` |
| Sketch and Adobe XD | `.sketch`, `.xd` |
| XMind mind maps | `.xmind` |
| DesignCraft | `.designcraft`, `.dcdoc` |
| FigCraft, PhotoCraft and TextureCraft | `.figcraft`, `.pcraft`, `.tcraft` |
| VectorCraft documents and templates | `.vectorcraft`, `.drawcraft`, `.vctemplate` |

PhotoLine documents need an embedded JPEG or PNG preview. Craft documents and templates need an embedded preview.

## Audio and video

QuickLook uses MediaInfo to detect audio and video streams. Playback depends on the container and codecs. The **More** menu can open a separate MediaInfo window.

| Media | Common examples |
| --- | --- |
| Video | `.mp4`, `.mkv`, `.avi`, `.mov`, `.wmv`, `.flv`, `.webm` |
| Audio | `.mp3`, `.flac`, `.wav`, `.aac`, `.ogg`, `.m4a` |

### Raw YUV

VideoViewer opens a single raw `.yuv` frame as a still image. Longer sequences support playback, seeking and frame stepping. Select the format readout to adjust the current preview.

| Layout | 8-bit formats | Higher bit depths |
| --- | --- | --- |
| Planar | `yuv420p` (I420), `yv12`, `yuv422p`, `yuv444p` | Append `10`, `12` or `16` to the three `yuv…p` names |
| Grayscale (4:0:0) | `gray` | `gray10`, `gray12`, `gray16` |
| Semi-planar 4:2:0 | `nv12`, `nv21` | `p010`, `p012`, `p016` |
| Semi-planar 4:2:2 | `nv16`, `nv61` | `p210`, `p212`, `p216` |
| Semi-planar 4:4:4 | `nv24`, `nv42` | `p410`, `p412`, `p416` |
| Packed 4:2:2 | `yuyv422` (YUYV, YUY2), `uyvy422` (UYVY), `yvyu422`, `vyuy422` | `y210`, `y212`, `y216` |
| Packed 4:4:4 | `ayuv`, `vuya` | `xv30`, `xv36`, `xv48`, `ayuv64` |

Use `le` or `be` for higher bit depths, e.g. `yuv422p12be` or `p010le`. An omitted byte order defaults to little-endian. Planar 10/12-bit samples use the low bits of a 16-bit word. P010/P012 and their 4:2:2 and 4:4:4 equivalents use the high bits.

Raw frames carry no header. For reliable playback include parameters in the filename, e.g. `clip_1920x1080_nv21_29.97fps.yuv` or `clip_1920x1080_p010le_stride4096-4096_bt2020_full.yuv`. QuickLook estimates missing dimensions and layout from common sizes and pixel samples. Chroma order, bit depth and padding can be ambiguous. Confirm the settings if prompted or if colors look wrong.

Leave **Bytes per row** empty for tight rows. For padded data enter the pitches in bytes in storage order, e.g. `2048,1024,1024` for I420. A single pitch scales the chroma pitches proportionally. The limit is 256 MiB per frame, 8192 per side and 8192 × 4320 pixels in total.

Defaults are 30 fps and BT.709 limited range. BT.601, BT.2020 non-constant luminance and full range are selectable. Preview outputs opaque 8-bit RGB, ignores alpha and does not perform HDR tone mapping.

### Playlists, subtitles and lyrics

| Format | Extensions and filenames |
| --- | --- |
| M3U playlist text | `.m3u`, `.m3u8` |
| SubRip, SubStation Alpha and Advanced SubStation Alpha text | `.srt`, `.ssa`, `.ass` |
| Lyrics and decoded karaoke lyrics | `.lrc`, `.krc` |

Text-based `.sub` files can open as plain text.

## Font files

| Format | Extensions and filenames |
| --- | --- |
| TrueType and TrueType collections | `.ttf`, `.ttc` |
| OpenType | `.otf` |
| Web Open Font Format | `.woff`, `.woff2` |

## Archive files

| Format | Extensions and filenames |
| --- | --- |
| ZIP, 7-Zip and RAR | `.zip`, `.7z`, `.rar` |
| TAR and compressed TAR | `.tar`, `.tgz`, `.tar.gz`, `.tar.bz2`, `.tar.xz` |
| Gzip, bzip2, Lzip and XZ | `.gz`, `.bz2`, `.lz`, `.xz` |
| Comic book archives | `.cb7`, `.cbr`, `.cbt`, `.cbz` |
| Electron archives | `.asar` |
| Chrome and Visual Studio extensions | `.crx`, `.vsix` |
| Java archives | `.jar` |
| NuGet packages and symbol packages | `.nupkg`, `.snupkg` |
| Python wheels, eggs and zip applications | `.whl`, `.egg`, `.pyz` |
| Compound File Binary and QQ emoticon packages | `.cfb`, `.eif` |
| Chromium resource packages (version 5) | `.pak` |
| macOS Finder metadata | `.DS_Store` |
| Windows thumbnail databases (compound files) | `Thumbs.db` |
| BitTorrent metadata | `.torrent` |

## Applications and packages

| Format | Extensions and filenames |
| --- | --- |
| Android packages and app bundles | `.apk`, `.apk.1`, `.aab` |
| HarmonyOS packages | `.hap`, `.hap.1` |
| Windows AppX and MSIX packages and bundles | `.appx`, `.appxbundle`, `.msix`, `.msixbundle` |
| Windows Installer packages and patches | `.msi`, `.msp` |
| macOS disk images and iOS apps | `.dmg`, `.ipa` |
| Debian packages and debug symbols | `.deb`, `.ddeb` |
| AppImage and RPM packages | `.appimage`, `.rpm` |
| UniApp widgets and updates | `.wgt`, `.wgtu` |
| QuickLook plugin installer | `.qlplugin` |

NuGet packages also support a package information preview.

## Certificates and signatures

| Format | Extensions and filenames |
| --- | --- |
| X.509 certificates | `.cer`, `.crt`, `.pem` |
| PKCS #7 signatures | `.p7s`, `.pkcs7` |
| PKCS #12 certificate stores | `.p12`, `.pfx` |
| Apple provisioning profiles | `.mobileprovision` |
| Certificate signing requests | `.certSigningRequest` |

The certificate viewer shows certificate details when it can decode the file. Otherwise, it may show the raw bytes in hexadecimal.

## Binaries and system files

### Executables and libraries

| Format | Extensions and filenames |
| --- | --- |
| Windows executables and libraries | `.exe`, `.dll`, `.bpl`, `.mz` |
| Drivers and system components | `.sys`, `.drv`, `.vxd`, `.efi` |
| ActiveX controls, DirectShow filters and type libraries | `.ocx`, `.ax`, `.tlb` |
| Control Panel items and screen savers | `.cpl`, `.scr` |
| Windows resources and Windows Runtime metadata | `.mui`, `.mun`, `.winmd` |
| ELF executables and object files | `.elf`, `.axf`, `.bin`, `.o`, `.out`, `.prx`, `.puff` |
| ELF kernel modules and shared libraries | `.ko`, `.mod`, `.so` |
| Mach-O dynamic libraries | `.dylib` |
| U-Boot images | `.uimage`, `uImage` |

QuickLook checks headers for extensionless ELF and Mach-O binaries and recognizes versioned ELF libraries such as `libfoo.so.1.2`.

### Diagnostics and shell items

| Format | Extensions and filenames |
| --- | --- |
| Binary and hexadecimal preview | `.bin`, `.hex` |
| Windows Prefetch | `.pf` |
| Windows minidumps (identified by the `MDMP` signature) | `.dmp`, `.dump`, `.mdmp`, `.hdmp`, `.minidump` |
| Windows shortcuts (preview the resolved target) | `.lnk` |

QuickLook also shows information for Windows shell items identified by a CLSID in the form `::{GUID}`.
