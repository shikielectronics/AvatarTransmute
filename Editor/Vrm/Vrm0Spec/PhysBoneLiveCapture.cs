using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>PhysBone values of one rig transform (curves already evaluated, Unity space).</summary>
    internal struct LiveJointValues
    {
        public float pull, spring, stiffness, gravity, gravityFalloff, immobile, maxAngleX, maxAngleZ;
        /// <summary>PhysBone limitRotation (Euler degrees, Unity space).</summary>
        public Vector3 limitEuler;
    }

    /// <summary>
    /// Transform-free description of one chain for the Ultra capture rig. Geometry is in the same
    /// glTF rest space as <see cref="SimChain"/>; the rig is built in Unity space (X mirrored).
    /// </summary>
    internal sealed class LiveRigSpec
    {
        public SimChain chain;
        /// <summary>Rest world rotation of the chain's kinematic parent (glTF space).</summary>
        public Quaternion parentRestRotation = Quaternion.identity;
        /// <summary>Rest world rotations of the n joints and the tip (glTF space).</summary>
        public Quaternion[] restRotations;
        /// <summary>Values of the n joints and the tip.</summary>
        public LiveJointValues[] values;
        public string version = "Version_1_1", integration = "Simplified", immobileType = "AllMotion", limitType = "None";
    }

    internal sealed class LiveCaptureJob
    {
        public string key;
        public string kind;
        public LiveRigSpec rig;
        public SimMotion motion;
    }

    /// <summary>
    /// A batch of Ultra captures yielded by the export coroutine. A staged (UI) export driver calls
    /// <see cref="TryStart"/> and waits for <see cref="IsDone"/>; a synchronous driver ignores it and
    /// the converter falls back to the reference solver.
    /// </summary>
    internal sealed class PhysBoneLiveCaptureRequest
    {
        public readonly List<LiveCaptureJob> Jobs = new List<LiveCaptureJob>();
        public bool Started { get; internal set; }
        public bool IsDone { get; internal set; }
        public string FailureReason { get; internal set; }
        public int Captured { get; internal set; }
        internal bool AbortRequested;

        /// <summary>Starts the Play Mode capture; false if it could not start (FailureReason set).</summary>
        public bool TryStart() => PhysBoneLiveCapture.Start(this);

        public void Abort() => AbortRequested = true;
    }

    /// <summary>In-memory plus Library/ disk cache of captured reference trajectories.</summary>
    internal static class PhysBoneLiveCache
    {
        private static readonly Dictionary<string, SimTrajectory> memory = new Dictionary<string, SimTrajectory>(StringComparer.Ordinal);
        private static readonly object gate = new object();
        private const int FileMagic = 0x41544C43; // "ATLC"
        /// <summary>Test hook: when set, the disk store is skipped.</summary>
        internal static bool DisableDisk;

        internal static string Directory =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", "AvatarTransmute", "PhysBoneLiveCache");

        internal static bool TryGet(string key, out SimTrajectory trajectory)
        {
            lock (gate)
                if (memory.TryGetValue(key, out trajectory)) return true;
            trajectory = DisableDisk ? null : Load(key);
            if (trajectory == null) return false;
            lock (gate) memory[key] = trajectory;
            return true;
        }

        internal static void Put(string key, SimTrajectory trajectory)
        {
            lock (gate) memory[key] = trajectory;
            if (DisableDisk) return;
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                string path = Path.Combine(Directory, key + ".bin");
                string temp = path + ".tmp";
                using (var writer = new BinaryWriter(File.Create(temp)))
                {
                    writer.Write(FileMagic);
                    writer.Write(trajectory.Frames);
                    writer.Write(trajectory.Joints);
                    foreach (var frame in trajectory.tails)
                        foreach (var v in frame) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: PhysBone実機採取キャッシュを保存できませんでした: " + error.Message);
            }
        }

        internal static void ClearMemory() { lock (gate) memory.Clear(); }

        private static SimTrajectory Load(string key)
        {
            try
            {
                string path = Path.Combine(Directory, key + ".bin");
                if (!File.Exists(path)) return null;
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (reader.ReadInt32() != FileMagic) return null;
                    int frames = reader.ReadInt32(), joints = reader.ReadInt32();
                    if (frames <= 0 || joints <= 0 || frames > 100000 || joints > 4096) return null;
                    var t = new SimTrajectory { tails = new Vector3[frames][] };
                    for (int f = 0; f < frames; f++)
                    {
                        t.tails[f] = new Vector3[joints];
                        for (int j = 0; j < joints; j++) t.tails[f][j] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    return t;
                }
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// Ultra mode (theory v3 method A): every reference excitation is played on a real VRCPhysBone in
    /// Play Mode. One rig per (chain, excitation), all simulated in parallel at a fixed 60 Hz step.
    /// The whole scene is deactivated during the capture (avatars, NDMF apply-on-play, export
    /// copies) and restored afterwards; Play Mode reverts the rest.
    /// </summary>
    internal static class PhysBoneLiveCapture
    {
        internal const string CaptureVersion = "ultra-1";
        private const string PhysBoneTypeName = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        private const string PhysBoneManagerTypeName = "VRC.Dynamics.PhysBoneManager";
        private const string SdkCompletionStage = "VRC.SystemsPlayerLoop+VRCAvatarDynamicsComplete";
        private const float Step = 1f / 60f;
        private const float RigSpacing = 6f;
        private const int ManagerWaitFrames = 600, WarmupFrames = 10, FirstStepWaitFrames = 120;
        /// <summary>Entering Play Mode can be slow the first time (shader warm-up, SDK init); after that, any
        /// 60 s without a frame is a stall.</summary>
        private const double EnterTimeoutSeconds = 300d, StallTimeoutSeconds = 60d;

        private sealed class InputStage { }
        private sealed class SampleStage { }

        private sealed class Rig
        {
            public LiveCaptureJob job;
            public GameObject root;
            public Transform parent;
            public Transform[] bones; // n joints + tip
            public Vector3 offset;
            public Quaternion parentRestUnity;
            public Vector3[][] tails;
        }

        private sealed class Session
        {
            public PhysBoneLiveCaptureRequest request;
            public List<Rig> rigs = new List<Rig>();
            public Rig calibration;
            public List<(GameObject go, bool prefabOverride)> deactivated = new List<(GameObject, bool)>();
            public List<Scene> cleanScenes = new List<Scene>();
            public float oldCaptureDeltaTime;
            public bool oldOptionsEnabled;
            public EnterPlayModeOptions oldOptions;
            public bool loopInstalled, exitRequested, finalized, activated, started;
            public int managerWait, warmup, firstStepWait, frame, frames;
            public double deadline;
            public string failure;
        }

        private static Session current;

        /// <summary>Last session's state trace (Library/AvatarTransmute/PhysBoneLiveCache/capture.log).</summary>
        private static void Trace(string message, bool reset = false)
        {
            try
            {
                System.IO.Directory.CreateDirectory(PhysBoneLiveCache.Directory);
                string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine;
                string path = Path.Combine(PhysBoneLiveCache.Directory, "capture.log");
                if (reset) File.WriteAllText(path, line); else File.AppendAllText(path, line);
            }
            catch { }
        }

        internal static bool Busy => current != null;

        internal static Type PhysBoneType() => FindLoadedType(PhysBoneTypeName);

        /// <summary>Identifies the SDK build so cached captures are not reused across SDK updates.</summary>
        internal static string SdkFingerprint()
        {
            var type = PhysBoneType();
            if (type == null) return "nosdk";
            var assembly = type.Assembly;
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return assembly.GetName().Name + "/" + (info ?? assembly.GetName().Version?.ToString() ?? "?");
        }

        // ---------- keys ----------

        internal static string Key(LiveRigSpec rig, string kind, SimMotion motion, string sdk)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                w.Write(CaptureVersion); w.Write(sdk ?? ""); w.Write(kind ?? "");
                w.Write(rig.version); w.Write(rig.integration); w.Write(rig.immobileType); w.Write(rig.limitType);
                void V(Vector3 v) { w.Write(Q(v.x)); w.Write(Q(v.y)); w.Write(Q(v.z)); }
                void R(Quaternion q) { if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w); w.Write(Q(q.x)); w.Write(Q(q.y)); w.Write(Q(q.z)); w.Write(Q(q.w)); }
                V(rig.chain.parentPosition);
                foreach (var j in rig.chain.joints) V(j);
                V(rig.chain.leafTail);
                R(rig.parentRestRotation);
                foreach (var q in rig.restRotations) R(q);
                foreach (var v in rig.values)
                {
                    foreach (float f in new[] { v.pull, v.spring, v.stiffness, v.gravity, v.gravityFalloff, v.immobile, v.maxAngleX, v.maxAngleZ }) w.Write(Q(f));
                    V(v.limitEuler);
                }
                w.Write(motion.FrameCount);
                V(motion.parentPivot);
                for (int f = 0; f < motion.FrameCount; f++)
                {
                    V(motion.avatarRoot[f].position);
                    R(motion.avatarRoot[f].rotation);
                    R(motion.parentLocalRotation != null ? motion.parentLocalRotation[f] : Quaternion.identity);
                    // only written when present, so existing cache keys stay valid
                    if (motion.parentLocalOffset != null) V(motion.parentLocalOffset[f]);
                }
                w.Flush();
                using (var sha = SHA1.Create())
                    return string.Concat(sha.ComputeHash(stream.ToArray()).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>Quantises to 1e-6 so float noise in the export pipeline does not change the key.</summary>
        private static long Q(float value) => (long)Math.Round(value * 1e6);

        // ---------- coordinate mapping (glTF rest space ↔ Unity rig space, X mirror) ----------

        internal static Vector3 Mirror(Vector3 v) => new Vector3(-v.x, v.y, v.z);
        internal static Quaternion Mirror(Quaternion q) => VrmExporter.ConvertRotation(q);

        // ---------- start ----------

        internal static bool Start(PhysBoneLiveCaptureRequest request)
        {
            if (request.Started) return true;
            request.Started = true;
            string Fail(string reason)
            {
                request.FailureReason = reason;
                request.IsDone = true;
                return reason;
            }
            if (request.Jobs.Count == 0) { request.IsDone = true; return true; }
            if (current != null) { Fail("別のPhysBone実機採取が実行中です。"); return false; }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Fail("Playモード中は実機採取できません。"); return false; }
            var physBoneType = PhysBoneType();
            if (physBoneType == null) { Fail("VRChat SDKのPhysBoneが見つかりません。"); return false; }
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) { Fail("採取用のシーンが開かれていません。"); return false; }

            var session = new Session
            {
                request = request,
                oldCaptureDeltaTime = Time.captureDeltaTime,
                oldOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled,
                oldOptions = EditorSettings.enterPlayModeOptions,
                deadline = EditorApplication.timeSinceStartup + EnterTimeoutSeconds
            };
            try
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var s = SceneManager.GetSceneAt(i);
                    if (s.isLoaded && !s.isDirty) session.cleanScenes.Add(s);
                }
                // deactivate every scene root first so no avatar wakes up in Play Mode
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var s = SceneManager.GetSceneAt(i);
                    if (!s.isLoaded) continue;
                    foreach (var go in s.GetRootGameObjects())
                    {
                        if (!go.activeSelf) continue;
                        bool hadOverride = HasActiveOverride(go);
                        go.SetActive(false);
                        session.deactivated.Add((go, hadOverride));
                    }
                }
                int index = 0;
                foreach (var job in request.Jobs)
                    session.rigs.Add(BuildRig(job, physBoneType, index++));
                session.calibration = BuildRig(CalibrationJob(), physBoneType, index);
                session.frames = request.Jobs.Max(j => j.motion.FrameCount);
                current = session;
                Trace("start: " + request.Jobs.Count + " rigs, " + session.frames + " frames, " + session.deactivated.Count + " roots deactivated", true);
                EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
                EditorApplication.update += Watchdog;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
                Time.captureDeltaTime = Step;
                EditorApplication.isPlaying = true;
                return true;
            }
            catch (Exception error)
            {
                session.failure = "実機採取の準備に失敗しました: " + error.Message;
                current = session;
                Finalize(session);
                return false;
            }
        }

        private static LiveCaptureJob CalibrationJob()
        {
            // a horizontal two-segment chain under full gravity: its first simulated frame is unmistakable
            var chain = SimChain.FromPoints(Vector3.zero, new[] { Vector3.zero, new Vector3(0.1f, 0f, 0f), new Vector3(0.2f, 0f, 0f) });
            var values = new LiveJointValues[3];
            for (int i = 0; i < 3; i++) values[i] = new LiveJointValues { pull = 0.1f, spring = 0.2f, gravity = 1f, maxAngleX = 180f, maxAngleZ = 180f };
            return new LiveCaptureJob
            {
                kind = "calibration",
                rig = new LiveRigSpec { chain = chain, restRotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity }, values = values },
                motion = SimMotion.Static(1, Vector3.zero)
            };
        }

        private static Rig BuildRig(LiveCaptureJob job, Type physBoneType, int index)
        {
            var spec = job.rig;
            int n = spec.chain.Count;
            var rig = new Rig { job = job, tails = new Vector3[job.motion.FrameCount][], bones = new Transform[n + 1] };
            rig.offset = new Vector3((index % 32) * RigSpacing, 50f, (index / 32) * RigSpacing);
            rig.root = new GameObject("AT_Ultra_PhysBoneCapture_" + index.ToString(CultureInfo.InvariantCulture));
            rig.root.hideFlags = HideFlags.DontSave;
            rig.root.SetActive(false);
            rig.root.transform.position = rig.offset;
            rig.parent = new GameObject("Parent").transform;
            rig.parent.SetParent(rig.root.transform, false);
            rig.parent.localPosition = Mirror(job.motion.parentPivot);
            rig.parentRestUnity = Mirror(spec.parentRestRotation);
            rig.parent.localRotation = rig.parentRestUnity;
            Transform previous = rig.parent;
            for (int i = 0; i <= n; i++)
            {
                var t = new GameObject(i < n ? "Bone_" + i.ToString("D2", CultureInfo.InvariantCulture) : "Tip").transform;
                t.SetParent(previous, true);
                t.position = rig.offset + Mirror(i < n ? spec.chain.joints[i] : spec.chain.leafTail);
                var rotation = spec.restRotations != null && i < spec.restRotations.Length ? spec.restRotations[i] : spec.restRotations[spec.restRotations.Length - 1];
                t.rotation = Mirror(rotation);
                t.localScale = Vector3.one;
                rig.bones[i] = t;
                previous = t;
            }
            var component = rig.bones[0].gameObject.AddComponent(physBoneType);
            Configure(component, rig.bones[0], spec);
            ApplyPose(rig, 0);
            return rig;
        }

        /// <summary>Test hook: the rig of <paramref name="job"/> posed at <paramref name="frame"/> (caller destroys it).</summary>
        internal static GameObject BuildRigForTest(LiveCaptureJob job, int frame, out Transform[] bones, out Vector3 offset, out Component physBone)
        {
            var type = PhysBoneType() ?? throw new InvalidOperationException("VRCPhysBone type not found");
            var rig = BuildRig(job, type, 0);
            ApplyPose(rig, frame);
            bones = rig.bones;
            offset = rig.offset;
            physBone = rig.bones[0].GetComponent(type);
            return rig.root;
        }

        private static void Configure(Component component, Transform root, LiveRigSpec spec)
        {
            using (var so = new SerializedObject(component))
            {
                SerializedProperty P(string name) => so.FindProperty(name) ?? throw new MissingMemberException(PhysBoneTypeName, name);
                void Enum(string name, string value)
                {
                    var property = P(name);
                    int i = Array.IndexOf(property.enumNames, value);
                    if (i < 0) throw new InvalidOperationException("PhysBone " + name + " に " + value + " がありません。");
                    property.enumValueIndex = i;
                }
                int count = spec.values.Length;
                float Fraction(int i) => count <= 1 ? 0f : (float)i / (count - 1);
                void Curve(string name, Func<LiveJointValues, float> get, string curveName = null)
                {
                    float max = 0f;
                    for (int i = 0; i < count; i++) max = Mathf.Max(max, Mathf.Abs(get(spec.values[i])));
                    var curve = new AnimationCurve();
                    if (max > 0f)
                        for (int i = 0; i < count; i++) curve.AddKey(new Keyframe(Fraction(i), get(spec.values[i]) / max));
                    for (int i = 0; i < curve.length; i++) AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                    for (int i = 0; i < curve.length; i++) AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                    if (name != null) P(name).floatValue = max;
                    P(curveName ?? name + "Curve").animationCurveValue = curve;
                }
                P("rootTransform").objectReferenceValue = root;
                P("ignoreTransforms").arraySize = 0;
                P("endpointPosition").vector3Value = Vector3.zero;
                P("colliders").arraySize = 0;
                Enum("allowCollision", "False");
                Enum("version", spec.version);
                Enum("integrationType", spec.integration);
                Enum("immobileType", spec.immobileType);
                Enum("limitType", spec.limitType);
                Curve("pull", v => v.pull);
                Curve("spring", v => v.spring);
                Curve("stiffness", v => v.stiffness);
                Curve("gravity", v => v.gravity);
                Curve("gravityFalloff", v => v.gravityFalloff);
                Curve("immobile", v => v.immobile);
                Curve("maxAngleX", v => v.maxAngleX);
                Curve("maxAngleZ", v => v.maxAngleZ);
                P("radius").floatValue = 0f;
                P("radiusCurve").animationCurveValue = new AnimationCurve();
                var limit = Vector3.zero;
                foreach (var axis in new[] { 0, 1, 2 })
                {
                    float max = 0f;
                    foreach (var v in spec.values) max = Mathf.Max(max, Mathf.Abs(v.limitEuler[axis]));
                    limit[axis] = max;
                    var curve = new AnimationCurve();
                    if (max > 0f)
                        for (int i = 0; i < count; i++) curve.AddKey(new Keyframe(Fraction(i), spec.values[i].limitEuler[axis] / max));
                    for (int i = 0; i < curve.length; i++)
                    {
                        AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                        AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
                    }
                    P("limitRotation" + "XYZ"[axis] + "Curve").animationCurveValue = curve;
                }
                P("limitRotation").vector3Value = limit;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            var apply = component.GetType().GetMethod("ApplyConfigurationChanges", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            apply?.Invoke(component, null);
        }

        private static void ApplyPose(Rig rig, int frame)
        {
            var motion = rig.job.motion;
            frame = Mathf.Clamp(frame, 0, motion.FrameCount - 1);
            var root = motion.avatarRoot[frame];
            rig.root.transform.SetPositionAndRotation(rig.offset + Mirror(root.position), Mirror(root.rotation));
            var local = motion.parentLocalRotation != null ? motion.parentLocalRotation[frame] : Quaternion.identity;
            rig.parent.localRotation = Mirror(local) * rig.parentRestUnity;
            var offset = motion.parentLocalOffset != null ? motion.parentLocalOffset[frame] : Vector3.zero;
            rig.parent.localPosition = Mirror(motion.parentPivot + offset);
        }

        private static void Record(Rig rig, int frame)
        {
            if (frame < 0 || frame >= rig.tails.Length) return;
            int n = rig.bones.Length - 1;
            var tails = new Vector3[n];
            for (int i = 0; i < n; i++) tails[i] = Mirror(rig.bones[i + 1].position - rig.offset);
            rig.tails[frame] = tails;
        }

        // ---------- Play Mode loop ----------

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            var session = current;
            if (session == null) return;
            Trace("playMode " + state);
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                try
                {
                    Time.captureDeltaTime = Step;
                    SetLoop(true);
                    session.loopInstalled = true;
                }
                catch (Exception error) { RequestExit(session, "採取ループを設定できませんでした: " + error.Message); }
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                try { if (session.loopInstalled) { SetLoop(false); session.loopInstalled = false; } } catch { }
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                if (!session.exitRequested && session.failure == null) session.failure = "採取完了前にPlayモードが終了しました。";
                Finalize(session);
            }
        }

        private static void Drive()
        {
            var session = current;
            if (session == null || session.exitRequested) return;
            session.deadline = EditorApplication.timeSinceStartup + StallTimeoutSeconds;
            try
            {
                if (session.request.AbortRequested) { RequestExit(session, "キャンセルされました。"); return; }
                if (!session.activated)
                {
                    var managerType = FindLoadedType(PhysBoneManagerTypeName);
                    if (managerType == null || Object.FindObjectOfType(managerType) == null)
                    {
                        if (++session.managerWait >= ManagerWaitFrames)
                            RequestExit(session, "PlayモードでPhysBoneManagerが起動しませんでした。");
                        return;
                    }
                    if (session.warmup == 0) Trace("manager ready after " + session.managerWait + " frames");
                    if (session.warmup++ < WarmupFrames) return;
                    foreach (var rig in session.rigs) { ApplyPose(rig, 0); rig.root.SetActive(true); }
                    ApplyPose(session.calibration, 0);
                    session.calibration.root.SetActive(true);
                    session.activated = true;
                    Trace("rigs activated at frame " + Time.frameCount);
                    return;
                }
                // until the calibration rig moves, every rig holds frame 0
                int frame = session.started ? session.frame : 0;
                foreach (var rig in session.rigs) ApplyPose(rig, frame);
                ApplyPose(session.calibration, 0);
            }
            catch (Exception error) { RequestExit(session, "採取入力の設定に失敗しました: " + error.Message); }
        }

        private static void Sample()
        {
            var session = current;
            if (session == null || session.exitRequested || !session.activated) return;
            try
            {
                session.deadline = EditorApplication.timeSinceStartup + StallTimeoutSeconds;
                if (!session.started)
                {
                    var tip = session.calibration.bones[session.calibration.bones.Length - 1].position - session.calibration.offset;
                    var rest = Mirror(session.calibration.job.rig.chain.leafTail);
                    if ((tip - rest).sqrMagnitude < 1e-10f)
                    {
                        if (++session.firstStepWait >= FirstStepWaitFrames)
                            RequestExit(session, "PhysBoneのシミュレーションが開始されませんでした。");
                        return;
                    }
                    // this frame was the first PhysBone step, taken with pose 0 = motion frame 0
                    session.started = true;
                    session.frame = 0;
                    Trace("first PhysBone step at frame " + Time.frameCount + " (" + session.firstStepWait + " frames after activation)");
                }
                foreach (var rig in session.rigs) Record(rig, session.frame);
                session.frame++;
                if (session.frame >= session.frames)
                {
                    foreach (var rig in session.rigs)
                    {
                        if (rig.tails.Any(t => t == null || t.Any(v => float.IsNaN(v.x) || float.IsInfinity(v.x)))) continue;
                        var trajectory = new SimTrajectory { tails = rig.tails };
                        PhysBoneLiveCache.Put(rig.job.key, trajectory);
                        session.request.Captured++;
                    }
                    RequestExit(session, null);
                }
            }
            catch (Exception error) { RequestExit(session, "採取結果の記録に失敗しました: " + error.Message); }
        }

        private static void Watchdog()
        {
            var session = current;
            if (session == null || session.finalized) return;
            if (session.exitRequested)
            {
                if (!EditorApplication.isPlaying) Finalize(session);
                else if (EditorApplication.timeSinceStartup > session.deadline)
                {
                    try { EditorApplication.isPlaying = false; } catch { }
                    Finalize(session);
                }
                return;
            }
            if (session.request.AbortRequested && !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                RequestExit(session, "キャンセルされました。");
                return;
            }
            if (EditorApplication.timeSinceStartup > session.deadline)
                RequestExit(session, "PhysBone実機採取がタイムアウトしました。");
        }

        private static void RequestExit(Session session, string failure)
        {
            if (failure != null && session.failure == null) session.failure = failure;
            Trace("exit requested" + (failure != null ? ": " + failure : " (complete, " + session.request.Captured + " captured)"));
            if (session.exitRequested) return;
            session.exitRequested = true;
            session.deadline = EditorApplication.timeSinceStartup + 30d;
            try
            {
                if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
                else Finalize(session);
            }
            catch { Finalize(session); }
        }

        private static void Finalize(Session session)
        {
            if (session == null || session.finalized) return;
            session.finalized = true;
            Trace("finalize" + (session.failure != null ? ": " + session.failure : ""));
            try { EditorApplication.update -= Watchdog; } catch { }
            try { EditorApplication.playModeStateChanged -= OnPlayModeStateChanged; } catch { }
            try { if (session.loopInstalled) SetLoop(false); } catch { }
            try
            {
                EditorSettings.enterPlayModeOptionsEnabled = session.oldOptionsEnabled;
                EditorSettings.enterPlayModeOptions = session.oldOptions;
                Time.captureDeltaTime = session.oldCaptureDeltaTime;
            }
            catch { }
            foreach (var rig in session.rigs) if (rig.root) Object.DestroyImmediate(rig.root);
            if (session.calibration?.root) Object.DestroyImmediate(session.calibration.root);
            foreach (var (go, hadOverride) in session.deactivated)
            {
                if (!go) continue;
                try
                {
                    if (!go.activeSelf) go.SetActive(true);
                    if (!hadOverride && PrefabUtility.IsPartOfPrefabInstance(go)) RevertActiveOverride(go);
                }
                catch (Exception error) { Debug.LogWarning("Avatar Transmute: " + go.name + " の有効状態を戻せませんでした: " + error.Message); }
            }
            foreach (var scene in session.cleanScenes) ClearDirty(scene);
            var request = session.request;
            if (session.failure != null) request.FailureReason = session.failure;
            request.IsDone = true;
            if (current == session) current = null;
        }

        private static bool HasActiveOverride(GameObject go)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) return false;
            var modifications = PrefabUtility.GetPropertyModifications(go);
            return modifications != null && modifications.Any(m => m.target != null && m.propertyPath == "m_IsActive" &&
                                                                   PrefabUtility.GetCorrespondingObjectFromSource(go) == m.target);
        }

        private static void RevertActiveOverride(GameObject go)
        {
            using (var so = new SerializedObject(go))
            {
                var property = so.FindProperty("m_IsActive");
                if (property != null && property.prefabOverride)
                    PrefabUtility.RevertPropertyOverride(property, InteractionMode.AutomatedAction);
            }
        }

        private static void ClearDirty(Scene scene)
        {
            try
            {
                var method = typeof(EditorSceneManager).GetMethod("ClearSceneDirtiness", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (method != null && scene.IsValid() && scene.isLoaded) method.Invoke(null, new object[] { scene });
            }
            catch { }
        }

        private static void SetLoop(bool install)
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var stages = loop.subSystemList ?? Array.Empty<PlayerLoopSystem>();
            int update = Array.FindIndex(stages, s => s.type == typeof(UnityEngine.PlayerLoop.Update));
            int preLate = Array.FindIndex(stages, s => s.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate));
            int end = Array.FindIndex(stages, s => s.type == typeof(UnityEngine.PlayerLoop.PostLateUpdate));
            if (install && (update < 0 || preLate <= update || end <= preLate ||
                            stages[preLate].subSystemList?.Any(s => s.type?.FullName == SdkCompletionStage) != true))
                throw new InvalidOperationException("VRChatのAvatar Dynamics完了ステージが見つかりません。");
            bool changed = SetStage(stages, update, typeof(InputStage), install ? Drive : (PlayerLoopSystem.UpdateFunction)null,
                typeof(UnityEngine.PlayerLoop.Update.ScriptRunBehaviourUpdate));
            changed |= SetStage(stages, end, typeof(SampleStage), install ? Sample : (PlayerLoopSystem.UpdateFunction)null, null);
            if (changed) PlayerLoop.SetPlayerLoop(loop);
        }

        private static bool SetStage(PlayerLoopSystem[] stages, int index, Type marker, PlayerLoopSystem.UpdateFunction callback, Type before)
        {
            if (index < 0) return false;
            var systems = stages[index].subSystemList ?? Array.Empty<PlayerLoopSystem>();
            var updated = systems.Where(s => s.type != marker).ToList();
            if (callback == null && updated.Count == systems.Length) return false;
            if (callback != null)
            {
                int at = before == null ? updated.Count : updated.FindIndex(s => s.type == before);
                if (at < 0) throw new InvalidOperationException("PlayerLoopの挿入位置が見つかりません: " + before?.FullName);
                updated.Insert(at, new PlayerLoopSystem { type = marker, updateDelegate = callback });
            }
            stages[index].subSystemList = updated.ToArray();
            return true;
        }

        private static Type FindLoadedType(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            return null;
        }
    }
}
