using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    internal enum ExtendedShaderFamily
    {
        None,
        Poiyomi,
        Uts,
        StandardOrUrpLit
    }

    internal sealed class ExtendedShaderData
    {
        public ExtendedShaderFamily family = ExtendedShaderFamily.None;
        public string familyLabel = string.Empty;

        public Color baseColor = Color.white;
        public Texture baseTexture;
        public string baseTextureProperty;

        public bool hasShade;
        public Color shadeColor = Color.white;
        public Texture shadeTexture;
        public string shadeTextureProperty;
        public float shadingShiftFactor;
        public float shadingToonyFactor = 0.9f;

        public Texture normalTexture;
        public string normalTextureProperty;
        public float normalScale = 1f;

        public bool hasEmission;
        public Color emissionColor = Color.black;
        public Texture emissionTexture;
        public string emissionTextureProperty;

        public bool hasRim;
        public Color rimColor = Color.black;
        public float rimFresnelPower = 5f;
        public float rimLift;

        public bool hasOutline;
        public string outlineWidthMode = "none";
        public float outlineWidthFactor;
        public Color outlineColor = Color.black;

        public string alphaMode = "OPAQUE";
        public float alphaCutoff = MaterialAlphaPolicy.DefaultCutoff;
        public bool doubleSided;

        public List<string> approximations = new List<string>();
    }

    internal interface IShaderPropertySource
    {
        string ShaderName { get; }
        string RenderType { get; }
        bool HasProperty(string name);
        float GetFloat(string name);
        Color GetColor(string name);
        Texture GetTexture(string name);
    }

    internal sealed class MaterialShaderPropertySource : IShaderPropertySource
    {
        private readonly Material material;

        internal MaterialShaderPropertySource(Material material)
        {
            this.material = material;
        }

        public string ShaderName => material && material.shader ? material.shader.name : string.Empty;
        public string RenderType => material ? material.GetTag("RenderType", false, string.Empty) : string.Empty;
        public bool HasProperty(string name) => material && !string.IsNullOrEmpty(name) && material.HasProperty(name);
        public float GetFloat(string name) => material.GetFloat(name);
        public Color GetColor(string name) => material.GetColor(name);
        public Texture GetTexture(string name) => material.GetTexture(name);
    }

    internal static class ExtendedShaderReader
    {
        internal const string FindingCodePoiyomi = "MATERIAL_POIYOMI_CONVERTED";
        internal const string FindingCodeUts = "MATERIAL_UTS_CONVERTED";
        internal const string FindingCodeStandard = "MATERIAL_STANDARD_CONVERTED";

        internal static ExtendedShaderFamily DetectFamily(Material material)
        {
            if (!material || !material.shader)
                return ExtendedShaderFamily.None;
            return DetectFamily(material.shader.name);
        }

        internal static ExtendedShaderFamily DetectFamily(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
                return ExtendedShaderFamily.None;

            // lilToon and MToon already have dedicated conversion paths in MaterialWriter.
            if (ContainsIgnoreCase(shaderName, "liltoon") || ContainsIgnoreCase(shaderName, "mtoon"))
                return ExtendedShaderFamily.None;

            if (ContainsIgnoreCase(shaderName, "poiyomi") || ContainsIgnoreCase(shaderName, ".poiyomi/"))
                return ExtendedShaderFamily.Poiyomi;

            if (ContainsIgnoreCase(shaderName, "UnityChanToonShader") ||
                ContainsIgnoreCase(shaderName, "Toon/Lit") ||
                HasUtsToken(shaderName))
                return ExtendedShaderFamily.Uts;

            if (IsStandardOrUrpLitName(shaderName))
                return ExtendedShaderFamily.StandardOrUrpLit;

            return ExtendedShaderFamily.None;
        }

        internal static string GetFamilyLabel(ExtendedShaderFamily family)
        {
            switch (family)
            {
                case ExtendedShaderFamily.Poiyomi:
                    return "Poiyomi";
                case ExtendedShaderFamily.Uts:
                    return "UnityChanToonShader";
                case ExtendedShaderFamily.StandardOrUrpLit:
                    return "Standard / URP Lit";
                default:
                    return string.Empty;
            }
        }

        internal static string GetFindingCode(ExtendedShaderFamily family)
        {
            switch (family)
            {
                case ExtendedShaderFamily.Poiyomi:
                    return FindingCodePoiyomi;
                case ExtendedShaderFamily.Uts:
                    return FindingCodeUts;
                case ExtendedShaderFamily.StandardOrUrpLit:
                    return FindingCodeStandard;
                default:
                    return "MATERIAL_OTHER_CONVERTED";
            }
        }

        internal static bool TryRead(Material material, out ExtendedShaderData data)
        {
            if (!material || !material.shader)
            {
                data = null;
                return false;
            }
            return TryRead(new MaterialShaderPropertySource(material), out data);
        }

        internal static bool TryRead(IShaderPropertySource source, out ExtendedShaderData data)
        {
            if (source == null || DetectFamily(source.ShaderName) == ExtendedShaderFamily.None)
            {
                data = null;
                return false;
            }
            data = Read(source);
            return data != null && data.family != ExtendedShaderFamily.None;
        }

        internal static ExtendedShaderData Read(Material material)
        {
            if (!material || !material.shader)
                return new ExtendedShaderData();
            return Read(new MaterialShaderPropertySource(material));
        }

        internal static ExtendedShaderData Read(IShaderPropertySource source)
        {
            if (source == null)
                return new ExtendedShaderData();

            var family = DetectFamily(source.ShaderName);
            if (family == ExtendedShaderFamily.None)
                return new ExtendedShaderData();

            switch (family)
            {
                case ExtendedShaderFamily.Poiyomi:
                    return ReadPoiyomi(source);
                case ExtendedShaderFamily.Uts:
                    return ReadUts(source);
                case ExtendedShaderFamily.StandardOrUrpLit:
                    return ReadStandardOrUrpLit(source);
                default:
                    return new ExtendedShaderData();
            }
        }

        internal static Vector2 ConvertPoiyomiShading(float shadowOffset, float shadowBorder)
        {
            float shift = Mathf.Clamp(SanitizeFloat(shadowOffset, 0f), -1f, 1f);
            float border = Mathf.Clamp01(SanitizeFloat(shadowBorder, 0.1f));
            float toony = Mathf.Clamp01(1f - border);
            return new Vector2(shift, toony);
        }

        internal static Vector2 ConvertUtsShading(float baseColorStep, float baseShadeFeather)
        {
            float step = Mathf.Clamp01(SanitizeFloat(baseColorStep, 0.5f));
            float feather = Mathf.Clamp01(SanitizeFloat(baseShadeFeather, 0.05f));
            float shift = Mathf.Clamp(1f - 2f * step, -1f, 1f);
            float toony = Mathf.Clamp01(1f - feather);
            return new Vector2(shift, toony);
        }

        private static ExtendedShaderData ReadPoiyomi(IShaderPropertySource source)
        {
            var data = new ExtendedShaderData
            {
                family = ExtendedShaderFamily.Poiyomi,
                familyLabel = GetFamilyLabel(ExtendedShaderFamily.Poiyomi)
            };

            // Base color & texture
            data.baseColor = ReadLinearColor(source, "_Color", Color.white);
            ReadFirstTexture(source, out data.baseTexture, out data.baseTextureProperty, "_MainTex");

            // Shading
            bool shadingEnabled = !source.HasProperty("_ShadingEnabled") || FloatOf(source, "_ShadingEnabled", 1f) > 0.5f;
            float shadowStrength = Mathf.Clamp01(FloatOf(source, "_ShadowStrength", 1f));
            data.hasShade = shadingEnabled && shadowStrength > 0.001f;

            if (data.hasShade)
            {
                Color rawTint;
                if (source.HasProperty("_ShadowTint"))
                    rawTint = ReadLinearColor(source, "_ShadowTint", new Color(0.75f, 0.75f, 0.75f, 1f));
                else if (source.HasProperty("_1st_ShadeColor"))
                    rawTint = ReadLinearColor(source, "_1st_ShadeColor", new Color(0.75f, 0.75f, 0.75f, 1f));
                else
                    rawTint = new Color(0.75f, 0.75f, 0.75f, 1f);

                var tintedShade = new Color(
                    data.baseColor.r * rawTint.r,
                    data.baseColor.g * rawTint.g,
                    data.baseColor.b * rawTint.b,
                    1f);
                data.shadeColor = Color.Lerp(
                    new Color(data.baseColor.r, data.baseColor.g, data.baseColor.b, 1f),
                    tintedShade,
                    shadowStrength);
                data.shadeColor.a = 1f;

                if (!ReadFirstTexture(source, out data.shadeTexture, out data.shadeTextureProperty, "_1st_ShadeMap", "_LightingShadowMap"))
                {
                    data.shadeTexture = data.baseTexture;
                    data.shadeTextureProperty = data.baseTextureProperty;
                }

                float offset = FloatOf(source, "_ShadowOffset", 0f);
                float border = FloatOf(source, "_ShadowBorder", 0.1f);
                var shading = ConvertPoiyomiShading(offset, border);
                data.shadingShiftFactor = shading.x;
                data.shadingToonyFactor = shading.y;
            }
            else
            {
                data.shadeColor = new Color(data.baseColor.r, data.baseColor.g, data.baseColor.b, 1f);
                data.shadeTexture = data.baseTexture;
                data.shadeTextureProperty = data.baseTextureProperty;
                data.shadingShiftFactor = 0f;
                data.shadingToonyFactor = 0.9f;
            }

            // Normal map
            if (ReadFirstTexture(source, out data.normalTexture, out data.normalTextureProperty, "_BumpMap"))
                data.normalScale = SanitizeFloat(FloatOf(source, "_BumpScale", 1f), 1f);

            // Emission
            bool emissionEnabled = !source.HasProperty("_EmissionEnabled") || FloatOf(source, "_EmissionEnabled", 0f) > 0.5f;
            if (emissionEnabled)
            {
                float emissionStrength = Mathf.Max(0f, SanitizeFloat(FloatOf(source, "_EmissionStrength", 1f), 1f));
                var rawEmission = ReadLinearColor(source, "_EmissionColor", Color.black);
                var scaledEmission = new Color(
                    rawEmission.r * emissionStrength,
                    rawEmission.g * emissionStrength,
                    rawEmission.b * emissionStrength,
                    1f);
                ReadFirstTexture(source, out var emTex, out var emProp, "_EmissionMap");

                if (emissionStrength > 0.0001f && (emTex != null || MaxRgb(scaledEmission) > 0.0001f))
                {
                    data.hasEmission = true;
                    data.emissionColor = scaledEmission;
                    data.emissionTexture = emTex;
                    data.emissionTextureProperty = emProp;
                }
            }

            // Rim lighting
            bool rimEnabled = source.HasProperty("_EnableRimLighting") && FloatOf(source, "_EnableRimLighting", 0f) > 0.5f;
            if (rimEnabled)
            {
                var rimColor = ReadLinearColor(source, "_RimColor", Color.white);
                if (MaxRgb(rimColor) > 0.0001f)
                {
                    data.hasRim = true;
                    data.rimColor = new Color(rimColor.r, rimColor.g, rimColor.b, 1f);
                    float rimWidth = Mathf.Clamp01(SanitizeFloat(FloatOf(source, "_RimWidth", 0.5f), 0.5f));
                    data.rimFresnelPower = Mathf.Clamp(Mathf.Lerp(10f, 1f, rimWidth), 0.0001f, 100f);
                    data.rimLift = 0f;
                }
            }

            // Outline
            bool outlineEnabled = source.HasProperty("_EnableOutline")
                ? FloatOf(source, "_EnableOutline", 0f) > 0.5f
                : ContainsIgnoreCase(source.ShaderName, "Outline");
            float lineWidth = Mathf.Max(0f, SanitizeFloat(FloatOf(source, "_LineWidth", 0f), 0f));
            if (outlineEnabled && lineWidth > 0.0001f)
            {
                data.hasOutline = true;
                data.outlineWidthMode = "worldCoordinates";
                data.outlineWidthFactor = lineWidth * 0.005f;
                data.outlineColor = ReadLinearColor(source, "_LineColor", Color.black);
                data.outlineColor.a = 1f;
            }

            // Alpha & culling
            data.alphaMode = ResolvePoiyomiAlphaMode(source);
            data.alphaCutoff = MaterialAlphaPolicy.NormalizeCutoff(FloatOf(source, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff));
            data.doubleSided = FloatOf(source, "_Cull", 2f) < 0.5f;

            // Approximations
            if (FloatOf(source, "_GrabPassEnabled", 0f) > 0.5f || ContainsIgnoreCase(source.ShaderName, "GrabPass"))
                data.approximations.Add("Poiyomi GrabPass / refraction is not supported in MToon 1.0.");
            if (FloatOf(source, "_EnableAudioLink", 0f) > 0.5f || FloatOf(source, "_AudioLinkEnable", 0f) > 0.5f)
                data.approximations.Add("Poiyomi AudioLink is not supported in MToon 1.0.");
            if (FloatOf(source, "_EnableFur", 0f) > 0.5f || FloatOf(source, "_FurEnable", 0f) > 0.5f || ContainsIgnoreCase(source.ShaderName, "Fur"))
                data.approximations.Add("Poiyomi Fur is not supported in MToon 1.0.");
            if (ContainsIgnoreCase(source.ShaderName, "TwoPass") || FloatOf(source, "_TessellationEnabled", 0f) > 0.5f)
                data.approximations.Add("Poiyomi TwoPass / Tessellation is approximated as a single MToon 1.0 pass.");
            if (FloatOf(source, "_EnableGlitter", 0f) > 0.5f)
                data.approximations.Add("Poiyomi Glitter is not supported in MToon 1.0.");
            if (FloatOf(source, "_DissolveEnabled", 0f) > 0.5f)
                data.approximations.Add("Poiyomi Dissolve is not supported in MToon 1.0.");

            return data;
        }

        private static ExtendedShaderData ReadUts(IShaderPropertySource source)
        {
            var data = new ExtendedShaderData
            {
                family = ExtendedShaderFamily.Uts,
                familyLabel = GetFamilyLabel(ExtendedShaderFamily.Uts)
            };

            // Base color & texture (UTS2 uses _Color/_MainTex; UTS3 uses _BaseColor/_BaseMap)
            string baseColorProp = source.HasProperty("_BaseColor") ? "_BaseColor" : "_Color";
            data.baseColor = ReadLinearColor(source, baseColorProp, Color.white);
            ReadFirstTexture(source, out data.baseTexture, out data.baseTextureProperty, "_MainTex", "_BaseMap");

            // Shading
            data.hasShade = true;
            if (source.HasProperty("_1st_ShadeColor"))
            {
                data.shadeColor = ReadLinearColor(source, "_1st_ShadeColor", Color.white);
                data.shadeColor.a = 1f;
            }
            else
            {
                data.shadeColor = new Color(
                    data.baseColor.r * 0.75f,
                    data.baseColor.g * 0.75f,
                    data.baseColor.b * 0.75f,
                    1f);
            }

            bool useBaseAsFirst = FloatOf(source, "_Use_BaseAs1st", 0f) > 0.5f;
            if (useBaseAsFirst || !ReadFirstTexture(source, out data.shadeTexture, out data.shadeTextureProperty, "_1st_ShadeMap"))
            {
                data.shadeTexture = data.baseTexture;
                data.shadeTextureProperty = data.baseTextureProperty;
            }

            float step = FloatOf(source, "_BaseColor_Step", 0.5f);
            float feather = FloatOf(source, "_BaseShade_Feather", 0.05f);
            var shading = ConvertUtsShading(step, feather);
            data.shadingShiftFactor = shading.x;
            data.shadingToonyFactor = shading.y;

            // Normal map (UTS2/UTS3 uses _NormalMap, fallback _BumpMap)
            if (ReadFirstTexture(source, out data.normalTexture, out data.normalTextureProperty, "_NormalMap", "_BumpMap"))
                data.normalScale = SanitizeFloat(FloatOf(source, "_BumpScale", 1f), 1f);

            // Emission
            var emissionColor = ReadLinearColor(source, "_Emissive_Color", Color.black);
            ReadFirstTexture(source, out var emTex, out var emProp, "_Emissive_Tex", "_EmissionMap");
            if (emTex != null || MaxRgb(emissionColor) > 0.0001f)
            {
                data.hasEmission = true;
                data.emissionColor = new Color(emissionColor.r, emissionColor.g, emissionColor.b, 1f);
                data.emissionTexture = emTex;
                data.emissionTextureProperty = emProp;
            }

            // Rim lighting
            bool rimEnabled = source.HasProperty("_RimLight") && FloatOf(source, "_RimLight", 0f) > 0.5f;
            if (rimEnabled)
            {
                var rimColor = ReadLinearColor(source, "_RimLightColor", Color.white);
                if (MaxRgb(rimColor) > 0.0001f)
                {
                    data.hasRim = true;
                    data.rimColor = new Color(rimColor.r, rimColor.g, rimColor.b, 1f);
                    float rimPower = SanitizeFloat(FloatOf(source, "_RimLight_Power", 0.1f), 0.1f);
                    data.rimFresnelPower = rimPower > 1f
                        ? Mathf.Clamp(rimPower, 0.0001f, 100f)
                        : Mathf.Clamp(Mathf.Lerp(1f, 10f, Mathf.Clamp01(rimPower)), 0.0001f, 100f);
                    data.rimLift = Mathf.Clamp01(SanitizeFloat(FloatOf(source, "_RimLight_InsideMask", 0f), 0f));
                }
            }

            // Outline
            bool noOutlineShader = ContainsIgnoreCase(source.ShaderName, "NoOutline");
            float outlineWidth = Mathf.Max(0f, SanitizeFloat(FloatOf(source, "_Outline_Width", 0f), 0f));
            if (!noOutlineShader && outlineWidth > 0.0001f)
            {
                data.hasOutline = true;
                data.outlineWidthMode = "worldCoordinates";
                data.outlineWidthFactor = outlineWidth * 0.001f;
                data.outlineColor = ReadLinearColor(source, "_Outline_Color", Color.black);
                data.outlineColor.a = 1f;
            }

            // Alpha & culling
            data.alphaMode = ResolveUtsAlphaMode(source);
            float rawCutoff = source.HasProperty("_Clipping_Level")
                ? FloatOf(source, "_Clipping_Level", MaterialAlphaPolicy.DefaultCutoff)
                : FloatOf(source, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff);
            data.alphaCutoff = MaterialAlphaPolicy.NormalizeCutoff(rawCutoff);
            float cull = source.HasProperty("_CullMode")
                ? FloatOf(source, "_CullMode", 2f)
                : FloatOf(source, "_Cull", 2f);
            data.doubleSided = cull < 0.5f;

            // Approximations
            if (source.HasProperty("_2nd_ShadeColor") && source.HasProperty("_ShadeColor_Step"))
                data.approximations.Add("UTS 2nd shade band is merged into MToon 1.0 single-band shading.");
            if (FloatOf(source, "_AngelRing", 0f) > 0.5f)
                data.approximations.Add("UTS AngelRing is not supported in MToon 1.0.");
            if (FloatOf(source, "_MatCap", 0f) > 0.5f)
                data.approximations.Add("UTS MatCap is not converted automatically by ExtendedShaderReader.");
            if (ContainsIgnoreCase(source.ShaderName, "TransClipping") || ContainsIgnoreCase(source.ShaderName, "TwoPass"))
                data.approximations.Add("UTS TransClipping / TwoPass is approximated as a single MToon 1.0 pass.");

            return data;
        }

        private static ExtendedShaderData ReadStandardOrUrpLit(IShaderPropertySource source)
        {
            var data = new ExtendedShaderData
            {
                family = ExtendedShaderFamily.StandardOrUrpLit,
                familyLabel = GetFamilyLabel(ExtendedShaderFamily.StandardOrUrpLit)
            };

            // Base color & texture (Standard uses _Color/_MainTex; URP Lit uses _BaseColor/_BaseMap)
            string baseColorProp = source.HasProperty("_Color") ? "_Color" : "_BaseColor";
            data.baseColor = ReadLinearColor(source, baseColorProp, Color.white);
            ReadFirstTexture(source, out data.baseTexture, out data.baseTextureProperty, "_MainTex", "_BaseMap");

            // Derived soft toon shade for MToon 1.0 compatibility
            data.hasShade = true;
            data.shadeColor = new Color(
                data.baseColor.r * 0.75f,
                data.baseColor.g * 0.75f,
                data.baseColor.b * 0.75f,
                1f);
            data.shadeTexture = data.baseTexture;
            data.shadeTextureProperty = data.baseTextureProperty;
            data.shadingShiftFactor = -0.1f;
            data.shadingToonyFactor = 0.5f;

            // Normal map
            if (ReadFirstTexture(source, out data.normalTexture, out data.normalTextureProperty, "_BumpMap"))
                data.normalScale = SanitizeFloat(FloatOf(source, "_BumpScale", 1f), 1f);

            // Emission
            var emissionColor = ReadLinearColor(source, "_EmissionColor", Color.black);
            ReadFirstTexture(source, out var emTex, out var emProp, "_EmissionMap");
            if (emTex != null || MaxRgb(emissionColor) > 0.0001f)
            {
                data.hasEmission = true;
                data.emissionColor = new Color(emissionColor.r, emissionColor.g, emissionColor.b, 1f);
                data.emissionTexture = emTex;
                data.emissionTextureProperty = emProp;
            }

            // Alpha & culling
            data.alphaMode = ResolveStandardAlphaMode(source);
            data.alphaCutoff = MaterialAlphaPolicy.NormalizeCutoff(FloatOf(source, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff));
            data.doubleSided = FloatOf(source, "_Cull", 2f) < 0.5f;

            // Approximations
            if (FloatOf(source, "_Metallic", 0f) > 0.01f ||
                HasAssignedTexture(source, "_MetallicGlossMap") ||
                HasAssignedTexture(source, "_SpecGlossMap"))
                data.approximations.Add("PBR metallic/specular response is approximated with soft toon shading under MToon 1.0.");
            if (HasAssignedTexture(source, "_ParallaxMap") || HasAssignedTexture(source, "_OcclusionMap"))
                data.approximations.Add("PBR parallax/occlusion maps are not supported in MToon 1.0.");

            return data;
        }

        private static string ResolvePoiyomiAlphaMode(IShaderPropertySource source)
        {
            if (source.HasProperty("_Mode"))
            {
                int mode = Mathf.RoundToInt(SanitizeFloat(source.GetFloat("_Mode"), 0f));
                if (mode == 1) return "MASK";
                if (mode >= 2) return "BLEND";
                return "OPAQUE";
            }

            string name = source.ShaderName ?? string.Empty;
            if (ContainsIgnoreCase(name, "Cutout")) return "MASK";
            if (ContainsIgnoreCase(name, "Transparent") || ContainsIgnoreCase(name, "Fade")) return "BLEND";
            return MaterialAlphaPolicy.Resolve(name, source.RenderType, 0);
        }

        private static string ResolveUtsAlphaMode(IShaderPropertySource source)
        {
            if (source.HasProperty("_TransparentEnabled") && FloatOf(source, "_TransparentEnabled", 0f) > 0.5f)
                return "BLEND";

            string name = source.ShaderName ?? string.Empty;
            if (ContainsIgnoreCase(name, "TransClipping") || ContainsIgnoreCase(name, "Transparent"))
                return "BLEND";
            if (ContainsIgnoreCase(name, "Clipping") || ContainsIgnoreCase(name, "Cutout"))
                return "MASK";

            return MaterialAlphaPolicy.Resolve(name, source.RenderType, 0);
        }

        private static string ResolveStandardAlphaMode(IShaderPropertySource source)
        {
            // URP Lit uses _Surface (0=Opaque, 1=Transparent) + _AlphaClip (0=Off, 1=On)
            if (source.HasProperty("_Surface"))
            {
                if (FloatOf(source, "_Surface", 0f) >= 0.5f)
                    return "BLEND";
                if (FloatOf(source, "_AlphaClip", 0f) > 0.5f)
                    return "MASK";
                return "OPAQUE";
            }

            // Built-in Standard uses _Mode (0=Opaque, 1=Cutout, 2=Fade, 3=Transparent)
            if (source.HasProperty("_Mode"))
            {
                int mode = Mathf.RoundToInt(SanitizeFloat(source.GetFloat("_Mode"), 0f));
                if (mode == 1) return "MASK";
                if (mode >= 2) return "BLEND";
                return "OPAQUE";
            }

            return MaterialAlphaPolicy.Resolve(source.ShaderName, source.RenderType, 0);
        }

        private static bool IsStandardOrUrpLitName(string shaderName)
        {
            if (shaderName.Equals("Standard", StringComparison.OrdinalIgnoreCase) ||
                shaderName.StartsWith("Standard ", StringComparison.OrdinalIgnoreCase) ||
                shaderName.StartsWith("Standard/", StringComparison.OrdinalIgnoreCase))
                return true;

            if (ContainsIgnoreCase(shaderName, "Universal Render Pipeline/Lit") ||
                ContainsIgnoreCase(shaderName, "Autodesk Interactive"))
                return true;

            return false;
        }

        private static bool HasUtsToken(string shaderName)
        {
            int index = 0;
            while (index < shaderName.Length)
            {
                int found = shaderName.IndexOf("UTS", index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                    return false;

                bool leftOk = found == 0 || !char.IsLetter(shaderName[found - 1]);
                int after = found + 3;
                bool rightOk = after >= shaderName.Length || !char.IsLetter(shaderName[after]);
                if (leftOk && rightOk)
                    return true;

                index = found + 3;
            }
            return false;
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            return !string.IsNullOrEmpty(text) &&
                   text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static float FloatOf(IShaderPropertySource source, string property, float fallback)
        {
            return source.HasProperty(property) ? SanitizeFloat(source.GetFloat(property), fallback) : fallback;
        }

        private static float SanitizeFloat(float value, float fallback)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? fallback : value;
        }

        private static Color ReadLinearColor(IShaderPropertySource source, string property, Color fallbackSrgb)
        {
            Color c = source.HasProperty(property) ? source.GetColor(property) : fallbackSrgb;
            return c.linear;
        }

        private static bool ReadFirstTexture(IShaderPropertySource source, out Texture texture, out string propertyName, params string[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (!source.HasProperty(candidate))
                    continue;
                var tex = source.GetTexture(candidate);
                if (tex != null)
                {
                    texture = tex;
                    propertyName = candidate;
                    return true;
                }
            }

            texture = null;
            propertyName = null;
            return false;
        }

        private static bool HasAssignedTexture(IShaderPropertySource source, string property)
        {
            return source.HasProperty(property) && source.GetTexture(property) != null;
        }

        private static float MaxRgb(Color c)
        {
            return Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        }
    }
}
