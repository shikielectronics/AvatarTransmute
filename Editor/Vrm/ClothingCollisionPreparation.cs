using System;
using System.Linq;
using System.Collections.Generic;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class ClothingCollisionPreparation
    {
        internal static HashSet<int> Apply(GameObject avatar,Dictionary<Transform,int> ids,JArray nodes,
            JArray springs,JArray colliders,JArray groups,AvatarReport report,
            VrmSpecVersion version = VrmSpecVersion.Vrm1)
        {
            var keep=new HashSet<int>();var animator=avatar.GetComponent<Animator>();
            if(!animator || !animator.isHuman)return keep;
            var pose=new SpringRestPose(nodes);
            var transforms=ids.ToDictionary(x=>x.Value,x=>x.Key);
            var torsoGeometry=TorsoGeometry.Create(animator,ids,pose);
            var weightedSkin=BuildWeightedSkin(avatar,ids,pose);
            foreach(JObject spring in springs){
                if((bool?)spring["transmuteAutoClothDisabled"]==true)continue;
                string name=((string)spring["name"]??"").ToLowerInvariant();
                bool sleeve=name.Contains("sleeve") || name.Contains("袖");
                bool skirt=SkirtCollisionPolicy.IsSkirt(name);
                bool lowerAccessory=!skirt && ContainsAny(name,
                    "pants","trouser","shorts","stocking","sock","shoe","boot","ankle","legwear","garter",
                    "ズボン","靴下","靴","足飾り");
                if(!sleeve && !skirt && !lowerAccessory){
                    ApplyTorsoCoverage(animator,ids,transforms,pose,torsoGeometry,weightedSkin,spring,colliders,groups,report,keep,version);
                    continue;
                }
                var joints=(JArray)spring["joints"];if(joints.Count<2)continue;
                var selected=(spring["colliderGroups"] as JArray??new JArray()).Values<int>()
                    .SelectMany(g=>((JArray)groups[g]["colliders"]).Values<int>()).Distinct().ToList();
                var pairs=sleeve ? new[]{
                    new[]{HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm},
                    new[]{HumanBodyBones.LeftLowerArm,HumanBodyBones.LeftHand},
                    new[]{HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm},
                    new[]{HumanBodyBones.RightLowerArm,HumanBodyBones.RightHand}}
                    : lowerAccessory ? new[]{
                    new[]{HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg},
                    new[]{HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot},
                    new[]{HumanBodyBones.LeftFoot,HumanBodyBones.LeftToes},
                    new[]{HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg},
                    new[]{HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot},
                    new[]{HumanBodyBones.RightFoot,HumanBodyBones.RightToes}}
                    : new[]{new[]{HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg},new[]{HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg}};
                var root=pose.Matrix((int)joints[0]["node"]).MultiplyPoint3x4(Vector3.zero);
                // Choose the nearest side for sleeves and local lower-leg accessories. A skirt keeps both legs.
                int side=-1;float sideDistance=float.PositiveInfinity;
                int sideSpan=sleeve?2:(lowerAccessory?3:1);
                if(sleeve || lowerAccessory)for(int k=0;k<pairs.Length;k++){
                    var a=animator.GetBoneTransform(pairs[k][0]);var b=animator.GetBoneTransform(pairs[k][1]);
                    if(!a||!b||!ids.ContainsKey(a)||!ids.ContainsKey(b))continue;
                    float d=SpringBodyDetection.SegmentDistance(root,pose.Matrix(ids[a]).MultiplyPoint3x4(Vector3.zero),pose.Matrix(ids[b]).MultiplyPoint3x4(Vector3.zero));
                    if(d<sideDistance){sideDistance=d;side=k/sideSpan;}
                }
                int added=0;
                for(int k=0;k<pairs.Length;k++){
                    if((sleeve || lowerAccessory) && (side<0 || k/sideSpan!=side))continue;
                    var a=animator.GetBoneTransform(pairs[k][0]);var b=animator.GetBoneTransform(pairs[k][1]);
                    if(!a||!b||!ids.TryGetValue(a,out int ai)||!ids.TryGetValue(b,out int bi))continue;
                    if(joints.Take(joints.Count-1).Any(j=>pose.IsAncestor((int)j["node"],ai)))continue;
                    // Existing body colliders take precedence; no duplicate pressure from new capsules.
                    var assigned=selected.Where(c=>ExtendedSpringCollider.Shape(colliders[c]) == null &&
                        pose.IsAncestor(ai,(int)colliders[c]["node"]) && !pose.IsAncestor(bi,(int)colliders[c]["node"])).ToArray();
                    if(assigned.Length>0){keep.UnionWith(assigned);continue;}
                    var from=pose.Matrix(ai).MultiplyPoint3x4(Vector3.zero);var to=pose.Matrix(bi).MultiplyPoint3x4(Vector3.zero);
                    float length=Vector3.Distance(from,to);if(length<.01f)continue;
                    float nearest=float.PositiveInfinity;
                    foreach(var j in joints.Skip(1))nearest=Mathf.Min(nearest,SpringBodyDetection.SegmentDistance(pose.Matrix((int)j["node"]).MultiplyPoint3x4(Vector3.zero),from,to));
                    // Conservative geometry estimate, not a measurement of body mesh thickness.
                    if(nearest>length*.75f)continue;
                    float radius=Mathf.Min(length*(sleeve?.16f:(lowerAccessory?.18f:.22f)),nearest*.8f);
                    if(radius<.003f){report.Add(Severity.Warning,"CLOTHING_COLLIDER_UNRESOLVED",name,"骨が身体軸に近すぎるため半径を安全に推定できません。既存Colliderの明示割当が必要です。");continue;}
                    var collider=SpringCollisionAssigner.Capsule(avatar.transform,a,b,ai,radius);
                    int index=-1;
                    for(int c=0;c<colliders.Count;c++)if(JToken.DeepEquals(colliders[c],collider)){index=c;break;}
                    if(index<0){index=colliders.Count;colliders.Add(collider);}
                    if(!selected.Contains(index))selected.Add(index);keep.Add(index);added++;
                    report.Add(Severity.Info,"CLOTHING_BODY_COLLIDER_GENERATED",name,$"{pairs[k][0]}に補助カプセルを割当。推定半径{radius:F4}m。身体表面を測定した値ではないため動作確認が必要です。");
                }
                if(added>0){spring["colliderGroups"]=new JArray(groups.Count);groups.Add(new JObject{["name"]=name+"_ClothingBody",["colliders"]=new JArray(selected)});}
            }
            return keep;
        }

        private sealed class TorsoGeometry
        {
            internal Vector3 Hips,Spine,Chest,Neck,Head,LeftUpperArm,RightUpperArm;
            internal readonly List<(Vector3 from,Vector3 to)> Limbs=new List<(Vector3,Vector3)>();
            internal static TorsoGeometry Create(Animator animator,Dictionary<Transform,int> ids,SpringRestPose pose)
            {
                var g=new TorsoGeometry();
                if(!Try(HumanBodyBones.Hips,out g.Hips) || !Try(HumanBodyBones.Spine,out g.Spine) ||
                   !Try(HumanBodyBones.Chest,out g.Chest) || !Try(HumanBodyBones.Neck,out g.Neck) ||
                   !Try(HumanBodyBones.Head,out g.Head) ||
                   !Try(HumanBodyBones.LeftUpperArm,out g.LeftUpperArm) ||
                   !Try(HumanBodyBones.RightUpperArm,out g.RightUpperArm))return null;
                Add(HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm);
                Add(HumanBodyBones.LeftLowerArm,HumanBodyBones.LeftHand);
                Add(HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm);
                Add(HumanBodyBones.RightLowerArm,HumanBodyBones.RightHand);
                Add(HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg);
                Add(HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot);
                Add(HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg);
                Add(HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot);
                return g;
                bool Try(HumanBodyBones bone,out Vector3 value)
                {
                    var t=animator.GetBoneTransform(bone);
                    if(!t || !ids.TryGetValue(t,out int id)){value=Vector3.zero;return false;}
                    value=pose.Matrix(id).MultiplyPoint3x4(Vector3.zero);
                    return true;
                }
                void Add(HumanBodyBones a,HumanBodyBones b)
                {
                    if(Try(a,out var from)&&Try(b,out var to)&&from!=to)g.Limbs.Add((from,to));
                }
            }
            internal bool NearTorso(Vector3 point)
            {
                float torso=Mathf.Min(SpringBodyDetection.SegmentDistance(point,Hips,Spine),
                    Mathf.Min(SpringBodyDetection.SegmentDistance(point,Spine,Chest),
                        SpringBodyDetection.SegmentDistance(point,Chest,Neck)));
                float limb=Limbs.Count==0?float.PositiveInfinity:Limbs.Min(x=>SpringBodyDetection.SegmentDistance(point,x.from,x.to));
                return torso<=limb && torso<=Vector3.Distance(point,Head);
            }
        }

        private sealed class WeightedSkin
        {
            internal double weight;
            internal Vector3 sum;
            internal float maxY=float.NegativeInfinity;
        }

        private static Dictionary<Transform,WeightedSkin> BuildWeightedSkin(GameObject avatar,
            Dictionary<Transform,int> ids,SpringRestPose pose)
        {
            var result=new Dictionary<Transform,WeightedSkin>();
            if(!ids.TryGetValue(avatar.transform,out int rootId))return result;
            // Convert Unity world-space vertices into avatar-local space, reflect X into glTF
            // right-handed coordinates, and apply the glTF root node matrix so points match
            // SpringRestPose (glTF model space) regardless of scene root position/rotation/scale.
            var unityWorldToPose=pose.Matrix(rootId) *
                Matrix4x4.Scale(new Vector3(-1f,1f,1f)) *
                avatar.transform.worldToLocalMatrix;
            foreach(var skin in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(!skin || !skin.sharedMesh)continue;
                var mesh=skin.sharedMesh;
                Vector3[] vertices;BoneWeight[] weights;Matrix4x4[] bindposes;
                try{vertices=mesh.vertices;weights=mesh.boneWeights;bindposes=mesh.bindposes;}
                catch{continue;}
                var bones=skin.bones;
                if(vertices==null || weights==null || bindposes==null || bones==null ||
                   vertices.Length!=weights.Length || bones.Length!=bindposes.Length)continue;
                var boneMatrices=new Matrix4x4[bones.Length];
                var boneEntries=new WeightedSkin[bones.Length];
                for(int bi=0;bi<bones.Length;bi++)
                {
                    var bone=bones[bi];
                    if(!bone)continue;
                    boneMatrices[bi]=unityWorldToPose * bone.localToWorldMatrix * bindposes[bi];
                }
                for(int vi=0;vi<vertices.Length;vi++)
                {
                    var w=weights[vi];
                    var v=vertices[vi];
                    Add(w.boneIndex0,w.weight0);Add(w.boneIndex1,w.weight1);
                    Add(w.boneIndex2,w.weight2);Add(w.boneIndex3,w.weight3);
                    void Add(int boneIndex,float influence)
                    {
                        if(influence<=0 || (uint)boneIndex>=(uint)bones.Length || !bones[boneIndex])return;
                        var point=boneMatrices[boneIndex].MultiplyPoint3x4(v);
                        var entry=boneEntries[boneIndex];
                        if(entry==null)
                        {
                            var bone=bones[boneIndex];
                            if(!result.TryGetValue(bone,out entry)){entry=new WeightedSkin();result[bone]=entry;}
                            boneEntries[boneIndex]=entry;
                        }
                        entry.weight+=influence;
                        entry.sum+=point*influence;
                        entry.maxY=Mathf.Max(entry.maxY,point.y);
                    }
                }
            }
            return result;
        }

        private static void ApplyTorsoCoverage(Animator animator,Dictionary<Transform,int> ids,
            Dictionary<int,Transform> transforms,SpringRestPose pose,TorsoGeometry geometry,
            Dictionary<Transform,WeightedSkin> weightedSkin,JObject spring,
            JArray colliders,JArray groups,AvatarReport report,HashSet<int> keep,
            VrmSpecVersion version)
        {
            if(geometry==null)return;
            var joints=spring["joints"] as JArray;
            if(joints==null || joints.Count<2)return;
            if(!transforms.TryGetValue((int)joints[0]["node"],out var rootTransform)||!rootTransform)return;
            var head=animator.GetBoneTransform(HumanBodyBones.Head);
            var leftUpperArm=animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var rightUpperArm=animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            var leftUpperLeg=animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            var rightUpperLeg=animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            var leftLowerLeg=animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            var rightLowerLeg=animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            if(IsWithin(rootTransform,head) || IsWithin(rootTransform,leftUpperArm) ||
               IsWithin(rootTransform,rightUpperArm) || IsWithin(rootTransform,leftUpperLeg) ||
               IsWithin(rootTransform,rightUpperLeg) || IsWithin(rootTransform,leftLowerLeg) ||
               IsWithin(rootTransform,rightLowerLeg))return;
            if(!head || !leftUpperArm || !rightUpperArm)return;
            float torsoLength=Vector3.Distance(geometry.Hips,geometry.Neck);
            if(torsoLength<=1e-4f)return;
            var root=pose.Matrix((int)joints[0]["node"]).MultiplyPoint3x4(Vector3.zero);
            if(root.y>geometry.Neck.y-0.02f*torsoLength)return;
            if(root.y<geometry.Hips.y-0.15f*torsoLength)return;
            float shoulderSpan=Vector3.Distance(geometry.LeftUpperArm,geometry.RightUpperArm);
            float radiusCap=Mathf.Min(0.45f*shoulderSpan,0.35f*torsoLength);
            if(!(radiusCap>0.02f*torsoLength) || float.IsNaN(radiusCap) || float.IsInfinity(radiusCap))return;
            float axisLimit=Mathf.Max(0.45f*shoulderSpan+0.11f*torsoLength,0.18f*torsoLength);
            if(SpringBodyDetection.SegmentDistance(root,geometry.Hips,geometry.Neck)>axisLimit)return;
            var axis=geometry.Neck-geometry.Hips;
            var projection=geometry.Hips+axis*Mathf.Clamp01(Vector3.Dot(root-geometry.Hips,axis)/Mathf.Max(1e-8f,axis.sqrMagnitude));
            if((root-projection).z < -0.075f*torsoLength)return;
            float lowest=root.y,horizontal=0;
            foreach(JObject joint in joints)
            {
                var point=pose.Matrix((int)joint["node"]).MultiplyPoint3x4(Vector3.zero);
                lowest=Mathf.Min(lowest,point.y);
                var delta=point-root;
                horizontal=Mathf.Max(horizontal,Mathf.Sqrt(delta.x*delta.x+delta.z*delta.z));
            }
            float drop=root.y-lowest;
            if(drop<0.12f*torsoLength || horizontal>0.65f*drop+0.04f*torsoLength)return;
            double weight=0,upperTorsoWeight=0;float maxWeightedY=float.NegativeInfinity;
            foreach(JObject joint in joints)
                if(transforms.TryGetValue((int)joint["node"],out var t)&&t&&weightedSkin.TryGetValue(t,out var evidence)&&evidence.weight>1e-6)
                {
                    weight+=evidence.weight;
                    maxWeightedY=Mathf.Max(maxWeightedY,evidence.maxY);
                }
            if(weight<=1e-6 || maxWeightedY>geometry.Neck.y+0.10f*torsoLength)return;
            for(int i=0;i<joints.Count && i<2;i++)
                if(transforms.TryGetValue((int)joints[i]["node"],out var upperBone)&&upperBone&&
                   weightedSkin.TryGetValue(upperBone,out var upperEvidence)&&upperEvidence.weight>1e-6 &&
                   geometry.NearTorso(upperEvidence.sum/(float)upperEvidence.weight))
                    upperTorsoWeight+=upperEvidence.weight;
            if(upperTorsoWeight<0.10*weight)return;
            var selected=(spring["colliderGroups"] as JArray??new JArray()).Values<int>()
                .Where(g=>g>=0 && g<groups.Count)
                .SelectMany(g=>((groups[g]["colliders"] as JArray)??new JArray()).Values<int>())
                .Where(c=>c>=0 && c<colliders.Count).Distinct().ToList();
            if(selected.Any(c=>CoversChest(c,pose,colliders,geometry,version)))return;
            float worst=0;
            foreach(int c in selected)worst=Mathf.Max(worst,RestPenetration(c,pose,colliders,joints,version));
            if(worst>0.001f)
            {
                report.Add(Severity.Warning,"TORSO_BODY_COLLIDER_SKIPPED",(string)spring["name"],
                    $"既存Colliderと静止姿勢で{worst:F4}m重なっているため、胴体補助カプセルを追加しません。");
                return;
            }
            float allowed=radiusCap;
            for(int i=0;i<joints.Count-1;i++)
            {
                var child=pose.Matrix((int)joints[i+1]["node"]).MultiplyPoint3x4(Vector3.zero);
                float hitRadius=(float?)joints[i]["hitRadius"]??0;
                float clearance=SpringBodyDetection.SegmentDistance(child,geometry.Hips,geometry.Neck)-hitRadius-0.001f;
                allowed=Mathf.Min(allowed,clearance);
            }
            float radius=allowed;
            float minRadius=0.02f*torsoLength;
            if(radius<minRadius || !(radius>0) || float.IsNaN(radius) || float.IsInfinity(radius))
            {
                report.Add(Severity.Warning,"TORSO_BODY_COLLIDER_SKIPPED",(string)spring["name"],
                    $"親節Hit Radiusを含む静止クリアランスから安全な半径を確保できません（候補{allowed:F4}m、最小{minRadius:F4}m）。");
                return;
            }
            var hips=animator.GetBoneTransform(HumanBodyBones.Hips);
            var neck=animator.GetBoneTransform(HumanBodyBones.Neck);
            if(!hips || !neck || !ids.TryGetValue(hips,out int hipsId) || !ids.TryGetValue(neck,out int neckId))return;
            var hipsMatrix=pose.Matrix(hipsId);
            var neckPoint=pose.Matrix(neckId).MultiplyPoint3x4(Vector3.zero);
            var localTip=hipsMatrix.inverse.MultiplyPoint3x4(neckPoint);
            float exportScale=OutputScale(pose,hipsId,version);
            if(exportScale<=0 || float.IsNaN(exportScale) || float.IsInfinity(exportScale))return;
            var data=new JObject { ["node"]=hipsId, ["shape"]=new JObject { ["capsule"]=new JObject {
                ["offset"]=new JArray(0,0,0), ["tail"]=new JArray(localTip.x,localTip.y,localTip.z),
                ["radius"]=radius/exportScale } } };
            int index=-1;
            for(int i=0;i<colliders.Count;i++)if(JToken.DeepEquals(colliders[i],data)){index=i;break;}
            if(index<0){index=colliders.Count;colliders.Add(data);}
            int groupIndex=groups.Count;
            groups.Add(new JObject{["name"]=(string)spring["name"]+"_TorsoBody",["colliders"]=new JArray(index)});
            var groupsArray=spring["colliderGroups"] as JArray;
            if(groupsArray==null){groupsArray=new JArray();spring["colliderGroups"]=groupsArray;}
            groupsArray.Add(groupIndex);
            keep.Add(index);
            report.Add(Severity.Info,"TORSO_BODY_COLLIDER_GENERATED",(string)spring["name"],
                $"胴体に沿う揺れチェーンへ補助カプセルを追加。範囲 Hips→Neck、半径{radius:F4}m（親節Hit Radius込みの候補{allowed:F4}m、体格上限{radiusCap:F4}m、出力Scale {exportScale:G5}）。既存のCollider割当は保持します。");
        }

        private static bool IsWithin(Transform value,Transform parent)=>
            value && parent && (value==parent || value.IsChildOf(parent));

        private static bool CoversChest(int index,SpringRestPose pose,JArray colliders,TorsoGeometry geometry,
            VrmSpecVersion version)
        {
            if(!TryColliderPoints(colliders[index] as JObject,pose,out var points,out float radius,version))return false;
            foreach(var point in points)
                if(geometry.NearTorso(point) && point.y+radius>=geometry.Spine.y-0.02f)return true;
            return false;
        }

        private static float RestPenetration(int index,SpringRestPose pose,JArray colliders,JArray joints,
            VrmSpecVersion version)
        {
            var collider=colliders[index] as JObject;
            if(collider==null || ExtendedSpringCollider.Shape(collider)!=null)return 0;
            var shape=collider["shape"];
            if(shape==null)return 0;
            int colliderNode=(int)collider["node"];
            var matrix=pose.Matrix(colliderNode);
            var rotation=version==VrmSpecVersion.Vrm0?(Quaternion?)null:pose.Rotation(colliderNode);
            bool vrm0=version==VrmSpecVersion.Vrm0;
            float worst=0;
            for(int i=0;i<joints.Count-1;i++)
            {
                var head=pose.Matrix((int)joints[i]["node"]).MultiplyPoint3x4(Vector3.zero);
                var child=pose.Matrix((int)joints[i+1]["node"]).MultiplyPoint3x4(Vector3.zero);
                float hitRadius=(float?)joints[i]["hitRadius"]??0;
                worst=Mathf.Max(worst,ExtendedSpringCollider.RestPenetration(
                    shape,matrix,child,hitRadius,head,rotation,vrm0));
            }
            return worst;
        }

        private static bool TryColliderPoints(JObject collider,SpringRestPose pose,out Vector3[] points,
            out float radius,VrmSpecVersion version)
        {
            points=null;radius=0;
            if(collider==null)return false;
            var shape=collider["shape"]?["sphere"]??collider["shape"]?["capsule"];
            if(shape==null)return false;
            var matrix=pose.Matrix((int)collider["node"]);
            var offset=matrix.MultiplyPoint3x4(SpringRestPose.Vector(shape["offset"],Vector3.zero));
            radius=Mathf.Max(0,(float)shape["radius"])*OutputScale(pose,(int)collider["node"],version);
            points=shape["tail"] is JArray
                ? new[]{offset,matrix.MultiplyPoint3x4(SpringRestPose.Vector(shape["tail"],offset))}
                : new[]{offset};
            return true;
        }

        // VRM 0.x radii are baked with the max basis-vector length; VRM 1.0 uses the larger of
        // the two runtime rules. Both divisions must use the same value as the final check.
        private static float OutputScale(SpringRestPose pose,int node,VrmSpecVersion version) =>
            version==VrmSpecVersion.Vrm0
                ? SpringRestPose.BasisScale(pose.Matrix(node))
                : pose.Vrm1RuntimeScaleUpperBound(node);

        private static bool ContainsAny(string value,params string[] tokens)=>tokens.Any(value.Contains);
    }
}
