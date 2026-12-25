using System;
using System.IO;
using System.Linq;
using SHIKI.UI;
using SHIKI.UI.Icons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    internal enum NextPage { Overview, Materials, Expressions, Physics, Meta, Outfits, Reduce, Covered, Bones, Meshes, Export, Report, Help, Settings, Structure }

    internal static class NextUi
    {
        private static string packageFolder, packageVersion;
        private static UnityEditor.PackageManager.PackageInfo Package =>
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AvatarTransmuteNextWindow).Assembly);
        internal static string ReadmePath => Path.GetFullPath(Path.Combine(Package?.resolvedPath ?? PackageFolder, "README.md"));

        internal static string PackageFolder
        {
            get
            {
                if (packageFolder != null) return packageFolder;
                var package = Package;
                if (package != null) return packageFolder = package.assetPath;
                var definition = UnityEditor.Compilation.CompilationPipeline
                    .GetAssemblyDefinitionFilePathFromAssemblyName(typeof(AvatarTransmuteNextWindow).Assembly.GetName().Name);
                return packageFolder = Path.GetDirectoryName(Path.GetDirectoryName(definition ?? "")) ?? "";
            }
        }

        internal static string PackageVersion
        {
            get
            {
                if (packageVersion != null) return packageVersion;
                var package = Package;
                if (package != null) return packageVersion = package.version;
                var path = Path.Combine(PackageFolder, "package.json");
                if (!string.IsNullOrEmpty(PackageFolder) && File.Exists(path))
                {
                    var manifest = JsonUtility.FromJson<PackageManifest>(File.ReadAllText(path));
                    if (!string.IsNullOrEmpty(manifest?.version)) return packageVersion = manifest.version;
                }
                return packageVersion = AvatarTransmuteApi.PackageVersion;
            }
        }

        [Serializable]
        private sealed class PackageManifest
        {
            public string version = null;
        }

        internal static string T(string key) => Localizer.Get("ui.next." + key);
        internal static string F(string key, params object[] args) => Localizer.Format("ui.next." + key, args);
        internal static string PageKey(NextPage page) => page.ToString().ToLowerInvariant();
        internal static string PageTitle(NextPage page) => T(PageKey(page));
        internal static string VersionName(VrmSpecVersion version) => T(version == VrmSpecVersion.Vrm0 ? "vrm0" : "vrm1");
        internal static string Megabytes(long bytes) => F("mb_decimal", bytes / 1000000d);
        internal static string Seconds(TimeSpan duration) => F("seconds", duration.TotalSeconds);
        internal static int Count(AvatarReport report, Severity severity) =>
            report?.findings.Count(finding => finding != null && finding.severity == severity) ?? 0;

        internal static Label Text(string value, string css = null)
        {
            var label = new Label(value) { pickingMode = PickingMode.Ignore };
            if (css != null) label.AddToClassList(css);
            return label;
        }

        internal static VisualElement Box(string css)
        {
            var element = new VisualElement();
            element.AddToClassList(css);
            return element;
        }

        internal static void Heading(VisualElement parent, string title, string description) =>
            Heading(parent, title, description, null);

        // The footnote keeps the safety copy on its own line instead of orphaning 1-2 Japanese characters.
        internal static void Heading(VisualElement parent, string title, string description, string footnote)
        {
            var header = Box("at-next__heading");
            header.Add(Text(title, "at-next__title"));
            header.Add(Text(description, "at-next__description"));
            if (!string.IsNullOrEmpty(footnote))
            {
                var note = Text(footnote, "at-next__description");
                note.AddToClassList("at-next__description--footnote");
                header.Add(note);
            }
            parent.Add(header);
        }

        internal static ShikiButton Button(string key, Action action,
            ShikiButtonVariant variant = ShikiButtonVariant.Secondary, string icon = null)
        {
            return new ShikiButton(T(key), variant, leadingIcon: icon == null ? null : new SvgIcon(icon), onClick: action);
        }

        internal static void Stat(VisualElement parent, string key, string value, string note = null)
        {
            var cell = Box("at-next__stat");
            cell.EnableInClassList("at-next__stat--right", parent.childCount % 2 == 1);
            cell.EnableInClassList("at-next__stat--bottom", parent.childCount >= 2);
            cell.Add(Text(T(key), "at-next__caption"));
            var values = Box("at-next__stat-values");
            values.Add(Text(value, "at-next__stat-value"));
            if (!string.IsNullOrEmpty(note)) values.Add(Text(note, "at-next__caption"));
            cell.Add(values);
            parent.Add(cell);
        }

        internal static bool IsPhysicsFinding(Finding finding) => FindingPage(finding.code) == NextPage.Physics;

        internal static string FindingTitle(Finding finding)
        {
            var existing = Localizer.Finding(finding.code, finding.message);
            if (existing != finding.message) return existing;
            var key = "finding." + finding.code;
            var localized = T(key);
            return localized == "ui.next." + key ? existing : localized;
        }

        internal static NextPage? FindingPage(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            if (code.StartsWith("META_", StringComparison.Ordinal)) return NextPage.Meta;
            if (code.Contains("EXPRESSION") || code.StartsWith("VRC_FX_", StringComparison.Ordinal)) return NextPage.Expressions;
            if (code.Contains("SPRING") || code.Contains("COLLIDER") || code.Contains("PHYSBONE") ||
                code.StartsWith("PHYSICS_", StringComparison.Ordinal) || code == "PORTABLE_VALUE")
                return NextPage.Physics;
            if (code.Contains("MATERIAL") || code.StartsWith("LILTOON_", StringComparison.Ordinal) || code == "CLUSTER_MTOON")
                return NextPage.Materials;
            if (code.StartsWith("NDMF_", StringComparison.Ordinal) || code.EndsWith("BUILD_PROCESSOR", StringComparison.Ordinal))
                return NextPage.Overview;
            if (code == "CLUSTER_POLYGON_LIMIT" || code == "CLUSTER_VRM0_DISPLAY_POLYGON") return NextPage.Reduce;
            if (code == "CLUSTER_GENERAL_LIMIT") return NextPage.Export;
            if (code.EndsWith("SIZE_LIMIT", StringComparison.Ordinal) || code == "TEXTURE_SIZE" ||
                code == "REST_POSE" || code == "APPROXIMATION" || IsHumanoidFinding(code)) return NextPage.Export;
            return null;
        }

        internal static bool IsHumanoidFinding(string code) =>
            code == "HUMANOID" || code == "BONE_REQUIRED" || code == "VRM0_BONE_REQUIRED" ||
            code == "EXTERNAL_BONE" || code == "DUPLICATE_HUMANOID" || code == "ROOT_SCALE";

        internal static ShikiStatus FindingsStatus(AvatarReport report, NextPage page, bool warning = false)
        {
            if (report == null) return warning ? ShikiStatus.Warning : ShikiStatus.Ok;
            var findings = report.findings.Where(f => f != null && FindingPage(f.code) == page);
            if (findings.Any(f => f.severity == Severity.Error)) return ShikiStatus.Error;
            return warning || findings.Any(f => f.severity == Severity.Warning) ? ShikiStatus.Warning : ShikiStatus.Ok;
        }

        internal static string StageText(string stage)
        {
            if (string.IsNullOrEmpty(stage)) return string.Empty;
            if (stage.StartsWith("export/material-", StringComparison.Ordinal)) return T("stage_material");
            if (stage.StartsWith("export/mesh-", StringComparison.Ordinal)) return T("stage_mesh");
            if (stage.StartsWith("export/build-texture-limit-", StringComparison.Ordinal)) return T("stage_texture");
            return T(stage switch
            {
                "validate" => "stage_validate",
                "prepare" => "stage_prepare",
                "compare" or "export/roundtrip" => "stage_compare",
                "export/prepare-ndmf" => "stage_ndmf",
                "export/optimize" => "stage_optimize",
                "export/materials-and-meshes" => "stage_material",
                "export/merge-renderers" => "stage_mesh",
                "export/expressions" => "stage_expression",
                "export/springs-and-colliders" => "stage_spring",
                "export/write" or "export/glb-buffer" => "stage_write",
                "export/prefab" => "stage_prefab",
                "export/verify-buffer" or "export/output-diagnostics" => "stage_verify",
                "export/complete" => "stage_complete",
                _ => "stage_convert"
            });
        }
    }
}

