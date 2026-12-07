using System;
using System.Linq;
using System.Collections.Generic;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    // Average gravity as a vector. Averaging magnitudes with the first direction loses sign changes.
    internal static class SpringGravityAverage
    {
        internal static void Apply(JObject group, IEnumerable<JObject> activeJoints)
        {
            var joints = activeJoints.ToArray();
            if (joints.Length == 0) return;
            double x = 0, y = 0, z = 0;
            foreach (var joint in joints)
            {
                var dir = joint["gravityDir"] as JArray ?? new JArray(0, -1, 0);
                double dx = (double?)dir.ElementAtOrDefault(0) ?? 0;
                double dy = (double?)dir.ElementAtOrDefault(1) ?? -1;
                double dz = (double?)dir.ElementAtOrDefault(2) ?? 0;
                double length = Math.Sqrt(dx*dx + dy*dy + dz*dz);
                double power = (double?)joint["gravityPower"] ?? 0;
                if (double.IsNaN(length) || double.IsInfinity(length) || double.IsNaN(power) || double.IsInfinity(power) || power < 0)
                    throw new InvalidOperationException("Springの重力に不正な値があります。");
                if (length > 1e-12) { x += dx/length*power/joints.Length; y += dy/length*power/joints.Length; z += dz/length*power/joints.Length; }
            }
            double magnitude = Math.Sqrt(x*x+y*y+z*z);
            group["gravityPower"] = magnitude;
            group["gravityDir"] = magnitude > 1e-12
                ? new JObject { ["x"] = x/magnitude, ["y"] = y/magnitude, ["z"] = z/magnitude }
                : new JObject { ["x"] = 0, ["y"] = -1, ["z"] = 0 };
        }
    }
}
