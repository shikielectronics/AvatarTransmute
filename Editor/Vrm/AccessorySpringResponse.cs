using System;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    // A conversion heuristic, not an exact PhysBone solver. Keep gravity/return-force ratio.
    internal static class AccessorySpringResponse
    {
        internal static bool Matches(string name)
        {
            name = (name ?? "").ToLowerInvariant();
            return new[] { "sleeve", "shirt", "coat", "ribbon", "bowknot", "袖", "リボン" }
                .Any(name.Contains);
        }

        // Restrict the drape approximation to long, multi-joint ribbon strips.
        internal static void ApplyRibbonDrape(JArray springs, Func<int, int, double> distance, Func<int, bool> isFingerDescendant, AvatarReport report)
        {
            foreach (JObject spring in springs)
            {
                string name = ((string)spring["name"] ?? "").ToLowerInvariant();
                if (!name.Contains("ribbon") && !name.Contains("リボン")) continue;
                if ((bool?)spring["transmuteDrapeDisabled"] == true)
                {
                    report?.Add(Severity.Info, "FINGER_RIBBON_DRAPE_SKIPPED", (string)spring["name"], "手動設定または重力の明示指定を優先し、リボンの自動補正を省略しました。");
                    continue;
                }
                var joints = spring["joints"] as JArray ?? new JArray();
                if (joints.Count < 5) continue;
                if (!isFingerDescendant((int)joints[0]["node"])) continue;
                double total = 0;
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    double length = distance((int)joints[i]["node"], (int)joints[i+1]["node"]);
                    if (double.IsNaN(length) || double.IsInfinity(length) || length < 0)
                        throw new InvalidOperationException("リボンの節長が不正です: " + name);
                    total += length;
                }
                if (total < 0.15) continue;
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    double t = (double)i / (joints.Count - 2);
                    // Bounded, deliberately different gravity/return ratio; no mesh or bind-pose changes.
                    joints[i]["stiffness"] = 0.12 * (1 - 0.6 * t);
                    joints[i]["gravityPower"] = 0.12;
                    joints[i]["gravityDir"] = new JArray(0, -1, 0);
                    joints[i]["dragForce"] = 0.5 - 0.15 * t;
                }
                report?.Add(Severity.Info, "FINGER_RIBBON_DRAPE", (string)spring["name"],
                    $"長い指リボン {total:F3} m を垂らす近似設定を適用。根元から先端へ復元力を緩め、下向き重力と抵抗を調整しました。形状・ウェイト・コライダーは保持します。");
            }
        }

        internal static void Apply(JArray springs, Func<int, int, double> distance, AvatarReport report)
        {
            foreach (JObject spring in springs)
            {
                string name = (string)spring["name"] ?? "";
                if (!Matches(name)) continue;
                var joints = spring["joints"] as JArray ?? new JArray();
                double min = double.PositiveInfinity, max = 0, minFactor = 1;
                int changed = 0;
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    double length = distance((int)joints[i]["node"], (int)joints[i+1]["node"]);
                    if (double.IsNaN(length) || double.IsInfinity(length) || length < 0)
                        throw new InvalidOperationException("揺れ物の節長が不正です: " + name);
                    if (length < 1e-6)
                    {
                        report?.Add(Severity.Warning, "SPRING_ZERO_LENGTH", name,
                            "同じ位置のHead/Tailがあります。この節は長さ補正できません。");
                        continue;
                    }
                    min = Math.Min(min, length); max = Math.Max(max, length);
                    // Very short bones must not approach zero restoring force. The old length/0.1
                    // multiplier reduced a 4 mm ribbon to 4% and made it float like low gravity.
                    // Keep a bounded softening floor and leave gravity independent, as in the source.
                    double normalized = Math.Max(0, Math.Min(1, length / 0.1));
                    double factor = 0.35 + 0.65 * normalized;
                    minFactor = Math.Min(minFactor, factor);
                    if (factor >= 1) continue;
                    joints[i]["stiffness"] = ((double?)joints[i]["stiffness"] ?? 1) * factor;
                    changed++;
                }
                var active = joints.Take(Math.Max(0, joints.Count - 1)).ToArray();
                double maxStiffness = active.Select(j => (double?)j["stiffness"] ?? 1).DefaultIfEmpty(0).Max();
                double maxDrag = active.Select(j => (double?)j["dragForce"] ?? 0.5).DefaultIfEmpty(0).Max();
                report?.Add(Severity.Info, "ACCESSORY_SPRING_RESPONSE", name,
                    $"袖・リボンの短い節: {changed}節補正。節長 {(double.IsInfinity(min) ? 0 : min):F5}–{max:F5} m、最小復元力倍率 {minFactor:F3}。出力最大stiffness={maxStiffness:F5}, drag={maxDrag:F3}。元の重力・接触半径・抵抗は保持します。");
            }
        }
    }
}
