using System.Linq;
using System.Text.RegularExpressions;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    internal static class SupportReportData
    {
        internal static JObject OutputStructure(JObject gltf)
        {
            var result = new JObject();
            foreach (string key in new[]{"asset","nodes","skins","materials","extensions","extensionsUsed"})
                if (gltf[key] != null) result[key] = gltf[key].DeepClone();
            foreach (var property in result.Descendants().OfType<JProperty>()
                .Where(p => p.Name == "meta" || p.Name == "extras" || p.Name == "uri").ToArray()) property.Remove();
            return result;
        }
        private static readonly Regex WindowsPathRegex = new Regex(@"[A-Za-z]:[\\/][^\r\n\""<>]*", RegexOptions.Compiled);
        private static readonly Regex UnixPathRegex = new Regex(@"/(?:Users|home|workspace|tmp)/[^\s\""<>]*", RegexOptions.Compiled);
        private static readonly Regex EmailRegex = new Regex(@"[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

        internal static string RedactPaths(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOf(':') >= 0) text = WindowsPathRegex.Replace(text, "[local-path]");
            if (text.IndexOf('/') >= 0) text = UnixPathRegex.Replace(text, "[local-path]");
            if (text.IndexOf('@') >= 0) text = EmailRegex.Replace(text, "[email]");
            return text;
        }
    }
}
