using System;
using System.Linq;
using System.Collections.Generic;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute {
    internal static class OutputNodeNames {
        internal static void Apply(JArray nodes, JToken humanBones)
        {
            var humanoid = new HashSet<int>();
            VisitNodeReferences(humanBones, p => humanoid.Add((int)p.Value));
            var reserved = new HashSet<string>(nodes.Select(n => (string)n["name"] ?? "Node"));
            var used = new HashSet<string>();
            foreach (int i in Enumerable.Range(0, nodes.Count).OrderByDescending(humanoid.Contains))
            {
                string name = (string)nodes[i]["name"] ?? "Node";
                if (!used.Add(name))
                {
                    string stem = name + "_Transmute"; int suffix = 1;
                    do { name = stem + suffix++; } while (reserved.Contains(name) || !used.Add(name));
                    nodes[i]["name"] = name; reserved.Add(name);
                }
            }
        }
        private static void VisitNodeReferences(JToken token, Action<JProperty> action)
        {
            if(token is JObject obj)foreach(var p in obj.Properties()){
                if(p.Name=="node" && p.Value.Type==JTokenType.Integer)action(p);
                else VisitNodeReferences(p.Value,action);
            }
            else if(token is JArray array)foreach(var child in array)VisitNodeReferences(child,action);
        }
    }
}
