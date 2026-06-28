using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator
{
    // Saves / restores the whole build configuration to a JSON template file so a setup can be
    // reused for a future build. System.Text.Json ships in the .NET runtime (no NuGet package).
    public static class BuildTemplate
    {
        public const string Extension = ".wibtemplate";

        // What gets written to disk. Mirrors the reusable parts of BuildSession.
        private sealed class Dto
        {
            public string AppVersion { get; set; }
            public DateTime SavedUtc { get; set; }
            public bool IsoMode { get; set; }
            public string SourcePath { get; set; }
            public List<WimImageInfo> Editions { get; set; }
            public List<DriverPack> OnlinePacks { get; set; }
            public List<string> LocalPaths { get; set; }
            public string OutputIso { get; set; }
            public string WorkingFolder { get; set; }
            public DebloatOptions Debloat { get; set; }
            public List<MsixPackage> MsixPackages { get; set; }
            public ProvisioningOptions Provision { get; set; }
        }

        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            IncludeFields = true,   // several option classes use public fields, not properties
            WriteIndented = true
        };

        public static void Save(string path)
        {
            var s = BuildSession.Current;
            var dto = new Dto
            {
                AppVersion = "1.1",
                SavedUtc = DateTime.UtcNow,
                IsoMode = s.IsoMode,
                SourcePath = s.SourcePath,
                Editions = s.Editions ?? new List<WimImageInfo>(),
                OnlinePacks = s.OnlinePacks ?? new List<DriverPack>(),
                LocalPaths = s.LocalPaths ?? new List<string>(),
                OutputIso = s.OutputIso,
                WorkingFolder = s.WorkingFolder,
                Debloat = s.Debloat ?? new DebloatOptions(),
                MsixPackages = s.MsixPackages ?? new List<MsixPackage>(),
                Provision = s.Provision ?? new ProvisioningOptions()
            };
            File.WriteAllText(path, JsonSerializer.Serialize(dto, Opts));
        }

        // Reads a template into BuildSession.Current. The caller is responsible for refreshing the
        // wizard views afterwards (they hold their own UI state and re-commit it on navigation).
        public static void Load(string path)
        {
            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(path), Opts);
            if (dto == null) throw new Exception("The template file is empty or unreadable.");

            var s = BuildSession.Current;
            s.IsoMode = dto.IsoMode;
            s.SourcePath = dto.SourcePath ?? "";
            s.Editions = dto.Editions ?? new List<WimImageInfo>();
            s.OnlinePacks = dto.OnlinePacks ?? new List<DriverPack>();
            s.LocalPaths = dto.LocalPaths ?? new List<string>();
            s.OutputIso = dto.OutputIso ?? "";
            s.WorkingFolder = dto.WorkingFolder ?? "";
            s.Debloat = dto.Debloat ?? new DebloatOptions();
            s.MsixPackages = dto.MsixPackages ?? new List<MsixPackage>();
            s.Provision = dto.Provision ?? new ProvisioningOptions();
        }
    }
}
