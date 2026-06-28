using System.Collections.Generic;
using System.IO;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// A single MSIX / AppX package to be provisioned into the offline image
    /// via DISM /Add-ProvisionedAppxPackage. Provisioned packages install for
    /// every user at first logon and are applied entirely offline during WIM
    /// servicing — no SetupComplete.cmd staging required (unlike VC++ / Office).
    /// </summary>
    public sealed class MsixPackage
    {
        /// <summary>Full path to the .msix / .msixbundle / .appx / .appxbundle.</summary>
        public string PackagePath { get; set; }

        /// <summary>
        /// Optional framework dependency packages (e.g. VCLibs, .NET, WinUI).
        /// Most non-trivial MSIX apps need at least one, or DISM fails with
        /// 0x80073CF3 "dependency not found".
        /// </summary>
        public List<string> Dependencies { get; set; } = new List<string>();

        /// <summary>Optional offline license (.xml) for Store-licensed packages.</summary>
        public string LicensePath { get; set; }

        /// <summary>
        /// When true (default), pass /SkipLicense — correct for sideloaded / LOB
        /// packages. Set false and supply LicensePath for offline-licensed Store apps.
        /// </summary>
        public bool SkipLicense { get; set; } = true;

        /// <summary>File name shown in the picker list.</summary>
        public string DisplayName
        {
            get
            {
                return string.IsNullOrWhiteSpace(PackagePath)
                    ? "(no file)"
                    : Path.GetFileName(PackagePath);
            }
        }
    }
}
