using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class SkinBindingRepairResult
    {
        public Transform[] bones = Array.Empty<Transform>();
        public Matrix4x4[] bindposes = Array.Empty<Matrix4x4>();
        public BoneWeight[] weights = Array.Empty<BoneWeight>();
        public bool valid = true;
        public int removedUnused;
        public int removedUnusedInvalid;
        public int retargetedExternal;
    }

    /// <summary>
    /// SkinnedMeshRenderer の bone palette を VRM/glTF 出力用に安全化する。
    /// 未使用 palette slot は削除し、使用中の外部 Transform は「同名かつ同一姿勢」の
    /// avatar 内 Transform が一意に見つかった場合だけ差し替える。使用中 Null や曖昧な
    /// 外部 bone は形状破壊を避けるため自動で親へ寄せず、明示的な検証エラーにする。
    /// </summary>
    internal static class SkinBindingRepair
    {
        private const float WeightEpsilon = 1e-7f;

        internal static bool IsDetachedClothing(GameObject root, SkinnedMeshRenderer skin)
        {
            if (!root || !skin || !skin.rootBone) return false;
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman || !animator.avatar || !animator.avatar.isValid) return false;
            var humanoid = new List<Transform>();
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var t = animator.GetBoneTransform((HumanBodyBones)i);
                if (t && !humanoid.Contains(t)) humanoid.Add(t);
            }
            // A separate MA/NDMF garment armature usually has an AutoAnchor root.
            // Do not retarget skins already bound to the body's skeleton.
            return !humanoid.Any(t => t == skin.rootBone || t.IsChildOf(skin.rootBone)) &&
                   skin.bones.Count(b => b && humanoid.Any(t => t.name == b.name && t != b)) >= 2;
        }

        internal static void RetargetDetachedClothing(GameObject root, SkinnedMeshRenderer skin,
            SkinBindingRepairResult binding, AvatarReport report)
        {
            if (!binding.valid || !IsDetachedClothing(root, skin)) return;
            var animator = root.GetComponent<Animator>();
            var targets = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var t = animator.GetBoneTransform((HumanBodyBones)i);
                if (!t) continue;
                if (!targets.TryGetValue(t.name, out var list)) targets[t.name] = list = new List<Transform>();
                if (!list.Contains(t)) list.Add(t);
            }
            var bones = (Transform[])binding.bones.Clone();
            var poses = (Matrix4x4[])binding.bindposes.Clone();
            int changed = 0, ambiguous = 0, far = 0, conflict = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                var old = bones[i];
                if (!old || !targets.TryGetValue(old.name, out var candidates) || candidates.Count != 1) continue;
                var target = candidates[0];
                if (old == target || target.IsChildOf(skin.rootBone)) continue;
                if ((old.position - target.position).sqrMagnitude > 0.12f * 0.12f) { far++; continue; }
                var pose = target.worldToLocalMatrix * old.localToWorldMatrix * poses[i];
                if (!Finite(pose)) { ambiguous++; continue; }
                bool incompatible = false;
                for (int j = 0; j < bones.Length; j++)
                    if (j != i && bones[j] == target && !MatrixApproximately(poses[j], pose))
                        incompatible = true;
                if (incompatible) { conflict++; continue; }
                bones[i] = target;
                poses[i] = pose;
                changed++;
            }
            if (changed == 0) return;
            binding.bones = bones;
            binding.bindposes = poses;
            report?.Add(Severity.Warning, "DETACHED_CLOTHING_REBOUND", AvatarIds.Label(root.transform, skin.transform),
                $"独立した衣装Armatureの骨 {changed} 本を同名のHumanoid骨へ出力時だけ再割当しました。各BindPoseを現姿勢で補正し、元のScene/Prefabは変更していません。" +
                $" 対応できない骨: 距離 {far} / 行列不正 {ambiguous} / BindPose競合 {conflict}。腕を曲げた状態で再インポート結果を確認してください。");
        }

        private static bool Finite(Matrix4x4 m)
        {
            for (int i = 0; i < 16; i++)
                if (float.IsNaN(m[i]) || float.IsInfinity(m[i])) return false;
            return true;
        }

        internal static SkinBindingRepairResult Prepare(
            GameObject root, SkinnedMeshRenderer skin, Mesh mesh,
            AvatarReport report = null, bool emitDiagnostics = false)
        {
            if (!root || !skin || !mesh) throw new ArgumentNullException();
            var result = new SkinBindingRepairResult();
            var bones = skin.bones ?? Array.Empty<Transform>();
            var bindposes = mesh.bindposes ?? Array.Empty<Matrix4x4>();
            var weights = mesh.boneWeights ?? Array.Empty<BoneWeight>();
            result.weights = (BoneWeight[])weights.Clone();

            if (bones.Length == 0 || bones.Length != bindposes.Length || weights.Length != mesh.vertexCount)
            {
                result.valid = false;
                result.bones = bones;
                result.bindposes = bindposes;
                return result;
            }

            var vertexCounts = new int[bones.Length];
            var totalWeights = new float[bones.Length];
            var maxWeights = new float[bones.Length];
            bool invalidIndex = false;
            var indices = new int[4];
            var values = new float[4];
            var seen = new int[4];
            for (int vertex = 0; vertex < weights.Length; vertex++)
            {
                var w = weights[vertex];
                indices[0] = w.boneIndex0; indices[1] = w.boneIndex1; indices[2] = w.boneIndex2; indices[3] = w.boneIndex3;
                values[0] = w.weight0; values[1] = w.weight1; values[2] = w.weight2; values[3] = w.weight3;
                int seenCount = 0;
                for (int slot = 0; slot < 4; slot++)
                {
                    float value = values[slot];
                    if (!(value > WeightEpsilon)) continue;
                    int index = indices[slot];
                    if (index < 0 || index >= bones.Length)
                    {
                        invalidIndex = true;
                        continue;
                    }
                    totalWeights[index] += value;
                    if (value > maxWeights[index]) maxWeights[index] = value;
                    bool duplicate = false;
                    for (int s = 0; s < seenCount; s++) if (seen[s] == index) { duplicate = true; break; }
                    if (!duplicate) { seen[seenCount++] = index; vertexCounts[index]++; }
                }
            }
            if (invalidIndex)
            {
                result.valid = false;
                result.bones = bones;
                result.bindposes = bindposes;
                return result;
            }

            var targets = new Transform[bones.Length];
            var unresolved = new bool[bones.Length];
            var avatarTransforms = root.GetComponentsInChildren<Transform>(true);
            int unusedValid = 0, unusedInvalid = 0, retargeted = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                bool used = totalWeights[i] > WeightEpsilon;
                var bone = bones[i];
                bool internalBone = IsInside(root.transform, bone);
                if (!used)
                {
                    if (internalBone) unusedValid++;
                    else unusedInvalid++;
                    continue;
                }
                if (internalBone)
                {
                    targets[i] = bone;
                    continue;
                }

                if (bone)
                {
                    var candidate = FindSafeInternalEquivalent(root.transform, bone, avatarTransforms);
                    if (candidate)
                    {
                        targets[i] = candidate;
                        retargeted++;
                        if (emitDiagnostics && report != null)
                        {
                            report.Add(Severity.Info, "SKIN_EXTERNAL_BONE_RETARGETED", AvatarIds.Label(root.transform, skin.transform),
                                $"boneIndex {i}: 外部ボーン {ExternalPath(bone)} を avatar 内 {AvatarIds.Label(root.transform, candidate)} へ安全に差し替えます。" +
                                $" 使用頂点 {vertexCounts[i]:N0} / 最大Weight {maxWeights[i]:F4}。同名かつ現在のワールド姿勢が一致する一意候補のみ自動修復します。");
                        }
                        continue;
                    }
                }

                unresolved[i] = true;
                result.valid = false;
                if (emitDiagnostics && report != null)
                {
                    string reference = bone ? ExternalPath(bone) : "<null>";
                    report.Add(Severity.Error, "SKIN_WEIGHTED_BONE_INVALID", AvatarIds.Label(root.transform, skin.transform),
                        $"boneIndex {i} ({reference}) は頂点ウェイトで使用中ですが、avatar 内へ安全に対応付けできません。" +
                        $" 使用頂点 {vertexCounts[i]:N0} / 合計Weight {totalWeights[i]:F4} / 最大Weight {maxWeights[i]:F4}。" +
                        "Body/Faceを含め、形状を壊す可能性があるため親ボーンへの自動寄せは行いません。参照元ボーンを修復するか、MAベイク後のArmatureを確認してください。");
                }
            }

            result.removedUnused = unusedValid + unusedInvalid;
            result.removedUnusedInvalid = unusedInvalid;
            result.retargetedExternal = retargeted;
            if (emitDiagnostics && report != null)
            {
                if (unusedInvalid > 0)
                    report.Add(Severity.Info, "SKIN_UNUSED_INVALID_BONE_REMOVED", AvatarIds.Label(root.transform, skin.transform),
                        $"頂点から使われていないNull/外部ボーンスロット {unusedInvalid}件をVRM出力パレットから除去します。元のScene/Prefabは変更しません。");
                if (unusedValid > 0)
                    report.Add(Severity.Info, "SKIN_UNUSED_BONE_COMPACTED", AvatarIds.Label(root.transform, skin.transform),
                        $"未使用スキンボーンスロット {unusedValid}件をVRM出力パレットから整理します。Transform自体は削除しません。");
            }

            if (!result.valid)
            {
                result.bones = bones;
                result.bindposes = bindposes;
                return result;
            }

            var compactBones = new List<Transform>();
            var compactBindposes = new List<Matrix4x4>();
            var oldToNew = Enumerable.Repeat(-1, bones.Length).ToArray();
            for (int old = 0; old < bones.Length; old++)
            {
                if (totalWeights[old] <= WeightEpsilon) continue;
                var target = targets[old];
                if (!target || unresolved[old]) continue;

                int existing = -1;
                for (int n = 0; n < compactBones.Count; n++)
                {
                    if (compactBones[n] != target) continue;
                    if (MatrixApproximately(compactBindposes[n], bindposes[old])) { existing = n; break; }
                    // 同じjoint nodeを異なるinverse bind matrixで共有するのは安全に自動統合できない。
                    result.valid = false;
                    if (emitDiagnostics && report != null)
                        report.Add(Severity.Error, "SKIN_RETARGET_BINDPOSE_CONFLICT", AvatarIds.Label(root.transform, skin.transform),
                            $"boneIndex {old}: {AvatarIds.Label(root.transform, target)} へのRetarget候補は見つかりましたが、既存パレットとBindPoseが一致しません。自動統合すると変形が変わるため停止します。");
                    break;
                }
                if (!result.valid) break;
                if (existing < 0)
                {
                    existing = compactBones.Count;
                    compactBones.Add(target);
                    compactBindposes.Add(bindposes[old]);
                }
                oldToNew[old] = existing;
            }

            if (!result.valid)
            {
                result.bones = bones;
                result.bindposes = bindposes;
                return result;
            }

            for (int vertex = 0; vertex < result.weights.Length; vertex++)
            {
                var w = result.weights[vertex];
                w.boneIndex0 = w.weight0 > WeightEpsilon ? oldToNew[w.boneIndex0] : 0;
                w.boneIndex1 = w.weight1 > WeightEpsilon ? oldToNew[w.boneIndex1] : 0;
                w.boneIndex2 = w.weight2 > WeightEpsilon ? oldToNew[w.boneIndex2] : 0;
                w.boneIndex3 = w.weight3 > WeightEpsilon ? oldToNew[w.boneIndex3] : 0;
                result.weights[vertex] = w;
            }
            result.bones = compactBones.ToArray();
            result.bindposes = compactBindposes.ToArray();
            return result;
        }

        internal static void OrderByOutputNode(SkinBindingRepairResult binding, Dictionary<Transform, int> nodes)
        {
            // The baked renderer can supply the same skin with different palette slots.
            // Export node indices follow the hierarchy and are independent of bone names.
            var newToOld = Enumerable.Range(0, binding.bones.Length)
                .OrderBy(old => nodes[binding.bones[old]]).ToArray();
            if (newToOld.SequenceEqual(Enumerable.Range(0, newToOld.Length))) return;

            var oldToNew = new int[newToOld.Length];
            var bones = new Transform[newToOld.Length];
            var bindposes = new Matrix4x4[newToOld.Length];
            for (int slot = 0; slot < newToOld.Length; slot++)
            {
                int old = newToOld[slot];
                oldToNew[old] = slot;
                bones[slot] = binding.bones[old];
                bindposes[slot] = binding.bindposes[old];
            }

            // WriteMesh exports every positive slot, including weights below the repair cutoff.
            for (int vertex = 0; vertex < binding.weights.Length; vertex++)
            {
                var w = binding.weights[vertex];
                if (w.weight0 > 0) w.boneIndex0 = oldToNew[w.boneIndex0];
                if (w.weight1 > 0) w.boneIndex1 = oldToNew[w.boneIndex1];
                if (w.weight2 > 0) w.boneIndex2 = oldToNew[w.boneIndex2];
                if (w.weight3 > 0) w.boneIndex3 = oldToNew[w.boneIndex3];
                binding.weights[vertex] = w;
            }
            binding.bones = bones;
            binding.bindposes = bindposes;
        }

        private static bool IsInside(Transform root, Transform bone) =>
            bone && (bone == root || bone.IsChildOf(root));

        private static Transform FindSafeInternalEquivalent(Transform root, Transform external, Transform[] avatarTransforms)
        {
            string exact = external.name;
            var exactCandidates = avatarTransforms.Where(t => t && t != root && t.name == exact && WorldEquivalent(t, external)).ToArray();
            if (exactCandidates.Length == 1) return exactCandidates[0];
            if (exactCandidates.Length > 1) return null;

            string normalized = NormalizeName(exact);
            if (normalized == exact) return null;
            var normalizedCandidates = avatarTransforms.Where(t => t && t != root && NormalizeName(t.name) == normalized && WorldEquivalent(t, external)).ToArray();
            return normalizedCandidates.Length == 1 ? normalizedCandidates[0] : null;
        }

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            int dollar = name.IndexOf('$');
            if (dollar > 0) name = name.Substring(0, dollar);
            const string clone = "(Clone)";
            if (name.EndsWith(clone, StringComparison.Ordinal)) name = name.Substring(0, name.Length - clone.Length).TrimEnd();
            return name;
        }

        private static bool WorldEquivalent(Transform a, Transform b)
        {
            if (!a || !b) return false;
            if ((a.position - b.position).sqrMagnitude > 0.000001f) return false; // 1 mm
            if (Quaternion.Angle(a.rotation, b.rotation) > 0.75f) return false;
            var sa = a.lossyScale; var sb = b.lossyScale;
            if ((sa - sb).sqrMagnitude > 0.0001f) return false;
            return true;
        }

        private static bool MatrixApproximately(Matrix4x4 a, Matrix4x4 b)
        {
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    if (Mathf.Abs(a[r, c] - b[r, c]) > 0.0001f) return false;
            return true;
        }

        private static string ExternalPath(Transform t)
        {
            if (!t) return "<null>";
            var parts = new List<string>();
            for (var p = t; p; p = p.parent) parts.Add(p.name);
            parts.Reverse();
            string scene = t.gameObject.scene.IsValid() ? t.gameObject.scene.name : "Asset";
            return scene + ":/" + string.Join("/", parts);
        }
    }
}
