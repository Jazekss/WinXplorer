using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinXplorer.Services
{
    public enum PreviewKind { None, Image, Svg, Video, Audio, Text }

    public static class FileTypes
    {
        // Decoded via Windows Imaging Component; WebP/HEIC/AVIF/RAW work when the free Microsoft Store codecs are present
        // (HEIC = Samsung/iPhone photos, SRW = Samsung RAW). Anything else falls back to the shell thumbnail.
        public static readonly HashSet<string> Image = Set(
            ".jpg .jpeg .jpe .jfif .png .apng .gif .bmp .dib .tif .tiff .ico .cur .wdp .jxr .hdp .webp .heic .heif .hif .avif .jxl " +
            ".dng .cr2 .cr3 .crw .nef .nrw .arw .srf .sr2 .orf .rw2 .raf .pef .srw .3fr .kdc .mrw .erf .x3f .psd .psb .tga .dds .exr .hdr .ai .ait");

        /// <summary>Design files: the viewer shows them (Space), but double-click opens them in their own program.</summary>
        public static readonly HashSet<string> Design = Set(".psd .psb .ai .ait");

        /// <summary>Thumbnails of these look like plain pictures: a small type icon in the corner tells them apart.</summary>
        public static readonly HashSet<string> Badged = Set(".psd .psb .ai .ait .eps .indd .idml .pdf .svg .svgz");

        /// <summary>Archives WinXplorer opens like folders.</summary>
        public static readonly HashSet<string> Archive = Set(".zip .7z .rar .tar .gz .tgz .bz2 .tbz2 .xz .txz .zst .lz .cab .jar .apk .nupkg .vsix .whl .epub .cbz .cbr");

        /// <summary>Disc / disk images: mounted as a drive (Windows or DAEMON Tools, Alcohol…), not browsed like archives.</summary>
        public static readonly HashSet<string> DiskImage = Set(".iso .img .vhd .vhdx .mdf .mds .nrg .cue .ccd .isz .b5t .b6t .cdi .bwt .dmg");

        /// <summary>Programs: show their details, never their bytes.</summary>
        public static readonly HashSet<string> Executable = Set(".exe .dll .sys .ocx .cpl .scr .com .efi .drv .mui .ax .winmd");

        // binary formats that may look like text in their first bytes
        private static readonly HashSet<string> NotText = Set(".ai .ait .eps .ps .pdf .indd .idml .psd .psb .swf .fla .sketch .fig .xd .blend .fbx .obj .stl .ttf .otf .woff .woff2");

        public static readonly HashSet<string> Svg = Set(".svg .svgz");

        public static readonly HashSet<string> Video = Set(".mp4 .m4v .mov .wmv .avi .mkv .webm .mpg .mpeg .m2ts .mts .ts .3gp .3g2 .asf .flv");

        public static readonly HashSet<string> Audio = Set(".mp3 .wav .wma .m4a .aac .flac .ogg .oga .opus .aiff .aif .mid .midi .ac3 .amr");

        public static readonly HashSet<string> Text = Set(
            ".txt .log .md .markdown .rst .csv .tsv .json .jsonc .json5 .xml .xaml .axaml .html .htm .xhtml .css .scss .sass .less " +
            ".js .mjs .cjs .jsx .ts .tsx .vue .svelte .astro .cs .csx .vb .fs .fsx .fsi .c .h .cpp .cc .cxx .hpp .hh .hxx .ino .m .mm " +
            ".java .kt .kts .scala .groovy .gradle .go .rs .zig .nim .swift .dart .py .pyw .pyi .rb .php .pl .pm .lua .r .jl .ex .exs .erl .hs .clj .cljs .elm .ml " +
            ".sh .bash .zsh .fish .ps1 .psm1 .psd1 .bat .cmd .vbs .ahk .sql .graphql .gql .proto .ini .cfg .conf .config .toml .yaml .yml .env .properties .prefs " +
            ".csproj .vbproj .fsproj .vcxproj .props .targets .sln .slnx .nuspec .resx .manifest .editorconfig .gitignore .gitattributes .gitmodules .dockerignore .npmrc .nvmrc " +
            ".lock .tf .tfvars .hcl .cmake .mk .make .asm .s .glsl .hlsl .shader .wgsl .tex .bib .srt .vtt .ass .nfo .diff .patch .reg .inf .iss .svgx .lst .lua .gd .cfm");

        public static readonly HashSet<string> TextNames = new(StringComparer.OrdinalIgnoreCase)
            { "dockerfile", "makefile", "license", "licence", "readme", "changelog", "authors", "copying", "procfile", "gemfile", "rakefile", "vagrantfile", "jenkinsfile", "cmakelists.txt", ".bashrc", ".zshrc", ".profile" };

        private static HashSet<string> Set(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

        public static PreviewKind Kind(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (Svg.Contains(ext)) return PreviewKind.Svg;
            if (Image.Contains(ext)) return PreviewKind.Image;
            if (Video.Contains(ext)) return PreviewKind.Video;
            if (Audio.Contains(ext)) return PreviewKind.Audio;
            if (Text.Contains(ext) || TextNames.Contains(Path.GetFileName(path))) return PreviewKind.Text;
            return PreviewKind.None;
        }

        public static bool MayBeText(string path)
        {
            var ext = Path.GetExtension(path);
            return !NotText.Contains(ext) && !Archive.Contains(ext) && !Executable.Contains(ext) && !DiskImage.Contains(ext);
        }

        /// <summary>A Microsoft Store package Windows needs for a format: its name, Store id and package name.</summary>
        public sealed record StorePackage(string Name, string Id, string Package, bool Paid = false)
        {
            /// <summary>Button text: "Get “AV1 Video Extension” (Microsoft Store)".</summary>
            public string GetText => Loc.F(Paid ? "StoreGetPaid" : "StoreGet", Name);
        }

        public static readonly StorePackage
            PkgHeif = new("HEIF Image Extension", "9PMMSR1CGPWG", "Microsoft.HEIFImageExtension"),
            // the free HEVC package is only given to some PCs (by their maker); everybody else gets the one that costs about 1 €
            PkgHevc = new("HEVC Video Extensions from Device Manufacturer", "9N4WGH0Z6VHQ", "Microsoft.HEVCVideoExtension"),
            PkgHevcPaid = new("HEVC Video Extensions", "9NMZLZ57R3T7", "Microsoft.HEVCVideoExtension", true),
            PkgAv1 = new("AV1 Video Extension", "9MVZQVXJBQ9V", "Microsoft.AV1VideoExtension"),
            PkgVp9 = new("VP9 Video Extensions", "9N4D0MSMP0PT", "Microsoft.VP9VideoExtensions"),
            PkgMpeg2 = new("MPEG-2 Video Extension", "9N95Q1ZZPMH4", "Microsoft.MPEG2VideoExtension"),
            PkgWebMedia = new("Web Media Extensions", "9N5TDP8VCMHS", "Microsoft.WebMediaExtensions"),
            PkgWebp = new("WebP Image Extension", "9PG2DK419DRG", "Microsoft.WebpImageExtension"),
            PkgRaw = new("Raw Image Extension", "9NCTDW2W1BH8", "Microsoft.RawImageExtension"),
            PkgJxl = new("JPEG XL Image Extension", "9MZPRTH5C0TB", "Microsoft.JPEG-XLImageExtension");

        /// <summary>Is it installed for this user? (read fresh every time: it may have just been added)</summary>
        public static bool Installed(StorePackage p)
        {
            if (AppState.Test("WINXPLORER_NOCODECS") != null) return false;   // tests: a PC without any
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                return k != null && k.GetSubKeyNames().Any(n => n.StartsWith(p.Package, StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        /// <summary>Store packages this PC lacks for a picture that couldn't be shown; empty when none would help.</summary>
        public static List<StorePackage> MissingForImage(string path) => (Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".heic" or ".heif" or ".hif" => new[] { PkgHeif, PkgHevc, PkgHevcPaid },
            ".avif" => new[] { PkgHeif, PkgAv1 },
            ".webp" => new[] { PkgWebp },
            ".jxl" => new[] { PkgJxl },
            ".dng" or ".cr2" or ".cr3" or ".crw" or ".nef" or ".nrw" or ".arw" or ".srf" or ".sr2" or ".orf" or ".rw2" or ".raf" or ".pef" or ".srw"
                or ".3fr" or ".kdc" or ".mrw" or ".erf" or ".x3f" => new[] { PkgRaw },
            _ => Array.Empty<StorePackage>(),
        }).Where(p => !Installed(p)).ToList();

        /// <summary>
        /// Store packages this PC lacks for a video or sound that doesn't play (or plays without its picture): looks for the
        /// codec's tag in the file, then goes by the kind of file. Empty when no package would help.
        /// </summary>
        public static List<StorePackage> MissingForMedia(string path)
        {
            var need = new List<StorePackage>();
            void Need(params StorePackage[] ps) { foreach (var p in ps) if (!need.Contains(p)) need.Add(p); }
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                const int chunk = 4 << 20;
                foreach (var start in new[] { 0L, Math.Max(0, fs.Length - chunk) })
                {
                    fs.Position = start;
                    var buf = new byte[(int)Math.Min(chunk, fs.Length - start)];
                    int n = fs.ReadAtLeast(buf, buf.Length, false);
                    var text = System.Text.Encoding.Latin1.GetString(buf, 0, n);
                    bool Has(params string[] tags) => tags.Any(t => text.Contains(t, StringComparison.Ordinal));
                    if (Has("hvc1", "hev1", "V_MPEGH/ISO/HEVC")) Need(PkgHevc, PkgHevcPaid);
                    else if (Has("av01", "V_AV1")) Need(PkgAv1);
                    else if (Has("vp09", "V_VP9")) Need(PkgVp9);
                    else if (Has("mpg2", "V_MPEG2")) Need(PkgMpeg2);
                    if (need.Count > 0) break;
                }
            }
            catch { }
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".webm" or ".ogg" or ".oga" or ".opus": Need(PkgWebMedia); break;   // VP8, Theora, Vorbis, Opus
                case ".mpg" or ".mpeg" or ".m2ts" or ".mts" or ".ts" when need.Count == 0: Need(PkgMpeg2); break;
            }
            return need.Where(p => !Installed(p)).ToList();
        }

        private static bool? _wmp;

        /// <summary>
        /// Can Windows Media Player's engine be created? WPF plays all video and audio through it; when
        /// "Windows Media Player Legacy" is removed, nothing plays in WinXplorer (other players don't need it).
        /// </summary>
        public static bool MediaPlayerAvailable()
        {
            if (_wmp is bool b) return b;
            try
            {
                var t = Type.GetTypeFromCLSID(new Guid("6BF52A52-394A-11d3-B153-00C04F79FAA6"));
                var o = t == null ? null : Activator.CreateInstance(t);
                if (o != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(o);
                _wmp = o != null;
            }
            catch { _wmp = false; }
            return _wmp.Value;
        }

        public static void OpenStore(string productId)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-windows-store://pdp/?ProductId=" + productId) { UseShellExecute = true }); } catch { }
        }

        public static bool IsViewableImage(string path)
        {
            var k = Kind(path);
            return k == PreviewKind.Image || k == PreviewKind.Svg;
        }

        /// <summary>Unknown extension: treat as text if the first bytes contain no NUL characters.</summary>
        public static bool LooksLikeText(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 8 * 1024 * 1024) return false;
                var buf = new byte[Math.Min(8192, (int)fs.Length)];
                int n = fs.Read(buf, 0, buf.Length);
                if (n >= 2 && (buf[0] == 0xFF && buf[1] == 0xFE || buf[0] == 0xFE && buf[1] == 0xFF)) return true; // UTF-16 BOM
                for (int i = 0; i < n; i++) if (buf[i] == 0) return false;
                return true;
            }
            catch { return false; }
        }
    }
}
