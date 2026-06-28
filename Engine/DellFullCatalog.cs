using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Reads Dell's comprehensive Driver Pack Catalog (the Dell Command | Deploy catalog) and returns
    /// one <see cref="DriverPack"/> per system driver pack. Unlike the Family Driver Packs KB page, this
    /// covers the full Latitude / OptiPlex / Precision / Tablet back-catalog - including older models
    /// such as the Latitude 5420 and 7560.
    ///
    /// Dell ships it as DriverPackCatalog.cab containing DriverPackCatalog.xml:
    ///   DriverPackManifest (baseLocation, version)
    ///     > DriverPackage (path, dellVersion, type)
    ///         > SupportedOperatingSystems > OperatingSystem (osCode, osArch)
    ///         > SupportedSystems > Brand (Display) > Model (systemID, Display)
    /// The download URL is "https://" + baseLocation + "/" + path. Packs are .cab, which the engine's
    /// ExpandPack already extracts. CAB handling mirrors HpCatalog (expand.exe -D to list, -F: to pull
    /// the member); element/attribute lookups use LocalName so a namespace won't break parsing.
    /// </summary>
    public static class DellFullCatalog
    {
        public const string DefaultCatalogUrl = "https://downloads.dell.com/catalog/DriverPackCatalog.cab";

        public static async Task<List<DriverPack>> FetchAsync(string url, string osFilter, CancellationToken ct)
        {
            string baseName = "winidi_dellcat_" + Guid.NewGuid().ToString("N");
            string cabPath = Path.Combine(Path.GetTempPath(), baseName + ".cab");
            string outDir = Path.Combine(Path.GetTempPath(), baseName);
            Directory.CreateDirectory(outDir);
            try
            {
                long size = 0;
                var head = new byte[4];
                using (var http = DellCatalog.CreateClient(TimeSpan.FromSeconds(180)))
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    var bytes = await resp.Content.ReadAsByteArrayAsync();
                    File.WriteAllBytes(cabPath, bytes);
                    size = bytes.Length;
                    Array.Copy(bytes, head, Math.Min(4, bytes.Length));
                }
                ct.ThrowIfCancellationRequested();

                bool isCab = size >= 4 && head[0] == 0x4D && head[1] == 0x53 && head[2] == 0x43 && head[3] == 0x46;
                if (!isCab)
                    throw new Exception("not a cab (" + size + " bytes, starts '"
                        + System.Text.Encoding.ASCII.GetString(head) + "')");

                ExpandCab(cabPath, outDir);

                // expand can mis-name its output; read whatever landed, skip a cab copy, parse the rest.
                foreach (var f in Directory.GetFiles(outDir))
                {
                    var h = new byte[4];
                    try { using (var fs = File.OpenRead(f)) fs.Read(h, 0, 4); } catch { continue; }
                    if (h[0] == 0x4D && h[1] == 0x53 && h[2] == 0x43 && h[3] == 0x46) continue; // cab copy
                    try { return ParseDoc(XDocument.Load(f), osFilter); }
                    catch { /* not the XML - try next */ }
                }
                throw new Exception("cab expanded but no XML found.");
            }
            finally
            {
                try { File.Delete(cabPath); } catch { }
                try { Directory.Delete(outDir, true); } catch { }
            }
        }

        public static List<DriverPack> Parse(string xml, string osFilter)
        {
            if (string.IsNullOrWhiteSpace(xml)) return new List<DriverPack>();
            return ParseDoc(XDocument.Parse(xml), osFilter);
        }

        public static List<DriverPack> ParseDoc(XDocument doc, string osFilter)
        {
            var packs = new List<DriverPack>();
            if (doc == null || doc.Root == null) return packs;

            string baseLoc = Attr(doc.Root, "baseLocation").Trim().TrimEnd('/');
            if (baseLoc.Length == 0) baseLoc = "downloads.dell.com";

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dp in doc.Descendants().Where(e => e.Name.LocalName == "DriverPackage"))
            {
                string path = Attr(dp, "path");
                if (path.Length == 0) continue;

                // System packs only - skip WinPE packs.
                string type = Attr(dp, "type");
                string pathLow = path.ToLowerInvariant();
                if (type.IndexOf("winpe", StringComparison.OrdinalIgnoreCase) >= 0 || pathLow.Contains("winpe")) continue;

                // OS + architecture from SupportedOperatingSystems (x64 client OS only).
                string osNorm = "";
                foreach (var os in dp.Descendants().Where(e => e.Name.LocalName == "OperatingSystem"))
                {
                    string arch = (Attr(os, "osArch") + " " + Attr(os, "osCode")).ToLowerInvariant();
                    if (arch.Contains("arm") || arch.Contains("x86") || arch.Contains("32bit")) continue;
                    string blob = (Attr(os, "osCode") + " " + Child(os, "Display")).ToLowerInvariant();
                    if (blob.Contains("11")) { osNorm = "Win11"; break; }
                    if (blob.Contains("10") && osNorm.Length == 0) osNorm = "Win10";
                }
                if (osNorm.Length == 0) continue;
                if (!string.IsNullOrEmpty(osFilter) &&
                    !string.Equals(osNorm, osFilter, StringComparison.OrdinalIgnoreCase)) continue;

                // Models + System IDs this pack covers.
                var models = new List<string>();
                var sysIds = new List<string>();
                foreach (var brand in dp.Descendants().Where(e => e.Name.LocalName == "Brand"))
                {
                    string brandName = Child(brand, "Display");
                    foreach (var model in brand.Descendants().Where(e => e.Name.LocalName == "Model"))
                    {
                        string md = Child(model, "Display");
                        if (md.Length == 0) md = Attr(model, "name");
                        string sid = Attr(model, "systemID");
                        if (sid.Length == 0) sid = Attr(model, "systemId");
                        string name = md;
                        if (brandName.Length > 0 && md.IndexOf(brandName, StringComparison.OrdinalIgnoreCase) < 0)
                            name = (brandName + " " + md).Trim();
                        if (name.Length > 0) models.Add(name);
                        if (sid.Length > 0 && !sysIds.Contains(sid)) sysIds.Add(sid);
                    }
                }

                // Fallback: some entries list Model nodes without a Brand wrapper.
                if (models.Count == 0)
                {
                    foreach (var model in dp.Descendants().Where(e => e.Name.LocalName == "Model"))
                    {
                        string md = Child(model, "Display");
                        if (md.Length == 0) md = Attr(model, "name");
                        string sid = Attr(model, "systemID");
                        if (sid.Length == 0) sid = Attr(model, "systemId");
                        if (md.Length > 0) models.Add(md);
                        if (sid.Length > 0 && !sysIds.Contains(sid)) sysIds.Add(sid);
                    }
                }

                string url = "https://" + baseLoc + "/" + path.Replace('\\', '/').TrimStart('/');
                if (!seen.Add(url)) continue;

                string rev = Attr(dp, "dellVersion");
                if (rev.Length == 0) rev = Attr(dp, "vendorVersion");

                string first = models.Count > 0 ? models[0] : "(Dell driver pack)";
                string label = first
                    + (models.Count > 1 ? "  (+" + (models.Count - 1) + " more)" : "")
                    + (sysIds.Count > 0 ? "  [" + string.Join("/", sysIds.Take(6)) + "]" : "")
                    + "  \u2013  " + osNorm;
                if (label.Length > 90) label = label.Substring(0, 90).Trim();

                packs.Add(new DriverPack
                {
                    Vendor = "Dell",
                    OS = osNorm,
                    Family = sysIds.Count > 0 ? string.Join("/", sysIds) : Norm(first),
                    Revision = rev,
                    Label = label,
                    Source = "full catalog",
                    SystemIds = sysIds,
                    FileName = FileNameFromUrl(url),
                    Url = url
                });
            }

            return packs.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---- helpers ----
        private static readonly Regex NonAlnum = new Regex("[^a-z0-9]", RegexOptions.Compiled);
        private static string Norm(string s) { return s == null ? "" : NonAlnum.Replace(s.ToLowerInvariant(), ""); }

        private static string Attr(XElement e, string name)
        {
            if (e == null) return "";
            var a = e.Attributes().FirstOrDefault(x => string.Equals(x.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            return a != null ? (a.Value ?? "").Trim() : "";
        }

        private static string Child(XElement e, string localName)
        {
            if (e == null) return "";
            var c = e.Elements().FirstOrDefault(x => x.Name.LocalName == localName);
            return c != null ? (c.Value ?? "").Trim() : "";
        }

        private static string FileNameFromUrl(string url)
        {
            try
            {
                string u = url.Split('?', '#')[0];
                int slash = u.LastIndexOf('/');
                string f = slash >= 0 ? u.Substring(slash + 1) : u;
                return f.Length > 0 ? f : "dell_driverpack.cab";
            }
            catch { return "dell_driverpack.cab"; }
        }

        private static void ExpandCab(string cab, string outDir)
        {
            string list = RunExpand("-D \"" + cab + "\"");
            var m = Regex.Match(list, @"[^\s\\/:*?""<>|]+\.xml", RegexOptions.IgnoreCase);
            if (m.Success) RunExpand("\"" + cab + "\" -F:" + m.Value + " \"" + outDir + "\"");
            else RunExpand("\"" + cab + "\" -F:*.* \"" + outDir + "\"");
        }

        private static string RunExpand(string args)
        {
            var psi = new ProcessStartInfo("expand.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit(120000);
                return (o + " " + e).Replace("\r", " ").Replace("\n", " ").Trim();
            }
        }
    }
}
