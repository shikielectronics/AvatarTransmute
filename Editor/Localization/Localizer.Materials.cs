using System.Collections.Generic;

namespace AvatarTransmute
{
    public static partial class Localizer
    {
        // MAT-02 diagnostics live in a partial table so the main Localizer inventory
        // stays unchanged.
        private static readonly Dictionary<string, string[]> MaterialRenderingTable = Register(
            new Dictionary<string, string[]>
            {
                { "finding.MTOON_RENDER_QUEUE_COLLAPSED", new[] {
                    "半透明の描画順圧縮で同じ順位になった材質があります",
                    "Compressed transparent queues share the same render order",
                    "半透明绘制顺序压缩后存在相同排序的材质", "半透明繪製順序壓縮後存在相同排序的材質", "반투명 그리기 순서 압축 후 같은 정렬 순서를 가진 머티리얼이 있습니다" } },
                { "finding.MTOON_RENDER_QUEUE_GROUP_REORDERED", new[] {
                    "ZWrite群が先に描画されるため元Queue順と前後が逆になります",
                    "ZWrite group renders first, reversing the source queue order",
                    "ZWrite 组先绘制，导致与原始 Queue 顺序相反", "ZWrite 群組先繪製，導致與原始 Queue 順序相反", "ZWrite 그룹이 먼저 그려져 원본 Queue 순서와 반대로 됩니다" } },
                { "finding.LILTOON_TWOPASS_DEPTH_APPROXIMATED", new[] {
                    "lilToon TwoPassの背面ZWriteを単一の深度設定で近似しました",
                    "lilToon TwoPass back-face ZWrite was approximated with one depth setting",
                    "已用单一深度设置近似 lilToon TwoPass 的背面 ZWrite", "已用單一深度設定近似 lilToon TwoPass 的背面 ZWrite", "단일 깊이 설정으로 lilToon TwoPass의 뒷면 ZWrite를 근사했습니다" } },
                { "finding.LILTOON_REFLECTION_SAMPLE", new[] {
                    "反射テクスチャの画素サンプル結果",
                    "Per-pixel reflection texture sampling result",
                    "反射纹理逐像素采样结果", "反射紋理逐像素取樣結果", "반사 텍스처 픽셀별 샘플링 결과" } },
                { "finding.VRM0_RENDER_QUEUE_CLAMPED", new[] {
                    "VRM 0.x MToonの描画順範囲へ制限しました",
                    "Render queue was clamped to the VRM 0.x MToon range",
                    "已将绘制顺序限制在 VRM 0.x MToon 范围内", "已將繪製順序限制在 VRM 0.x MToon 範圍內", "그리기 순서를 VRM 0.x MToon 범위로 제한했습니다" } },
                { "finding.VRM0_TRANSPARENT_RENDERING_IGNORED", new[] {
                    "BLEND専用の描画設定を無視しました",
                    "BLEND-only rendering settings were ignored",
                    "已忽略仅适用于 BLEND 的绘制设置", "已忽略僅適用於 BLEND 的繪製設定", "BLEND 전용 그리기 설정을 무시했습니다" } },
                { "finding.VRM0_TRANSPARENT_RENDERING_INVALID", new[] {
                    "描画設定の値が不正なため既定値を使いました",
                    "Invalid rendering setting values were replaced with defaults",
                    "绘制设置值无效，已改用默认值", "繪製設定值無效，已改用預設值", "그리기 설정 값이 잘못되어 기본값을 사용했습니다" } },
                { "finding.LILTOON_LIGHTING_SCOPE", new[] {
                    "3条件照明フィットの適用範囲（無色flat環境光のみ）",
                    "Scope of the three-condition lighting fit (colorless flat ambient only)",
                    "三条件光照拟合的适用范围（仅无色平面环境光）", "三條件光照擬合的適用範圍（僅無色平面環境光）", "3조건 조명 피팅 적용 범위 (무채색 평면 환경광만)" } },
                { "finding.LILTOON_LIGHTING_BRIGHTNESS_INVALID", new[] {
                    "材質の明るさ設定が有限値でないため既定値を使いました",
                    "The material brightness was not finite and the default was used",
                    "材质亮度不是有限值，已使用默认值", "材質亮度不是有限值，已使用預設值", "머티리얼 밝기가 유한 값이 아니어서 기본값을 사용했습니다" } },
                { "finding.LILTOON_LIGHTING_FIT_SKIPPED", new[] {
                    "3条件照明フィットを省略し旧補正へ戻しました",
                    "Three-condition lighting fit was skipped and the legacy correction was used",
                    "已跳过三条件光照拟合并回退到旧版校正", "已略過三條件光照擬合並回退到舊版校正", "3조건 조명 피팅을 생략하고 기존 보정으로 되돌렸습니다" } },
                { "finding.LILTOON_LIGHTING_FIT_BASE_DECODE_FAILED", new[] {
                    "ベイク済み基本色テクスチャを読み取れませんでした",
                    "The baked base color texture could not be decoded",
                    "无法读取烘焙的基础颜色纹理", "無法讀取烘焙的基礎顏色紋理", "베이크된 기본 색상 텍스처를 읽을 수 없습니다" } },
                { "finding.LILTOON_LIGHTING_FIT_SHADE_DECODE_FAILED", new[] {
                    "ベイク済み影テクスチャを読み取れませんでした",
                    "The baked shade texture could not be decoded",
                    "无法读取烘焙的阴影纹理", "無法讀取烘焙的陰影紋理", "베이크된 그림자 텍스처를 읽을 수 없습니다" } },
            });
    }
}
