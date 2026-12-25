using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class VrcMenuExpressionEntry
    {
        internal string Label = "";
        internal string MenuPath = "";
        internal string Parameter = "";
        internal float Value;
        internal string ControlType = "";
        internal bool IsBinary = true;
        internal int PosePriority;
        internal FaceEmoExpressionInfo FaceEmo;
        internal List<ExpressionMenuAssignment> Assignments = new List<ExpressionMenuAssignment>();

        internal IEnumerable<ExpressionMenuAssignment> EffectiveAssignments()
        {
            if (Assignments != null && Assignments.Count > 0)
                return Assignments.Where(assignment => assignment != null &&
                    !string.IsNullOrWhiteSpace(assignment.Parameter));
            if (!string.IsNullOrWhiteSpace(Parameter))
                return new[] { new ExpressionMenuAssignment(Parameter, Value) };
            return Array.Empty<ExpressionMenuAssignment>();
        }
    }

    internal sealed class VrcCustomExpressionCandidate
    {
        internal string Name;
        internal string Label;
        internal string MenuPath;
        internal string Parameter;
        internal float ParameterValue;
        internal string Source;
        internal string ClipName;
        internal string Group;
        internal string SourceLabel;
        internal bool IsFaceEmo;
        internal bool MappedPreset;
        internal bool MergedIntoExisting;
        internal ExpressionOverride OverrideBlink;
        internal ExpressionOverride OverrideLookAt;
        internal ExpressionOverride OverrideMouth;
        internal bool IsBinary;
        internal bool Enabled;
        internal bool ExistingManual;
        internal bool Partial;
        internal bool TimeVarying;
        internal List<ExpressionBinding> Bindings = new List<ExpressionBinding>();
    }

    internal sealed class VrcCustomExpressionScan
    {
        internal List<VrcCustomExpressionCandidate> Candidates = new List<VrcCustomExpressionCandidate>();
        internal List<Finding> Findings = new List<Finding>();
        internal int MenuEntryCount;
        internal bool Succeeded;
        internal bool Registered;
        internal GameObject Root;
    }

    internal static class VrcCustomExpressionImporter
    {
        private const int MaxMenuDepth = 32;

        private static readonly string[] GestureParameters =
            { "GestureLeft", "GestureRight", "GestureLeftWeight", "GestureRightWeight" };

        private static readonly ConditionalWeakTable<VrmExportOptions, VrcCustomExpressionScan> Scans =
            new ConditionalWeakTable<VrmExportOptions, VrcCustomExpressionScan>();

        private static readonly ConditionalWeakTable<VrmExportOptions, object> Registered =
            new ConditionalWeakTable<VrmExportOptions, object>();

        private static readonly ConditionalWeakTable<VrmExportOptions, AutoBindingRegistry> AutoBindings =
            new ConditionalWeakTable<VrmExportOptions, AutoBindingRegistry>();

        private sealed class AutoBindingKey
        {
            internal string RendererId = "";
            internal string BlendShape = "";
            internal float Weight;

            internal bool Matches(ExpressionBinding binding) =>
                binding != null &&
                string.Equals(binding.rendererId, RendererId, StringComparison.Ordinal) &&
                string.Equals(binding.blendShape, BlendShape, StringComparison.Ordinal) &&
                Mathf.Abs(binding.weight - Weight) <= 0.0001f;
        }

        private sealed class AutoBindingRegistry
        {
            internal readonly Dictionary<string, List<AutoBindingKey>> ByName =
                new Dictionary<string, List<AutoBindingKey>>(StringComparer.OrdinalIgnoreCase);
        }

        internal static void Invalidate(VrmExportOptions options)
        {
            if (options != null) Scans.Remove(options);
        }

        internal static void EnsureRegistered(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null) return;
            if (Registered.TryGetValue(options, out _)) return;
            if (Scans.TryGetValue(options, out var cached) && cached != null && cached.Root == root &&
                cached.Registered && cached.Succeeded)
            {
                Registered.Add(options, new object());
                return;
            }
            var scan = Analyze(root, options, true);
            if (scan.Succeeded && !Registered.TryGetValue(options, out _))
                Registered.Add(options, new object());
        }

        /// <summary>
        /// Builds custom-expression candidates by stepping the merged FX Animator on a copy
        /// of <paramref name="root"/>. When <paramref name="register"/> is true the sampled
        /// bindings are written to <paramref name="options"/> only after the whole scan
        /// completes successfully.
        /// </summary>
        internal static VrcCustomExpressionScan Analyze(GameObject root, VrmExportOptions options,
            bool register = false, IEnumerable<VrcMenuExpressionEntry> menuEntries = null,
            IEnumerable<RuntimeAnimatorController> controllers = null,
            IReadOnlyDictionary<string, float> parameterDefaults = null)
        {
            bool customDiscovery = menuEntries == null && controllers == null && parameterDefaults == null;
            if (!register && customDiscovery && root && options != null &&
                Scans.TryGetValue(options, out var cached) && cached.Root == root)
                return cached;

            var scan = new VrcCustomExpressionScan { Root = root };
            if (!root || options == null) return scan;
            try
            {
                ExpressionAssignmentStatus.NormalizeLists(options);

                var rawEntries = (menuEntries ?? DiscoverMenuEntries(root, scan.Findings))
                    .Where(entry => entry != null && entry.EffectiveAssignments().Any())
                    .ToList();
                scan.MenuEntryCount = rawEntries.Count;

                if (customDiscovery && CustomExpressionsEnabled(root) && HasUnprocessedModularAvatar(root))
                {
                    scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_MA_UNPROCESSED",
                        root.name, Localizer.Get("expression.custom.ma_unprocessed")));
                }

                var controllerList = (controllers ?? DiscoverFxControllers(root))
                    .Where(controller => controller).Distinct().ToList();
                var faceEmo = FaceEmoExpressionImporter.Describe(root, controllerList, rawEntries);
                if (faceEmo.Detected)
                {
                    scan.Findings.AddRange(faceEmo.Findings);
                    controllerList = new[] { faceEmo.Controller }
                        .Concat(controllerList.Where(controller => controller != faceEmo.Controller))
                        .Where(controller => controller).Distinct().ToList();
                    rawEntries = rawEntries
                        .Where(entry => !FaceEmoExpressionImporter.IsFaceEmoParameter(entry)).ToList();
                }
                var entries = rawEntries.Concat(faceEmo.Entries)
                    .OrderBy(entry => entry.MenuPath, StringComparer.Ordinal)
                    .ThenBy(entry => entry.PosePriority)
                    .ThenBy(entry => entry.Label, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Parameter, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Value)
                    .ToList();
                scan.MenuEntryCount = entries.Count;

                if (controllerList.Count == 0)
                {
                    if (entries.Count > 0)
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_NO_CONTROLLER",
                            root.name, Localizer.Get("expression.custom.no_controller")));
                    scan.Succeeded = true;
                    Store(options, scan);
                    return scan;
                }
                if (controllerList.Count > 1)
                {
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_MULTIPLE_CONTROLLERS",
                        root.name, Localizer.Format("expression.custom.multiple_controllers",
                            controllerList.Count)));
                }

                AnimatorController sampledController = null;
                if (controllerList.Count > 0 &&
                    ExpressionAnimatorSampler.Unwrap(controllerList[0], out var sampledControllerValue))
                    sampledController = sampledControllerValue;

                var defaults = new Dictionary<string, float>(StringComparer.Ordinal);
                var controllerKinds = new Dictionary<string, ExpressionParameterKind>(StringComparer.Ordinal);
                ReadControllerParameters(controllerList, defaults, controllerKinds);
                var expressionKinds = new Dictionary<string, ExpressionParameterKind>(StringComparer.Ordinal);
                ReadExpressionParameterDefaults(root, defaults, expressionKinds);
                foreach (var builtin in VrcInitialState.DesktopBuiltins())
                    defaults[builtin.Key] = builtin.Value;
                if (parameterDefaults != null)
                    foreach (var pair in parameterDefaults)
                        if (!string.IsNullOrWhiteSpace(pair.Key))
                            defaults[pair.Key] = pair.Value;
                foreach (var pair in VrcToggleCatalog.BuildOverrideMap(options.parameterOverrides))
                    defaults[pair.Key] = pair.Value;

                if (entries.Count == 0)
                {
                    if (faceEmo.Detected)
                        FaceEmoExpressionImporter.RegisterDefaultFace(root, options, scan, faceEmo, register);
                    scan.Succeeded = true;
                    Store(options, scan);
                    return scan;
                }

                if (ControllerHasBehaviours(controllerList))
                {
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_STATE_BEHAVIOUR",
                        root.name, Localizer.Get("expression.custom.state_behaviour")));
                }

                bool needsSampler = entries.Any(entry => entry.FaceEmo == null);
                string samplerFailure = null;
                using var sampler = needsSampler
                    ? ExpressionAnimatorSampler.Create(root, controllerList[0],
                        controllerKinds, expressionKinds, defaults, out samplerFailure)
                    : null;
                if (needsSampler && sampler == null)
                {
                    scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_ANIMATOR_UNAVAILABLE",
                        root.name, Localizer.Format("expression.custom.animator_unavailable",
                            samplerFailure ?? "")));
                    scan.Succeeded = true;
                    Store(options, scan);
                    return scan;
                }

                var pending = new List<PendingCandidate>();
                var seenBindings = new HashSet<string>(StringComparer.Ordinal);
                var shapeCache = new AutomaticAssignment.ShapeCache();
                foreach (var entry in entries)
                {
                    if (IsGestureParameter(entry.Parameter) ||
                        entry.EffectiveAssignments().Any(assignment =>
                            IsGestureParameter(assignment.Parameter)))
                    {
                        scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_GESTURE_SKIPPED",
                            entry.MenuPath, Localizer.Format("expression.custom.gesture_skipped", entry.Label)));
                        continue;
                    }

                    if (entry.FaceEmo != null)
                    {
                        var sampledBindings = FaceEmoExpressionImporter.SampleClip(root,
                            entry.FaceEmo.Clip, entry.FaceEmo.StateName, out bool partial,
                            out string failure);
                        if (sampledBindings == null || sampledBindings.Count == 0)
                        {
                            scan.Findings.Add(new Finding(Severity.Warning,
                                "FACEEMO_EXPRESSION_SKIPPED", entry.MenuPath,
                                Localizer.Format("expression.faceemo.skipped", entry.Label,
                                    failure ?? Localizer.Get("expression.faceemo.no_shapes"))));
                            continue;
                        }
                        foreach (var binding in sampledBindings)
                            binding.preset = entry.FaceEmo.StateName;
                        pending.Add(new PendingCandidate
                        {
                            Entry = entry,
                            Bindings = sampledBindings,
                            Partial = partial,
                            TimeVarying = false,
                            Source = entry.FaceEmo.Clip.name
                        });
                        continue;
                    }

                    var pose = sampler.Sample(entry.EffectiveAssignments(), out string sampleFailure);
                    if (pose == null)
                    {
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNRESOLVED",
                            entry.MenuPath, Localizer.Format("expression.custom.unresolved", entry.Label,
                                entry.Parameter, FormatValue(entry.Value),
                                sampleFailure ?? Localizer.Get("expression.custom.no_change_reason"))));
                        continue;
                    }
                    if (!pose.Settled)
                    {
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNSETTLED",
                            entry.MenuPath, Localizer.Format("expression.custom.unsettled", entry.Label,
                                sampleFailure ?? pose.TimeVaryingDetail ?? "")));
                        continue;
                    }

                    var diff = sampler.Compare(pose);
                    bool alternateOnly = false;
                    if (!diff.HasAnyChange && IsToggleEntry(entry))
                    {
                        foreach (float alternate in AlternateToggleValues(entry, entries))
                        {
                            var alternateAssignments = WithParameterValue(entry.EffectiveAssignments(),
                                entry.Parameter, alternate);
                            var alternatePose = sampler.Sample(alternateAssignments, out _);
                            if (alternatePose == null || !alternatePose.Settled) continue;
                            var alternateDiff = sampler.Compare(alternatePose);
                            if (!alternateDiff.HasAnyChange) continue;
                            diff = alternateDiff;
                            alternateOnly = true;
                            break;
                        }
                    }
                    if (diff.Unsupported.Count > 0)
                    {
                        string unsupportedReason;
                        if (alternateOnly)
                            unsupportedReason = Localizer.Format("expression.custom.alternate_unsupported",
                                entry.Label, diff.DescribeChanges(), JoinDetails(diff.Unsupported));
                        else if (diff.HasSceneChange)
                            unsupportedReason = Localizer.Format("expression.custom.not_expression_unsupported",
                                entry.Label, diff.DescribeChanges(), JoinDetails(diff.Unsupported));
                        else
                            unsupportedReason = Localizer.Format("expression.custom.unsupported_reason",
                                entry.Label, JoinDetails(diff.Unsupported));
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNSUPPORTED",
                            entry.MenuPath, unsupportedReason));
                        continue;
                    }
                    if (alternateOnly)
                    {
                        scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_NOT_EXPRESSION",
                            entry.MenuPath, Localizer.Format("expression.custom.not_expression_alternate",
                                entry.Label, diff.DescribeChanges())));
                        continue;
                    }
                    if (diff.Shapes.Count == 0 && diff.HasSceneChange)
                    {
                        scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_NOT_EXPRESSION",
                            entry.MenuPath, Localizer.Format("expression.custom.not_expression",
                                entry.Label, diff.DescribeChanges())));
                        continue;
                    }
                    if (diff.Shapes.Count == 0)
                    {
                        if (diff.NonShape.Count > 0)
                        {
                            scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNSUPPORTED",
                                entry.MenuPath, Localizer.Format("expression.custom.unresolved", entry.Label,
                                    entry.Parameter, FormatValue(entry.Value),
                                    Localizer.Format("expression.custom.non_shape_only",
                                        JoinDetails(diff.NonShape)))));
                            continue;
                        }
                        if (IsRadialPuppet(entry))
                        {
                            var emptyStates = EmptyMotionTimeStates(sampledController, entry.Parameter);
                            if (emptyStates.Count > 0)
                            {
                                string reason = Localizer.Format("expression.custom.radial_empty_motion",
                                    entry.Label, FormatValue(entry.Value), JoinEmptyMotionStateNames(emptyStates));
                                if (HasStateBehaviour(emptyStates))
                                    reason += " " + Localizer.Get("expression.custom.empty_motion_behaviour");
                                scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_NOT_EXPRESSION",
                                    entry.MenuPath, reason));
                                continue;
                            }
                            scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNRESOLVED",
                                entry.MenuPath, Localizer.Format("expression.custom.unresolved", entry.Label,
                                    entry.Parameter, FormatValue(entry.Value),
                                    Localizer.Format("expression.custom.radial_no_change",
                                        FormatValue(entry.Value)))));
                            continue;
                        }
                        string noChangeReason = Localizer.Get("expression.custom.no_change");
                        if (IsToggleEntry(entry))
                        {
                            var emptyStates = EmptyMotionStates(sampledController, entry.Parameter);
                            if (emptyStates.Count > 0)
                            {
                                noChangeReason = Localizer.Format("expression.custom.toggle_empty_motion",
                                    JoinEmptyMotionStateNames(emptyStates));
                                if (HasStateBehaviour(emptyStates))
                                    noChangeReason += " " + Localizer.Get(
                                        "expression.custom.empty_motion_behaviour");
                            }
                        }
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNRESOLVED",
                            entry.MenuPath, Localizer.Format("expression.custom.unresolved", entry.Label,
                                entry.Parameter, FormatValue(entry.Value), noChangeReason)));
                        continue;
                    }

                    var bindings = new List<ExpressionBinding>();
                    bool bindingFailure = false;
                    foreach (var shape in diff.Shapes)
                    {
                        var node = AvatarIds.Resolve(root.transform, shape.RendererId);
                        var skin = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
                        string failure = null;
                        if (!skin || !skin.sharedMesh)
                            failure = Localizer.Format("expression.custom.missing_target", shape.RendererPath);
                        else if (!skin.enabled || !skin.gameObject.activeInHierarchy)
                            failure = Localizer.Format("expression.custom.inactive_target", skin.name);
                        else
                        {
                            int index = skin.sharedMesh.GetBlendShapeIndex(shape.Shape);
                            if (index < 0)
                                failure = Localizer.Format("expression.custom.missing_shape", shape.Shape);
                            else if (!BlendShapeFrames.CanExport(skin.sharedMesh, index))
                                failure = Localizer.Format("expression.custom.unsupported_morph", shape.Shape);
                            else if (!shapeCache.Effective(skin.sharedMesh, shape.Shape))
                                failure = Localizer.Format("expression.custom.zero_delta", shape.Shape);
                            else
                            {
                                // Nobody chose this shape by hand, so do not register one that looks different.
                                var error = BlendShapeFrames.MeasureLinearError(root, skin, skin.sharedMesh, index,
                                    Mathf.Clamp(shape.SampledWeight, 0f, BlendShapeFrames.FullWeight), 0f);
                                if (error.Visible)
                                    failure = Localizer.Format("expression.custom.curved_morph", shape.Shape,
                                        (error.Meters * 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                            }
                        }
                        if (failure != null)
                        {
                            scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNSUPPORTED",
                                entry.MenuPath, Localizer.Format("expression.custom.unsupported_reason",
                                    entry.Label, failure)));
                            bindingFailure = true;
                            break;
                        }
                        bindings.Add(new ExpressionBinding
                        {
                            rendererId = AvatarIds.Of(root.transform, node.transform),
                            blendShape = shape.Shape,
                            weight = Mathf.Clamp01(shape.SampledWeight / 100f)
                        });
                    }
                    if (bindingFailure || bindings.Count == 0) continue;

                    string bindingSignature = string.Join(";", bindings
                        .OrderBy(binding => binding.rendererId, StringComparer.Ordinal)
                        .ThenBy(binding => binding.blendShape, StringComparer.Ordinal)
                        .Select(binding => binding.rendererId + "|" + binding.blendShape + "|" +
                            binding.weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                    if (!seenBindings.Add(entry.MenuPath + "\n" + entry.ControlType + "\n" +
                        bindingSignature)) continue;

                    if (diff.NonShape.Count > 0)
                    {
                        scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_PARTIAL",
                            entry.MenuPath, Localizer.Format("expression.custom.partial", entry.Label,
                                JoinDetails(diff.NonShape))));
                    }
                    if (pose.TimeVarying)
                    {
                        scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_TIME_VARYING",
                            entry.MenuPath, Localizer.Format("expression.custom.time_varying", entry.Label,
                                pose.TimeVaryingDetail ?? "")));
                    }

                    pending.Add(new PendingCandidate
                    {
                        Entry = entry,
                        Bindings = bindings,
                        Partial = diff.NonShape.Count > 0,
                        TimeVarying = pose.TimeVarying,
                        Source = pose.Source
                    });
                }

                AssignNamesAndRegister(scan, options, pending, register);
                if (faceEmo.Detected)
                    FaceEmoExpressionImporter.RegisterDefaultFace(root, options, scan, faceEmo, register);
                scan.Succeeded = true;
                scan.Registered = register;
                Store(options, scan);
            }
            catch (Exception exception)
            {
                scan.Succeeded = false;
                scan.Registered = false;
                scan.Findings.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_SCAN_FAILED",
                    root ? root.name : "", Localizer.Format("expression.custom.scan_failed", exception.Message)));
                Store(options, scan);
            }
            return scan;
        }

        private sealed class PendingCandidate
        {
            internal VrcMenuExpressionEntry Entry;
            internal List<ExpressionBinding> Bindings;
            internal bool Partial;
            internal bool TimeVarying;
            internal string Source;
        }

        private static void AssignNamesAndRegister(VrcCustomExpressionScan scan, VrmExportOptions options,
            List<PendingCandidate> pending, bool register)
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string preset in VrmExporter.Presets) usedNames.Add(preset);
            if (options.exportPerfectSync)
                foreach (string arkit in PerfectSyncMapper.CanonicalNames)
                    usedNames.Add(arkit);
            var presetNames = new HashSet<string>(VrmExporter.Presets, StringComparer.OrdinalIgnoreCase);
            var registry = Registry(options);
            var desired = new List<(string Name, ExpressionBinding Binding)>();
            var toRemove = new List<(string Name, AutoBindingKey Key)>();
            var clearNames = new List<string>();
            var faceEmoSignatures = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in pending)
            {
                string label = FirstNonEmpty(item.Entry.Label, item.Source, item.Entry.Parameter,
                    item.Bindings[0].blendShape, "Expression");
                var faceEmo = item.Entry.FaceEmo;
                if (faceEmo != null && !faceEmoSignatures.Add(BindingSignature(item.Bindings)))
                {
                    scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MERGED", label,
                        Localizer.Format("expression.faceemo.merged", label, item.Entry.MenuPath)));
                    continue;
                }

                string baseName = NormalizeName(label);
                if (string.IsNullOrEmpty(baseName)) baseName = NormalizeName(item.Entry.Parameter);
                if (string.IsNullOrEmpty(baseName)) baseName = NormalizeName(item.Source);
                if (string.IsNullOrEmpty(baseName)) baseName = "Expression";
                string mappedPreset = faceEmo?.MappedPreset;
                bool presetMapped = !string.IsNullOrEmpty(mappedPreset) &&
                    (presetNames.Contains(mappedPreset) || mappedPreset == "neutral");
                if (presetMapped)
                {
                    string mappedName = mappedPreset;
                    foreach (var binding in item.Bindings) binding.preset = mappedName;
                    bool mappedExcluded = ExpressionAssignmentStatus.AutoExcluded(options, mappedName);
                    bool hasExisting = HasAnyAssignment(options, mappedName, registry);
                    var mapped = new VrcCustomExpressionCandidate
                    {
                        Name = mappedName,
                        Label = label,
                        MenuPath = item.Entry.MenuPath,
                        Parameter = item.Entry.Parameter,
                        ParameterValue = item.Entry.Value,
                        Source = item.Source,
                        ClipName = item.Source,
                        Group = faceEmo.Group,
                        SourceLabel = faceEmo.SourceLabel,
                        IsFaceEmo = true,
                        MappedPreset = true,
                        MergedIntoExisting = hasExisting,
                        OverrideBlink = faceEmo.BlinkDisabled ? ExpressionOverride.block : ExpressionOverride.none,
                        OverrideMouth = faceEmo.MouthMorphCancel ? ExpressionOverride.block : ExpressionOverride.none,
                        IsBinary = true,
                        ExistingManual = hasExisting,
                        Enabled = !mappedExcluded,
                        Partial = item.Partial,
                        TimeVarying = item.TimeVarying,
                        Bindings = item.Bindings
                    };
                    if (register)
                    {
                        if (!mappedExcluded) EnsureExpressionSettings(options, mapped);
                        if (!hasExisting && !mappedExcluded)
                            foreach (var binding in item.Bindings) desired.Add((mappedName, binding));
                    }
                    if (mappedExcluded)
                        scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_DISABLED", mappedName,
                            Localizer.Format("expression.faceemo.disabled", label, mappedName)));
                    else if (hasExisting)
                        scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MERGED", mappedName,
                            Localizer.Format("expression.faceemo.merged", label, item.Entry.MenuPath)));
                    else
                        scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MAPPED", mappedName,
                            Localizer.Format("expression.faceemo.mapped", label, mappedName,
                                item.Entry.MenuPath)));
                    scan.Candidates.Add(mapped);
                    continue;
                }
                if (presetNames.Contains(baseName))
                {
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_PRESET_CONFLICT",
                        baseName, Localizer.Format("expression.custom.preset_conflict", label, baseName)));
                    continue;
                }

                string name = baseName;
                int suffix = 2;
                while (usedNames.Contains(name))
                {
                    name = baseName + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    suffix++;
                }
                usedNames.Add(name);
                if (!string.Equals(name, baseName, StringComparison.Ordinal))
                {
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_DUPLICATE_NAME", name,
                        Localizer.Format("expression.custom.duplicate_name", label, name,
                            item.Entry.MenuPath)));
                }

                foreach (var binding in item.Bindings) binding.preset = name;
                var candidate = new VrcCustomExpressionCandidate
                {
                    Name = name,
                    Label = label,
                    MenuPath = item.Entry.MenuPath,
                    Parameter = item.Entry.Parameter,
                    ParameterValue = item.Entry.Value,
                    Source = item.Source,
                    ClipName = item.Source,
                    Group = faceEmo?.Group,
                    SourceLabel = faceEmo?.SourceLabel,
                    IsFaceEmo = faceEmo != null,
                    OverrideBlink = faceEmo != null && faceEmo.BlinkDisabled
                        ? ExpressionOverride.block : ExpressionOverride.none,
                    OverrideMouth = faceEmo != null && faceEmo.MouthMorphCancel
                        ? ExpressionOverride.block : ExpressionOverride.none,
                    IsBinary = item.Entry.IsBinary,
                    Partial = item.Partial,
                    TimeVarying = item.TimeVarying,
                    Bindings = item.Bindings
                };

                registry.ByName.TryGetValue(name, out var autoKeys);
                bool hasManual = HasManual(options, name, autoKeys);
                bool excluded = ExpressionAssignmentStatus.AutoExcluded(options, name);
                candidate.ExistingManual = hasManual;
                candidate.Enabled = !hasManual && !excluded;

                if (register)
                {
                    if (!hasManual)
                    {
                        clearNames.Add(name);
                        foreach (var key in autoKeys ?? new List<AutoBindingKey>())
                            toRemove.Add((name, key));
                    }
                    if (!hasManual && !excluded)
                    {
                        foreach (var binding in item.Bindings)
                            desired.Add((name, binding));
                        if (faceEmo != null) EnsureExpressionSettings(options, candidate);
                    }
                }

                if (hasManual)
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_MANUAL_KEPT", name,
                        Localizer.Format("expression.custom.manual_kept", label, name)));
                else if (excluded)
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_DISABLED", name,
                        Localizer.Format("expression.custom.disabled", label, name)));
                else if (faceEmo != null)
                    scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_IMPORTED", name,
                        Localizer.Format("expression.faceemo.imported", label, item.Bindings.Count, name,
                            item.Entry.MenuPath)));
                else
                    scan.Findings.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_IMPORTED", name,
                        Localizer.Format("expression.custom.imported", label, item.Bindings.Count, name,
                            item.Entry.MenuPath)));

                scan.Candidates.Add(candidate);
            }

            if (!register) return;

            foreach (var removal in toRemove)
            {
                options.expressions.RemoveAll(binding => binding != null &&
                    string.Equals(binding.preset, removal.Name, StringComparison.Ordinal) &&
                    removal.Key.Matches(binding));
            }
            foreach (string name in clearNames)
                if (registry.ByName.TryGetValue(name, out var old)) old.Clear();
            foreach (var addition in desired)
            {
                bool exists = options.expressions.Any(existing => existing != null &&
                    string.Equals(existing.preset, addition.Name, StringComparison.Ordinal) &&
                    string.Equals(existing.rendererId, addition.Binding.rendererId, StringComparison.Ordinal) &&
                    string.Equals(existing.blendShape, addition.Binding.blendShape, StringComparison.Ordinal));
                if (exists) continue;
                var binding = new ExpressionBinding
                {
                    preset = addition.Name,
                    rendererId = addition.Binding.rendererId,
                    blendShape = addition.Binding.blendShape,
                    weight = Mathf.Clamp01(addition.Binding.weight)
                };
                options.expressions.Add(binding);
                if (!registry.ByName.TryGetValue(addition.Name, out var keys))
                {
                    keys = new List<AutoBindingKey>();
                    registry.ByName[addition.Name] = keys;
                }
                keys.Add(new AutoBindingKey
                {
                    RendererId = binding.rendererId,
                    BlendShape = binding.blendShape,
                    Weight = binding.weight
                });
            }
        }

        private static string BindingSignature(IEnumerable<ExpressionBinding> bindings) =>
            string.Join(";", (bindings ?? Enumerable.Empty<ExpressionBinding>())
                .Where(binding => binding != null)
                .OrderBy(binding => binding.rendererId, StringComparer.Ordinal)
                .ThenBy(binding => binding.blendShape, StringComparer.Ordinal)
                .Select(binding => binding.rendererId + "|" + binding.blendShape + "|" +
                    binding.weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

        private static bool HasAnyAssignment(VrmExportOptions options, string name, AutoBindingRegistry registry)
        {
            if (options.expressions.Any(binding => binding != null &&
                string.Equals(binding.preset, name, StringComparison.Ordinal))) return true;
            if (options.expressionMaterials.Any(binding => binding != null &&
                string.Equals(binding.preset, name, StringComparison.Ordinal))) return true;
            if (options.expressionSettings.Any(setting => setting != null &&
                string.Equals(setting.name, name, StringComparison.Ordinal))) return true;
            return registry != null && registry.ByName.TryGetValue(name, out var keys) && keys.Count > 0;
        }

        private static void EnsureExpressionSettings(VrmExportOptions options,
            VrcCustomExpressionCandidate candidate)
        {
            if (options == null || candidate == null || string.IsNullOrEmpty(candidate.Name)) return;
            ExpressionAssignmentStatus.NormalizeLists(options);
            var settings = options.expressionSettings.Find(setting => setting != null &&
                string.Equals(setting.name, candidate.Name, StringComparison.Ordinal));
            if (settings == null)
            {
                settings = new ExpressionSettings
                {
                    name = candidate.Name,
                    isBinary = candidate.IsBinary
                };
                options.expressionSettings.Add(settings);
            }
            if (settings.overrideBlink == ExpressionOverride.none &&
                candidate.OverrideBlink != ExpressionOverride.none)
                settings.overrideBlink = candidate.OverrideBlink;
            if (settings.overrideLookAt == ExpressionOverride.none &&
                candidate.OverrideLookAt != ExpressionOverride.none)
                settings.overrideLookAt = candidate.OverrideLookAt;
            if (settings.overrideMouth == ExpressionOverride.none &&
                candidate.OverrideMouth != ExpressionOverride.none)
                settings.overrideMouth = candidate.OverrideMouth;
        }

        private static bool HasManual(VrmExportOptions options, string name, List<AutoBindingKey> autoKeys)
        {
            foreach (var binding in options.expressions)
            {
                if (binding == null || !string.Equals(binding.preset, name, StringComparison.Ordinal)) continue;
                bool auto = autoKeys != null && autoKeys.Any(key => key.Matches(binding));
                if (!auto) return true;
            }
            return options.expressionMaterials.Any(binding => binding != null &&
                       string.Equals(binding.preset, name, StringComparison.OrdinalIgnoreCase)) ||
                   options.expressionSettings.Any(setting => setting != null &&
                       string.Equals(setting.name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static AutoBindingRegistry Registry(VrmExportOptions options)
        {
            if (!AutoBindings.TryGetValue(options, out var registry))
            {
                registry = new AutoBindingRegistry();
                AutoBindings.Add(options, registry);
            }
            return registry;
        }

        internal static void RegisterCandidate(VrmExportOptions options, VrcCustomExpressionCandidate candidate)
        {
            if (options == null || candidate == null || string.IsNullOrWhiteSpace(candidate.Name)) return;
            ExpressionAssignmentStatus.NormalizeLists(options);
            if (ExpressionAssignmentStatus.AutoExcluded(options, candidate.Name)) return;
            var registry = Registry(options);
            registry.ByName.TryGetValue(candidate.Name, out var autoKeys);
            if (HasManual(options, candidate.Name, autoKeys)) return;
            if (candidate.IsFaceEmo) EnsureExpressionSettings(options, candidate);
            if (autoKeys != null)
            {
                options.expressions.RemoveAll(binding => binding != null &&
                    string.Equals(binding.preset, candidate.Name, StringComparison.Ordinal) &&
                    autoKeys.Any(key => key.Matches(binding)));
                autoKeys.Clear();
            }
            foreach (var source in candidate.Bindings)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.blendShape)) continue;
                bool exists = options.expressions.Any(binding => binding != null &&
                    string.Equals(binding.preset, candidate.Name, StringComparison.Ordinal) &&
                    string.Equals(binding.rendererId, source.rendererId, StringComparison.Ordinal) &&
                    string.Equals(binding.blendShape, source.blendShape, StringComparison.Ordinal));
                if (exists) continue;
                var binding = new ExpressionBinding
                {
                    preset = candidate.Name,
                    rendererId = source.rendererId,
                    blendShape = source.blendShape,
                    weight = Mathf.Clamp01(source.weight)
                };
                options.expressions.Add(binding);
                if (!registry.ByName.TryGetValue(candidate.Name, out var keys))
                {
                    keys = new List<AutoBindingKey>();
                    registry.ByName[candidate.Name] = keys;
                }
                keys.Add(new AutoBindingKey
                {
                    RendererId = binding.rendererId,
                    BlendShape = binding.blendShape,
                    Weight = binding.weight
                });
            }
        }

        /// <summary>Removes only bindings created by this importer. Unknown origins are kept.</summary>
        internal static void RemoveAutoBindings(VrmExportOptions options, string name)
        {
            if (options == null || string.IsNullOrWhiteSpace(name)) return;
            ExpressionAssignmentStatus.NormalizeLists(options);
            var registry = Registry(options);
            if (!registry.ByName.TryGetValue(name, out var keys)) return;
            options.expressions.RemoveAll(binding => binding != null &&
                string.Equals(binding.preset, name, StringComparison.Ordinal) &&
                keys.Any(key => key.Matches(binding)));
            keys.Clear();
        }

        internal static ExpressionSettings SettingsFor(VrmExportOptions options, string name)
        {
            if (options == null || string.IsNullOrEmpty(name)) return null;
            var configured = options.expressionSettings?.Find(setting =>
                setting != null && setting.name == name);
            if (configured != null) return configured;
            if (!Scans.TryGetValue(options, out var scan)) return null;
            var candidate = scan.Candidates.FirstOrDefault(item => item != null &&
                string.Equals(item.Name, name, StringComparison.Ordinal));
            if (candidate == null) return null;
            return new ExpressionSettings
            {
                name = name,
                isBinary = candidate.IsBinary,
                overrideBlink = candidate.OverrideBlink,
                overrideLookAt = candidate.OverrideLookAt,
                overrideMouth = candidate.OverrideMouth
            };
        }

        internal static List<VrcMenuExpressionEntry> DiscoverMenuEntries(GameObject root,
            List<Finding> diagnostics = null)
        {
            var result = new List<VrcMenuExpressionEntry>();
            if (!root) return result;
            var descriptor = FindDescriptor(root);
            if (!descriptor) return result;
            using var data = new SerializedObject(descriptor);
            var customExpressions = data.FindProperty("customExpressions");
            if (customExpressions != null && !customExpressions.boolValue) return result;
            var rootMenu = data.FindProperty("expressionsMenu")?.objectReferenceValue;
            if (!rootMenu) return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            TraverseMenu(rootMenu, new List<ExpressionMenuAssignment>(), "", 0, result, seen,
                new HashSet<UnityEngine.Object>(), diagnostics);
            return result;
        }

        private static void TraverseMenu(UnityEngine.Object menuAsset,
            List<ExpressionMenuAssignment> gates, string parentPath, int depth,
            List<VrcMenuExpressionEntry> result, HashSet<string> seen,
            HashSet<UnityEngine.Object> visiting, List<Finding> diagnostics)
        {
            if (!menuAsset || depth > MaxMenuDepth || !visiting.Add(menuAsset)) return;
            try
            {
                using var data = new SerializedObject(menuAsset);
                var controls = data.FindProperty("controls");
                if (controls == null || !controls.isArray) return;
                for (int index = 0; index < controls.arraySize; index++)
                {
                    var control = controls.GetArrayElementAtIndex(index);
                    string controlName = control.FindPropertyRelative("name")?.stringValue ?? "";
                    string controlType = ReadControlTypeName(control.FindPropertyRelative("type"));
                    string parameter = control.FindPropertyRelative("parameter")
                        ?.FindPropertyRelative("name")?.stringValue ?? "";
                    float value = TryReadNumeric(control.FindPropertyRelative("value"), out float read)
                        ? read
                        : 1f;
                    string fullPath = string.IsNullOrEmpty(parentPath)
                        ? controlName
                        : (string.IsNullOrEmpty(controlName) ? parentPath : parentPath + "/" + controlName);

                    if (string.Equals(controlType, "SubMenu", StringComparison.OrdinalIgnoreCase))
                    {
                        var childGates = new List<ExpressionMenuAssignment>(gates);
                        if (!string.IsNullOrWhiteSpace(parameter))
                            Upsert(childGates, parameter, value);
                        var subMenu = control.FindPropertyRelative("subMenu")?.objectReferenceValue;
                        TraverseMenu(subMenu, childGates, fullPath, depth + 1, result, seen, visiting,
                            diagnostics);
                        continue;
                    }

                    if (IsPuppet(controlType))
                    {
                        AddPuppetEntries(control, controlName, controlType, parameter, fullPath, gates,
                            result, seen, diagnostics);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(parameter)) continue;
                    var assignments = new List<ExpressionMenuAssignment>(gates);
                    Upsert(assignments, parameter, value);
                    string label = FirstNonEmpty(controlName, parameter, fullPath);
                    string menuPath = FirstNonEmpty(fullPath, label, parameter);
                    if (!seen.Add(Signature(assignments, label, menuPath))) continue;
                    result.Add(new VrcMenuExpressionEntry
                    {
                        Label = label,
                        MenuPath = menuPath,
                        Parameter = parameter,
                        Value = value,
                        ControlType = controlType,
                        IsBinary = !string.Equals(controlType, "Float", StringComparison.OrdinalIgnoreCase),
                        Assignments = assignments
                    });
                }
            }
            finally
            {
                visiting.Remove(menuAsset);
            }
        }

        private static void AddPuppetEntries(SerializedProperty control, string controlName,
            string controlType, string controlParameter, string fullPath,
            List<ExpressionMenuAssignment> gates, List<VrcMenuExpressionEntry> result,
            HashSet<string> seen, List<Finding> diagnostics)
        {
            var axes = ReadPuppetAxes(control, controlType, controlParameter);
            if (axes.Count == 0)
            {
                diagnostics?.Add(new Finding(Severity.Warning, "CUSTOM_EXPRESSION_UNRESOLVED", fullPath,
                    Localizer.Format("expression.custom.puppet_without_axis",
                        FirstNonEmpty(controlName, controlParameter, fullPath))));
                return;
            }
            diagnostics?.Add(new Finding(Severity.Info, "CUSTOM_EXPRESSION_PUPPET_APPROXIMATED", fullPath,
                Localizer.Format("expression.custom.puppet_approximated",
                    FirstNonEmpty(controlName, fullPath))));

            foreach (var pose in PuppetPoses(axes, controlType))
            {
                var assignments = new List<ExpressionMenuAssignment>(gates);
                if (!string.IsNullOrWhiteSpace(controlParameter))
                    Upsert(assignments, controlParameter, 1f);
                for (int i = 0; i < axes.Count; i++)
                    Upsert(assignments, axes[i].Name, pose.Values[i]);

                string label = axes.Count == 1
                    ? FirstNonEmpty(controlName, axes[0].Label)
                    : FirstNonEmpty(controlName, fullPath) + " " + pose.Label;
                string menuPath = FirstNonEmpty(fullPath, label, axes[0].Name);
                if (!seen.Add(Signature(assignments, label, menuPath))) continue;
                result.Add(new VrcMenuExpressionEntry
                {
                    Label = label,
                    MenuPath = menuPath,
                    Parameter = axes[0].Name,
                    Value = pose.Values[0],
                    ControlType = controlType,
                    IsBinary = false,
                    PosePriority = pose.Corner ? 2 : 1,
                    Assignments = assignments
                });
            }
        }

        private sealed class PuppetPose
        {
            internal float[] Values;
            internal string Label;
            internal bool Corner;
        }

        private static List<PuppetPose> PuppetPoses(List<PuppetAxis> axes, string controlType)
        {
            var poses = new List<PuppetPose>();
            if (string.Equals(controlType, "RadialPuppet", StringComparison.OrdinalIgnoreCase))
            {
                poses.Add(new PuppetPose
                {
                    Values = new[] { 1f },
                    Label = ""
                });
                return poses;
            }

            for (int axis = 0; axis < axes.Count; axis++)
            {
                foreach (float value in new[] { -1f, 1f })
                {
                    var values = new float[axes.Count];
                    values[axis] = value;
                    poses.Add(new PuppetPose
                    {
                        Values = values,
                        Label = AxisLabel(axes[axis], axis) + (value < 0 ? " -" : " +")
                    });
                }
            }

            int combinations = 1 << axes.Count;
            for (int mask = 0; mask < combinations; mask++)
            {
                var values = new float[axes.Count];
                var parts = new List<string>(axes.Count);
                for (int axis = 0; axis < axes.Count; axis++)
                {
                    bool positive = (mask & (1 << axis)) != 0;
                    values[axis] = positive ? 1f : -1f;
                    parts.Add(AxisLabel(axes[axis], axis) + (positive ? "+" : "-"));
                }
                poses.Add(new PuppetPose
                {
                    Values = values,
                    Label = "(" + string.Join(",", parts) + ")",
                    Corner = true
                });
            }
            return poses;
        }

        private static string AxisLabel(PuppetAxis axis, int index) =>
            FirstNonEmpty(axis.Label, "Axis" + (index + 1).ToString(
                System.Globalization.CultureInfo.InvariantCulture));

        private sealed class PuppetAxis
        {
            internal string Name;
            internal string Label;
        }

        private static List<PuppetAxis> ReadPuppetAxes(SerializedProperty control, string controlType,
            string controlParameter)
        {
            var axes = new List<PuppetAxis>();
            int count = string.Equals(controlType, "RadialPuppet", StringComparison.OrdinalIgnoreCase)
                ? 1
                : (string.Equals(controlType, "TwoAxisPuppet", StringComparison.OrdinalIgnoreCase) ? 2 : 4);
            var subParameters = control.FindPropertyRelative("subParameters");
            var labels = control.FindPropertyRelative("labels");
            for (int i = 0; i < count; i++)
            {
                string name = subParameters != null && subParameters.isArray && i < subParameters.arraySize
                    ? subParameters.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue
                    : null;
                if (string.IsNullOrWhiteSpace(name) && i == 0) name = controlParameter;
                if (string.IsNullOrWhiteSpace(name)) continue;
                string label = labels != null && labels.isArray && i < labels.arraySize
                    ? labels.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue
                    : null;
                axes.Add(new PuppetAxis { Name = name, Label = label ?? "" });
            }
            return axes;
        }

        private static bool IsPuppet(string controlType) =>
            string.Equals(controlType, "RadialPuppet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(controlType, "TwoAxisPuppet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(controlType, "FourAxisPuppet", StringComparison.OrdinalIgnoreCase);

        private static void Upsert(List<ExpressionMenuAssignment> assignments, string parameter, float value)
        {
            if (assignments == null || string.IsNullOrWhiteSpace(parameter)) return;
            for (int i = 0; i < assignments.Count; i++)
            {
                if (!string.Equals(assignments[i].Parameter, parameter, StringComparison.Ordinal)) continue;
                assignments[i] = new ExpressionMenuAssignment(parameter, value);
                return;
            }
            assignments.Add(new ExpressionMenuAssignment(parameter, value));
        }

        private static string Signature(List<ExpressionMenuAssignment> assignments, string label, string path) =>
            path + "\n" + label + "\n" + string.Join("\n", assignments
                .OrderBy(assignment => assignment.Parameter, StringComparer.Ordinal)
                .Select(assignment => assignment.Parameter + "=" +
                    assignment.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

        internal static List<RuntimeAnimatorController> DiscoverFxControllers(GameObject root)
        {
            var result = new List<RuntimeAnimatorController>();
            if (!root) return result;
            var descriptor = FindDescriptor(root);
            if (descriptor)
            {
                using var data = new SerializedObject(descriptor);
                var customExpressions = data.FindProperty("customExpressions");
                if (customExpressions != null && !customExpressions.boolValue) return result;
                var layers = data.FindProperty("baseAnimationLayers");
                if (layers != null && layers.isArray)
                {
                    for (int index = 0; index < layers.arraySize; index++)
                    {
                        var layer = layers.GetArrayElementAtIndex(index);
                        var type = layer.FindPropertyRelative("type");
                        if (type == null || type.propertyType != SerializedPropertyType.Enum ||
                            type.enumValueIndex < 0 || type.enumValueIndex >= type.enumNames.Length ||
                            type.enumNames[type.enumValueIndex] != "FX") continue;
                        var isDefault = layer.FindPropertyRelative("isDefault");
                        if (isDefault != null && isDefault.boolValue) continue;
                        if (layer.FindPropertyRelative("animatorController")?.objectReferenceValue
                            is RuntimeAnimatorController controller && controller)
                            result.Add(controller);
                    }
                }
            }
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                string typeName = component.GetType().Name;
                if (typeName != "ModularAvatarMergeAnimator" &&
                    !(typeName.EndsWith("MergeAnimator", StringComparison.Ordinal) &&
                      (component.GetType().Namespace ?? "").StartsWith("nadena.dev.modular_avatar",
                          StringComparison.Ordinal))) continue;
                using var data = new SerializedObject(component);
                if (data.FindProperty("animator")?.objectReferenceValue
                    is RuntimeAnimatorController controller && controller)
                    result.Add(controller);
            }
            return result.Distinct().ToList();
        }

        private static Component FindDescriptor(GameObject root)
        {
            if (!root) return null;
            foreach (var component in root.GetComponents<Component>())
                if (component && component.GetType().Name == "VRCAvatarDescriptor") return component;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
                if (component && component.GetType().Name == "VRCAvatarDescriptor") return component;
            return null;
        }

        private static bool CustomExpressionsEnabled(GameObject root)
        {
            var descriptor = FindDescriptor(root);
            if (!descriptor) return true;
            using var data = new SerializedObject(descriptor);
            var property = data.FindProperty("customExpressions");
            return property == null || property.boolValue;
        }

        private static bool HasUnprocessedModularAvatar(GameObject root)
        {
            if (!root) return false;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                string name = component.GetType().Name;
                if (name == "ModularAvatarMenuItem" || name == "ModularAvatarMergeAnimator" ||
                    name == "ModularAvatarParameters") return true;
                if ((component.GetType().Namespace ?? "").StartsWith("nadena.dev.modular_avatar",
                    StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool IsToggleEntry(VrcMenuExpressionEntry entry) =>
            entry != null && (entry.IsBinary ||
                string.Equals(entry.ControlType, "Toggle", StringComparison.OrdinalIgnoreCase));

        private static IEnumerable<float> AlternateToggleValues(VrcMenuExpressionEntry entry,
            List<VrcMenuExpressionEntry> entries)
        {
            var seen = new HashSet<float>();
            float alternate = Mathf.Abs(entry.Value) <= 0.0001f ? 1f : 0f;
            if (seen.Add(alternate)) yield return alternate;
            foreach (var other in entries)
            {
                if (other == null || ReferenceEquals(other, entry) ||
                    !string.Equals(other.Parameter, entry.Parameter, StringComparison.Ordinal)) continue;
                if (Mathf.Abs(other.Value - entry.Value) <= 0.0001f) continue;
                if (seen.Add(other.Value)) yield return other.Value;
            }
        }

        private static List<ExpressionMenuAssignment> WithParameterValue(
            IEnumerable<ExpressionMenuAssignment> assignments, string parameter, float value)
        {
            var result = new List<ExpressionMenuAssignment>();
            bool replaced = false;
            foreach (var assignment in assignments)
            {
                if (assignment == null || string.IsNullOrWhiteSpace(assignment.Parameter)) continue;
                if (string.Equals(assignment.Parameter, parameter, StringComparison.Ordinal))
                {
                    result.Add(new ExpressionMenuAssignment(parameter, value));
                    replaced = true;
                }
                else
                {
                    result.Add(new ExpressionMenuAssignment(assignment.Parameter, assignment.Value));
                }
            }
            if (!replaced) result.Add(new ExpressionMenuAssignment(parameter, value));
            return result;
        }

        private static bool IsRadialPuppet(VrcMenuExpressionEntry entry) =>
            entry != null &&
            string.Equals(entry.ControlType, "RadialPuppet", StringComparison.OrdinalIgnoreCase);

        private static bool ReferencesParameter(AnimatorStateTransition transition, string parameter)
        {
            if (!transition || string.IsNullOrWhiteSpace(parameter)) return false;
            foreach (var condition in transition.conditions)
                if (string.Equals(condition.parameter, parameter, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>
        /// Collects states that a toggle parameter switches to and that have no motion clip.
        /// Only states whose whole parameter-switched group is empty are reported so a
        /// working state with a clip is never described as an empty motion state.
        /// </summary>
        private static List<EmptyMotionStateInfo> EmptyMotionStates(AnimatorController controller,
            string parameter)
        {
            var result = new List<EmptyMotionStateInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (controller == null || string.IsNullOrWhiteSpace(parameter)) return result;
            foreach (var layer in controller.layers)
                CollectEmptyMotionStates(layer.stateMachine, parameter, result, seen, 0, false);
            return result;
        }

        private static void CollectEmptyMotionStates(AnimatorStateMachine machine, string parameter,
            List<EmptyMotionStateInfo> result, HashSet<string> seen, int depth, bool ancestorHasBehaviours)
        {
            if (!machine || depth > MaxMenuDepth) return;
            bool machineHasBehaviours = ancestorHasBehaviours ||
                (machine.behaviours != null && machine.behaviours.Length > 0);
            var referenced = new List<AnimatorState>();
            foreach (var child in machine.states)
            {
                var state = child.state;
                if (!state) continue;
                foreach (var transition in state.transitions)
                {
                    if (!ReferencesParameter(transition, parameter)) continue;
                    if (!referenced.Contains(state)) referenced.Add(state);
                    if (transition.destinationState &&
                        !referenced.Contains(transition.destinationState))
                        referenced.Add(transition.destinationState);
                }
            }
            foreach (var transition in machine.anyStateTransitions)
            {
                if (!ReferencesParameter(transition, parameter) ||
                    !transition.destinationState) continue;
                if (!referenced.Contains(transition.destinationState))
                    referenced.Add(transition.destinationState);
            }
            if (referenced.Count > 0 && machine.defaultState &&
                !referenced.Contains(machine.defaultState))
                referenced.Add(machine.defaultState);
            bool allEmpty = referenced.Count > 0 &&
                referenced.All(state => state && !state.motion);
            if (allEmpty)
            {
                foreach (var state in referenced)
                {
                    bool hasBehaviour = machineHasBehaviours || StateHasBehaviours(state);
                    if (seen.Add(state.name))
                    {
                        result.Add(new EmptyMotionStateInfo(state.name, hasBehaviour));
                        continue;
                    }
                    int index = result.FindIndex(item =>
                        string.Equals(item.Name, state.name, StringComparison.Ordinal));
                    if (index >= 0 && hasBehaviour && !result[index].HasBehaviour)
                        result[index] = new EmptyMotionStateInfo(state.name, true);
                }
            }
            foreach (var child in machine.stateMachines)
                CollectEmptyMotionStates(child.stateMachine, parameter, result, seen, depth + 1,
                    machineHasBehaviours);
        }

        private static List<EmptyMotionStateInfo> EmptyMotionTimeStates(AnimatorController controller,
            string parameter)
        {
            var result = new List<EmptyMotionStateInfo>();
            if (controller == null || string.IsNullOrWhiteSpace(parameter)) return result;
            foreach (var layer in controller.layers)
                CollectEmptyMotionTimeStates(layer.stateMachine, parameter, result, 0, false);
            return result;
        }

        private static void CollectEmptyMotionTimeStates(AnimatorStateMachine machine, string parameter,
            List<EmptyMotionStateInfo> result, int depth, bool ancestorHasBehaviours)
        {
            if (!machine || depth > MaxMenuDepth) return;
            bool machineHasBehaviours = ancestorHasBehaviours ||
                (machine.behaviours != null && machine.behaviours.Length > 0);
            foreach (var child in machine.states)
            {
                var state = child.state;
                if (!state || !state.timeParameterActive ||
                    !string.Equals(state.timeParameter, parameter, StringComparison.Ordinal) ||
                    state.motion) continue;
                result.Add(new EmptyMotionStateInfo(state.name,
                    machineHasBehaviours || StateHasBehaviours(state)));
            }
            foreach (var child in machine.stateMachines)
                CollectEmptyMotionTimeStates(child.stateMachine, parameter, result, depth + 1,
                    machineHasBehaviours);
        }

        private static bool StateHasBehaviours(AnimatorState state) =>
            state && state.behaviours != null && state.behaviours.Length > 0;

        private static bool HasStateBehaviour(IEnumerable<EmptyMotionStateInfo> states) =>
            states != null && states.Any(state => state.HasBehaviour);

        private static string JoinEmptyMotionStateNames(IEnumerable<EmptyMotionStateInfo> states) =>
            string.Join(", ", states.Select(state => state.Name).Distinct());

        private sealed class EmptyMotionStateInfo
        {
            internal readonly string Name;
            internal readonly bool HasBehaviour;

            internal EmptyMotionStateInfo(string name, bool hasBehaviour)
            {
                Name = name;
                HasBehaviour = hasBehaviour;
            }
        }

        private static void ReadControllerParameters(IEnumerable<RuntimeAnimatorController> controllers,
            Dictionary<string, float> defaults, Dictionary<string, ExpressionParameterKind> kinds)
        {
            foreach (var runtime in controllers)
            {
                if (!ExpressionAnimatorSampler.Unwrap(runtime, out var controller)) continue;
                foreach (var parameter in controller.parameters)
                {
                    if (string.IsNullOrWhiteSpace(parameter.name)) continue;
                    switch (parameter.type)
                    {
                        case AnimatorControllerParameterType.Bool:
                            defaults[parameter.name] = parameter.defaultBool ? 1f : 0f;
                            kinds[parameter.name] = ExpressionParameterKind.Bool;
                            break;
                        case AnimatorControllerParameterType.Int:
                            defaults[parameter.name] = parameter.defaultInt;
                            kinds[parameter.name] = ExpressionParameterKind.Int;
                            break;
                        case AnimatorControllerParameterType.Float:
                            defaults[parameter.name] = parameter.defaultFloat;
                            kinds[parameter.name] = ExpressionParameterKind.Float;
                            break;
                        case AnimatorControllerParameterType.Trigger:
                            defaults[parameter.name] = 0f;
                            kinds[parameter.name] = ExpressionParameterKind.Trigger;
                            break;
                    }
                }
            }
        }

        private static void ReadExpressionParameterDefaults(GameObject root,
            Dictionary<string, float> defaults, Dictionary<string, ExpressionParameterKind> kinds)
        {
            var descriptor = FindDescriptor(root);
            if (!descriptor) return;
            using var data = new SerializedObject(descriptor);
            var customExpressions = data.FindProperty("customExpressions");
            if (customExpressions != null && !customExpressions.boolValue) return;
            var asset = data.FindProperty("expressionParameters")?.objectReferenceValue;
            if (!asset) return;
            using var assetData = new SerializedObject(asset);
            var parameters = assetData.FindProperty("parameters");
            if (parameters == null || !parameters.isArray) return;
            for (int index = 0; index < parameters.arraySize; index++)
            {
                var parameter = parameters.GetArrayElementAtIndex(index);
                string name = parameter.FindPropertyRelative("name")?.stringValue;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var kindProperty = parameter.FindPropertyRelative("valueType");
                string kindName = ReadEnumName(kindProperty);
                ExpressionParameterKind kind = ExpressionParameterKind.Float;
                if (kindName == "Bool") kind = ExpressionParameterKind.Bool;
                else if (kindName == "Int") kind = ExpressionParameterKind.Int;
                else if (kindName == "Float") kind = ExpressionParameterKind.Float;
                if (TryReadNumeric(parameter.FindPropertyRelative("defaultValue"), out float value))
                    defaults[name] = value;
                kinds[name] = kind;
            }
        }

        private static bool ControllerHasBehaviours(IEnumerable<RuntimeAnimatorController> controllers)
        {
            foreach (var runtime in controllers)
            {
                if (!ExpressionAnimatorSampler.Unwrap(runtime, out var controller)) continue;
                foreach (var layer in controller.layers)
                    if (MachineHasBehaviours(layer.stateMachine, 0)) return true;
            }
            return false;
        }

        private static bool MachineHasBehaviours(AnimatorStateMachine machine, int depth)
        {
            if (!machine || depth > MaxMenuDepth) return false;
            if (machine.behaviours != null && machine.behaviours.Length > 0) return true;
            foreach (var state in machine.states)
                if (state.state && state.state.behaviours != null && state.state.behaviours.Length > 0)
                    return true;
            foreach (var child in machine.stateMachines)
                if (MachineHasBehaviours(child.stateMachine, depth + 1)) return true;
            return false;
        }

        private static bool IsGestureParameter(string parameter) =>
            !string.IsNullOrEmpty(parameter) &&
            GestureParameters.Contains(parameter, StringComparer.OrdinalIgnoreCase);

        private static string ReadControlTypeName(SerializedProperty property)
        {
            string name = ReadEnumName(property);
            if (!string.IsNullOrEmpty(name)) return name;
            if (property == null) return "Toggle";
            switch (property.intValue)
            {
                case 101: return "Button";
                case 102: return "Toggle";
                case 103: return "SubMenu";
                case 201: return "TwoAxisPuppet";
                case 202: return "FourAxisPuppet";
                case 203: return "RadialPuppet";
                default: return "Toggle";
            }
        }

        private static string ReadEnumName(SerializedProperty property)
        {
            if (property == null || property.propertyType != SerializedPropertyType.Enum) return null;
            var names = property.enumNames;
            if (names == null || property.enumValueIndex < 0 || property.enumValueIndex >= names.Length)
                return null;
            return names[property.enumValueIndex];
        }

        private static bool TryReadNumeric(SerializedProperty property, out float value)
        {
            value = 0f;
            if (property == null) return false;
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float:
                    value = property.floatValue;
                    break;
                case SerializedPropertyType.Integer:
                    value = property.intValue;
                    break;
                case SerializedPropertyType.Boolean:
                    value = property.boolValue ? 1f : 0f;
                    break;
                default:
                    return false;
            }
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            return "";
        }

        private static string JoinDetails(IEnumerable<string> details, int limit = 5)
        {
            var list = (details ?? Enumerable.Empty<string>())
                .Where(detail => !string.IsNullOrWhiteSpace(detail)).ToList();
            string joined = string.Join(" / ", list.Take(limit));
            if (list.Count > limit)
                joined += " " + Localizer.Format("expression.custom.more_details", list.Count - limit);
            return joined;
        }

        private static string FormatValue(float value) =>
            value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Keeps Unicode labels; only control characters and empty names are removed.</summary>
        internal static string NormalizeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var builder = new System.Text.StringBuilder(value.Length);
            foreach (char character in value.Trim())
            {
                if (char.IsControl(character)) continue;
                builder.Append(character);
            }
            string result = builder.ToString().Trim();
            if (result.Length > 64)
            {
                int length = 64;
                if (char.IsHighSurrogate(result[length - 1])) length--;
                result = result.Substring(0, length).Trim();
            }
            return result;
        }

        private static void Store(VrmExportOptions options, VrcCustomExpressionScan scan)
        {
            if (options == null || scan == null) return;
            Scans.Remove(options);
            Scans.Add(options, scan);
        }
    }
}
