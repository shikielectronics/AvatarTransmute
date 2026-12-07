using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // Operates only on private export data, after the VRM0 facing conversion.
    internal static class Vrm0BoneNormalizer
    {
        static Vector3 V(JToken t, Vector3 fallback) => t == null ? fallback : new Vector3((float)t[0],(float)t[1],(float)t[2]);
        static JArray A(Vector3 v) => new JArray(v.x,v.y,v.z);
        // VRM0 first-person offsets are read directly as Unity vectors, while world is in glTF space.
        internal static Vector3 NormalizeFirstPersonOffset(Matrix4x4 world, Vector3 offset)
        {
            var v = world.MultiplyVector(new Vector3(offset.x, offset.y, -offset.z));
            return new Vector3(v.x, v.y, -v.z);
        }
        static Matrix4x4 ReadMatrix(float[] a,int i)
        { var m=new Matrix4x4(); for(int c=0;c<4;c++) for(int r=0;r<4;r++) m[r,c]=a[i*16+c*4+r]; return m; }
        static Matrix4x4 Blend(Matrix4x4[] matrices,float[] joints,float[] weights,int vertex)
        {
            var m=new Matrix4x4(); float sum=0;
            for(int k=0;k<4;k++) { int at=vertex*4+k; float w=weights[at]; if(w<=0) continue;
                int joint=(int)joints[at]; if(joint<0 || joint>=matrices.Length) throw new InvalidOperationException("Invalid skin joint.");
                sum+=w; for(int c=0;c<4;c++) for(int r=0;r<4;r++) m[r,c]+=matrices[joint][r,c]*w;
            }
            if(sum<0.00001f) throw new InvalidOperationException("VRM0正規化: ウェイトのない頂点があります。");
            for(int c=0;c<4;c++) for(int r=0;r<4;r++) m[r,c]/=sum;
            return m;
        }
        internal static void Apply(GlbBuilder glb, AvatarReport report)
        {
            int count=glb.Nodes.Count; var parents=Enumerable.Repeat(-1,count).ToArray();
            for(int i=0;i<count;i++) foreach(var child in glb.Nodes[i]["children"] as JArray ?? new JArray()) parents[(int)child]=i;
            var world=new Matrix4x4[count]; var state=new int[count];
            Func<int,Matrix4x4> resolve=null;
            resolve=i=> {
                if(state[i]==2) return world[i]; if(state[i]==1) throw new InvalidOperationException("Cyclic bones."); state[i]=1;
                var n=glb.Nodes[i]; var q=n["rotation"]; var rotation=q==null?Quaternion.identity:new Quaternion((float)q[0],(float)q[1],(float)q[2],(float)q[3]);
                var local=Matrix4x4.TRS(V(n["translation"],Vector3.zero),rotation,V(n["scale"],Vector3.one));
                if(n["matrix"]!=null) { for(int c=0;c<4;c++) for(int r=0;r<4;r++) local[r,c]=(float)n["matrix"][c*4+r]; }
                world[i]=parents[i]<0?local:resolve(parents[i])*local; state[i]=2; return world[i];
            };
            for(int i=0;i<count;i++) resolve(i);
            if(glb.Nodes.Where(n=>n["mesh"]!=null).GroupBy(n=>(int)n["mesh"]).Any(g=>g.Count()>1))
                throw new InvalidOperationException("VRM0正規化: 共有メッシュノードには対応していません。");
            var positions=world.Select(m=>m.MultiplyPoint3x4(Vector3.zero)).ToArray();
            for(int ni=0;ni<count;ni++)
            {
                var node=(JObject)glb.Nodes[ni]; if(node["mesh"]==null) continue;
                var mesh=(JObject)glb.Meshes[(int)node["mesh"]];
                var processed=new HashSet<int>();
                var origin=Matrix4x4.Translate(-positions[ni]);
                Matrix4x4[] transforms=null;
                if(node["skin"]!=null)
                {
                    var skin=(JObject)glb.Skins[(int)node["skin"]]; var joints=(JArray)skin["joints"];
                    var inverse=glb.ReadValues((int)skin["inverseBindMatrices"],16);
                    transforms=joints.Select((j,k)=>origin*world[(int)j]*ReadMatrix(inverse,k)).ToArray();
                }
                // Material batches can share all vertex and skin accessors. Atlas batches can have their own.
                Matrix4x4[] matrices = null, normalMatrices = null;
                int previousJoints = -1, previousWeights = -1;
                foreach(JObject primitive in (JArray)mesh["primitives"])
                {
                    var attrs=(JObject)primitive["attributes"];
                    int vertices = glb.AccessorCount((int)attrs["POSITION"]);
                    int jointsIndex = transforms == null ? -1 : (int)attrs["JOINTS_0"];
                    int weightsIndex = transforms == null ? -1 : (int)attrs["WEIGHTS_0"];
                    if (matrices == null || matrices.Length != vertices ||
                        previousJoints != jointsIndex || previousWeights != weightsIndex)
                    {
                        var ji = transforms == null ? null : glb.ReadValues(jointsIndex, 4);
                        var we = transforms == null ? null : glb.ReadValues(weightsIndex, 4);
                        matrices = new Matrix4x4[vertices];
                        normalMatrices = null;
                        previousJoints = jointsIndex;
                        previousWeights = weightsIndex;
                        for (int i = 0; i < vertices; i++)
                        {
                            matrices[i] = transforms == null ? origin * world[ni] : Blend(transforms, ji, we, i);
                            if (matrices[i].determinant <= 0.00000001f)
                                throw new InvalidOperationException("VRM0正規化: 反転または退化した変形は安全に焼き込めません。");
                        }
                    }
                    foreach(string semantic in new[]{"POSITION","NORMAL","TANGENT"})
                    {
                        if(attrs[semantic]==null || !processed.Add((int)attrs[semantic])) continue;
                        int width=semantic=="TANGENT"?4:3;
                        var values=glb.ReadValues((int)attrs[semantic],width);
                        if (semantic == "NORMAL")
                            normalMatrices ??= matrices.Select(matrix => matrix.inverse.transpose).ToArray();
                        for(int i=0;i<vertices;i++) {
                            var v=new Vector3(values[i*width],values[i*width+1],values[i*width+2]);
                            v=semantic=="POSITION"?matrices[i].MultiplyPoint3x4(v):semantic=="NORMAL"?normalMatrices[i].MultiplyVector(v).normalized:matrices[i].MultiplyVector(v).normalized;
                            values[i*width]=v.x;values[i*width+1]=v.y;values[i*width+2]=v.z;
                        }
                        glb.ReplaceFloats((int)attrs[semantic],values,semantic=="POSITION");
                    }
                    foreach(JObject target in primitive["targets"] as JArray ?? new JArray())
                        foreach(string semantic in new[]{"POSITION","NORMAL","TANGENT"}) {
                            if(target[semantic]==null || !processed.Add((int)target[semantic])) continue; var values=glb.ReadValues((int)target[semantic],3);
                            if (semantic == "NORMAL")
                                normalMatrices ??= matrices.Select(matrix => matrix.inverse.transpose).ToArray();
                            for(int i=0;i<vertices;i++) {
                                var v=new Vector3(values[i*3],values[i*3+1],values[i*3+2]);
                                v=semantic=="NORMAL"?normalMatrices[i].MultiplyVector(v):matrices[i].MultiplyVector(v);
                                values[i*3]=v.x;values[i*3+1]=v.y;values[i*3+2]=v.z;
                            }
                            glb.ReplaceFloats((int)target[semantic],values,semantic=="POSITION");
                        }
                }
                if(node["skin"]!=null) {
                    var skin=(JObject)glb.Skins[(int)node["skin"]]; var js=(JArray)skin["joints"];var values=new float[js.Count*16];
                    for(int k=0;k<js.Count;k++) { var m=Matrix4x4.Translate(positions[ni]-positions[(int)js[k]]);for(int c=0;c<4;c++) for(int r=0;r<4;r++) values[k*16+c*4+r]=m[r,c]; }
                    glb.ReplaceFloats((int)skin["inverseBindMatrices"],values);
                }
            }
            var vrm=glb.Json["extensions"]?["VRM"];
            foreach(JObject group in vrm?["secondaryAnimation"]?["colliderGroups"] as JArray ?? new JArray()) {
                // Same max basis-vector multiplier as StableSpringConversion's VRM0 plane fit.
                int i=(int)group["node"];var m=world[i]; float scale=SpringRestPose.BasisScale(m);
                foreach(JObject collider in group["colliders"] as JArray ?? new JArray()) {
                    var o = collider["offset"];
                    var v = m.MultiplyPoint3x4(new Vector3((float)o["x"], (float)o["y"], (float)o["z"])) - positions[i];
                    // UniVRM reflects glTF nodes on Z and reads VRM0 collider offsets as Unity
                    // vectors. Reflect after baking rotation and scale into the offset.
                    collider["offset"] = new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = -v.z };
                    collider["radius"] = (float)collider["radius"] * scale;
                }
            }
            var fp=vrm?["firstPerson"] as JObject;
            if(fp!=null && (int?)fp["firstPersonBone"]>=0) { int i=(int)fp["firstPersonBone"];var o=fp["firstPersonBoneOffset"];if(o!=null){var v=NormalizeFirstPersonOffset(world[i],new Vector3((float)o["x"],(float)o["y"],(float)o["z"]));fp["firstPersonBoneOffset"]=new JObject{["x"]=v.x,["y"]=v.y,["z"]=v.z};} }
            for(int i=0;i<count;i++) { var n=(JObject)glb.Nodes[i];n.Remove("matrix");n["translation"]=A(positions[i]-(parents[i]<0?Vector3.zero:positions[parents[i]]));n["rotation"]=new JArray(0,0,0,1);n["scale"]=new JArray(1,1,1); }
            report.Add(Severity.Info,"VRM0_BONES_NORMALIZED","","VRM0出力の回転・Scaleをメッシュへ焼き込み、Bind行列・表情・Collider・視点を変換しました。T-Poseは入力側で設定してください。");
        }
    }
}
