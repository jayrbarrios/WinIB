using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Reads Lenovo's public SCCM/MDT driver-pack catalog (catalogv2.xml) and
    /// returns one <see cref="DriverPack"/> per &lt;SCCM&gt; entry.
    ///
    /// Schema (confirmed from Lenovo's live catalog):
    ///   &lt;Model name="ThinkPad P14s Gen 5 Type 21G2 21G3"&gt;
    ///     &lt;Types&gt;&lt;Type&gt;21G3&lt;/Type&gt;&lt;Type&gt;21G2&lt;/Type&gt;&lt;/Types&gt;
    ///     &lt;SCCM os="win11" version="24H2" date="..."&gt;https://.../...sccm....exe&lt;/SCCM&gt;
    ///     &lt;SCCM os="win11" version="24H2" date="..."&gt;https://.../...nvidia....exe&lt;/SCCM&gt;
    ///   &lt;/Model&gt;
    ///
    /// NOTE: Lenovo lists BOTH a full "_sccm_" pack and a GPU-only "nvidia" pack
    /// for some models/OS, and the NVIDIA-only one is often dated newer. We keep
    /// both rows but tag each ("full SCCM" / "NVIDIA only") so the user picks the
    /// right one. Element lookups use LocalName so a default XML namespace, if any,
    /// won't break parsing. This downloader fetches the pack only; the user extracts
    /// it (Lenovo packs are self-extracting .exe) and points Local-drive at the folder.
    /// </summary>
    public static class LenovoCatalog
    {
        public const string DefaultCatalogUrl = "https://download.lenovo.com/cdrt/td/catalogv2.xml";

        public static async Task<List<DriverPack>> FetchAsync(string url, string osFilter, CancellationToken ct)
        {
            string xml;
            using (var http = DellCatalog.CreateClient(TimeSpan.FromSeconds(120)))
                xml = await http.GetStringAsync(url);
            ct.ThrowIfCancellationRequested();
            return Parse(xml, osFilter);
        }

        /// <summary>Parse the catalog XML. <paramref name="osFilter"/> is "Win11" / "Win10" / null (all).</summary>
        public static List<DriverPack> Parse(string xml, string osFilter)
        {
            var packs = new List<DriverPack>();
            if (string.IsNullOrWhiteSpace(xml)) return packs;

            var doc = XDocument.Parse(xml);

            foreach (var model in doc.Descendants().Where(e => e.Name.LocalName == "Model"))
            {
                string name = ((string)model.Attribute("name") ?? "").Trim();
                if (name.Length == 0) name = "(unnamed model)";

                var typesEl = model.Elements().FirstOrDefault(e => e.Name.LocalName == "Types");
                var types = (typesEl == null
                        ? Enumerable.Empty<XElement>()
                        : typesEl.Elements().Where(e => e.Name.LocalName == "Type"))
                    .Select(t => (t.Value ?? "").Trim())
                    .Where(s => s.Length > 0)
                    .Distinct()
                    .ToList();
                string typeStr = string.Join("/", types);

                foreach (var sccm in model.Elements().Where(e => e.Name.LocalName == "SCCM"))
                {
                    string os = ((string)sccm.Attribute("os") ?? "").Trim().ToLowerInvariant();
                    string ver = ((string)sccm.Attribute("version") ?? "").Trim();
                    string link = (sccm.Value ?? "").Trim();
                    if (link.Length == 0) continue;

                    string osNorm = os.Contains("11") ? "Win11" : os.Contains("10") ? "Win10" : (os.Length > 0 ? os : "Win11");
                    if (!string.IsNullOrEmpty(osFilter) &&
                        !string.Equals(osNorm, osFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string file = FileNameFromUrl(link);
                    bool nvidia = file.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0
                               || link.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0;
                    string tag = nvidia ? "NVIDIA only" : "full SCCM";

                    string label = name
                        + (typeStr.Length > 0 ? "  (" + typeStr + ")" : "")
                        + "  \u2013  " + osNorm + (ver.Length > 0 ? " " + ver : "")
                        + "  [" + tag + "]";

                    packs.Add(new DriverPack
                    {
                        Vendor = "Lenovo",
                        OS = osNorm,
                        Family = typeStr,
                        Revision = tag,
                        FeatureUpdates = ver,
                        Label = label,
                        FileName = file,
                        Url = link
                    });
                }
            }

            // Tidy ordering: by label (full SCCM sorts before NVIDIA-only for the same model/OS).
            return packs.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string FileNameFromUrl(string url)
        {
            try
            {
                string u = url.Split('?', '#')[0];
                int slash = u.LastIndexOf('/');
                string f = slash >= 0 ? u.Substring(slash + 1) : u;
                return f.Length > 0 ? f : "lenovo_driverpack.exe";
            }
            catch { return "lenovo_driverpack.exe"; }
        }
    }
}
