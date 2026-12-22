using System;

namespace AvatarTransmute
{
    // ---------------------------------------------------------------------------------------------
    // SPR-U2: scene-independent reproduction of the two bundled UniVRM spring-bone steps.
    //
    // The step equations below are transcribed from the bundled UniVRM sources (MIT):
    //   VRM1 FastSpringBone:
    //     Packages/com.soulflame.vrm-exporter/ThirdParty/UniVRM/com.vrmc.gltf/Runtime/
    //     SpringBoneJobs/UpdateFastSpringBoneJob.cs:74-95, 121-123
    //   VRM0 VRMSpringBone:
    //     Packages/com.soulflame.vrm-exporter/ThirdParty/UniVRM/com.vrmc.univrm/Runtime/
    //     SpringBone/Logic/SpringBoneJointInit.cs:37-45
    //     Packages/com.soulflame.vrm-exporter/ThirdParty/UniVRM/com.vrmc.univrm/Runtime/
    //     SpringBone/Logic/SpringBoneSystem.cs:166-198
    //     Packages/com.soulflame.vrm-exporter/ThirdParty/UniVRM/com.vrmc.univrm/Runtime/
    //     SpringBone/Logic/SpringBoneJointState.cs:16-47
    // The one-joint linearisation follows Plans/strategy/20261205_SPR-STIFF_design_sol.md section 2
    // (git history ed9e7e9).
    // Limits and collisions are deliberately outside this model (the acceptance comparison is
    // collision-free); they are applied by the callers / the runtime after the length constraint.
    // ---------------------------------------------------------------------------------------------

    /// <summary>Double precision vector for the scene-independent model.</summary>
    internal readonly struct SpringVec3
    {
        internal readonly double X;
        internal readonly double Y;
        internal readonly double Z;

        internal SpringVec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        internal static SpringVec3 Zero
        {
            get { return new SpringVec3(0d, 0d, 0d); }
        }

        internal double LengthSquared
        {
            get { return X * X + Y * Y + Z * Z; }
        }

        internal double Length
        {
            get { return Math.Sqrt(LengthSquared); }
        }

        internal bool IsFinite
        {
            get { return IsFiniteValue(X) && IsFiniteValue(Y) && IsFiniteValue(Z); }
        }

        internal static double Dot(SpringVec3 a, SpringVec3 b)
        {
            return a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        }

        internal static SpringVec3 Cross(SpringVec3 a, SpringVec3 b)
        {
            return new SpringVec3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);
        }

        public static SpringVec3 operator +(SpringVec3 a, SpringVec3 b)
        {
            return new SpringVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public static SpringVec3 operator -(SpringVec3 a, SpringVec3 b)
        {
            return new SpringVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static SpringVec3 operator -(SpringVec3 value)
        {
            return new SpringVec3(-value.X, -value.Y, -value.Z);
        }

        public static SpringVec3 operator *(SpringVec3 value, double scale)
        {
            return new SpringVec3(value.X * scale, value.Y * scale, value.Z * scale);
        }

        public static SpringVec3 operator *(double scale, SpringVec3 value)
        {
            return value * scale;
        }

        /// <summary>UnityEngine.Vector3.normalized: magnitude must exceed 1e-5, otherwise zero.</summary>
        internal SpringVec3 NormalizedUnity()
        {
            double length = Length;
            return length > 1e-5 ? this * (1d / length) : Zero;
        }

        /// <summary>Unity.Mathematics.math.normalizesafe: normalise unless length squared is subnormal.</summary>
        internal SpringVec3 NormalizedSafe()
        {
            const double minimumNormalLengthSquared = 1.1754943508222875e-38d;
            double lengthSquared = LengthSquared;
            return lengthSquared > minimumNormalLengthSquared ? this * (1d / Math.Sqrt(lengthSquared)) : Zero;
        }

        private static bool IsFiniteValue(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>Quaternion in Unity's (x, y, z, w) Hamilton convention.</summary>
    internal readonly struct SpringQuat
    {
        internal readonly double X;
        internal readonly double Y;
        internal readonly double Z;
        internal readonly double W;

        internal SpringQuat(double x, double y, double z, double w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        internal static SpringQuat Identity
        {
            get { return new SpringQuat(0d, 0d, 0d, 1d); }
        }

        internal bool IsFinite
        {
            get
            {
                return !double.IsNaN(X) && !double.IsInfinity(X)
                    && !double.IsNaN(Y) && !double.IsInfinity(Y)
                    && !double.IsNaN(Z) && !double.IsInfinity(Z)
                    && !double.IsNaN(W) && !double.IsInfinity(W);
            }
        }

        /// <summary>Hamilton product. Matches UnityEngine.Quaternion.operator* (lhs applied after rhs).</summary>
        internal static SpringQuat Multiply(SpringQuat lhs, SpringQuat rhs)
        {
            return new SpringQuat(
                lhs.W * rhs.X + lhs.X * rhs.W + lhs.Y * rhs.Z - lhs.Z * rhs.Y,
                lhs.W * rhs.Y + lhs.Y * rhs.W + lhs.Z * rhs.X - lhs.X * rhs.Z,
                lhs.W * rhs.Z + lhs.Z * rhs.W + lhs.X * rhs.Y - lhs.Y * rhs.X,
                lhs.W * rhs.W - lhs.X * rhs.X - lhs.Y * rhs.Y - lhs.Z * rhs.Z);
        }

        internal SpringVec3 Rotate(SpringVec3 value)
        {
            var axis = new SpringVec3(X, Y, Z);
            SpringVec3 twiceCross = SpringVec3.Cross(axis, value) * 2d;
            return value + twiceCross * W + SpringVec3.Cross(axis, twiceCross);
        }

        internal SpringQuat Inverse()
        {
            double normSquared = X * X + Y * Y + Z * Z + W * W;
            if (normSquared <= 0d) return Identity;
            double inverse = 1d / normSquared;
            return new SpringQuat(-X * inverse, -Y * inverse, -Z * inverse, W * inverse);
        }
    }

    /// <summary>Affine transform equivalent to Unity's Transform localToWorld / worldToLocal (TRS).</summary>
    internal readonly struct SpringAffineTransform
    {
        internal readonly SpringVec3 Position;
        internal readonly SpringQuat Rotation;
        internal readonly SpringVec3 Scale;

        internal SpringAffineTransform(SpringVec3 position, SpringQuat rotation, SpringVec3 scale)
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }

        internal static SpringAffineTransform Identity
        {
            get { return new SpringAffineTransform(SpringVec3.Zero, SpringQuat.Identity, new SpringVec3(1d, 1d, 1d)); }
        }

        internal SpringVec3 TransformPoint(SpringVec3 point)
        {
            var scaled = new SpringVec3(point.X * Scale.X, point.Y * Scale.Y, point.Z * Scale.Z);
            return Position + Rotation.Rotate(scaled);
        }

        internal SpringVec3 InverseTransformPoint(SpringVec3 point)
        {
            var local = Rotation.Inverse().Rotate(point - Position);
            return new SpringVec3(local.X / Scale.X, local.Y / Scale.Y, local.Z / Scale.Z);
        }
    }

    /// <summary>All inputs of one spring step. The head pose is the current (post-animation) world pose.</summary>
    internal readonly struct SpringStepParameters
    {
        internal readonly SpringVec3 HeadPosition;
        internal readonly SpringQuat ParentRotation;
        internal readonly SpringQuat LocalRotation;
        internal readonly SpringVec3 BoneAxis;
        internal readonly double Length;
        internal readonly double StiffnessForce;
        internal readonly double DragForce;
        internal readonly SpringVec3 GravityDirection;
        internal readonly double GravityPower;
        internal readonly SpringVec3 ExternalForce;
        internal readonly double DeltaTime;
        internal readonly double ScalingFactor;
        internal readonly SpringAffineTransform? Center;

        internal SpringStepParameters(
            SpringVec3 headPosition,
            SpringQuat parentRotation,
            SpringQuat localRotation,
            SpringVec3 boneAxis,
            double length,
            double stiffnessForce,
            double dragForce,
            SpringVec3 gravityDirection,
            double gravityPower,
            SpringVec3 externalForce,
            double deltaTime,
            double scalingFactor,
            SpringAffineTransform? center)
        {
            HeadPosition = headPosition;
            ParentRotation = parentRotation;
            LocalRotation = localRotation;
            BoneAxis = boneAxis;
            Length = length;
            StiffnessForce = stiffnessForce;
            DragForce = dragForce;
            GravityDirection = gravityDirection;
            GravityPower = gravityPower;
            ExternalForce = externalForce;
            DeltaTime = deltaTime;
            ScalingFactor = scalingFactor;
            Center = center;
        }
    }

    /// <summary>Stored tail positions. With a center they are in the center's local space.</summary>
    internal readonly struct SpringTailState
    {
        internal readonly SpringVec3 Current;
        internal readonly SpringVec3 Prev;

        internal SpringTailState(SpringVec3 current, SpringVec3 prev)
        {
            Current = current;
            Prev = prev;
        }

        internal static SpringTailState AtRest(SpringVec3 tail)
        {
            return new SpringTailState(tail, tail);
        }
    }

    internal enum SpringResponseFailure
    {
        None = 0,
        NonFiniteInput,
        InvalidLength,
        InvalidScalingFactor,
        InvalidDeltaTime,
        InvalidDrag,
        NegativeAxialForce,
        NonPositiveAxialScale,
        AxialScaleAboveOne,
        NegativePoleProduct,
        DragOutOfRange,
        NonConjugatePoles,
        ReconstructionOutOfTolerance
    }

    internal readonly struct SpringComplex
    {
        internal readonly double Real;
        internal readonly double Imaginary;

        internal SpringComplex(double real, double imaginary)
        {
            Real = real;
            Imaginary = imaginary;
        }

        internal static SpringComplex FromPolar(double magnitude, double angle)
        {
            return new SpringComplex(magnitude * Math.Cos(angle), magnitude * Math.Sin(angle));
        }

        internal double Magnitude
        {
            get { return Math.Sqrt(Real * Real + Imaginary * Imaginary); }
        }

        internal double Phase
        {
            get { return Math.Atan2(Imaginary, Real); }
        }

        internal bool IsFinite
        {
            get
            {
                return !double.IsNaN(Real) && !double.IsInfinity(Real)
                    && !double.IsNaN(Imaginary) && !double.IsInfinity(Imaginary);
            }
        }
    }

    /// <summary>
    /// One-joint small angle linearisation:
    ///   x[n+1] = A x[n] - B x[n-1],  A = a (2 - d),  B = a (1 - d),
    ///   a = L / (L + sigma h q),    d = drag,  q = radial force (stiffness + gravity projection).
    /// Section 2 of Plans/strategy/20261205_SPR-STIFF_design_sol.md (git history ed9e7e9).
    /// </summary>
    internal readonly struct SpringLinearization
    {
        internal readonly double Length;
        internal readonly double ScalingFactor;
        internal readonly double DeltaTime;
        internal readonly double AxialForce;
        internal readonly double Drag;
        internal readonly double AxialScale;
        internal readonly double A;
        internal readonly double B;
        internal readonly SpringComplex Pole1;
        internal readonly SpringComplex Pole2;
        internal readonly bool IsComplex;
        internal readonly bool IsDoubleRoot;
        internal readonly bool IsStable;
        internal readonly double PoleRadius;
        internal readonly double DampingRate;
        internal readonly double OscillationRate;
        internal readonly double OscillationPeriod;

        internal SpringLinearization(
            double length,
            double scalingFactor,
            double deltaTime,
            double axialForce,
            double drag,
            double axialScale,
            double a,
            double b,
            SpringComplex pole1,
            SpringComplex pole2,
            bool isComplex,
            bool isDoubleRoot)
        {
            Length = length;
            ScalingFactor = scalingFactor;
            DeltaTime = deltaTime;
            AxialForce = axialForce;
            Drag = drag;
            AxialScale = axialScale;
            A = a;
            B = b;
            Pole1 = pole1;
            Pole2 = pole2;
            IsComplex = isComplex;
            IsDoubleRoot = isDoubleRoot;
            PoleRadius = Math.Max(pole1.Magnitude, pole2.Magnitude);
            IsStable = PoleRadius < 1d;
            DampingRate = PoleRadius > 0d ? -Math.Log(PoleRadius) / deltaTime : double.PositiveInfinity;
            OscillationRate = isComplex && pole1.Imaginary != 0d
                ? Math.Abs(Math.Atan2(pole1.Imaginary, pole1.Real)) / deltaTime
                : 0d;
            OscillationPeriod = OscillationRate > 0d ? 2d * Math.PI / OscillationRate : 0d;
        }
    }

    internal readonly struct SpringWaveformMetrics
    {
        internal readonly int SampleCount;
        internal readonly double Peak;
        internal readonly int PeakIndex;
        internal readonly double PeakTime;
        /// <summary>Sign changes between samples that exceed the observation noise floor.</summary>
        internal readonly int OvershootCount;
        internal readonly double SettlingTime;
        internal readonly bool SettledWithinWindow;
        internal readonly bool ObservationTruncated;
        internal readonly double SettleBand;
        internal readonly double FinalValue;
        internal readonly double EnvelopeAtEnd;
        internal readonly bool Diverged;

        internal SpringWaveformMetrics(
            int sampleCount,
            double peak,
            int peakIndex,
            double peakTime,
            int overshootCount,
            double settlingTime,
            bool settledWithinWindow,
            bool observationTruncated,
            double settleBand,
            double finalValue,
            double envelopeAtEnd,
            bool diverged)
        {
            SampleCount = sampleCount;
            Peak = peak;
            PeakIndex = peakIndex;
            PeakTime = peakTime;
            OvershootCount = overshootCount;
            SettlingTime = settlingTime;
            SettledWithinWindow = settledWithinWindow;
            ObservationTruncated = observationTruncated;
            SettleBand = settleBand;
            FinalValue = finalValue;
            EnvelopeAtEnd = envelopeAtEnd;
            Diverged = diverged;
        }
    }

    internal static class SpringResponseModel
    {
        internal const double CoefficientTolerance = 1e-9d;
        internal const double DefaultSettleBandRatio = 0.02d;
        private const double UnitRootAxialScaleTolerance = 1e-15d;

        /// <summary>
        /// Max absolute lossy scale component. Same value as VRM0 Transform.UniformedLossyScale()
        /// and VRM1 math.cmax(math.abs(headTransform.lossyScale)).
        /// </summary>
        internal static double MaxAbsScale(SpringVec3 lossyScale)
        {
            return Math.Max(Math.Abs(lossyScale.X), Math.Max(Math.Abs(lossyScale.Y), Math.Abs(lossyScale.Z)));
        }

        // -----------------------------------------------------------------------------------------
        // One step, VRM1 FastSpringBone (UpdateFastSpringBoneJob.cs:74-95, 121-123).
        // -----------------------------------------------------------------------------------------
        internal static SpringTailState StepVrm1(in SpringStepParameters parameters, in SpringTailState state)
        {
            return Step(parameters, state, true);
        }

        // -----------------------------------------------------------------------------------------
        // One step, VRM0 VRMSpringBone (SpringBoneJointInit.cs:37-45, SpringBoneSystem.cs:166-198).
        // -----------------------------------------------------------------------------------------
        internal static SpringTailState StepVrm0(in SpringStepParameters parameters, in SpringTailState state)
        {
            return Step(parameters, state, false);
        }

        private static SpringTailState Step(in SpringStepParameters p, in SpringTailState state, bool vrm1Normalization)
        {
            // Both sources convert the stored (center local) states to world with the CURRENT center.
            SpringVec3 currentTail = p.Center.HasValue
                ? p.Center.Value.TransformPoint(state.Current)
                : state.Current;
            SpringVec3 prevTail = p.Center.HasValue
                ? p.Center.Value.TransformPoint(state.Prev)
                : state.Prev;

            // VRM0/VRM1: parent rotation * initial local rotation * initial bone axis.
            SpringQuat rotation = SpringQuat.Multiply(p.ParentRotation, p.LocalRotation);
            SpringVec3 boneAxis = rotation.Rotate(p.BoneAxis);

            // external = (gravityDir * gravityPower + ExternalForce) * DeltaTime; both formats.
            SpringVec3 external = (p.GravityDirection * p.GravityPower + p.ExternalForce) * p.DeltaTime;

            SpringVec3 nextTail = currentTail
                + (currentTail - prevTail) * (1d - p.DragForce)
                + boneAxis * p.StiffnessForce * p.DeltaTime * p.ScalingFactor
                + external * p.ScalingFactor;

            // Length constraint. VRM1 uses math.normalizesafe, VRM0 uses Vector3.normalized.
            SpringVec3 offset = nextTail - p.HeadPosition;
            SpringVec3 direction = vrm1Normalization ? offset.NormalizedSafe() : offset.NormalizedUnity();
            nextTail = p.HeadPosition + direction * p.Length;

            SpringVec3 storedCurrent = p.Center.HasValue ? p.Center.Value.InverseTransformPoint(nextTail) : nextTail;
            SpringVec3 storedPrev = p.Center.HasValue ? p.Center.Value.InverseTransformPoint(currentTail) : currentTail;
            return new SpringTailState(storedCurrent, storedPrev);
        }

        // -----------------------------------------------------------------------------------------
        // Linearisation and pole conversion (design section 2).
        // -----------------------------------------------------------------------------------------

        internal static bool TryLinearize(
            double stiffness,
            double drag,
            double length,
            double scalingFactor,
            double deltaTime,
            out SpringLinearization result,
            out SpringResponseFailure failure)
        {
            return TryLinearizeFromAxialForce(stiffness, drag, length, scalingFactor, deltaTime, out result, out failure);
        }

        /// <summary>
        /// Linearise around a rest axis. The radial force observed by the poles is
        /// stiffness + gravityPower * dot(gravityDir, restAxis); gravity perpendicular to the axis
        /// changes the equilibrium angle but not the poles.
        ///
        /// Constraint: this closed form is valid only when the equilibrium direction equals
        /// <paramref name="restAxis"/> (the initial bone axis). With a tilted equilibrium the
        /// general form is dot(stiffness * initialAxis + gravityPower * gravityDirection,
        /// equilibriumDirection), so the stiffness term is projected as well. Replacing
        /// <paramref name="restAxis"/> with a different equilibrium axis is therefore not a
        /// valid approximation while stiffness is non-zero; a tilted equilibrium needs the
        /// two axes (initial axis and equilibrium direction) separately.
        /// </summary>
        internal static bool TryLinearizeAroundRestAxis(
            double stiffness,
            double gravityPower,
            SpringVec3 restAxis,
            SpringVec3 gravityDirection,
            double drag,
            double length,
            double scalingFactor,
            double deltaTime,
            out SpringLinearization result,
            out SpringResponseFailure failure)
        {
            double axialForce = stiffness + gravityPower * SpringVec3.Dot(gravityDirection, restAxis);
            return TryLinearizeFromAxialForce(axialForce, drag, length, scalingFactor, deltaTime, out result, out failure);
        }

        internal static bool TryLinearizeFromAxialForce(
            double axialForce,
            double drag,
            double length,
            double scalingFactor,
            double deltaTime,
            out SpringLinearization result,
            out SpringResponseFailure failure)
        {
            result = default(SpringLinearization);
            if (IsNonFinite(axialForce) || IsNonFinite(drag) || IsNonFinite(length)
                || IsNonFinite(scalingFactor) || IsNonFinite(deltaTime))
            {
                failure = SpringResponseFailure.NonFiniteInput;
                return false;
            }
            if (!(length > 0d))
            {
                failure = SpringResponseFailure.InvalidLength;
                return false;
            }
            if (!(scalingFactor > 0d))
            {
                failure = SpringResponseFailure.InvalidScalingFactor;
                return false;
            }
            if (!(deltaTime > 0d))
            {
                failure = SpringResponseFailure.InvalidDeltaTime;
                return false;
            }
            if (drag < 0d || drag > 1d)
            {
                failure = SpringResponseFailure.InvalidDrag;
                return false;
            }
            if (axialForce < 0d)
            {
                failure = SpringResponseFailure.NegativeAxialForce;
                return false;
            }

            double denominator = length + scalingFactor * deltaTime * axialForce;
            if (!(denominator > 0d))
            {
                failure = SpringResponseFailure.NonPositiveAxialScale;
                return false;
            }

            double axialScale = length / denominator;
            if (axialScale > 1d)
            {
                // Only reachable through rounding when axialForce is zero; 1 is the exact value.
                if (axialScale <= 1d + CoefficientTolerance)
                {
                    axialScale = 1d;
                }
                else
                {
                    failure = SpringResponseFailure.AxialScaleAboveOne;
                    return false;
                }
            }
            if (!(axialScale > 0d))
            {
                failure = SpringResponseFailure.NonPositiveAxialScale;
                return false;
            }

            double coefficientA = axialScale * (2d - drag);
            double coefficientB = axialScale * (1d - drag);
            result = CreateLinearization(
                length, scalingFactor, deltaTime, axialForce, drag, axialScale,
                coefficientA, coefficientB);
            failure = SpringResponseFailure.None;
            return true;
        }

        /// <summary>
        /// Recover A and B (and the parameters) from the poles. Only the radial force is observable;
        /// stiffness and gravity along the rest axis are summed in <see cref="SpringLinearization.AxialForce"/>.
        /// </summary>
        internal static bool TryLinearizeFromPoles(
            SpringComplex pole1,
            SpringComplex pole2,
            double length,
            double scalingFactor,
            double deltaTime,
            out SpringLinearization result,
            out SpringResponseFailure failure)
        {
            result = default(SpringLinearization);
            if (!pole1.IsFinite || !pole2.IsFinite)
            {
                failure = SpringResponseFailure.NonFiniteInput;
                return false;
            }

            double coefficientA = pole1.Real + pole2.Real;
            double coefficientB = pole1.Real * pole2.Real - pole1.Imaginary * pole2.Imaginary;
            double imaginaryA = pole1.Imaginary + pole2.Imaginary;
            double imaginaryB = pole1.Real * pole2.Imaginary + pole1.Imaginary * pole2.Real;
            double scale = 1d + Math.Abs(coefficientA) + Math.Abs(coefficientB);
            if (Math.Abs(imaginaryA) > CoefficientTolerance * scale
                || Math.Abs(imaginaryB) > CoefficientTolerance * scale)
            {
                failure = SpringResponseFailure.NonConjugatePoles;
                return false;
            }

            return TryLinearizeFromCoefficients(
                coefficientA, coefficientB, length, scalingFactor, deltaTime, out result, out failure);
        }

        internal static bool TryLinearizeFromCoefficients(
            double coefficientA,
            double coefficientB,
            double length,
            double scalingFactor,
            double deltaTime,
            out SpringLinearization result,
            out SpringResponseFailure failure)
        {
            result = default(SpringLinearization);
            if (IsNonFinite(coefficientA) || IsNonFinite(coefficientB)
                || IsNonFinite(length) || IsNonFinite(scalingFactor) || IsNonFinite(deltaTime))
            {
                failure = SpringResponseFailure.NonFiniteInput;
                return false;
            }
            if (!(length > 0d))
            {
                failure = SpringResponseFailure.InvalidLength;
                return false;
            }
            if (!(scalingFactor > 0d))
            {
                failure = SpringResponseFailure.InvalidScalingFactor;
                return false;
            }
            if (!(deltaTime > 0d))
            {
                failure = SpringResponseFailure.InvalidDeltaTime;
                return false;
            }

            double axialScale = coefficientA - coefficientB;
            if (!(axialScale > 0d))
            {
                failure = SpringResponseFailure.NonPositiveAxialScale;
                return false;
            }
            if (axialScale > 1d + CoefficientTolerance)
            {
                failure = SpringResponseFailure.AxialScaleAboveOne;
                return false;
            }
            if (axialScale > 1d)
            {
                axialScale = 1d;
            }
            else if (axialScale > 1d - UnitRootAxialScaleTolerance)
            {
                // A difference from 1 this small cannot be distinguished from an exact unit
                // root in double precision. Keep the exact factor (z - 1) so that a tiny drag
                // is not reported as asymptotically stable.
                axialScale = 1d;
            }

            if (coefficientB < -CoefficientTolerance)
            {
                // B < 0 means drag > 1 (negative pole product), outside the expressible range.
                failure = SpringResponseFailure.NegativePoleProduct;
                return false;
            }
            double coefficientBClamped = Math.Max(0d, coefficientB);
            if (coefficientBClamped > axialScale + CoefficientTolerance)
            {
                failure = SpringResponseFailure.DragOutOfRange;
                return false;
            }
            if (coefficientBClamped > axialScale)
            {
                coefficientBClamped = axialScale;
            }

            double drag = 1d - coefficientBClamped / axialScale;
            if (drag < 0d || drag > 1d + CoefficientTolerance)
            {
                failure = SpringResponseFailure.DragOutOfRange;
                return false;
            }
            if (drag > 1d)
            {
                drag = 1d;
            }

            double axialForce = (length / (scalingFactor * deltaTime)) * (1d / axialScale - 1d);
            if (axialForce < 0d)
            {
                failure = SpringResponseFailure.NegativeAxialForce;
                return false;
            }

            SpringLinearization reconstructed;
            SpringResponseFailure forwardFailure;
            if (!TryLinearizeFromAxialForce(
                    axialForce, drag, length, scalingFactor, deltaTime, out reconstructed, out forwardFailure))
            {
                failure = forwardFailure;
                return false;
            }

            double reconstructionScale = 1d + Math.Abs(coefficientA) + Math.Abs(coefficientB) + Math.Abs(axialForce);
            if (Math.Abs(reconstructed.A - coefficientA) > CoefficientTolerance * reconstructionScale
                || Math.Abs(reconstructed.B - coefficientBClamped) > CoefficientTolerance * reconstructionScale)
            {
                failure = SpringResponseFailure.ReconstructionOutOfTolerance;
                return false;
            }

            result = reconstructed;
            failure = SpringResponseFailure.None;
            return true;
        }

        private static SpringLinearization CreateLinearization(
            double length,
            double scalingFactor,
            double deltaTime,
            double axialForce,
            double drag,
            double axialScale,
            double coefficientA,
            double coefficientB)
        {
            SpringComplex pole1;
            SpringComplex pole2;
            bool isComplex = false;
            bool isDoubleRoot;
            if (axialScale == 1d)
            {
                // Zero radial force leaves the exact factor (z - 1)(z - coefficientB).
                // Evaluating A*A - 4*B loses it to cancellation for a tiny positive drag
                // (drag = 1e-10 has the exact discriminant 1e-20 but gives 0 in double),
                // which would turn the unit root into a stable double root. Keeping the
                // known factor makes the boundary exact instead.
                pole1 = new SpringComplex(1d, 0d);
                pole2 = new SpringComplex(coefficientB, 0d);
                isDoubleRoot = coefficientB == 1d;
            }
            else
            {
                double discriminant = coefficientA * coefficientA - 4d * coefficientB;
                isComplex = discriminant < 0d;
                double root = Math.Sqrt(Math.Abs(discriminant));
                double realPart = coefficientA * 0.5d;
                double imaginaryPart = root * 0.5d;
                if (isComplex)
                {
                    pole1 = new SpringComplex(realPart, imaginaryPart);
                    pole2 = new SpringComplex(realPart, -imaginaryPart);
                }
                else
                {
                    pole1 = new SpringComplex(realPart + imaginaryPart, 0d);
                    pole2 = new SpringComplex(realPart - imaginaryPart, 0d);
                }

                double doubleRootScale = 1d + Math.Abs(coefficientA) + Math.Abs(coefficientB);
                isDoubleRoot = !isComplex && root <= 1e-12d * doubleRootScale;
            }
            return new SpringLinearization(
                length, scalingFactor, deltaTime, axialForce, drag, axialScale,
                coefficientA, coefficientB, pole1, pole2, isComplex, isDoubleRoot);
        }

        // -----------------------------------------------------------------------------------------
        // Waveform indicators.
        // -----------------------------------------------------------------------------------------

        internal static double[] SimulateResponse(
            in SpringLinearization response,
            double initialDisplacement,
            double previousDisplacement,
            int steps)
        {
            if (steps < 0) throw new ArgumentOutOfRangeException(nameof(steps));

            var samples = new double[steps + 1];
            samples[0] = initialDisplacement;
            double previous = previousDisplacement;
            double current = initialDisplacement;
            for (int step = 0; step < steps; step++)
            {
                double next = response.A * current - response.B * previous;
                if (IsNonFinite(next))
                {
                    for (int index = step + 1; index < samples.Length; index++)
                    {
                        samples[index] = next;
                    }
                    break;
                }
                samples[step + 1] = next;
                previous = current;
                current = next;
            }
            return samples;
        }

        internal static SpringWaveformMetrics MeasureReleaseResponse(
            in SpringLinearization response,
            double initialDisplacement,
            int steps,
            double settleBandRatio,
            double noiseFloor)
        {
            return MeasureReleaseResponse(response, initialDisplacement, initialDisplacement, steps, settleBandRatio, noiseFloor);
        }

        internal static SpringWaveformMetrics MeasureReleaseResponse(
            in SpringLinearization response,
            double initialDisplacement,
            double previousDisplacement,
            int steps,
            double settleBandRatio,
            double noiseFloor)
        {
            double[] samples = SimulateResponse(response, initialDisplacement, previousDisplacement, steps);
            SpringWaveformMetrics empirical = MeasureWaveform(samples, response.DeltaTime, settleBandRatio, noiseFloor);

            double peak = empirical.Peak;
            double envelopeAtEnd;
            if (empirical.Diverged)
            {
                envelopeAtEnd = double.PositiveInfinity;
            }
            else if (response.PoleRadius >= 1d)
            {
                envelopeAtEnd = peak;
            }
            else
            {
                double decay = Math.Pow(response.PoleRadius, steps);
                double repeatedRootFactor = response.IsDoubleRoot ? 1d + steps : 1d;
                envelopeAtEnd = peak * decay * repeatedRootFactor;
            }

            bool truncated = empirical.Diverged
                || !response.IsStable
                || !empirical.SettledWithinWindow
                || envelopeAtEnd > empirical.SettleBand;
            return new SpringWaveformMetrics(
                empirical.SampleCount,
                empirical.Peak,
                empirical.PeakIndex,
                empirical.PeakTime,
                empirical.OvershootCount,
                empirical.SettlingTime,
                empirical.SettledWithinWindow,
                truncated,
                empirical.SettleBand,
                empirical.FinalValue,
                envelopeAtEnd,
                empirical.Diverged);
        }

        /// <summary>
        /// Measures peak, overshoots, settling and truncation of a sampled release waveform.
        /// Sign changes are counted as overshoots only between samples outside the observation
        /// noise floor; samples inside the floor are treated as rest, so measurement noise does
        /// not increase <see cref="SpringWaveformMetrics.OvershootCount"/>.
        /// </summary>
        internal static SpringWaveformMetrics MeasureWaveform(
            double[] samples,
            double deltaTime,
            double settleBandRatio,
            double noiseFloor)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            if (samples.Length == 0) throw new ArgumentException("The waveform must contain at least one sample.", nameof(samples));
            if (IsNonFinite(deltaTime) || deltaTime <= 0d)
                throw new ArgumentOutOfRangeException(nameof(deltaTime), "The time step must be finite and positive.");
            if (IsNonFinite(settleBandRatio) || settleBandRatio < 0d)
                throw new ArgumentOutOfRangeException(nameof(settleBandRatio), "The settle-band ratio must be finite and non-negative.");
            if (IsNonFinite(noiseFloor) || noiseFloor < 0d)
                throw new ArgumentOutOfRangeException(nameof(noiseFloor), "The observation noise floor must be finite and non-negative.");

            int sampleCount = samples.Length;
            bool diverged = false;
            double peak = 0d;
            int peakIndex = 0;
            for (int index = 0; index < sampleCount; index++)
            {
                double value = samples[index];
                if (IsNonFinite(value))
                {
                    diverged = true;
                    break;
                }
                double magnitude = Math.Abs(value);
                if (magnitude > peak)
                {
                    peak = magnitude;
                    peakIndex = index;
                }
            }

            double settleBand = Math.Max(settleBandRatio * Math.Max(Math.Abs(samples[0]), peak), noiseFloor);
            // Sign changes inside the observation noise floor are measurement noise, not
            // overshoots. Without a floor (0) keep the tiny exact-zero deadband so that raw
            // zero crossings are still counted.
            double deadband = noiseFloor > 0d
                ? noiseFloor
                : Math.Max(1e-15d, peak * 1e-12d);

            int lastOutside = -1;
            var signList = new int[sampleCount];
            for (int index = 0; index < sampleCount; index++)
            {
                double value = samples[index];
                if (IsNonFinite(value))
                {
                    signList[index] = 0;
                    lastOutside = index;
                    continue;
                }
                if (Math.Abs(value) > settleBand) lastOutside = index;
                signList[index] = value > deadband ? 1 : value < -deadband ? -1 : 0;
            }

            int overshoots = 0;
            int previousSign = 0;
            for (int index = 0; index < sampleCount; index++)
            {
                int sign = signList[index];
                if (sign == 0) continue;
                if (previousSign != 0 && sign != previousSign) overshoots++;
                previousSign = sign;
            }

            bool settledWithinWindow = !diverged
                && (lastOutside < sampleCount - 1 || (sampleCount == 1 && lastOutside < 0));
            double settlingTime = settledWithinWindow
                ? (lastOutside < 0 ? 0d : (lastOutside + 1) * deltaTime)
                : double.PositiveInfinity;

            return new SpringWaveformMetrics(
                sampleCount,
                peak,
                peakIndex,
                peakIndex * deltaTime,
                overshoots,
                settlingTime,
                settledWithinWindow,
                diverged || !settledWithinWindow,
                settleBand,
                samples[sampleCount - 1],
                double.NaN,
                diverged);
        }

        private static bool IsNonFinite(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value);
        }
    }
}
