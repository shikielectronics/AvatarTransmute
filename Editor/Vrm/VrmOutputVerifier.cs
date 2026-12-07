using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    // Avatar Transmute自身が生成する非Sparse・単一BINの出力を検査する。完全なglTF仕様バリデーターではない。
    internal static class VrmOutputVerifier
    {
        internal static void Validate(JObject json, byte[] bytes, VrmSpecVersion version)
        {
            void Require(bool valid, string message) { if (!valid) throw new InvalidDataException("VRM出力整合性: " + message); }
            int Index(JToken value, JArray array, string label)
            {
                Require(value != null && value.Type == JTokenType.Integer && (long)value >= 0 && (long)value < array.Count, label + " の参照範囲");
                return (int)value;
            }
            JArray Array(string key) => json[key] as JArray ?? new JArray();
            var nodes=Array("nodes"); var meshes=Array("meshes"); var skins=Array("skins"); var materials=Array("materials");
            var accessors=Array("accessors"); var views=Array("bufferViews"); var textures=Array("textures"); var images=Array("images");
            Require(bytes != null && bytes.Length >= 28, "GLBが短すぎます");
            Require(BitConverter.ToUInt32(bytes,0)==0x46546c67 && BitConverter.ToUInt32(bytes,4)==2 && BitConverter.ToUInt32(bytes,8)==bytes.Length,"GLBヘッダー");
            int jsonLength=checked((int)BitConverter.ToUInt32(bytes,12));
            long binHeader=20L+jsonLength;
            Require(jsonLength%4==0 && binHeader+8<=bytes.Length && BitConverter.ToUInt32(bytes,16)==0x4e4f534a,"JSONチャンク");
            int binStart=checked((int)binHeader+8);
            Require(BitConverter.ToUInt32(bytes,(int)binHeader+4)==0x004e4942 && BitConverter.ToUInt32(bytes,(int)binHeader)==bytes.Length-binStart,"BINチャンク");
            long binLength=bytes.Length-binStart;
            Require(json["buffers"] is JArray buffers && buffers.Count==1 && (long)buffers[0]["byteLength"]==binLength,"バッファ長");
            foreach(var value in json.Descendants().OfType<JValue>().Where(v=>v.Type==JTokenType.Float))
                if (double.IsNaN((double)value) || double.IsInfinity((double)value))
                    Require(false,"非有限値: "+value.Path);
            foreach(var view in views)
            {
                long offset=(long?)view["byteOffset"]??0, length=(long)view["byteLength"];
                Require((int)view["buffer"]==0 && offset>=0 && length>0 && offset+length<=binLength,"bufferView範囲");
            }
            int Components(string type)
            {
                switch(type) {case "SCALAR":return 1;case "VEC2":return 2;case "VEC3":return 3;case "VEC4":return 4;case "MAT4":return 16;default:throw new InvalidDataException("非対応Accessor型: "+type);}
            }
            int Size(int type) { switch(type) {case 5123:return 2;case 5125:case 5126:return 4;default:throw new InvalidDataException("非対応Component型: "+type);} }
            foreach(var a in accessors)
            {
                var view=views[Index(a["bufferView"],views,"Accessor")];
                int componentType=(int)a["componentType"];
                int size=Size(componentType), count=(int)a["count"], components=Components((string)a["type"]);
                long offset=(long?)a["byteOffset"]??0, stride=(long?)view["byteStride"]??size*components;
                long viewOffset=(long?)view["byteOffset"]??0;
                Require(count>0 && offset>=0 && stride>=size*components && offset+(count-1L)*stride+size*components<=(long)view["byteLength"],"Accessor範囲");
                Require((viewOffset+offset)%size==0,"Accessor配置");
                if (componentType==5126)
                {
                    if (BitConverter.IsLittleEndian && stride == size * components)
                    {
                        var bits = MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(checked(binStart + (int)viewOffset + (int)offset), count * components * 4));
                        for (int i = 0; i < bits.Length; i++)
                            if ((bits[i] & 0x7F800000u) == 0x7F800000u)
                                throw new InvalidDataException("VRM出力整合性: Accessor非有限値");
                    }
                    else
                    {
                        for(int i=0;i<count;i++) for(int k=0;k<components;k++) {
                            float v=BitConverter.ToSingle(bytes,checked(binStart+(int)viewOffset+(int)offset+i*(int)stride+k*4));
                            Require(!float.IsNaN(v)&&!float.IsInfinity(v),"Accessor非有限値");
                        }
                    }
                }
            }
            void ValidateIndices(JToken a, int count, int components, int limit, string message)
            {
                var view=views[(int)a["bufferView"]];
                int componentType=(int)a["componentType"], size=Size(componentType);
                long stride=(long?)view["byteStride"]??size*Components((string)a["type"]);
                long viewOffset=(long?)view["byteOffset"]??0, accessorOffset=(long?)a["byteOffset"]??0;
                Require(componentType!=5126,"インデックス型");
                if (BitConverter.IsLittleEndian && stride == size * components)
                {
                    uint lim = (uint)limit;
                    var span = bytes.AsSpan(checked(binStart + (int)viewOffset + (int)accessorOffset), count * components * size);
                    if (size == 2)
                    {
                        var vals = MemoryMarshal.Cast<byte, ushort>(span);
                        for (int i = 0; i < vals.Length; i++)
                            if (vals[i] >= lim) throw new InvalidDataException("VRM出力整合性: " + message);
                    }
                    else
                    {
                        var vals = MemoryMarshal.Cast<byte, uint>(span);
                        for (int i = 0; i < vals.Length; i++)
                            if (vals[i] >= lim) throw new InvalidDataException("VRM出力整合性: " + message);
                    }
                    return;
                }
                for (int element = 0; element < count; element++)
                    for (int component = 0; component < components; component++)
                    {
                        int offset=checked(binStart+(int)viewOffset+(int)accessorOffset+element*(int)stride+component*size);
                        uint value = size==2 ? BitConverter.ToUInt16(bytes,offset) : BitConverter.ToUInt32(bytes,offset);
                        Require(value < limit, message);
                    }
            }
            var parents=Enumerable.Repeat(-1,nodes.Count).ToArray();
            for(int i=0;i<nodes.Count;i++) foreach(var c in nodes[i]["children"] as JArray??new JArray()) {
                int child=Index(c,nodes,"子ノード");Require(child!=i && parents[child]<0,"ノードの自己参照/複数親");parents[child]=i;
            }
            for(int i=0;i<nodes.Count;i++) {
                var seen=new HashSet<int>();for(int n=i;n>=0;n=parents[n]) Require(seen.Add(n),"ノード循環");
            }
            bool Ancestor(int parent,int child) { for(int n=parents[child];n>=0;n=parents[n]) if(n==parent)return true;return false; }
            var reachable=new HashSet<int>();var stack=new Stack<int>();
            var scenes=Array("scenes");int scene=Index(json["scene"],scenes,"Scene");
            foreach(var n in (JArray)scenes[scene]["nodes"]) {int id=Index(n,nodes,"Sceneルート");Require(parents[id]<0,"Sceneルートに親があります");stack.Push(id);}
            while(stack.Count>0) {int n=stack.Pop();if(!reachable.Add(n))continue;foreach(int c in nodes[n]["children"] as JArray??new JArray())stack.Push(c);}
            Require(reachable.Count==nodes.Count,"Sceneから到達できないノード");
            foreach(var mesh in meshes)
            {
                var primitives=mesh["primitives"] as JArray;Require(primitives!=null && primitives.Count>0,"空メッシュ");
                int? shapeCount=null;
                foreach(var p in primitives) {
                    Require((int?)p["mode"]==4,"三角形以外のPrimitive");
                    Index(p["material"],materials,"Material");
                    var attrs=(JObject)p["attributes"];
                    var position=accessors[Index(attrs["POSITION"],accessors,"POSITION")];int count=(int)position["count"];
                    Require((string)position["type"]=="VEC3" && position["min"]!=null && position["max"]!=null,"POSITION形式/境界");
                    foreach(var attr in attrs.Properties())Require((int)accessors[Index(attr.Value,accessors,attr.Name)]["count"]==count,"頂点属性の数の不一致");
                    var indices=accessors[Index(p["indices"],accessors,"Indices")];Require((string)indices["type"]=="SCALAR" && (int)indices["count"]%3==0,"三角形インデックス数");
                    ValidateIndices(indices, (int)indices["count"], 1, count, "頂点インデックス範囲");
                    var targets=p["targets"] as JArray??new JArray();
                    Require(!shapeCount.HasValue || shapeCount==targets.Count,"Primitive間の表情数不一致");shapeCount=targets.Count;
                    foreach(JObject target in targets)foreach(var a in target.Properties())Require((int)accessors[Index(a.Value,accessors,"Morph")]["count"]==count,"Morph頂点数");
                }
                if(shapeCount>0)Require(mesh["weights"] is JArray weights && weights.Count==shapeCount && mesh["extras"]?["targetNames"] is JArray names && names.Count==shapeCount,"表情名/重みの数");
            }
            foreach(var skin in skins) {
                var joints=(JArray)skin["joints"];Require(joints.Count>0 && joints.Values<int>().Distinct().Count()==joints.Count,"スキンボーンの重複/空配列");
                foreach(var j in joints)Index(j,nodes,"スキンボーン");
                var matrix=accessors[Index(skin["inverseBindMatrices"],accessors,"BindPose")];
                Require((string)matrix["type"]=="MAT4" && (int)matrix["count"]==joints.Count,"BindPose数/型");
            }
            foreach(var node in nodes) if(node["mesh"]!=null) {
                var mesh=meshes[Index(node["mesh"],meshes,"Mesh")];
                if(node["skin"]!=null) {
                    var skin=skins[Index(node["skin"],skins,"Skin")];int bones=((JArray)skin["joints"]).Count;
                    foreach(var primitive in (JArray)mesh["primitives"]) {
                        var a=accessors[Index(primitive["attributes"]?["JOINTS_0"],accessors,"JOINTS_0")];
                        Require((string)a["type"]=="VEC4","JOINTS型");
                        ValidateIndices(a, (int)a["count"], 4, bones, "スキンJointインデックス範囲");
                    }
                }
            }
            foreach(var image in images)Index(image["bufferView"],views,"画像");
            foreach(var texture in textures) {Index(texture["source"],images,"Texture画像");Index(texture["sampler"],Array("samplers"),"Sampler");}
            foreach(var material in materials)foreach(var p in ((JContainer)material).Descendants().OfType<JProperty>().Where(p=>p.Name=="index"))Index(p.Value,textures,"Material画像");
            if (version == VrmSpecVersion.Vrm1)
            {
                var vrm=json["extensions"]?["VRMC_vrm"];Require(vrm!=null && (string)vrm["specVersion"]=="1.0","VRM 1.0拡張");
                var human=(JObject)vrm["humanoid"]["humanBones"];var humanIds=new HashSet<int>();
                foreach(var bone in human.Properties())Require(humanIds.Add(Index(bone.Value["node"],nodes,"Humanoid")),"Humanoid重複");
                foreach(var bind in (vrm["expressions"] as JContainer)?.Descendants().OfType<JProperty>().Where(p=>p.Name=="morphTargetBinds")??Enumerable.Empty<JProperty>())
                    foreach(var b in (JArray)bind.Value) {
                        var node=nodes[Index(b["node"],nodes,"表情ノード")];var mesh=meshes[Index(node["mesh"],meshes,"表情メッシュ")];
                        Index(b["index"],(JArray)mesh["primitives"][0]["targets"],"表情Shape");
                        Require((double)b["weight"]>=0 && (double)b["weight"]<=1,"表情重み");
                    }
                bool Numeric(JToken value) => value != null &&
                    (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) &&
                    !double.IsNaN((double)value) && !double.IsInfinity((double)value);
                foreach (var bind in (vrm["expressions"] as JContainer)?.Descendants().OfType<JProperty>()
                    .Where(p => p.Name == "materialColorBinds") ?? Enumerable.Empty<JProperty>())
                    foreach (var materialBind in bind.Value as JArray ?? new JArray())
                    {
                        var targetValue = materialBind?["targetValue"] as JArray;
                        Require(targetValue != null && targetValue.Count == 4 && targetValue.All(Numeric),
                            "VRM1 materialColorBind.targetValue は4要素の数値配列である必要があります");
                    }
                var physics=json["extensions"]?["VRMC_springBone"];
                if(physics!=null) {
                    var colliders=physics["colliders"] as JArray??new JArray();var groups=physics["colliderGroups"] as JArray??new JArray();var used=new HashSet<int>();
                    foreach(var collider in colliders) {
                        Index(collider["node"], nodes, "Colliderノード");
                        Require(ValidColliderShape(collider["shape"], false), "Collider基本形状");
                        var extended = collider["extensions"]?[ExtendedSpringCollider.Name];
                        if (extended != null)
                            Require((string)extended["specVersion"] == "1.0" &&
                                ValidColliderShape(extended["shape"], true), "Collider拡張形状");
                    }
                    foreach(var group in groups)foreach(var c in (JArray)group["colliders"])Index(c,colliders,"ColliderGroup");
                    foreach(var spring in physics["springs"] as JArray??new JArray()) {
                        var joints=(JArray)spring["joints"];Require(joints.Count>=2,"末端のないSpring");int previous=-1;
                        foreach(var j in joints) {
                            int id=Index(j["node"],nodes,"SpringJoint");Require(used.Add(id),"SpringJoint重複");
                            Require(previous<0 || Ancestor(previous,id),"SpringJointの階層順");previous=id;
                            Require(((double?)j["hitRadius"]??0)>=0 && ((double?)j["stiffness"]??0)>=0 && ((double?)j["gravityPower"]??0)>=0,"Spring物理値");
                            double drag=(double?)j["dragForce"]??.5;Require(drag>=0 && drag<=1,"Spring減衰");
                        }
                        foreach(var g in spring["colliderGroups"] as JArray??new JArray())Index(g,groups,"SpringColliderGroup");
                        if (spring["center"] != null) {
                            int center = Index(spring["center"], nodes, "SpringCenter");
                            int first = (int)joints[0]["node"];
                            Require(center == first || Ancestor(center, first), "SpringCenterは起点または祖先である必要があります");
                        }
                    }
                }
                NodeConstraintWriter.Validate(json, Require, Index);
            }
            else
            {
                var vrm=json["extensions"]?["VRM"];Require(vrm!=null && (string)vrm["specVersion"]=="0.0","VRM 0.x拡張");
                var humanBones=vrm["humanoid"]?["humanBones"] as JArray??new JArray();var humanIds=new HashSet<int>();
                foreach(var bone in humanBones)Require(humanIds.Add(Index(bone["node"],nodes,"VRM0 Humanoid")),"VRM0 Humanoid重複");
                foreach(var group in vrm["blendShapeMaster"]?["blendShapeGroups"] as JArray??new JArray())
                    foreach(var b in group["binds"] as JArray??new JArray()) {
                        int meshId=Index(b["mesh"],meshes,"VRM0表情Mesh");
                        var targets=meshes[meshId]["primitives"]?[0]?["targets"] as JArray??new JArray();
                        Index(b["index"],targets,"VRM0表情Shape");double w=(double)b["weight"];Require(w>=0&&w<=100,"VRM0表情重み");
                    }
                var secondary=vrm["secondaryAnimation"] as JObject;
                if(secondary!=null) {
                    var cgroups=secondary["colliderGroups"] as JArray??new JArray();
                    foreach(var cg in cgroups) {Index(cg["node"],nodes,"VRM0 Colliderノード");foreach(var c in cg["colliders"] as JArray??new JArray())Require(((double?)c["radius"]??0)>=0,"VRM0 Collider半径");}
                    var vrm0Driven=new HashSet<int>();
                    Action<int,HashSet<int>> collectSubtree=null;
                    collectSubtree=(root,set)=> {
                        Require(set.Add(root),"VRM0 Spring階層循環");
                        foreach(var child in nodes[root]?["children"] as JArray??new JArray()) {
                            int c=Index(child,nodes,"VRM0 Spring child");
                            if(!set.Contains(c)) collectSubtree(c,set);
                        }
                    };
                    foreach(var bg in secondary["boneGroups"] as JArray??new JArray()) {
                        if(bg["center"]!=null && (int)bg["center"] != -1) Index(bg["center"],nodes,"VRM0 Spring center");
                        var localDriven=new HashSet<int>();
                        foreach(var b in bg["bones"] as JArray??new JArray()) {
                            int root=Index(b,nodes,"VRM0 Spring root");
                            var subtree=new HashSet<int>();collectSubtree(root,subtree);
                            Require(!subtree.Any(vrm0Driven.Contains),"VRM0 SpringBoneの再帰対象が別boneGroupと重複しています");
                            Require(!subtree.Any(localDriven.Contains),"VRM0 SpringBone内のRoot subtreeが重複しています");
                            localDriven.UnionWith(subtree);
                        }
                        vrm0Driven.UnionWith(localDriven);
                        foreach(var g in bg["colliderGroups"] as JArray??new JArray())Index(g,cgroups,"VRM0 ColliderGroup");
                        double drag=(double?)bg["dragForce"]??.5;Require(drag>=0&&drag<=1,"VRM0 Spring減衰");
                        Require(((double?)bg["stiffiness"]??0)>=0&&((double?)bg["gravityPower"]??0)>=0&&((double?)bg["hitRadius"]??0)>=0,"VRM0 Spring物理値");
                    }
                }
                var vrm0Materials=vrm["materialProperties"] as JArray??new JArray();
                Require(vrm0Materials.Count==materials.Count,"VRM0 materialProperties数");
                for(int mi=0;mi<Math.Min(vrm0Materials.Count,materials.Count);mi++) {
                    string alpha=(string)materials[mi]["alphaMode"]??"OPAQUE";
                    var mp=vrm0Materials[mi] as JObject??new JObject();
                    var keywords=mp["keywordMap"] as JObject??new JObject();
                    if(alpha=="MASK") Require((bool?)keywords["_ALPHATEST_ON"]==true,"VRM0 Cutout keywordMap");
                    if(alpha=="BLEND") Require((bool?)keywords["_ALPHABLEND_ON"]==true,"VRM0 Transparent keywordMap");
                    Require((string)mp["shader"]=="VRM/MToon","VRM0 MToon shader");
                    var tp=mp["textureProperties"] as JObject??new JObject();
                    var vp=mp["vectorProperties"] as JObject??new JObject();
                    foreach(var tex in tp.Properties()) Index(tex.Value,textures,"VRM0 "+tex.Name+" texture");
                    if (tp["_SphereAdd"] != null)
                        Index(tp["_SphereAdd"],textures,"VRM0 MatCap _SphereAdd");
                    var sourceMain=materials[mi]?["pbrMetallicRoughness"]?["baseColorTexture"]?["index"];
                    if(sourceMain!=null && sourceMain.Type==JTokenType.Integer) {
                        Require(tp["_MainTex"]!=null && (int)tp["_MainTex"]==(int)sourceMain,"VRM0 _MainTex参照");
                        var st=vp["_MainTex"] as JArray;
                        Require(st!=null && st.Count==4,"VRM0 _MainTex変換ベクトル");
                        // VRM0/UniVRM は [offset.x, offset.y, scale.x, scale.y]。
                        // scale=0 はテクスチャを1点へ潰し、単色表示になるため禁止する。
                        Require(Math.Abs((double)st[2])>1e-12 && Math.Abs((double)st[3])>1e-12,"VRM0 _MainTex scaleが0です");
                    }
                }
            }
            var declared=new HashSet<string>((Array("extensionsUsed")).Values<string>());
            foreach(var ex in json.Descendants().OfType<JProperty>().Where(p=>p.Name=="extensions"))
                foreach(var p in ((JObject)ex.Value).Properties())Require(declared.Contains(p.Name),"未宣言拡張: "+p.Name);
        }

        internal static bool ValidColliderShape(JToken token, bool extended)
        {
            bool Number(JToken n) => n != null && (n.Type == JTokenType.Float || n.Type == JTokenType.Integer) &&
                !double.IsNaN((double)n) && !double.IsInfinity((double)n);
            bool Vector(JToken v) => v is JArray vector && vector.Count == 3 && vector.All(Number);
            if (!(token is JObject shape) || shape.Count != 1) return false;
            var property = shape.Properties().First();
            if (!(property.Value is JObject body) || !Vector(body["offset"])) return false;
            if (property.Name == "plane")
            {
                var normal = body["normal"];
                return extended && Vector(normal) &&
                    Math.Abs(normal.Values<double>().Sum(n => n * n) - 1) < 1e-4;
            }
            return (property.Name == "sphere" || (property.Name == "capsule" && Vector(body["tail"]))) &&
                Number(body["radius"]) && (double)body["radius"] >= 0 &&
                (body["inside"] == null || (extended && body["inside"].Type == JTokenType.Boolean));
        }
    }
}
