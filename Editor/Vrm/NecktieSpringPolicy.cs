using System;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    // Conservative, optional approximation; VRM SpringBone has no PhysBone angular limits.
    internal static class NecktieSpringPolicy
    {
        internal static bool Matches(string name) => (name??"").IndexOf("necktie",StringComparison.OrdinalIgnoreCase)>=0 || (name??"").Contains("ネクタイ");
        internal static void Apply(JArray springs,AvatarReport report)
        {
            foreach(JObject spring in springs){
                if(!Matches((string)spring["name"]) || (bool?)spring["transmuteDrapeDisabled"]==true)continue;
                var joints=spring["joints"] as JArray;if(joints==null || joints.Count<2)continue;
                for(int i=0;i<joints.Count-1;i++){
                    double t=(double)i/Math.Max(1,joints.Count-2);
                    double stiffness=Math.Max((double?)joints[i]["stiffness"]??0,1.2-0.4*t);
                    joints[i]["stiffness"]=stiffness;
                    joints[i]["dragForce"]=Math.Max((double?)joints[i]["dragForce"]??0,.65);
                    joints[i]["gravityPower"]=Math.Min((double?)joints[i]["gravityPower"]??0,stiffness*.08);
                }
                report.Add(Severity.Info,"NECKTIE_SHAPE_RESPONSE",(string)spring["name"],"ネクタイ専用の形状保持近似を適用。復元力の下限を根元1.2〜先端0.8、抵抗の下限を0.65に設定しました。角度制限の完全再現ではありません。手動設定は優先します。");
            }
        }
    }
}
