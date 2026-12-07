using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class HairMaterialPolicy
    {
        internal static bool NameMatches(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var words = Regex.Replace(name, "([a-z])([A-Z])", "$1_$2").ToLowerInvariant();
            return Regex.IsMatch(words, @"(^|[^a-z])(hair|tail|ears?)([^a-z]|$)") ||
                new[] { "髪", "尻尾", "しっぽ", "ケモ耳", "ケモノ耳", "獣耳", "猫耳", "狐耳", "犬耳" }.Any(name.Contains);
        }
        internal static bool Candidate(GameObject avatar, Material material)
        {
            if (!material) return false;
            if (NameMatches(material.name)) return true;
            if (!avatar) return false;
            var users = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy && r.sharedMaterials.Contains(material)).ToArray();
            // 汎用名の共有マテリアルは、全利用Rendererが毛の候補である場合のみ自動変更。
            return users.Length > 0 && users.All(r => NameMatches(r.name));
        }
    }
}
