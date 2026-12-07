using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    internal static class MeshAttributePolicy
    {
        internal static JObject ForMaterial(JObject attributes,bool lilToon)
        {
            var result=(JObject)attributes.DeepClone();
            // lilToon標準Mainには頂点色乗算がない。アウトライン等のデータを基本色へ流用しない。
            if(lilToon)result.Remove("COLOR_0");
            return result;
        }
    }
}
