using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AvatarTransmute
{
    internal enum PreviewVrmMethod
    {
        Auto = -1,
        Original = 0,
        UniVrm = 1,
        ThreeVrm = 2
    }

    /// <summary>
    /// Single place to flip each VRM preview implementation on as it lands. Until a method is
    /// implemented the settings page shows it as "coming soon" and it cannot be selected.
    /// </summary>
    internal static class PreviewVrmImplementation
    {
        internal const bool Original = false;
        internal const bool UniVrm = true;
        internal const bool ThreeVrm = false;

        internal static bool IsImplemented(PreviewVrmMethod method)
        {
            switch (method)
            {
                case PreviewVrmMethod.Original: return Original;
                case PreviewVrmMethod.UniVrm: return UniVrm;
                case PreviewVrmMethod.ThreeVrm: return ThreeVrm;
                default: return false;
            }
        }

        internal static PreviewVrmMethod ResolveDefault(UniVrmAvailability availability)
        {
            if (UniVrm && availability != null && availability.UniVrmAvailable)
                return PreviewVrmMethod.UniVrm;
            return PreviewVrmMethod.Original;
        }

        /// <summary>
        /// Separates the saved preference from the method that is actually used. P1 can only
        /// render through UniVRM; when that is unavailable the actual preview is the existing
        /// simplified one, even though the saved preference may still say UniVRM (or Auto).
        /// </summary>
        internal static PreviewVrmEffectiveMethod ResolveEffective(PreviewVrmMethod requested,
            UniVrmAvailability availability)
        {
            var desired = requested == PreviewVrmMethod.Auto
                ? ResolveDefault(availability)
                : requested;
            string noticeKey = null;
            if (desired == PreviewVrmMethod.UniVrm &&
                (availability == null || !availability.UniVrmAvailable))
            {
                desired = PreviewVrmMethod.Original;
                noticeKey = "preview_vrm_unavailable";
            }
            if (!IsImplemented(desired)) desired = PreviewVrmMethod.Original;
            bool legacy = desired == PreviewVrmMethod.Original &&
                !IsImplemented(PreviewVrmMethod.Original);
            return new PreviewVrmEffectiveMethod(requested, desired, legacy, noticeKey);
        }
    }

    /// <summary>Saved preference versus the method that is actually in effect.</summary>
    internal sealed class PreviewVrmEffectiveMethod
    {
        internal PreviewVrmMethod Requested { get; }
        internal PreviewVrmMethod Effective { get; }
        internal bool UsesLegacyPreview { get; }
        internal string NoticeKey { get; }

        internal PreviewVrmEffectiveMethod(PreviewVrmMethod requested, PreviewVrmMethod effective,
            bool usesLegacyPreview, string noticeKey)
        {
            Requested = requested;
            Effective = effective;
            UsesLegacyPreview = usesLegacyPreview;
            NoticeKey = noticeKey;
        }
    }

    /// <summary>One reflected UniVRM type and the assembly/package that supplied it.</summary>
    internal sealed class UniVrmTypeInfo
    {
        internal string TypeName { get; }
        internal string AssemblyName { get; }
        internal string AssemblyVersion { get; }
        internal string PackageName { get; }
        internal string PackageVersion { get; }
        internal bool FromVrmcPackage { get; }

        internal string DisplayVersion =>
            !string.IsNullOrEmpty(PackageVersion) ? PackageVersion : AssemblyVersion;

        internal string AssemblyDescription =>
            string.IsNullOrEmpty(PackageName) ? AssemblyName : PackageName + " " + DisplayVersion;

        internal UniVrmTypeInfo(string typeName, string assemblyName, string assemblyVersion,
            string packageName, string packageVersion, bool fromVrmcPackage)
        {
            TypeName = typeName;
            AssemblyName = assemblyName;
            AssemblyVersion = assemblyVersion;
            PackageName = packageName;
            PackageVersion = packageVersion;
            FromVrmcPackage = fromVrmcPackage;
        }

        /// <summary>
        /// Official vs. bundled is decided by the owning package name only, never by an asmdef
        /// path: other tools ship UniVRM asmdefs under ThirdParty/com.vrmc.* inside their own
        /// package (for example com.soulflame.vrm-exporter).
        /// </summary>
        internal static bool IsOfficialVrmcPackage(string packageName) =>
            !string.IsNullOrEmpty(packageName) &&
            packageName.StartsWith("com.vrmc.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reflection-only UniVRM detection, matching the type names used by
    /// <c>Editor/Vrm/VrmRoundTripInspector.cs</c> and <c>Editor/Verification/RegressionVrmImport.cs</c>
    /// without taking a compile-time dependency on the packages.
    /// </summary>
    internal sealed class UniVrmAvailability
    {
        private readonly List<UniVrmTypeInfo> types;

        private UniVrmAvailability(List<UniVrmTypeInfo> types)
        {
            this.types = types;
            Vrm0Utility = Preferred("VRM.VrmUtility");
            Vrm0Spring = Preferred("VRM.VRMSpringBone");
            Vrm1Loader = Preferred("UniVRM10.Vrm10");
            Vrm1Instance = Preferred("UniVRM10.Vrm10Instance");
            Vrm1SpringRuntime = Preferred("UniVRM10.Vrm10FastSpringboneRuntimeStandalone");
        }

        internal UniVrmTypeInfo Vrm0Utility { get; }
        internal UniVrmTypeInfo Vrm0Spring { get; }
        internal UniVrmTypeInfo Vrm1Loader { get; }
        internal UniVrmTypeInfo Vrm1Instance { get; }
        internal UniVrmTypeInfo Vrm1SpringRuntime { get; }

        internal bool Vrm0Available => Vrm0Utility != null && Vrm0Spring != null;
        internal bool Vrm1Available => Vrm1Loader != null && Vrm1Instance != null && Vrm1SpringRuntime != null;
        internal bool UniVrmAvailable => Vrm0Available || Vrm1Available;

        internal IReadOnlyList<UniVrmTypeInfo> Types => types;
        internal bool HasOfficialAssemblies => types.Any(type => type.FromVrmcPackage);
        internal bool HasBundledAssemblies => types.Any(type => !type.FromVrmcPackage);

        internal IReadOnlyList<string> BundledAssemblies => types
            .Where(type => !type.FromVrmcPackage)
            .Select(type => type.AssemblyDescription)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

        internal IReadOnlyList<string> OfficialAssemblies => types
            .Where(type => type.FromVrmcPackage)
            .Select(type => type.AssemblyDescription)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

        private UniVrmTypeInfo Preferred(string typeName) => PickPreferred(types, typeName);

        /// <summary>Pure choice: an official com.vrmc.* candidate always wins over a bundled one.</summary>
        internal static UniVrmTypeInfo PickPreferred(IReadOnlyList<UniVrmTypeInfo> types, string typeName) =>
            types
                .Where(type => type.TypeName == typeName)
                .OrderByDescending(type => type.FromVrmcPackage)
                .ThenBy(type => type.PackageName ?? "~", StringComparer.Ordinal)
                .ThenBy(type => type.AssemblyName, StringComparer.Ordinal)
                .FirstOrDefault();

        /// <summary>Builds an availability view from candidates (used by tests as well as Detect).</summary>
        internal static UniVrmAvailability FromTypes(List<UniVrmTypeInfo> types) =>
            new UniVrmAvailability(types ?? new List<UniVrmTypeInfo>());

        private static UniVrmAvailability cachedAvailability;

        internal static void ClearCacheForTests() => cachedAvailability = null;

        internal static UniVrmAvailability Detect()
        {
            if (cachedAvailability != null) return cachedAvailability;
            var all = new List<UniVrmTypeInfo>();
            AddCandidates(all, "VRM.VrmUtility");
            AddCandidates(all, "VRM.VRMSpringBone");
            AddCandidates(all, "UniVRM10.Vrm10");
            AddCandidates(all, "UniVRM10.Vrm10Instance");
            AddCandidates(all, "UniVRM10.Vrm10FastSpringboneRuntimeStandalone");
            cachedAvailability = new UniVrmAvailability(all
                .GroupBy(type => type.TypeName + "|" + type.AssemblyName + "|" + type.AssemblyDescription,
                    StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList());
            return cachedAvailability;
        }

        private static void AddCandidates(List<UniVrmTypeInfo> destination, string typeName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (assembly.GetType(typeName, false) == null) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                destination.Add(Describe(typeName, assembly));
            }
        }

        private static UniVrmTypeInfo Describe(string typeName, System.Reflection.Assembly assembly)
        {
            string assemblyName = assembly.GetName().Name ?? string.Empty;
            string assemblyVersion = assembly.GetName().Version?.ToString() ?? string.Empty;
            UnityEditor.PackageManager.PackageInfo package = null;
            try { package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(assembly); }
            catch (Exception) { }
            string packageName = package?.name;
            string packageVersion = package?.version;
            bool fromVrmc = UniVrmTypeInfo.IsOfficialVrmcPackage(packageName);
            return new UniVrmTypeInfo(typeName, assemblyName, assemblyVersion,
                packageName, packageVersion, fromVrmc);
        }
    }

    /// <summary>A loaded preview VRM, produced by <c>PreviewVrmLoader</c>.</summary>
    internal interface IPreviewVrmInstance : IDisposable
    {
        GameObject Root { get; }
        Animator Humanoid { get; }
        VrmSpecVersion Version { get; }

        /// <summary>Advances the exported spring bones by one frame with UniVRM's own runtime.</summary>
        void StepSpringBones(float deltaTime);

        /// <summary>Resets springs to their rest pose.</summary>
        void ResetSpringBones();

        /// <summary>Applies a VRM expression preset (for example "happy") at the given weight.</summary>
        void ApplyExpression(string preset, float weight);
    }

    /// <summary>Loads preview VRMs without making the editor assembly depend on UniVRM directly.</summary>
    internal interface IPreviewVrmRuntime
    {
        UniVrmAvailability Availability { get; }
        Task<IPreviewVrmInstance> LoadAsync(string path, VrmSpecVersion version,
            CancellationToken cancellationToken);
    }
}
