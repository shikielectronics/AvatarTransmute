using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Steps the spring bones of an already loaded VRM with UniVRM's own runtime. The type is
    /// reflection only so the editor assembly never depends on a specific UniVRM package.
    /// </summary>
    internal sealed class SpringStepper
    {
        private const BindingFlags InstanceAll =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly Action<float> step;
        private readonly Action reset;
        private readonly string description;

        private SpringStepper(Action<float> step, Action reset, bool hasSprings, string description)
        {
            this.step = step;
            this.reset = reset;
            HasSprings = hasSprings;
            this.description = description;
        }

        internal bool HasSprings { get; }
        internal string Description => description;
        internal string LastError { get; private set; }

        internal static SpringStepper Create(Component instance, VrmSpecVersion version,
            GameObject root, out string error)
        {
            error = null;
            if (instance == null || root == null)
            {
                error = "The VRM instance or its root is missing.";
                return null;
            }
            try
            {
                return version == VrmSpecVersion.Vrm0
                    ? CreateVrm0(root, out error)
                    : CreateVrm1(instance, out error);
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
                return null;
            }
        }

        internal void Step(float deltaTime)
        {
            if (!HasSprings || step == null) return;
            if (float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || deltaTime <= 0f) return;
            if (deltaTime > 1f / 15f) deltaTime = 1f / 15f;
            try
            {
                step(deltaTime);
                LastError = null;
            }
            catch (Exception exception)
            {
                LastError = exception.GetBaseException().Message;
            }
        }

        internal void Reset()
        {
            if (!HasSprings || reset == null) return;
            try
            {
                reset();
                LastError = null;
            }
            catch (Exception exception)
            {
                LastError = exception.GetBaseException().Message;
            }
        }

        private static SpringStepper CreateVrm1(Component instance, out string error)
        {
            error = null;
            var type = instance.GetType();
            var updateField = type.GetField("UpdateType", InstanceAll);
            if (updateField == null)
            {
                error = type.FullName + " has no UpdateType field.";
                return null;
            }
            updateField.SetValue(instance, Enum.Parse(updateField.FieldType, "None"));

            var runtime = type.GetProperty("Runtime", InstanceAll)?.GetValue(instance, null);
            var spring = runtime?.GetType().GetProperty("SpringBone", InstanceAll)?.GetValue(runtime, null);
            if (spring == null)
            {
                error = "The VRM 1.0 runtime has no SpringBone component.";
                return null;
            }

            int springCount = CountVrm1Springs(type, instance);
            string description = spring.GetType().FullName + " x" + springCount;
            if (springCount == 0)
                return new SpringStepper(null, null, false, description + " (no springs)");

            if (!Application.isPlaying)
            {
                var rebuild = spring.GetType().GetMethod("ReconstructSpringBone", Type.EmptyTypes);
                if (rebuild == null)
                {
                    error = spring.GetType().FullName + " has no ReconstructSpringBone().";
                    return null;
                }
                object value = rebuild.Invoke(spring, null);
                if (value is bool rebuilt && !rebuilt)
                {
                    error = "UniVRM could not reconstruct the spring runtime.";
                    return null;
                }
            }

            var process = spring.GetType().GetMethod("Process", new[] { typeof(float) });
            if (process == null)
            {
                error = spring.GetType().FullName + " has no Process(float).";
                return null;
            }
            var step = (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), spring, process);
            Action reset = null;
            var restore = spring.GetType().GetMethod("RestoreInitialTransform", Type.EmptyTypes);
            if (restore != null)
                reset = (Action)Delegate.CreateDelegate(typeof(Action), spring, restore);
            return new SpringStepper(step, reset, true, description);
        }

        private static SpringStepper CreateVrm0(GameObject root, out string error)
        {
            error = null;
            Type springType = root.GetComponentsInChildren<Component>(true)
                .Where(component => component)
                .Select(component => component.GetType())
                .FirstOrDefault(candidate => candidate.FullName == "VRM.VRMSpringBone");
            if (springType == null)
                return new SpringStepper(null, null, false, "VRM.VRMSpringBone (no springs)");

            var springs = root.GetComponentsInChildren(springType, true);
            if (springs.Length == 0)
                return new SpringStepper(null, null, false, springType.FullName + " (no springs)");

            var steps = new List<Action<float>>();
            var resets = new List<Action>();
            foreach (var spring in springs)
            {
                var updateField = springType.GetField("m_updateType", InstanceAll);
                if (updateField == null)
                {
                    error = springType.FullName + " has no m_updateType field.";
                    return null;
                }
                updateField.SetValue(spring, Enum.Parse(updateField.FieldType, "Manual"));
                var setup = springType.GetMethod("Setup", new[] { typeof(bool) });
                if (setup == null)
                {
                    error = springType.FullName + " has no Setup(bool).";
                    return null;
                }
                setup.Invoke(spring, new object[] { true });
                var manual = springType.GetMethod("ManualUpdate", new[] { typeof(float) });
                if (manual == null)
                {
                    error = springType.FullName + " has no ManualUpdate(float).";
                    return null;
                }
                steps.Add((Action<float>)Delegate.CreateDelegate(typeof(Action<float>), spring, manual));
                var restoreSetup = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), spring, setup);
                resets.Add(() => restoreSetup(false));
            }

            var stepAll = (Action<float>)(deltaTime =>
            {
                for (int i = 0; i < steps.Count; i++) steps[i](deltaTime);
            });
            Action resetAll = resets.Count == 0
                ? (Action)null
                : () =>
                {
                    for (int i = 0; i < resets.Count; i++) resets[i]();
                };
            return new SpringStepper(stepAll, resetAll, true, springType.FullName + " x" + springs.Length);
        }

        private static int CountVrm1Springs(Type instanceType, Component instance)
        {
            var springBone = instanceType.GetField("SpringBone", InstanceAll)?.GetValue(instance);
            if (springBone == null) return 0;
            var springs = springBone.GetType().GetField("Springs", InstanceAll)?.GetValue(springBone)
                as System.Collections.IList;
            return springs?.Count ?? 0;
        }
    }
}
