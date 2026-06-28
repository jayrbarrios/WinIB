using System;
using System.Collections.Generic;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator
{
    /// <summary>
    /// One shared place the wizard pages read/write, so Integrate can see what
    /// Image and Drivers selected. Pages commit on navigation; Integrate reads on show.
    /// </summary>
    public sealed class BuildSession
    {
        public static readonly BuildSession Current = new BuildSession();
        private BuildSession() { }

        // --- Image page ---
        public bool IsoMode = true;                                   // true = ISO, false = offline WIM/ESD
        public string SourcePath = "";
        public List<WimImageInfo> Editions = new List<WimImageInfo>(); // ticked editions

        // --- Drivers page ---
        public List<DriverPack> OnlinePacks = new List<DriverPack>();  // selected Dell online packs
        public List<string> LocalPaths = new List<string>();           // local folders / .zip / .cab

        // --- Integrate page ---
        public string OutputIso = "";
        public string WorkingFolder = "";

        // --- Settings page ---
        public DebloatOptions Debloat = new DebloatOptions();
        public List<MsixPackage> MsixPackages = new List<MsixPackage>();
        public ProvisioningOptions Provision = new ProvisioningOptions();

        // Set true when a build completes successfully; "Start a new build" uses this to know
        // whether to clear the previous selections.
        public static bool BuiltSinceReset = false;

        // Raised when a build starts (true) / ends (false) so the shell can lock down navigation.
        public static event Action<bool> BuildingChanged;
        public static void NotifyBuilding(bool building)
        {
            var h = BuildingChanged;
            if (h != null) h(building);
        }

        // Clear every selection back to defaults so the next build starts from a clean slate.
        public void Reset()
        {
            IsoMode = true;
            SourcePath = "";
            Editions = new List<WimImageInfo>();
            OnlinePacks = new List<DriverPack>();
            LocalPaths = new List<string>();
            OutputIso = "";
            WorkingFolder = "";
            Debloat = new DebloatOptions();
            MsixPackages = new List<MsixPackage>();
            Provision = new ProvisioningOptions();
        }

        public bool HasImage { get { return !string.IsNullOrWhiteSpace(SourcePath); } }
        public bool HasEditions { get { return Editions != null && Editions.Count > 0; } }
        public bool HasDrivers
        {
            get
            {
                return (OnlinePacks != null && OnlinePacks.Count > 0)
                    || (LocalPaths != null && LocalPaths.Count > 0);
            }
        }
    }
}
