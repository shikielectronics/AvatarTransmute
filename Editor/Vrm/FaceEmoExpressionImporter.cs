using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class FaceEmoExpressionInfo
    {
        internal string Group = "";
        internal string SourceLabel = "FaceEmo";
        internal string StateName = "";
        internal string MappedPreset = "";
        internal int ParameterValue;
        internal int PatternValue = -1;
        internal bool BlinkDisabled;
        internal bool MouthMorphCancel;
        internal bool TrackingEyesAnimation;
        internal bool TrackingMouthAnimation;
        internal bool DefaultFace;
        internal bool FromSourceMenu;
        internal AnimationClip Clip;
        internal List<ExpressionMenuAssignment> Assignments = new List<ExpressionMenuAssignment>();
    }

    internal sealed class FaceEmoDescription
    {
        internal bool Detected;
        internal RuntimeAnimatorController Controller;
        internal List<VrcMenuExpressionEntry> Entries = new List<VrcMenuExpressionEntry>();
        internal List<FaceEmoExpressionInfo> DefaultFaces = new List<FaceEmoExpressionInfo>();
        internal List<string> Modes = new List<string>();
        internal List<Finding> Findings = new List<Finding>();
        internal int ExpressionCount;
        internal int MergedClipCount;
        internal int SkippedStateCount;
        internal int MachineryLayerCount;
    }

    internal static class FaceEmoExpressionImporter
    {
        internal const string ExpressionParameter = "SYNC_EM_EMOTE";
        internal const string PatternParameter = "EM_EMOTE_PATTERN";

        private static readonly string[] EmotionPresets =
            { "happy", "angry", "sad", "relaxed", "surprised" };

        private static readonly string[] MachineryLayerTokens =
        {
            "faceemotecontrol", "faceemotesetcontrol", "faceemotelock", "inputconverter",
            "mouthmorphcanceller", "hai_gesturesmoothing", "bypass"
        };

        internal static bool IsFaceEmoParameter(VrcMenuExpressionEntry entry)
        {
            if (entry == null) return false;
            var assignments = entry.EffectiveAssignments().ToArray();
            if (assignments.Length == 0) return false;
            return assignments.Any(assignment => IsFaceEmoParameter(assignment.Parameter));
        }

        internal static List<ExpressionBinding> SampleClip(GameObject root, AnimationClip clip,
            string preset, out bool partial, out string failure)
        {
            partial = false;
            failure = null;
            if (!root || !clip)
            {
                failure = Localizer.Get("expression.faceemo.no_clip");
                return null;
            }
            var temporary = new VrmExportOptions();
            AvatarReport report;
            try
            {
                report = VrcExpressionImporter.Assign(root, clip,
                    AutomaticAssignment.SampleTime(clip), preset, temporary);
            }
            catch (Exception exception)
            {
                failure = exception.Message;
                return null;
            }
            partial = report.findings.Any(finding => finding != null &&
                finding.severity == Severity.Warning &&
                (finding.code == "EXPRESSION_UNSUPPORTED_CURVES" ||
                 finding.code == "EXPRESSION_BINDING_SKIPPED" ||
                 finding.code == "EXPRESSION_NON_MORPH" ||
                 finding.code == "EXPRESSION_PATH_RECOVERED"));
            var bindings = temporary.expressions.Where(binding => binding != null &&
                string.Equals(binding.preset, preset, StringComparison.Ordinal)).ToList();
            if (bindings.Count == 0)
            {
                var reason = report.findings.FirstOrDefault(finding => finding != null &&
                    finding.severity == Severity.Warning);
                failure = reason?.message ?? Localizer.Get("expression.faceemo.no_shapes");
            }
            return bindings;
        }

        private static bool IsFaceEmoParameter(string parameter)
        {
            if (string.IsNullOrWhiteSpace(parameter)) return false;
            return string.Equals(parameter, ExpressionParameter, StringComparison.Ordinal) ||
                string.Equals(parameter, PatternParameter, StringComparison.Ordinal) ||
                parameter.StartsWith("EM_EMOTE_", StringComparison.Ordinal) ||
                parameter.StartsWith("CN_", StringComparison.Ordinal) ||
                parameter.StartsWith("SYNC_CN_", StringComparison.Ordinal) ||
                parameter.StartsWith("FaceEmo_Hai_", StringComparison.Ordinal) ||
                string.Equals(parameter, "SYNC_EM_EMOTE", StringComparison.Ordinal);
        }

        internal static FaceEmoDescription Describe(GameObject root,
            IReadOnlyList<RuntimeAnimatorController> controllers,
            IReadOnlyList<VrcMenuExpressionEntry> menuEntries)
        {
            var description = new FaceEmoDescription();
            if (controllers == null) return description;
            AnimatorController controller = null;
            foreach (var runtime in controllers)
            {
                if (!runtime || !ExpressionAnimatorSampler.Unwrap(runtime, out var candidate)) continue;
                if (!IsFaceEmoController(candidate)) continue;
                controller = candidate;
                description.Controller = runtime;
                break;
            }
            if (controller == null) return description;

            description.Detected = true;
            var source = FaceEmoSourceReader.TryRead(root, controller);
            description.Modes = ReadModeNames(controller, source);
            description.MachineryLayerCount = controller.layers.Count(layer =>
                IsMachineryLayer(layer.name));
            if (description.MachineryLayerCount > 0)
                description.Findings.Add(new Finding(Severity.Info, "FACEEMO_MACHINERY_EXCLUDED",
                    controller.name, Localizer.Format("expression.faceemo.machinery_excluded",
                        description.MachineryLayerCount)));

            var selectors = BuildStateSelectors(controller);
            var menuByValue = BuildMenuMap(menuEntries);
            var menuByLabel = BuildLabelMap(menuEntries);
            var byClip = new Dictionary<AnimationClip, FaceEmoExpressionInfo>();
            int playerLayer = FindLayer(controller, "faceemoteplayer");
            if (playerLayer >= 0)
            {
                WalkExpressionStates(controller, playerLayer, selectors,
                    menuByValue, menuByLabel, description, byClip, source);
            }

            AddDefaultFaces(controller, source, description, byClip);
            if (description.MergedClipCount > 0)
                description.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MERGED",
                    controller.name, Localizer.Format("expression.faceemo.merged_clips",
                        description.MergedClipCount)));
            if (description.SkippedStateCount > 0)
                description.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_UNSELECTABLE",
                    controller.name, Localizer.Format("expression.faceemo.skipped_states",
                        description.SkippedStateCount)));

            foreach (var info in byClip.Values)
            {
                AnalyzeClip(info.Clip, out bool blink, out bool mouth);
                info.BlinkDisabled = blink || info.TrackingEyesAnimation;
                info.MouthMorphCancel = mouth || info.TrackingMouthAnimation;
            }
            ApplySourceFlags(source, byClip.Values);

            var usedPresets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var info in byClip.Values
                         .OrderBy(item => ModeOrder(description.Modes, item.Group))
                         .ThenBy(item => item.ParameterValue)
                         .ThenBy(item => item.StateName, StringComparer.Ordinal))
            {
                string preset = MapPreset(info.StateName, info.Clip ? info.Clip.name : "");
                if (string.IsNullOrEmpty(preset) || !usedPresets.Add(preset)) continue;
                info.MappedPreset = preset;
                description.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MAPPED",
                    info.StateName, Localizer.Format("expression.faceemo.mapped", info.StateName,
                        preset, info.Clip ? info.Clip.name : "")));
            }

            foreach (var info in byClip.Values)
            {
                var assignments = new List<ExpressionMenuAssignment>(info.Assignments);
                if (assignments.Count == 0)
                {
                    assignments.Add(new ExpressionMenuAssignment(ExpressionParameter,
                        info.ParameterValue));
                    if (info.PatternValue >= 0)
                        assignments.Add(new ExpressionMenuAssignment(PatternParameter,
                            info.PatternValue));
                }
                description.Entries.Add(new VrcMenuExpressionEntry
                {
                    Label = info.StateName,
                    MenuPath = "FaceEmo/" + (string.IsNullOrEmpty(info.Group) ? "Expressions" : info.Group) +
                        "/" + info.StateName,
                    Parameter = ExpressionParameter,
                    Value = info.ParameterValue,
                    ControlType = "Toggle",
                    IsBinary = true,
                    FaceEmo = info,
                    Assignments = assignments
                });
            }
            description.ExpressionCount = byClip.Count;
            description.Findings.Add(new Finding(Severity.Info, "FACEEMO_DETECTED",
                description.Controller ? description.Controller.name : (root ? root.name : ""),
                Localizer.Format("expression.faceemo.detected",
                    description.Modes.Count, description.ExpressionCount,
                    description.DefaultFaces.Count)));
            if (source != null)
                description.Findings.Add(new Finding(Severity.Info, "FACEEMO_SOURCE_MENU_READ",
                    source.Path ?? "", Localizer.Format("expression.faceemo.source_read",
                        source.Modes.Count)));
            return description;
        }

        internal static void RegisterDefaultFace(GameObject root, VrmExportOptions options,
            VrcCustomExpressionScan scan, FaceEmoDescription description, bool register)
        {
            if (!root || options == null || scan == null || description == null ||
                description.DefaultFaces.Count == 0) return;
            var info = description.DefaultFaces[0];
            if (!info.Clip) return;
            var candidate = new VrcCustomExpressionCandidate
            {
                Name = "neutral",
                Label = string.IsNullOrWhiteSpace(info.StateName) ? "neutral" : info.StateName,
                MenuPath = "FaceEmo/" + (string.IsNullOrEmpty(info.Group) ? "Expressions" : info.Group),
                Group = info.Group,
                SourceLabel = info.SourceLabel,
                IsFaceEmo = true,
                MappedPreset = true,
                IsBinary = false,
                Enabled = true,
                OverrideBlink = ExpressionOverride.none,
                OverrideLookAt = ExpressionOverride.none,
                OverrideMouth = ExpressionOverride.none,
                Bindings = new List<ExpressionBinding>()
            };
            bool existing = options.expressions.Any(binding => binding != null &&
                    string.Equals(binding.preset, "neutral", StringComparison.Ordinal)) ||
                options.expressionMaterials.Any(binding => binding != null &&
                    string.Equals(binding.preset, "neutral", StringComparison.Ordinal));
            if (ExpressionAssignmentStatus.AutoExcluded(options, "neutral"))
            {
                candidate.Enabled = false;
                scan.Candidates.Add(candidate);
                scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_DISABLED", "neutral",
                    Localizer.Format("expression.faceemo.disabled", info.StateName, "neutral")));
                return;
            }
            candidate.ExistingManual = existing;
            candidate.MergedIntoExisting = existing;
            if (existing)
            {
                candidate.Bindings = options.expressions.Where(binding => binding != null &&
                    string.Equals(binding.preset, "neutral", StringComparison.Ordinal)).ToList();
                scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_EXPRESSION_MERGED", "neutral",
                    Localizer.Format("expression.faceemo.merged", info.StateName,
                        "FaceEmo/default face")));
                scan.Candidates.Add(candidate);
                return;
            }
            if (!register)
            {
                scan.Candidates.Add(candidate);
                return;
            }

            var temporary = new VrmExportOptions();
            AvatarReport report;
            try
            {
                report = VrcExpressionImporter.Assign(root, info.Clip,
                    AutomaticAssignment.SampleTime(info.Clip), "neutral", temporary);
            }
            catch (Exception exception)
            {
                scan.Findings.Add(new Finding(Severity.Warning, "FACEEMO_DEFAULT_FACE_SKIPPED",
                    info.StateName, Localizer.Format("expression.faceemo.default_skipped",
                        info.StateName, exception.Message)));
                return;
            }
            var bindings = temporary.expressions.Where(binding => binding != null &&
                string.Equals(binding.preset, "neutral", StringComparison.Ordinal)).ToList();
            if (bindings.Count == 0)
            {
                scan.Findings.Add(new Finding(Severity.Warning, "FACEEMO_DEFAULT_FACE_SKIPPED",
                    info.StateName, Localizer.Format("expression.faceemo.default_skipped",
                        info.StateName, Localizer.Get("expression.faceemo.no_shapes"))));
                return;
            }
            foreach (var binding in bindings)
                options.expressions.Add(binding);
            candidate.Bindings = bindings;
            scan.Candidates.Add(candidate);
            scan.Findings.Add(new Finding(Severity.Info, "FACEEMO_DEFAULT_FACE_NEUTRAL",
                "neutral", Localizer.Format("expression.faceemo.default_neutral",
                    info.StateName, bindings.Count)));
            foreach (var finding in report.findings.Where(finding =>
                         finding != null && finding.code == "EXPRESSION_UNSUPPORTED_CURVES"))
                scan.Findings.Add(finding);
        }

        private static bool IsFaceEmoController(AnimatorController controller)
        {
            if (controller == null) return false;
            bool player = false, setControl = false, control = false, defaultFace = false,
                mouthCanceller = false;
            foreach (var layer in controller.layers)
            {
                string name = Normalize(layer.name);
                if (name.Contains("faceemoteplayer")) player = true;
                if (name.Contains("faceemotesetcontrol")) setControl = true;
                if (name.Contains("faceemotecontrol")) control = true;
                if (name.Contains("defaultface")) defaultFace = true;
                if (name.Contains("mouthmorphcanceller")) mouthCanceller = true;
            }
            bool sync = controller.parameters.Any(parameter =>
                string.Equals(parameter.name, ExpressionParameter, StringComparison.Ordinal));
            bool emotePrefix = controller.parameters.Any(parameter =>
                !string.IsNullOrEmpty(parameter.name) &&
                parameter.name.StartsWith("EM_EMOTE_", StringComparison.Ordinal));
            bool haiPrefix = controller.parameters.Any(parameter =>
                !string.IsNullOrEmpty(parameter.name) &&
                parameter.name.StartsWith("FaceEmo_Hai_", StringComparison.Ordinal));
            return (sync && (player || setControl || control || (defaultFace && mouthCanceller))) ||
                (emotePrefix && setControl && control) ||
                (sync && haiPrefix && player);
        }

        private static List<string> ReadModeNames(AnimatorController controller, FaceEmoSourceData source)
        {
            var modes = new List<string>();
            int layerIndex = FindLayer(controller, "faceemotesetcontrol");
            if (layerIndex >= 0)
            {
                var machine = controller.layers[layerIndex].stateMachine;
                foreach (var child in machine.stateMachines)
                    AddModeName(modes, child.stateMachine ? child.stateMachine.name : "");
            }
            if (source != null)
                foreach (var mode in source.Modes)
                    AddModeName(modes, mode.Name);
            return modes;
        }

        private static void AddModeName(List<string> modes, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!modes.Contains(name, StringComparer.OrdinalIgnoreCase)) modes.Add(name);
        }

        private static bool IsMachineryLayer(string layerName)
        {
            string name = Normalize(layerName);
            return MachineryLayerTokens.Any(token => name.Contains(token));
        }

        private static int FindLayer(AnimatorController controller, string token)
        {
            for (int index = 0; index < controller.layers.Length; index++)
                if (Normalize(controller.layers[index].name).Contains(token)) return index;
            return -1;
        }

        private sealed class StateSelector
        {
            internal int Value = int.MinValue;
            internal int Pattern = int.MinValue;
            internal List<ExpressionMenuAssignment> Assignments = new List<ExpressionMenuAssignment>();
        }

        private static Dictionary<int, StateSelector> BuildStateSelectors(AnimatorController controller)
        {
            var selectors = new Dictionary<int, StateSelector>();
            for (int layerIndex = 0; layerIndex < controller.layers.Length; layerIndex++)
            {
                var machine = controller.layers[layerIndex].stateMachine;
                if (!machine) continue;
                WalkMachines(machine, 0, current =>
                {
                    foreach (var state in current.states)
                        if (state.state)
                            foreach (var transition in state.state.transitions)
                                CollectSelector(selectors, transition);
                    foreach (var transition in current.anyStateTransitions)
                        CollectSelector(selectors, transition);
                    foreach (var transition in current.entryTransitions)
                        CollectSelector(selectors, transition);
                });
            }
            return selectors;
        }

        private static void CollectSelector(Dictionary<int, StateSelector> selectors,
            AnimatorTransitionBase transition)
        {
            if (transition == null || !transition.destinationState) return;
            int id = transition.destinationState.GetInstanceID();
            if (!selectors.TryGetValue(id, out var selector))
                selectors[id] = selector = new StateSelector();
            foreach (var condition in transition.conditions)
            {
                if (string.Equals(condition.parameter, ExpressionParameter, StringComparison.Ordinal))
                {
                    if (condition.mode == AnimatorConditionMode.Equals)
                        selector.Value = Mathf.RoundToInt(condition.threshold);
                }
                else if (string.Equals(condition.parameter, PatternParameter, StringComparison.Ordinal))
                {
                    if (condition.mode == AnimatorConditionMode.Equals)
                        selector.Pattern = Mathf.RoundToInt(condition.threshold);
                }
            }
        }

        private static Dictionary<int, List<VrcMenuExpressionEntry>> BuildMenuMap(
            IReadOnlyList<VrcMenuExpressionEntry> menuEntries)
        {
            var map = new Dictionary<int, List<VrcMenuExpressionEntry>>();
            if (menuEntries == null) return map;
            foreach (var entry in menuEntries)
            {
                if (entry == null) continue;
                foreach (var assignment in entry.EffectiveAssignments())
                {
                    if (!string.Equals(assignment.Parameter, ExpressionParameter,
                            StringComparison.Ordinal)) continue;
                    int value = Mathf.RoundToInt(assignment.Value);
                    if (!map.TryGetValue(value, out var list))
                        map[value] = list = new List<VrcMenuExpressionEntry>();
                    if (!list.Contains(entry)) list.Add(entry);
                }
            }
            return map;
        }

        private static Dictionary<string, VrcMenuExpressionEntry> BuildLabelMap(
            IReadOnlyList<VrcMenuExpressionEntry> menuEntries)
        {
            var map = new Dictionary<string, VrcMenuExpressionEntry>(StringComparer.OrdinalIgnoreCase);
            if (menuEntries == null) return map;
            foreach (var entry in menuEntries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Label)) continue;
                if (!entry.EffectiveAssignments().Any(assignment =>
                        string.Equals(assignment.Parameter, ExpressionParameter, StringComparison.Ordinal)))
                    continue;
                if (!map.ContainsKey(entry.Label)) map[entry.Label] = entry;
            }
            return map;
        }

        private static void WalkExpressionStates(AnimatorController controller, int layerIndex,
            Dictionary<int, StateSelector> selector,
            Dictionary<int, List<VrcMenuExpressionEntry>> menuByValue,
            Dictionary<string, VrcMenuExpressionEntry> menuByLabel,
            FaceEmoDescription description,
            Dictionary<AnimationClip, FaceEmoExpressionInfo> byClip,
            FaceEmoSourceData source)
        {
            var machine = controller.layers[layerIndex].stateMachine;
            WalkStates(machine, layerIndex, false, 0,
                onState: null,
                onClip: (state, clip, machinery) =>
                {
                    if (machinery)
                    {
                        description.SkippedStateCount++;
                        return;
                    }
                    selector.TryGetValue(state.GetInstanceID(), out var selected);
                    menuByLabel.TryGetValue(state.name, out var labelled);
                    int value = selected != null && selected.Value != int.MinValue
                        ? selected.Value
                        : labelled != null ? Mathf.RoundToInt(labelled.Value) : int.MinValue;
                    if (value == int.MinValue)
                    {
                        description.SkippedStateCount++;
                        description.Findings.Add(new Finding(Severity.Info,
                            "FACEEMO_EXPRESSION_UNSELECTABLE", state.name,
                            Localizer.Format("expression.faceemo.unselectable", state.name)));
                        return;
                    }
                    if (byClip.TryGetValue(clip, out var existing))
                    {
                        description.MergedClipCount++;
                        ReadStateTracking(state, out bool mergedEyes, out bool mergedMouth);
                        existing.TrackingEyesAnimation |= mergedEyes;
                        existing.TrackingMouthAnimation |= mergedMouth;
                        if (existing.ParameterValue > value) existing.ParameterValue = value;
                        if (selected != null && selected.Pattern != int.MinValue &&
                            existing.PatternValue < 0) existing.PatternValue = selected.Pattern;
                        return;
                    }
                    ReadStateTracking(state, out bool trackingEyes, out bool trackingMouth);
                    var info = new FaceEmoExpressionInfo
                    {
                        StateName = state.name,
                        ParameterValue = value,
                        TrackingEyesAnimation = trackingEyes,
                        TrackingMouthAnimation = trackingMouth,
                        Clip = clip
                    };
                    VrcMenuExpressionEntry menu = null;
                    if (selected != null && selected.Value != int.MinValue &&
                        menuByValue.TryGetValue(value, out var list))
                        menu = list.FirstOrDefault(entry => string.Equals(entry.Label, state.name,
                                   StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();
                    if (menu == null && labelled != null) menu = labelled;
                    if (selected != null) info.PatternValue = selected.Pattern;
                    if (menu != null)
                    {
                        info.FromSourceMenu = true;
                        info.Group = ModeFromMenu(menu.MenuPath, description.Modes);
                        info.Assignments = menu.EffectiveAssignments().Select(assignment =>
                            new ExpressionMenuAssignment(assignment.Parameter, assignment.Value)).ToList();
                        if (info.PatternValue < 0)
                        {
                            var pattern = info.Assignments.FirstOrDefault(assignment =>
                                string.Equals(assignment.Parameter, PatternParameter,
                                    StringComparison.Ordinal));
                            if (pattern != null) info.PatternValue = Mathf.RoundToInt(pattern.Value);
                        }
                    }
                    if (string.IsNullOrEmpty(info.Group))
                        info.Group = ModeFromPattern(info.PatternValue, description.Modes);
                    if (string.IsNullOrEmpty(info.Group))
                        info.Group = description.Modes.Count == 1 ? description.Modes[0] : "FaceEmo";
                    if (selected != null && selected.Pattern != int.MinValue)
                        info.PatternValue = selected.Pattern;
                    byClip[clip] = info;
                });
        }

        private static void AddDefaultFaces(AnimatorController controller, FaceEmoSourceData source,
            FaceEmoDescription description,
            Dictionary<AnimationClip, FaceEmoExpressionInfo> byClip)
        {
            if (source != null && source.DefaultClip)
            {
                description.DefaultFaces.Add(new FaceEmoExpressionInfo
                {
                    StateName = source.DefaultModeName,
                    Group = source.DefaultModeName,
                    MappedPreset = "neutral",
                    DefaultFace = true,
                    FromSourceMenu = true,
                    Clip = source.DefaultClip
                });
                return;
            }
            int layerIndex = FindLayer(controller, "defaultface");
            if (layerIndex < 0) return;
            WalkStates(controller.layers[layerIndex].stateMachine, layerIndex, false, 0,
                onState: null,
                onClip: (state, clip, machinery) =>
                {
                    if (machinery || byClip.ContainsKey(clip)) return;
                    ReadStateTracking(state, out bool trackingEyes, out bool trackingMouth);
                    description.DefaultFaces.Add(new FaceEmoExpressionInfo
                    {
                        StateName = state.name,
                        Group = description.Modes.Count > 0 ? description.Modes[0] : "FaceEmo",
                        MappedPreset = "neutral",
                        DefaultFace = true,
                        TrackingEyesAnimation = trackingEyes,
                        TrackingMouthAnimation = trackingMouth,
                        Clip = clip
                    });
                });
        }

        private static void ApplySourceFlags(FaceEmoSourceData source,
            IEnumerable<FaceEmoExpressionInfo> expressions)
        {
            if (source == null) return;
            foreach (var info in expressions)
            {
                if (!info.Clip) continue;
                foreach (var mode in source.Modes)
                    if (mode.TryGetFlags(info.Clip, out bool blink, out bool mouth))
                    {
                        info.BlinkDisabled |= !blink;
                        info.MouthMorphCancel |= mouth;
                    }
            }
        }

        private static string ModeFromMenu(string path, List<string> modes)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            var segments = path.Split('/');
            foreach (var segment in segments)
                foreach (var mode in modes)
                    if (string.Equals(segment, mode, StringComparison.OrdinalIgnoreCase))
                        return mode;
            return "";
        }

        private static string ModeFromPattern(int pattern, List<string> modes)
        {
            if (pattern < 0 || pattern >= modes.Count) return "";
            return modes[pattern];
        }

        private static int ModeOrder(List<string> modes, string group)
        {
            int index = modes.FindIndex(mode =>
                string.Equals(mode, group, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? int.MaxValue : index;
        }

        private static string MapPreset(string label, string clipName)
        {
            foreach (string preset in EmotionPresets)
            {
                if (MatchesPreset(preset, label) || MatchesPreset(preset, clipName)) return preset;
            }
            return "";
        }

        private static bool MatchesPreset(string preset, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (AutomaticAssignment.Matches(preset, value)) return true;
            return value.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(part => AutomaticAssignment.Matches(preset, part));
        }

        private static void ReadStateTracking(AnimatorState state, out bool eyesAnimation,
            out bool mouthAnimation)
        {
            eyesAnimation = false;
            mouthAnimation = false;
            if (!state) return;
            var behaviours = state.behaviours;
            if (behaviours == null) return;
            foreach (var behaviour in behaviours)
            {
                if (!behaviour) continue;
                Type type = behaviour.GetType();
                if (type.Name.IndexOf("TrackingControl", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (IsTrackingAnimation(type, behaviour, "trackingEyes")) eyesAnimation = true;
                if (IsTrackingAnimation(type, behaviour, "trackingMouth")) mouthAnimation = true;
            }
        }

        private static bool IsTrackingAnimation(Type type, object behaviour, string fieldName)
        {
            try
            {
                var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance);
                if (field == null) return false;
                object value = field.GetValue(behaviour);
                if (value == null) return false;
                if (field.FieldType.IsEnum)
                {
                    string name = Enum.GetName(field.FieldType, value);
                    if (string.Equals(name, "Animation", StringComparison.Ordinal)) return true;
                }
                return Convert.ToInt32(value) >= 2;
            }
            catch
            {
                return false;
            }
        }

        private static void AnalyzeClip(AnimationClip clip, out bool blinkDisabled,
            out bool mouthCancel)
        {
            blinkDisabled = false;
            mouthCancel = false;
            if (!clip) return;
            float time = AutomaticAssignment.SampleTime(clip);
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) continue;
                if (binding.type != null &&
                    (typeof(MonoBehaviour).IsAssignableFrom(binding.type) ||
                     typeof(StateMachineBehaviour).IsAssignableFrom(binding.type)) &&
                    binding.type.Name.IndexOf("TrackingControl", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string property = binding.propertyName ?? "";
                    bool eyes = property.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool mouth = property.IndexOf("mouth", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!eyes && !mouth) continue;
                    float value = curve.Evaluate(time);
                    string enumName = TrackingEnumName(binding.type, property, value);
                    bool animation = string.Equals(enumName, "Animation", StringComparison.Ordinal) ||
                        (enumName == null && value >= 2);
                    if (eyes && animation) blinkDisabled = true;
                    if (mouth && animation) mouthCancel = true;
                    continue;
                }
                if (!binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                string shape = binding.propertyName.Substring("blendShape.".Length);
                float weight = curve.Evaluate(time);
                if (weight < 50f) continue;
                if (AutomaticAssignment.Matches("blink", shape) ||
                    AutomaticAssignment.Matches("blinkLeft", shape) ||
                    AutomaticAssignment.Matches("blinkRight", shape) ||
                    AutomaticAssignment.FacialPart("blink", shape))
                    blinkDisabled = true;
                if (IsMouthShape(shape)) mouthCancel = true;
            }
        }

        private static string TrackingEnumName(Type type, string property, float value)
        {
            try
            {
                var field = type.GetField(property, BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance);
                if (field == null || !field.FieldType.IsEnum) return null;
                return Enum.GetName(field.FieldType, Mathf.RoundToInt(value));
            }
            catch
            {
                return null;
            }
        }

        private static bool IsMouthShape(string shape)
        {
            string normalized = Normalize(shape);
            if (normalized.Contains("mouth") || normalized.Contains("mth") ||
                normalized.Contains("kuti") || normalized.Contains("口")) return true;
            return EmotionPresets.Any(preset => AutomaticAssignment.FacialPart(preset, shape)) ||
                AutomaticAssignment.FacialPart("aa", shape) ||
                AutomaticAssignment.FacialPart("ih", shape) ||
                AutomaticAssignment.FacialPart("ou", shape) ||
                AutomaticAssignment.FacialPart("ee", shape) ||
                AutomaticAssignment.FacialPart("oh", shape);
        }

        private static void WalkMachines(AnimatorStateMachine machine, int depth,
            Action<AnimatorStateMachine> visit)
        {
            if (!machine || depth > 32) return;
            visit(machine);
            foreach (var child in machine.stateMachines)
                WalkMachines(child.stateMachine, depth + 1, visit);
        }

        private static void WalkStates(AnimatorStateMachine machine, int layerIndex, bool machinery,
            int depth, Action<AnimatorState> onState, Action<AnimatorState, AnimationClip, bool> onClip)
        {
            if (!machine || depth > 32) return;
            bool subtreeMachinery = machinery || IsMachineryName(machine.name);
            foreach (var child in machine.states)
            {
                var state = child.state;
                if (!state) continue;
                onState?.Invoke(state);
                var motion = state.motion;
                if (motion is AnimationClip clip && clip)
                    onClip?.Invoke(state, clip, subtreeMachinery || IsMachineryName(state.name));
            }
            foreach (var child in machine.stateMachines)
                WalkStates(child.stateMachine, layerIndex, subtreeMachinery, depth + 1, onState, onClip);
        }

        private static bool IsMachineryName(string name)
        {
            string normalized = Normalize(name);
            if (normalized.Length == 0) return false;
            if (normalized == "empty" || normalized == "bypass" || normalized == "init" ||
                normalized == "gate" || normalized == "inoverride") return true;
            if (normalized.StartsWith("afk", StringComparison.Ordinal)) return true;
            return normalized.Contains("dancegimmick") || normalized.Contains("indicatorsound");
        }

        private static string Normalize(string value) =>
            new string((value ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        private sealed class FaceEmoSourceMode
        {
            internal string Name = "";
            internal bool ChangeDefaultFace;
            internal AnimationClip DefaultClip;
            internal readonly Dictionary<AnimationClip, FlagPair> Flags =
                new Dictionary<AnimationClip, FlagPair>();

            internal bool TryGetFlags(AnimationClip clip, out bool blink, out bool mouth)
            {
                blink = true;
                mouth = false;
                if (clip && Flags.TryGetValue(clip, out var flags))
                {
                    blink = flags.Blink;
                    mouth = flags.Mouth;
                    return true;
                }
                return false;
            }
        }

        private sealed class FlagPair
        {
            internal bool Blink = true;
            internal bool Mouth;
        }

        private sealed class FaceEmoSourceData
        {
            internal string Path;
            internal string DefaultModeName = "";
            internal AnimationClip DefaultClip;
            internal readonly List<FaceEmoSourceMode> Modes = new List<FaceEmoSourceMode>();
        }

        private static class FaceEmoSourceReader
        {
            private const string ProjectTypeName = "Suzuryg.FaceEmo.Components.FaceEmoProject";
            private static FaceEmoSourceData cached;
            private static string cachedPath;

            internal static FaceEmoSourceData TryRead(GameObject root, AnimatorController controller)
            {
                var type = FindType(ProjectTypeName);
                if (type == null) return null;
                var clips = new HashSet<AnimationClip>(controller.animationClips
                    .Where(clip => clip));
                FaceEmoSourceData best = null;
                int bestScore = 0;
                foreach (var entry in FindProjectAssets(root, type))
                {
                    var asset = entry.Asset;
                    if (!asset) continue;
                    string path = AssetDatabase.GetAssetPath(asset);
                    FaceEmoSourceData data;
                    if (cached != null && string.Equals(cachedPath, path, StringComparison.Ordinal))
                        data = cached;
                    else
                        data = Read(asset);
                    if (data == null) continue;
                    int score = data.Modes
                        .SelectMany(mode => mode.Flags.Keys.Concat(new[] { mode.DefaultClip }))
                        .Where(clip => clip && clips.Contains(clip)).Distinct().Count();
                    if (entry.Referenced) score += 1;
                    if (score > bestScore)
                    {
                        best = data;
                        bestScore = score;
                    }
                }
                if (best == null) return null;
                cached = best;
                cachedPath = best.Path;
                return best;
            }

            private sealed class ProjectAsset
            {
                internal UnityEngine.Object Asset;
                internal bool Referenced;
            }

            private static List<ProjectAsset> FindProjectAssets(GameObject root, Type type)
            {
                var result = new List<ProjectAsset>();
                var seen = new HashSet<UnityEngine.Object>();
                if (root)
                {
                    foreach (var component in root.GetComponentsInChildren<Component>(true))
                    {
                        if (!component) continue;
                        try
                        {
                            using var serialized = new SerializedObject(component);
                            var iterator = serialized.GetIterator();
                            while (iterator.NextVisible(true))
                            {
                                if (iterator.propertyType != SerializedPropertyType.ObjectReference)
                                    continue;
                                var value = iterator.objectReferenceValue;
                                if (!value || !type.IsInstanceOfType(value) || !seen.Add(value))
                                    continue;
                                result.Add(new ProjectAsset { Asset = value, Referenced = true });
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                foreach (string guid in AssetDatabase.FindAssets("t:" + type.Name))
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                    var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(assetPath);
                    if (asset && type.IsInstanceOfType(asset) && seen.Add(asset))
                        result.Add(new ProjectAsset { Asset = asset });
                }
                return result;
            }

            private static FaceEmoSourceData Read(UnityEngine.Object asset)
            {
                try
                {
                    using var main = new SerializedObject(asset);
                    var menuProperty = main.FindProperty("SerializableMenu");
                    var menu = menuProperty?.objectReferenceValue;
                    if (!menu) return null;
                    using var menuData = new SerializedObject(menu);
                    var registered = menuData.FindProperty("Registered")?.objectReferenceValue;
                    if (!registered) return null;
                    using var registeredData = new SerializedObject(registered);
                    var modes = registeredData.FindProperty("Modes");
                    var ids = registeredData.FindProperty("Ids");
                    var types = registeredData.FindProperty("Types");
                    string defaultId = menuData.FindProperty("DefaultSelection")?.stringValue;
                    if (modes == null || !modes.isArray) return null;

                    var data = new FaceEmoSourceData { Path = AssetDatabase.GetAssetPath(asset) };
                    int defaultIndex = -1;
                    if (ids != null && ids.isArray)
                    {
                        for (int index = 0; index < ids.arraySize; index++)
                        {
                            if (!string.Equals(ids.GetArrayElementAtIndex(index)?.stringValue,
                                    defaultId, StringComparison.Ordinal))
                                continue;
                            if (types == null || !types.isArray)
                            {
                                defaultIndex = index;
                                break;
                            }
                            if (index >= types.arraySize ||
                                types.GetArrayElementAtIndex(index).enumValueIndex != 0)
                                break;
                            int modeIndex = 0;
                            for (int typeIndex = 0;
                                 typeIndex < index && typeIndex < types.arraySize; typeIndex++)
                            {
                                if (types.GetArrayElementAtIndex(typeIndex).enumValueIndex == 0)
                                    modeIndex++;
                            }
                            defaultIndex = modeIndex;
                            break;
                        }
                    }
                    for (int index = 0; index < modes.arraySize; index++)
                    {
                        var modeAsset = modes.GetArrayElementAtIndex(index).objectReferenceValue;
                        if (!modeAsset) continue;
                        var mode = ReadMode(modeAsset);
                        if (mode == null) continue;
                        data.Modes.Add(mode);
                        if (index == defaultIndex || (defaultIndex < 0 && mode.ChangeDefaultFace &&
                            !data.DefaultClip))
                        {
                            data.DefaultModeName = mode.Name;
                            data.DefaultClip = mode.DefaultClip;
                        }
                    }
                    if (!data.DefaultClip && data.Modes.Count > 0)
                    {
                        data.DefaultModeName = data.Modes[0].Name;
                        data.DefaultClip = data.Modes[0].DefaultClip;
                    }
                    return data;
                }
                catch
                {
                    return null;
                }
            }

            private static FaceEmoSourceMode ReadMode(UnityEngine.Object modeAsset)
            {
                using var modeData = new SerializedObject(modeAsset);
                var mode = new FaceEmoSourceMode
                {
                    Name = modeData.FindProperty("DisplayName")?.stringValue ?? "",
                    ChangeDefaultFace = modeData.FindProperty("ChangeDefaultFace")?.boolValue ?? false,
                    DefaultClip = ResolveClip(modeData.FindProperty("Animation")?.objectReferenceValue)
                };
                if (string.IsNullOrWhiteSpace(mode.Name)) mode.Name = modeAsset.name;
                bool modeBlink = modeData.FindProperty("BlinkEnabled")?.boolValue ?? true;
                bool modeMouth = modeData.FindProperty("MouthMorphCancelerEnabled")?.boolValue ?? false;
                var branches = modeData.FindProperty("Branches");
                if (branches != null && branches.isArray)
                {
                    for (int index = 0; index < branches.arraySize; index++)
                    {
                        var branchAsset = branches.GetArrayElementAtIndex(index).objectReferenceValue;
                        if (!branchAsset) continue;
                        using var branchData = new SerializedObject(branchAsset);
                        bool blink = branchData.FindProperty("BlinkEnabled")?.boolValue ?? modeBlink;
                        bool mouth = branchData.FindProperty("MouthMorphCancelerEnabled")?.boolValue ??
                            modeMouth;
                        AddBranchClip(mode, branchData, "BaseAnimation", blink, mouth);
                        AddBranchClip(mode, branchData, "LeftHandAnimation", blink, mouth);
                        AddBranchClip(mode, branchData, "RightHandAnimation", blink, mouth);
                        AddBranchClip(mode, branchData, "BothHandsAnimation", blink, mouth);
                    }
                }
                return mode;
            }

            private static void AddBranchClip(FaceEmoSourceMode mode, SerializedObject branchData,
                string propertyName, bool blink, bool mouth)
            {
                var clip = ResolveClip(branchData.FindProperty(propertyName)?.objectReferenceValue);
                if (!clip) return;
                if (mode.Flags.TryGetValue(clip, out var flags))
                {
                    flags.Blink &= blink;
                    flags.Mouth |= mouth;
                }
                else
                {
                    mode.Flags[clip] = new FlagPair { Blink = blink, Mouth = mouth };
                }
            }

            private static AnimationClip ResolveClip(UnityEngine.Object value)
            {
                if (value is AnimationClip clip) return clip;
                if (!value) return null;
                try
                {
                    using var data = new SerializedObject(value);
                    string guid = data.FindProperty("GUID")?.stringValue;
                    if (string.IsNullOrWhiteSpace(guid)) return null;
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    return string.IsNullOrEmpty(path) ? null :
                        AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                }
                catch
                {
                    return null;
                }
            }

            private static Type FindType(string fullName)
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        var type = assembly.GetType(fullName, false);
                        if (type != null) return type;
                    }
                    catch
                    {
                    }
                }
                return null;
            }
        }
    }
}
