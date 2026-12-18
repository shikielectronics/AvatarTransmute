using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>Bundled motions offered by the spring/physics preview.</summary>
    internal enum SpringPreviewMotion
    {
        Rest,
        Idle,
        Walk,
        Jog,
        Sprint,
        Jump,
        CrouchWalk,
        Dance,
        Roll,
        Punch,
        Sword
    }

    /// <summary>
    /// Maps the viewer presets to the extracted UAL Humanoid clips under Editor/PreviewMotions.
    /// </summary>
    internal static class PreviewMotionCatalog
    {
        private static readonly SpringPreviewMotion[] Bundled =
        {
            SpringPreviewMotion.Idle, SpringPreviewMotion.Walk, SpringPreviewMotion.Jog,
            SpringPreviewMotion.Sprint, SpringPreviewMotion.Jump, SpringPreviewMotion.CrouchWalk,
            SpringPreviewMotion.Dance, SpringPreviewMotion.Roll, SpringPreviewMotion.Punch,
            SpringPreviewMotion.Sword
        };

        private static string folder;

        internal static IReadOnlyList<SpringPreviewMotion> Motions => Bundled;

        internal static string FileName(SpringPreviewMotion motion)
        {
            switch (motion)
            {
                case SpringPreviewMotion.Idle: return "idle.anim";
                case SpringPreviewMotion.Walk: return "walk.anim";
                case SpringPreviewMotion.Jog: return "jog.anim";
                case SpringPreviewMotion.Sprint: return "sprint.anim";
                case SpringPreviewMotion.Jump: return "jump.anim";
                case SpringPreviewMotion.CrouchWalk: return "crouch_walk.anim";
                case SpringPreviewMotion.Dance: return "dance.anim";
                case SpringPreviewMotion.Roll: return "roll.anim";
                case SpringPreviewMotion.Punch: return "punch.anim";
                case SpringPreviewMotion.Sword: return "sword.anim";
                default: return null;
            }
        }

        internal static string Folder
        {
            get
            {
                if (!string.IsNullOrEmpty(folder) && AssetDatabase.IsValidFolder(folder)) return folder;
                folder = LocateFolder();
                return folder;
            }
        }

        internal static string ResolvePath(SpringPreviewMotion motion)
        {
            string file = FileName(motion);
            string root = Folder;
            if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(root)) return null;
            string path = root.TrimEnd('/') + "/" + file;
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path) ? path : null;
        }

        internal static AnimationClip Load(SpringPreviewMotion motion)
        {
            string path = ResolvePath(motion);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        private static string LocateFolder()
        {
            try
            {
                foreach (string guid in AssetDatabase.FindAssets("idle t:AnimationClip"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid).Replace('\\', '/');
                    if (!path.EndsWith("/PreviewMotions/idle.anim", StringComparison.OrdinalIgnoreCase))
                        continue;
                    return path.Substring(0, path.Length - "/idle.anim".Length);
                }
            }
            catch (Exception) { }

            try
            {
                foreach (string guid in AssetDatabase.FindAssets("HumanoidClipMotion t:MonoScript"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid).Replace('\\', '/');
                    if (!path.EndsWith("/UI/Next/Preview/HumanoidClipMotion.cs",
                            StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = path.Substring(0,
                        path.Length - "/UI/Next/Preview/HumanoidClipMotion.cs".Length) +
                        "/PreviewMotions";
                    if (AssetDatabase.IsValidFolder(candidate)) return candidate;
                }
            }
            catch (Exception) { }
            return null;
        }
    }

    /// <summary>
    /// Applies a project Humanoid AnimationClip to a loaded preview avatar. The pose is sampled
    /// immediately before each spring fixed step so the exported SpringBones react to the clip
    /// instead of the rest pose.
    /// <para>
    /// <see cref="AnimationClip.SampleAnimation"/> does not drive Humanoid muscle curves. The clip
    /// is evaluated here as muscle curves and written through <see cref="HumanPoseHandler"/>,
    /// which works in edit mode and for objects that live in a preview scene (the preview clone is
    /// moved into a <c>PreviewRenderUtility</c> scene). Root motion curves are ignored so the
    /// preview framing and the shake/wind offsets stay in control of the root transform.
    /// </para>
    /// </summary>
    internal sealed class HumanoidClipMotion : IDisposable
    {
        private struct MuscleCurve
        {
            internal int Index;
            internal AnimationCurve Curve;
        }

        private GameObject root;
        private Animator animator;
        private AnimationClip clip;
        private HumanPoseHandler poseHandler;
        private HumanPose humanPose;
        private HumanPose restPose;
        private bool hasRestPose;
        private MuscleCurve[] muscleCurves;
        private float time;
        private bool disposed;
        private string error;

        internal bool IsBound => root && animator && animator.avatar && animator.avatar.isHuman &&
            poseHandler != null;
        internal bool HasClip => clip != null && IsBound;
        internal AnimationClip Clip => clip;
        internal float Time => time;
        internal bool Loop { get; set; } = true;
        internal string Error => error;

        /// <summary>
        /// A clip is usable when Unity marks it as Humanoid or when it drives Animator muscle
        /// properties (programmatically built humanoid clips may not set humanMotion).
        /// </summary>
        internal static bool IsHumanoidClip(AnimationClip value)
        {
            if (value == null) return false;
            if (value.humanMotion) return true;
            return AnimationUtility.GetCurveBindings(value)
                .Any(binding => binding.type == typeof(Animator));
        }

        internal bool Bind(GameObject target)
        {
            Unbind();
            error = null;
            if (disposed)
            {
                error = "The Humanoid clip player has been disposed.";
                return false;
            }
            if (!target)
            {
                error = "No preview avatar is available for the AnimationClip.";
                return false;
            }
            Animator found = null;
            foreach (var candidate in target.GetComponentsInChildren<Animator>(true))
            {
                if (candidate && candidate.avatar && candidate.avatar.isHuman)
                {
                    found = candidate;
                    break;
                }
            }
            if (!found)
            {
                error = "The preview avatar has no Humanoid Animator.";
                return false;
            }
            HumanPoseHandler handler = null;
            try
            {
                handler = new HumanPoseHandler(found.avatar, found.transform);
                handler.GetHumanPose(ref restPose);
            }
            catch (Exception exception)
            {
                if (handler != null)
                {
                    try { handler.Dispose(); }
                    catch (Exception) { }
                }
                error = "The Humanoid pose handler could not be created: " +
                    exception.GetBaseException().Message;
                return false;
            }
            if (restPose.muscles == null || restPose.muscles.Length != HumanTrait.MuscleCount)
                restPose.muscles = new float[HumanTrait.MuscleCount];
            root = target;
            animator = found;
            poseHandler = handler;
            hasRestPose = true;
            time = 0f;
            if (clip != null && IsHumanoidClip(clip)) RebuildCurves();
            return true;
        }

        internal void Unbind()
        {
            if (poseHandler != null)
            {
                try { poseHandler.Dispose(); }
                catch (Exception) { }
            }
            poseHandler = null;
            root = null;
            animator = null;
            hasRestPose = false;
            restPose = default;
            time = 0f;
            muscleCurves = null;
        }

        internal bool SetClip(AnimationClip value)
        {
            error = null;
            if (disposed)
            {
                error = "The Humanoid clip player has been disposed.";
                return false;
            }
            if (value != null && !IsHumanoidClip(value))
            {
                clip = null;
                muscleCurves = null;
                time = 0f;
                error = "The selected AnimationClip is not a Humanoid clip.";
                return false;
            }
            clip = value;
            time = 0f;
            RebuildCurves();
            if (HasClip) Sample(0f);
            return true;
        }

        internal void Step(float deltaTime)
        {
            if (!HasClip) return;
            if (float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || deltaTime <= 0f) return;
            float length = clip.length;
            if (length <= 1e-5f) return;
            time += deltaTime;
            time = Loop
                ? Mathf.Repeat(time, length)
                : Mathf.Min(time, length);
            Sample(time);
        }

        internal void Reset()
        {
            time = 0f;
            if (HasClip) Sample(0f);
        }

        /// <summary>Writes the rest pose captured at bind time back to the avatar.</summary>
        internal void RestoreRestPose()
        {
            if (!IsBound || !hasRestPose) return;
            try
            {
                var pose = restPose;
                poseHandler.SetHumanPose(ref pose);
                error = null;
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
            }
        }

        private void RebuildCurves()
        {
            muscleCurves = null;
            if (clip == null || !IsHumanoidClip(clip)) return;
            var map = MuscleIndexMap.Value;
            var curves = new List<MuscleCurve>();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.type != typeof(Animator) || !string.IsNullOrEmpty(binding.path)) continue;
                if (!map.TryGetValue(binding.propertyName, out int index)) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) continue;
                curves.Add(new MuscleCurve { Index = index, Curve = curve });
            }
            muscleCurves = curves.ToArray();
            if (humanPose.muscles == null || humanPose.muscles.Length != HumanTrait.MuscleCount)
                humanPose.muscles = new float[HumanTrait.MuscleCount];
        }

        private void Sample(float sampleTime)
        {
            if (!HasClip) return;
            if (muscleCurves == null) RebuildCurves();
            if (muscleCurves == null || muscleCurves.Length == 0) return;
            try
            {
                // Read the current root transform so the preview keeps its framing and the
                // shake/wind offsets; only the muscle pose is replaced by the clip.
                poseHandler.GetHumanPose(ref humanPose);
                // GetHumanPose/SetHumanPose do not round-trip the body position when the
                // Animator root is not at the world origin, which accumulated a drift on every
                // sample. Pin the body to the bind-time pose and let only muscles come from the
                // clip; root motion is ignored and shake/wind move the root transform instead.
                if (hasRestPose)
                {
                    humanPose.bodyPosition = restPose.bodyPosition;
                    humanPose.bodyRotation = restPose.bodyRotation;
                }
                if (humanPose.muscles == null || humanPose.muscles.Length != HumanTrait.MuscleCount)
                    humanPose.muscles = new float[HumanTrait.MuscleCount];
                if (hasRestPose && restPose.muscles != null &&
                    restPose.muscles.Length == humanPose.muscles.Length)
                    Array.Copy(restPose.muscles, humanPose.muscles, humanPose.muscles.Length);
                else
                    Array.Clear(humanPose.muscles, 0, humanPose.muscles.Length);
                for (int i = 0; i < muscleCurves.Length; i++)
                {
                    var entry = muscleCurves[i];
                    humanPose.muscles[entry.Index] = entry.Curve.Evaluate(sampleTime);
                }
                poseHandler.SetHumanPose(ref humanPose);
                error = null;
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
            }
        }

        private static readonly Lazy<Dictionary<string, int>> MuscleIndexMap =
            new Lazy<Dictionary<string, int>>(BuildMuscleIndexMap);

        private static Dictionary<string, int> BuildMuscleIndexMap()
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < HumanTrait.MuscleCount; i++)
            {
                string name = HumanTrait.MuscleName[i];
                map[name] = i;
                string clipName = FingerClipName(name);
                if (clipName != null) map[clipName] = i;
            }
            return map;
        }

        /// <summary>
        /// Unity stores finger muscles under hand-relative names ("LeftHand.Index.1 Stretched")
        /// while <see cref="HumanTrait.MuscleName"/> uses "Left Index 1 Stretched".
        /// </summary>
        private static string FingerClipName(string muscleName)
        {
            var parts = muscleName.Split(' ');
            if (parts.Length < 3) return null;
            if (parts[0] != "Left" && parts[0] != "Right") return null;
            string hand = parts[0] + "Hand." + parts[1];
            if (parts.Length == 3 && parts[2] == "Spread") return hand + " Spread";
            if (parts.Length == 4 && parts[3] == "Stretched")
                return hand + "." + parts[2] + " Stretched";
            return null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Unbind();
            clip = null;
            error = null;
        }
    }
}
