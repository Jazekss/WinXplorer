using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinXplorer.Interop;
using WinXplorer.Services;

namespace WinXplorer.Views
{
    /// <summary>
    /// Settings › System check: what WinXplorer uses from Windows, checked live on this PC – a green tick or what
    /// to add (with a button to the right Settings / Store page). Answers "it plays elsewhere but not here".
    /// </summary>
    public partial class SettingsView
    {
        private void BuildSystem()
        {
            _page.Children.Add(Dim(Loc.T("SysIntro")).With(t => t.Margin = new Thickness(0, 0, 0, 6)));
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            // a Store package: installed, or a button to its page
            void Pkg(string glyph, string title, string desc, params FileTypes.StorePackage[] any)
            {
                bool ok = any.Any(FileTypes.Installed);
                Check(glyph, title, desc, ok, false, any[0].Paid ? any[0].GetText : Loc.T("GetCodec"), () => FileTypes.OpenStore(any[0].Id));
            }
            void Optional() => FileOps.OpenUrl("ms-settings:optionalfeatures");

            Header(Loc.T("SysWindows"));
            var (product, edition, build) = WindowsInfo();
            bool nEdition = edition != null && (edition.EndsWith("N") || edition.EndsWith("NN"));
            Check("", product + (build != null ? "  ·  " + Loc.T("SysBuild") + " " + build : ""), nEdition ? Loc.T("SysEditionN") : Loc.T("SysWindowsOk"), !nEdition, true, null, null);

            Header(Loc.T("SysMedia"));
            bool mf = File.Exists(Path.Combine(sys, "mfplat.dll"));
            Check("", "Media Foundation", mf ? Loc.T("SysMfOk") : Loc.T("MediaNoFeaturePack"), mf, true, Loc.T("OpenOptionalFeatures"), Optional);
            bool wmp = FileTypes.MediaPlayerAvailable();
            Check("", "Windows Media Player Legacy", wmp ? Loc.T("SysWmpOk") : Loc.T("MediaNoWmp"), wmp, true, Loc.T("OpenOptionalFeatures"), Optional);
            Pkg("", "HEVC Video Extensions (H.265)", Loc.T("SysHevc"), FileTypes.PkgHevcPaid, FileTypes.PkgHevc);
            Pkg("", "AV1 Video Extension", Loc.T("SysAv1"), FileTypes.PkgAv1);
            Pkg("", "Web Media Extensions", Loc.T("SysWebMedia"), FileTypes.PkgWebMedia);
            Pkg("", "VP9 Video Extensions", Loc.T("SysVp9"), FileTypes.PkgVp9);
            Pkg("", "MPEG-2 Video Extension", Loc.T("SysMpeg2"), FileTypes.PkgMpeg2);

            Header(Loc.T("SysPictures"));
            bool heif = NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "libheif.dll"), out var h);
            if (heif) NativeLibrary.Free(h);
            Check("", "HEIC / HEIF / AVIF", heif ? Loc.T("SysHeifOk") : Loc.T("SysHeifMissing"), heif, true, null, null);
            Pkg("", "WebP Image Extension", Loc.T("SysWebp"), FileTypes.PkgWebp);
            Pkg("", "Raw Image Extension", Loc.T("SysRaw"), FileTypes.PkgRaw);

            Header(Loc.T("SysDocuments"));
            Check("", "PDF", Loc.T("SysPdfOk"), true, true, null, null);
            bool pdfHandler = PreviewHandlerHost.HandlerFor(".pdf") != null;
            Check("", Loc.T("SysPdfPages"), pdfHandler ? Loc.T("SysPdfPagesOk") : Loc.T("SysPdfPagesMissing"), pdfHandler, false, null, null);
            bool word = PreviewHandlerHost.HandlerFor(".docx") != null, excel = PreviewHandlerHost.HandlerFor(".xlsx") != null;
            Check("", "Word / Excel / PowerPoint", word && excel ? Loc.T("SysOfficeOk") : Loc.T("SysOfficeMissing"), true, false, null, null);

            Header(Loc.T("SysIntegration"));
            Check("", Loc.T("DefaultFM"), DefaultFileManager.IsActive() ? Loc.T("SysOn") : Loc.T("SysOff"), DefaultFileManager.IsActive(), false, null, null);
        }

        /// <summary>One check: icon, name, explanation; on the right ✓ / ⚠ (required) / – (optional) and an optional fix button.</summary>
        private void Check(string glyph, string title, string desc, bool ok, bool required, string fixText, Action fix)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!ok && fix != null) right.Children.Add(Btn(fixText, fix));
            var badge = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
            if (ok)
            {
                t.Text = "✓  " + Loc.T("SysOk");
                badge.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x33, 0x10, 0x89, 0x3E));
                t.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0xA0, 0x5A));
            }
            else if (required)
            {
                t.Text = "⚠  " + Loc.T("SysMissing");
                badge.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x33, 0xE8, 0x11, 0x23));
                t.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x45, 0x50));
            }
            else
            {
                t.Text = Loc.T("SysOptional");
                badge.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                t.SetResourceReference(TextBlock.ForegroundProperty, "FgDimBrush");
            }
            badge.Child = t;
            right.Children.Add(badge);
            Card(glyph, title, desc, right);
        }

        private static (string product, string edition, string build) WindowsInfo()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                var product = k?.GetValue("ProductName") as string ?? "Windows";
                var build = k?.GetValue("CurrentBuild") as string;
                // the registry still says "Windows 10" on Windows 11
                if (int.TryParse(build, out var b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
                var display = k?.GetValue("DisplayVersion") as string;
                return (product + (display != null ? " " + display : ""), k?.GetValue("EditionID") as string, build);
            }
            catch { return ("Windows", null, null); }
        }
    }
}
