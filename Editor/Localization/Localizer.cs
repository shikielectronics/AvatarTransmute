using System;
using System.Collections.Generic;
using System.Reflection;
using SHIKI.UI;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    public static partial class Localizer
    {
        public const string PreferenceKey = "AvatarTransmute.Language";
        public static readonly Dictionary<string, string[]> Table = new Dictionary<string, string[]>
        {
            { "ndmfPcPlatform", new[] { "NDMF処理をPC向けで実行（Quest変換を無効化）", "Run NDMF for PC (skip Quest conversion)", "以 PC 模式运行 NDMF（跳过 Quest 转换）", "以 PC 模式執行 NDMF（略過 Quest 轉換）", "PC용으로 NDMF 실행 (Quest 변환 건너뛰기)" } },
            { "applyVrcInitialState", new[] { "VRChatの初期表示を反映する", "Apply VRChat initial appearance", "应用 VRChat 初始外观", "套用 VRChat 初始外觀", "VRChat 초기 모습 적용" } },
            { "tab.analysis", new[] { "診断", "Analysis", "诊断", "診斷", "분석" } },
            { "tab.optimize", new[] { "軽量化コピー", "Optimize Copy", "轻量化副本", "最佳化副本", "최적화 사본" } },
            { "tab.export", new[] { "VRM出力", "Export VRM", "导出 VRM", "匯出 VRM", "VRM 내보내기" } },
            { "tab.help", new[] { "API・説明", "API & Help", "API 与说明", "API 與說明", "API 및 도움말" } },
            { "finding.BUILD_PROCESSOR", new[] { "MA衣装を反映してください", "Apply MA outfits", "请应用 MA 服装", "請套用 MA 服裝", "MA 의상을 반영하세요" } },
            { "finding.AUTO_PHYSICS_BAKE_REQUIRED", new[] { "MA衣装を反映してください", "Apply MA outfits", "请应用 MA 服装", "請套用 MA 服裝", "MA 의상을 반영하세요" } },
            { "finding.OUTFIT_NDMF_REQUIRED", new[] { "MA衣装を反映してください", "Apply MA outfits", "请应用 MA 服装", "請套用 MA 服裝", "MA 의상을 반영하세요" } },
            { "finding.CUSTOM_EXPRESSION_MA_UNPROCESSED", new[] { "MA衣装を反映してください", "Apply MA outfits", "请应用 MA 服装", "請套用 MA 服裝", "MA 의상을 반영하세요" } },
            { "finding.NDMF_BAKE_REQUIRED", new[] { "未処理の設定があります", "Some settings still need to be applied", "存在尚未应用的设置", "存在尚未套用的設定", "아직 적용되지 않은 설정이 있습니다" } },
            { "finding.FINAL_SPRING_COLLIDER_BINDINGS", new[] { "最終Springのコライダー割当", "Final SpringBone collider bindings", "最终 SpringBone 碰撞体绑定", "最終 SpringBone 碰撞體綁定", "최종 SpringBone 콜라이더 바인딩" } },
            { "finding.ROUNDTRIP_SPRING_MAP", new[] { "再読込時のSpring対応", "Reimported SpringBone mapping", "重新导入的 SpringBone 映射", "重新匯入的 SpringBone 對應", "다시 가져온 SpringBone 매핑" } },
            { "finding.SPRING_NO_COLLIDERS", new[] { "Springに有効な衝突対象がありません", "SpringBone has no valid colliders", "SpringBone 没有有效的碰撞体", "SpringBone 沒有有效的碰撞體", "SpringBone에 유효한 콜라이더가 없습니다" } },
            { "finding.VRM0_SPRING_ROOT_LOST", new[] { "VRM 0.x変換でSpringのrootが失われました", "A SpringBone root was lost during VRM 0.x conversion", "VRM 0.x 转换期间丢失了 SpringBone 根节点", "VRM 0.x 轉換期間遺失了 SpringBone 根節點", "VRM 0.x 변환 중 SpringBone 루트가 유실되었습니다" } },
            { "report.VRM0_SPRING_FINAL_COUNT", new[] {
                "VRM 0.x SecondaryAnimation: source spring {0}件 → final boneGroups {1}件 / colliderGroups {2}件（内訳: 固定 {3}件・重複省略 {4}件）。",
                "VRM 0.x SecondaryAnimation: source springs {0} → final boneGroups {1} / colliderGroups {2} (fixed {3}, overlap skipped {4}).",
                "VRM 0.x SecondaryAnimation: 源 spring {0} 项 → 最终 boneGroups {1} 项 / colliderGroups {2} 项（明细: 固定 {3} 项・重复省略 {4} 项）。",
                "VRM 0.x SecondaryAnimation: 來源 spring {0} 項 → 最終 boneGroups {1} 項 / colliderGroups {2} 項（明細：固定 {3} 項・重複省略 {4} 項）。",
                "VRM 0.x SecondaryAnimation: 원본 spring {0}개 → 최종 boneGroups {1}개 / colliderGroups {2}개 (고정 {3}개, 중복 생략 {4}개)." } },
            { "finding.PHYSICS_MODE_APPROXIMATION", new[] { "物理設定を近似変換しました", "Physics settings were approximated", "物理设置已近似转换", "物理設定已近似轉換", "물리 설정을 근사 변환했습니다" } },
            { "finding.PORTABLE_PHYSICS_ALIAS", new[] { "同一ルートのVRC設定を優先しました", "VRC settings take precedence for this root", "此根节点优先使用 VRC 设置", "此根節點優先使用 VRC 設定", "이 루트에서는 VRC 설정을 우선했습니다" } },
            { "finding.PHYSICS_SOURCE_CHAIN_COUNT", new[] { "元のPhysBoneチェーン数", "Source PhysBone chain count", "原始 PhysBone 链数量", "原始 PhysBone 鏈數量", "원본 PhysBone 체인 수" } },
            { "finding.SOURCE_COLLIDER_BINDINGS", new[] { "元のコライダー参照と変換後の割当", "Source and converted collider bindings", "原始及转换后的碰撞体绑定", "原始及轉換後的碰撞體綁定", "원본 및 변환된 콜라이더 바인딩" } },
            { "finding.PHYSBONE_APPROXIMATION", new[] { "PhysBoneを近似変換しました", "PhysBone was approximated", "PhysBone 已近似转换", "PhysBone 已近似轉換", "PhysBone을 근사 변환했습니다" } },
            { "finding.EXPORT_SUBMESH", new[] { "出力するサブメッシュの情報", "Exported submesh details", "导出子网格的信息", "匯出子網格的資訊", "내보낸 서브메시 정보" } },
            { "finding.PHYSICS_SETTING_NOT_REPRODUCED", new[] { "再現できない物理設定があります", "Some physics settings cannot be reproduced", "部分物理设置无法还原", "部分物理設定無法重現", "재현할 수 없는 물리 설정이 있습니다" } },
            { "finding.MATERIAL_LILTOON_CONVERTED", new[] { "lilToon材質を変換しました", "lilToon material was converted", "lilToon 材质已转换", "lilToon 材質已轉換", "lilToon 머티리얼을 변환했습니다" } },
            { "finding.LILTOON_DERIVATIVE_FEATURES", new[] { "拡張lilToonの独自機能は再現していません", "Custom lilToon features are not reproduced", "未还原自定义 lilToon 的独有功能", "未還原自訂 lilToon 的獨有功能", "커스텀 lilToon의 고유 기능은 재현되지 않습니다" } },
            { "finding.LILTOON_SPECIAL_COLOR_COVERAGE", new[] { "特殊色の合成範囲", "Special color coverage", "特殊颜色覆盖范围", "特殊顏色覆蓋範圍", "특수 색상 적용 범위" } },
            { "finding.LILTOON_COLOR_SOURCE", new[] { "元のlilToon色設定", "Source lilToon color settings", "原始 lilToon 颜色设置", "原始 lilToon 顏色設定", "원본 lilToon 색상 설정" } },
            { "finding.BAKED_RGB_RANGE", new[] { "合成画像のRGB範囲", "Baked image RGB range", "烘焙图像的 RGB 范围", "烘焙影像的 RGB 範圍", "베이크된 이미지 RGB 범위" } },
            { "finding.BAKED_ALPHA_RANGE", new[] { "合成画像の透明度範囲", "Baked image alpha range", "烘焙图像的透明度范围", "烘焙影像的透明度範圍", "베이크된 이미지 알파 범위" } },
            { "finding.LILTOON_COLORS_BAKED", new[] { "lilToonの色を合成しました", "lilToon colors were baked", "lilToon 颜色已烘焙", "lilToon 顏色已烘焙", "lilToon 색상을 베이크했습니다" } },
            { "finding.EXPORT_MATERIAL_ALPHA", new[] { "出力材質の透明度設定", "Exported material alpha settings", "导出材质的透明度设置", "匯出材質的透明度設定", "내보낸 머티리얼의 알파 설정" } },
            { "finding.LILTOON_LIGHTING_SOURCE", new[] { "元のlilToon照明設定", "Source lilToon lighting settings", "原始 lilToon 光照设置", "原始 lilToon 光照設定", "원본 lilToon 조명 설정" } },
            { "finding.LILTOON_VRM1_LIGHTING_UNREPRESENTED", new[] { "VRM 1.0で引き継げないlilToon照明設定", "lilToon lighting settings unavailable in VRM 1.0", "VRM 1.0 无法保留的 lilToon 光照设置", "VRM 1.0 無法保留的 lilToon 光照設定", "VRM 1.0에서 유지할 수 없는 lilToon 조명 설정" } },
            { "finding.LILTOON_LIGHT_MINIMUM_APPROXIMATED", new[] { "lilToonの最低照度を標準発光で小さく近似しました", "lilToon minimum light was approximated with standard emission", "已用标准自发光小幅近似 lilToon 最低照度", "已用標準自發光小幅近似 lilToon 最低照度", "표준 자발광으로 lilToon 최소 조도를 약하게 근사했습니다" } },
            { "finding.VRM0_LIGHT_COLOR_ATTENUATION_APPROXIMATED", new[] { "VRM 0.xで光源色の影響を近似しました", "Light color influence was approximated in VRM 0.x", "VRM 0.x 已近似光源颜色的影响", "VRM 0.x 已近似光源顏色的影響", "VRM 0.x에서 광원 색상 영향을 근사했습니다" } },

            { "finding.LILTOON_OUTLINE_DELETE_MESH_SPLIT", new[] { "輪郭線を消す部分を別の材質に分けました", "Faces without an outline were moved to a separate material", "已将不显示轮廓线的部分拆分为单独的材质", "已將不顯示輪廓線的部分拆分為單獨的材質", "윤곽선이 없는 부분을 별도의 머티리얼로 분리했습니다" } },
            { "finding.LILTOON_OUTLINE_DELETE_MESH_OMITTED", new[] { "この材質の輪郭線を出力しませんでした", "The outline of this material was not exported", "未导出此材质的轮廓线", "未匯出此材質的輪廓線", "이 머티리얼의 윤곽선을 내보내지 않았습니다" } },
            { "finding.LILTOON_SHADE_APPROXIMATION", new[] { "lilToonの影を近似変換しました", "lilToon shading was approximated", "lilToon 阴影已近似转换", "lilToon 陰影已近似轉換", "lilToon 셰이딩을 근사 변환했습니다" } },
            { "finding.ROUNDTRIP_MATERIAL", new[] { "再読込した材質の情報", "Reimported material details", "重新导入的材质信息", "重新匯入的材質資訊", "다시 가져온 머티리얼 정보" } },
            { "finding.ROUNDTRIP_SOURCE_MATERIAL", new[] { "元の材質と出力材質の対応", "Source to exported material mapping", "原始材质与导出材质的对应关系", "原始材質與匯出材質的對應關係", "원본 머티리얼과 내보낸 머티리얼의 대응" } },
            { "finding.VRC_INITIAL_STATE_UNRESOLVED", new[] { "VRChatの初期状態を一部評価できません", "Some VRChat initial states could not be evaluated", "部分 VRChat 初始状态无法计算", "部分 VRChat 初始狀態無法計算", "일부 VRChat 초기 상태를 평가할 수 없습니다" } },
            { "finding.LILTOON_MATCAP_SOURCE", new[] { "元のlilToon MatCap設定", "Source lilToon MatCap settings", "原始 lilToon MatCap 设置", "原始 lilToon MatCap 設定", "원본 lilToon MatCap 설정" } },
            { "finding.LILTOON_SHADE_BASE_PRESERVED", new[] { "影画像の基本色を保持しました", "Base color was preserved in the shade texture", "阴影贴图保留了基础颜色", "陰影貼圖保留了基礎顏色", "그림자 텍스처의 기본 색상을 유지했습니다" } },
            { "finding.LILTOON_SHADOW_BANDS_MERGED", new[] { "lilToonの影段階を統合しました", "lilToon shadow bands were merged", "lilToon 阴影层级已合并", "lilToon 陰影層級已合併", "lilToon 그림자 단계를 병합했습니다" } },
            { "finding.LILTOON_ZWRITE_CUTOUT_RESTORED", new[] { "lilToonのZWrite二値透過をMASK(Cutout)へ復元しました", "Restored binary-alpha lilToon ZWrite transparent material to MASK (Cutout)", "已将二值透明的 lilToon ZWrite 透明材质恢复为 MASK (Cutout)", "已將二值透明的 lilToon ZWrite 透明材質還原為 MASK (Cutout)", "이진 알파 lilToon ZWrite 투명 머티리얼을 MASK(Cutout)로 복원했습니다" } },
            { "finding.SOURCE_COLLIDER_PRESERVED", new[] { "元のコライダーを保持しました", "Source collider was preserved", "已保留原始碰撞体", "已保留原始碰撞體", "원본 콜라이더를 유지했습니다" } },
            { "finding.MATCAP_EXPORTED", new[] { "MatCapを出力しました", "MatCap was exported", "MatCap 已导出", "MatCap 已匯出", "MatCap을 내보냈습니다" } },
            { "finding.MTOON_COLOR_CLAMPED", new[] { "MToonの色係数を0〜1に補正しました", "MToon color factors were clamped to 0-1", "MToon 颜色系数已限制在 0-1", "MToon 顏色係數已限制在 0-1", "MToon 색상 계수를 0-1로 보정했습니다" } },
            { "finding.AUTO_EXPRESSION_UNMARKED_RENDERER", new[] { "顔マーカーのないRendererのBlendShapeを表情に割り当てました", "Assigned an expression from a BlendShape on a renderer without face markers", "已将无面部标记的 Renderer 上的 BlendShape 分配给表情", "已將無面部標記的 Renderer 上的 BlendShape 分配給表情", "얼굴 마커가 없는 Renderer의 BlendShape를 표정에 할당했습니다" } },
            { "finding.PHYSICS_ADVANCED_MAPPED", new[] { "Advanced PhysBoneを近似変換しました", "Advanced PhysBone was approximated", "Advanced PhysBone 已近似转换", "Advanced PhysBone 已近似轉換", "Advanced PhysBone을 근사 변환했습니다" } },
            { "finding.PHYSICS_NONUNIFORM_SCALE", new[] { "非一様スケールの物理挙動を確認してください", "Check physics with non-uniform scale", "请检查非均匀缩放下的物理表现", "請檢查非均勻縮放下的物理表現", "비균일 스케일에서의 물리 동작을 확인하세요" } },
            { "finding.EXPORT_RENDERER_READY", new[] { "Rendererを出力対象にしました", "Renderer is ready for export", "Renderer 已准备导出", "Renderer 已準備匯出", "Renderer를 내보내기 대상으로 설정했습니다" } },
            { "finding.TANGENTS_OMITTED", new[] { "接線の出力を省略しました", "Tangents were omitted", "已省略切线数据", "已省略切線資料", "탄젠트 출력을 생략했습니다" } },
            { "finding.MATERIAL_ATLAS_SKIPPED", new[] { "安全条件によりアトラス化を省略しました", "Atlas packing was skipped for safety", "因安全条件跳过图集打包", "因安全條件略過圖集打包", "안전 조건으로 인해 아틀라스화를 생략했습니다" } },
            { "finding.EXPORT_RENDERER_WRITTEN", new[] { "RendererをVRMに出力しました", "Renderer was written to VRM", "Renderer 已导出至 VRM", "Renderer 已匯出至 VRM", "Renderer를 VRM에 출력했습니다" } },
            { "finding.PHYSICS_RADIUS_SCALED", new[] { "スケールを接触半径に反映しました", "Scale was applied to the collision radius", "已将缩放应用于碰撞半径", "已將縮放套用於碰撞半徑", "스케일을 충돌 반경에 반영했습니다" } },
            { "finding.VRC_INITIAL_STATE_APPLIED", new[] { "VRChatの初期状態を反映しました", "VRChat initial state was applied", "已应用 VRChat 初始状态", "已套用 VRChat 初始狀態", "VRChat 초기 상태를 적용했습니다" } },
            { "finding.ACCESSORY_SPRING_RESPONSE", new[] { "装飾品のSpring挙動を調整しました", "Accessory SpringBone response was adjusted", "已调整饰品的 SpringBone 动态", "已調整飾品的 SpringBone 動態", "액세서리 SpringBone 동작을 조정했습니다" } },
            { "finding.LILTOON_VERTEX_COLOR_IGNORED", new[] { "未使用の頂点色を除外しました", "Unused vertex colors were excluded", "已排除未使用的顶点颜色", "已排除未使用的頂點顏色", "사용하지 않는 정점 색상을 제외했습니다" } },
            { "finding.COMPONENT_NOT_EXPORTED", new[] { "VRMへ移植されないコンポーネントがあります", "A component was not exported to VRM", "部分组件未导出到 VRM", "部分元件未匯出到 VRM", "VRM으로 내보내지지 않은 컴포넌트가 있습니다" } },
            { "finding.LILTOON_REFLECTION_SOURCE", new[] { "元のlilToon反射設定", "Source lilToon reflection settings", "原始 lilToon 反射设置", "原始 lilToon 反射設定", "원본 lilToon 반사 설정" } },
            { "finding.SOURCE_BODY_COLLIDERS_AUTO_ASSIGNED", new[] { "元の身体コライダーを自動割当しました", "Source body colliders were assigned automatically", "已自动分配原始身体碰撞体", "已自動分配原始身體碰撞體", "원본 신체 콜라이더를 자동 할당했습니다" } },
            { "finding.LILTOON_RIM_MATCAP_EXPORTED", new[] { "lilToon リムライトをカスタム MatCap として出力", "lilToon RimLight exported as custom Rim LUT MatCap", "已将 lilToon 边缘光导出为自定义 MatCap", "已將 lilToon 邊緣光匯出為自訂 MatCap", "lilToon RimLight를 사용자 정의 Rim LUT MatCap으로 내보냈습니다" } },
            { "finding.LILTOON_RIM_PARAMETRIC_EXPORTED", new[] { "lilToon リムライトを ParametricRim で近似出力", "lilToon RimLight approximated via ParametricRim", "已通过 ParametricRim 近似导出 lilToon 边缘光", "已透過 ParametricRim 近似匯出 lilToon 邊緣光", "ParametricRim으로 lilToon RimLight를 근사 내보냈습니다" } },
            { "finding.LILTOON_RIM_MATCAP_CONFLICT", new[] { "MatCap 競合により lilToon リムライト出力を省略", "lilToon RimLight skipped due to MatCap mask conflict", "因 MatCap 遮罩冲突跳过 lilToon 边缘光", "因 MatCap 遮罩衝突略過 lilToon 邊緣光", "MatCap 마스크 충돌로 lilToon RimLight 출력을 생략했습니다" } },
            { "finding.LILTOON_RIMSHADE_APPROXIMATED", new[] { "lilToon RimShade を反転加算 MatCap で近似", "lilToon RimShade approximated via inverted-additive MatCap", "已通过反向叠加 MatCap 近似 lilToon RimShade", "已透過反向疊加 MatCap 近似 lilToon RimShade", "반전 가산 MatCap으로 lilToon RimShade를 근사했습니다" } },
            { "finding.LILTOON_RIMSHADE_CONFLICT", new[] { "MatCap 競合により lilToon RimShade 近似を省略", "lilToon RimShade skipped due to MatCap conflict", "因 MatCap 冲突跳过 lilToon RimShade 近似", "因 MatCap 衝突略過 lilToon RimShade 近似", "MatCap 충돌로 lilToon RimShade 근사를 생략했습니다" } },
            { "finding.LILTOON_BACKLIGHT_APPROXIMATED", new[] { "lilToon 逆光を上半球ハイライトで弱く近似", "lilToon Backlight weakly approximated via upper-hemisphere highlight", "已通过上半球高光弱近似 lilToon 逆光", "已透過上半球高光弱近似 lilToon 逆光", "상반구 하이라이트로 lilToon Backlight를 약하게 근사했습니다" } },
            { "finding.SPRING_LIMIT_EXTENDED_COLLIDER_EXPORTED", new[] { "角度制限の extended_collider フォールバックを併設", "Spring angle limit extended_collider fallback exported", "已附加角度限制的 extended_collider 回退碰撞体", "已附加角度限制的 extended_collider 回退碰撞體", "각도 제한의 extended_collider 폴백을 함께 내보냈습니다" } },
            { "finding.SPRING_GRAVITY_FALLOFF_PREBEND", new[] { "GravityFalloff 用に静止姿勢をプリベンド", "Rest pose pre-bent for GravityFalloff with recalculated bindposes", "已为 GravityFalloff 预弯曲静止姿势并重算绑定矩阵", "已為 GravityFalloff 預彎曲靜止姿勢並重算綁定矩陣", "GravityFalloff를 위해 정지 자세를 미리 구부리고 바인드 포즈를 다시 계산했습니다" } },
            { "finding.SPRING_FINAL_REST_CLEARANCE", new[] { "プリベンド後の最終静止姿勢で拡大半径を再検査", "Expanded radii rechecked against the final pre-bent rest pose", "在预弯曲后的最终静止姿势中重新检查扩大半径", "在預彎曲後的最終靜止姿勢中重新檢查擴大半徑", "미리 구부린 최종 정지 자세에서 확장 반경을 다시 검사했습니다" } },
            { "finding.OPTIMIZED_EXPORT", new[] { "軽量化してVRMを出力しました", "Optimized before VRM export", "优化后导出了 VRM", "最佳化後匯出了 VRM", "최적화 후 VRM을 내보냈습니다" } },
            { "finding.PERFECT_SYNC_EXPORTED", new[] { "Perfect Sync (ARKit 52) 表情を出力しました", "Perfect Sync (ARKit 52) expressions were exported", "已导出 Perfect Sync (ARKit 52) 表情", "已匯出 Perfect Sync (ARKit 52) 表情", "Perfect Sync (ARKit 52) 표정을 내보냈습니다" } },
            { "finding.PERFECT_SYNC_SKIPPED_BELOW_THRESHOLD", new[] { "ARKit一致数が閾値未満のため Perfect Sync 出力を省略しました", "Perfect Sync export was skipped because exact ARKit matches were below threshold", "因精确 ARKit 匹配数低于阈值，已跳过 Perfect Sync 导出", "因精確 ARKit 匹配數低於閾值，已略過 Perfect Sync 匯出", "정확한 ARKit 일치 수가 임계값 미만이라 Perfect Sync 내보내기를 건너뛰었습니다" } },
            { "finding.VRC_TOGGLE_OVERRIDES_APPLIED", new[] { "VRChat EXメニュー/パラメーターの上書きを適用しました", "Applied VRChat EX Menu / parameter overrides", "已应用 VRChat EX 菜单/参数覆盖", "已套用 VRChat EX 選單/參數覆寫", "VRChat EX 메뉴/파라미터 재정의를 적용했습니다" } },
            { "finding.NODE_CONSTRAINT_EXPORTED", new[] { "ノード制約を出力", "Node constraint exported", "已导出节点约束", "已匯出節點約束", "노드 제약을 내보냈습니다" } },
            { "finding.NODE_CONSTRAINT_CYCLE_SKIPPED", new[] { "循環ノード制約を省略", "Cyclic node constraint skipped", "已跳过循环节点约束", "已略過循環節點約束", "순환 노드 제약을 건너뛰었습니다" } },
            { "finding.NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", new[] { "未対応ノード制約を省略", "Unsupported node constraint skipped", "已跳过不支持的节点约束", "已略過不支援的節點約束", "지원되지 않는 노드 제약을 건너뛰었습니다" } },
            { "finding.NODE_CONSTRAINT_PARENT_ROTATION_ONLY", new[] { "ParentConstraintは回転のみ出力", "ParentConstraint exported as rotation only", "ParentConstraint 仅导出旋转", "ParentConstraint 僅匯出旋轉", "ParentConstraint는 회전만 내보냅니다" } },
            { "finding.MATERIAL_POIYOMI_CONVERTED", new[] { "Poiyomi材質の専用リーダーで基本色・影・発光・リム・輪郭線をVRM MToonへ変換しました", "Converted Poiyomi material properties to VRM MToon via dedicated reader", "已通过 Poiyomi 专用读取器将材质转换为 VRM MToon", "已透過 Poiyomi 專用讀取器將材質轉換為 VRM MToon", "Poiyomi 전용 리더로 머티리얼을 VRM MToon으로 변환했습니다" } },
            { "finding.MATERIAL_UTS_CONVERTED", new[] { "UnityChanToonShader (UTS) 材質の専用リーダーで1stシェード・境界・発光・リム・輪郭線をVRM MToonへ変換しました", "Converted UnityChanToonShader (UTS) material properties to VRM MToon via dedicated reader", "已通过 UnityChanToonShader (UTS) 专用读取器将材质转换为 VRM MToon", "已透過 UnityChanToonShader (UTS) 專用讀取器將材質轉換為 VRM MToon", "UnityChanToonShader (UTS) 전용 리더로 머티리얼을 VRM MToon으로 변환했습니다" } },
            { "finding.MATERIAL_STANDARD_CONVERTED", new[] { "Standard / URP Lit 材質の専用リーダーで基本色・法線・発光・透過設定を読み取り、VRM MToonへ変換しました", "Converted Standard / URP Lit material properties via dedicated reader for VRM MToon", "已通过 Standard / URP Lit 专用读取器将材质转换为 VRM MToon", "已透過 Standard / URP Lit 專用讀取器將材質轉換為 VRM MToon", "Standard / URP Lit 전용 리더로 머티리얼을 VRM MToon으로 변환했습니다" } },
            { "language", new[] { "言語", "Language", "语言", "語言", "언어" } },
            { "bake.title", new[] { "現在の体型BlendShapeの焼き込み", "Bake current body BlendShapes", "烘焙当前体型 BlendShape", "烘焙目前體型 BlendShape", "현재 체형 BlendShape 베이크" } },
            { "bake.description", new[] { "Weightが0以外で、VRM表情に割り当てられていないBlendShapeをベースメッシュへ焼き込みます。靴・衣装合わせなど、ワールド側でWeightが初期化されても維持したい体型補正向けです。元のUnityメッシュは変更しません。", "Bake nonzero BlendShapes that are not assigned to VRM expressions into the base mesh. This preserves body adjustments such as shoe or clothing fit even if the world resets weights. The original Unity mesh is unchanged.", "将权重非零且未分配给 VRM 表情的 BlendShape 烘焙到基础网格。这可保留鞋子或服装的体型调整，即使世界重置权重也不会丢失。不会更改原始 Unity 网格。", "將權重非零且未分配給 VRM 表情的 BlendShape 烘焙到基礎網格。這可保留鞋子或服裝的體型調整，即使世界重置權重也不會遺失。不會更改原始 Unity 網格。", "가중치가 0이 아니고 VRM 표정에 할당되지 않은 BlendShape를 기본 메시에 베이크합니다. 신발이나 의상 핏 같은 체형 보정은 월드에서 가중치를 초기화해도 유지됩니다. 원본 Unity 메시는 변경되지 않습니다." } },
            { "bake.shape", new[] { "{0}  ({1:F1}%) をベース形状へ焼き込む", "Bake {0}  ({1:F1}%) into the base shape", "将 {0}  ({1:F1}%) 烘焙到基础形状", "將 {0}  ({1:F1}%) 烘焙到基礎形狀", "{0}  ({1:F1}%)을 기본 형태에 베이크" } },
            { "bake.expression", new[] { "VRM表情に割り当て済みのため、表情として保持します。", "Already assigned to a VRM expression; preserved as an expression.", "已分配给 VRM 表情，将作为表情保留。", "已分配給 VRM 表情，將作為表情保留。", "VRM 표정에 이미 할당되어 표정으로 유지됩니다." } },
            { "bake.unsupported", new[] { "不正なフレーム重みのため自動焼き込み対象外です。", "Excluded from automatic baking because it has invalid frame weights.", "由于帧权重无效，已排除自动烘焙。", "由於影格權重無效，已排除自動烘焙。", "잘못된 프레임 가중치 때문에 자동 베이크 대상에서 제외되었습니다." } },
            { "bake.multi_frame", new[] { "複数フレームのため、現在の形を反映したうえで BlendShape としても残します。", "Because it has multiple frames, its current shape is applied and it is also kept as a blend shape.", "由于包含多个帧，会应用当前形状，并同时保留为 BlendShape。", "由於包含多個影格，會套用目前形狀，並同時保留為 BlendShape。", "여러 프레임이므로 현재 형태를 반영하고 BlendShape로도 남깁니다." } },
            { "bake.empty", new[] { "現在Weightが0以外のBlendShapeはありません。", "No BlendShapes currently have a nonzero weight.", "当前没有权重非零的 BlendShape。", "目前沒有權重非零的 BlendShape。", "현재 가중치가 0이 아닌 BlendShape가 없습니다." } },
        };
        private static string cachedSetting;
        private static int cachedLanguageIndex = -1;

        public static string Setting
        {
            get => cachedSetting ?? (cachedSetting = EditorPrefs.GetString(PreferenceKey, "Auto"));
            set
            {
                string next = string.IsNullOrEmpty(value) ? "Auto" : value;
                cachedSetting = next;
                cachedLanguageIndex = -1;
                EditorPrefs.SetString(PreferenceKey, next);
            }
        }
        public static int LanguageIndex =>
            cachedLanguageIndex >= 0
                ? cachedLanguageIndex
                : (cachedLanguageIndex = Mathf.Clamp(ShikiLanguage.ResolveIndex(Setting) - 1, 0, 4));

        internal static void RefreshSetting()
        {
            cachedSetting = null;
            cachedLanguageIndex = -1;
        }
        // Per-file tables live in partial files (Localizer.<Area>.cs) and register themselves through
        // Register(); all static initializers of the partial class run before the first lookup.
        private static List<Dictionary<string, string[]>> extraTables;
        private static Dictionary<string, string[]> Register(Dictionary<string, string[]> table)
        {
            (extraTables ??= new List<Dictionary<string, string[]>>()).Add(table);
            return table;
        }
        // Finding labels are generated from a checked-in inventory extracted from Editor report.Add calls.
        // The five columns follow the same [ja, en, zh-Hans, zh-Hant, ko] order as Table.
        private const string FindingCodeInventory = @"
AAO_BUILD_PROCESSOR
ACCESSORY_SPRING_RESPONSE
ANIMATION_ASSETS_SHARED
APPEARANCE_CHECK_EXCEEDED
APPEARANCE_CHECK_FAILED
APPEARANCE_CHECK_SKIPPED
APPEARANCE_KEPT
APPEARANCE_NEGATIVE_SCALE
APPEARANCE_NO_COLLAPSE
APPEARANCE_REDUCED
APPEARANCE_TARGET_LIMIT
APPEARANCE_UNSUPPORTED
APPROXIMATION
AUTO_AMBIGUOUS
AUTO_ASSIGNMENT
AUTO_BODY_UNRESOLVED
AUTO_CLIP_SKIPPED
AUTO_COLLIDER_COMPONENT_REFERENCE
AUTO_EXPRESSION
AUTO_EXPRESSION_AMBIGUOUS_CHOSEN
AUTO_EXPRESSION_SUMMARY
AUTO_EXPRESSION_UNRESOLVED
AUTO_EXPRESSION_UNMARKED_RENDERER
AUTO_FACIAL_FALLBACK
AUTO_LOOKAT_BONES
AUTO_LOOKAT_BONES_MISSING
AUTO_PHYSICS
AUTO_PHYSICS_BAKE_REQUIRED
AUTO_PHYSICS_FAILED
AUTO_ROOT_NONE
AUTO_ROOT_PARENT_PRESERVED
AUTO_ROOTS_ASSIGNED
BAKED_ALPHA_RANGE
BAKED_RGB_RANGE
BLENDSHAPE_PRESERVED
BLINK_NOT_FOUND
BONE_MERGE_APPLIED
BONE_MERGE_DECISIONS
BONE_MERGE_EMPTY_REMOVED
BONE_MERGE_NONE
BONE_MERGE_PLAN_MISMATCH
BONE_MERGE_PLANNED
BONE_MERGE_PROTECTED
BONE_MERGE_SKIN
BONE_MERGE_SUMMARY
BONE_MERGE_TRANSFORM_KEPT
BONE_MERGE_TRANSFORM_REMOVED
BONE_REQUIRED
BOX_FACES_REMOVED
BOX_NO_FACES_REMOVED
BOX_POSE_FALLBACK
BUILD_PROCESSOR
CLOTHING_BODY_COLLIDER_GENERATED
CLOTHING_COLLIDER_UNRESOLVED
CLUSTER_BYTES
CLUSTER_CANDIDATE_REJECTED
CLUSTER_COLLIDER
CLUSTER_CONSTRAINT
CLUSTER_INVALID_BONES
CLUSTER_MATERIAL
CLUSTER_MESH_KEPT
CLUSTER_MESH_PROTECTED
CLUSTER_MESH_REDUCED
CLUSTER_MTOON
CLUSTER_NODE
CLUSTER_NODES
CLUSTER_POLYGON
CLUSTER_POLYGON_LIMIT
CLUSTER_SPRING_BUDGET
CLUSTER_SPRING_FULLSPAN_REDUCED
CLUSTER_SPRING_OMITTED
CLUSTER_SPRINGBONE
CLUSTER_SUBMESH
CLUSTER_UNREADABLE
CLUSTER_UNSUPPORTED_WEIGHTS
CLUSTER_VRM0_AUTO_REDUCTION
CLUSTER_VRM0_DISPLAY_MATERIAL
CLUSTER_VRM0_DISPLAY_POLYGON
CLUSTER_VRM0_EXPORTER_COMPATIBILITY
COLLIDER_UNSUPPORTED
COMPONENT_NOT_EXPORTED
CONSTRAINT_ARM_FOLLOW_ALREADY_PARENTED
CONSTRAINT_ARM_FOLLOW_CONFLICT
CONSTRAINT_ARM_FOLLOW_RETARGETED
CONSTRAINT_ARM_FOLLOW_WILL_RETARGET
CONSTRAINT_FOLLOW_CYCLE
CONSTRAINT_HUMANOID_APPROXIMATION
CONSTRAINT_PARENT_FOLLOW_RETARGETED
CONSTRAINT_SKIN_FOLLOW_VERIFIED
CONSTRAINT_VALIDATION
CONSTRAINT_WEIGHTED_ARM_UNRESOLVED
COVER_BREAKDOWN
COVER_CANDIDATES
COVER_DIAGNOSTIC_STAGES
COVER_FIXED_MORPH_POSE
COVER_FIXED_SHAPES
COVER_GARMENTS
COVER_HEAD_UNRESOLVED
COVER_HIGH_WEIGHT_COUNT
COVER_KEEP
COVER_MATERIAL_SKIPPED
COVER_MATERIAL_USED
COVER_MISS_DETAIL
COVER_MORPH_BLOCKED
COVER_NO_PAIR
COVER_POSE_INTERSECTION
COVER_POSE_UNVERIFIED
COVER_POSE_VALIDATION
COVER_POSE_VALIDATION_FAILED
COVER_POSES_UNAVAILABLE
COVER_RENDERER_SKIPPED
COVER_SKIN_INVALID
COVER_SKIRT_EXCLUDED
COVER_STATIC_POSE
COVER_TIGHT_FIT
COVER_UNREADABLE
COVER_VERTEX_PROTECTION
COVER_VIEW_ALPHA_UNREADABLE
COVER_VIEW_PROBE_UNAVAILABLE
COVER_VIEW_STATE
COVER_VIEW_STATE_MASS_EXPOSURE
COVER_WHOLE_MESH
CURRENT_APPEARANCE
CURRENT_BLENDSHAPES_BAKED
DECIMATE_CANDIDATE_REJECTED
DECIMATE_EXCLUDED
DECIMATE_FACE_OVERRIDE
DECIMATE_FIXED_TARGETS_EXCEED
DECIMATE_GUARDED
DECIMATE_INPUT
DECIMATE_NO_COLLAPSE
DECIMATE_NO_SELECTION
DECIMATE_REDUCED
DECIMATE_RENDERER_SKIPPED
DECIMATE_SKIPPED
DECIMATE_TARGET_LIMIT
DECIMATE_TARGET_UNCHANGED
DECIMATE_UNSUPPORTED
DEGENERATE_MESH_PRESERVED
DETACHED_CLOTHING_REBOUND
DUPLICATE_HUMANOID
EMISSION_REQUIRES_COLOR_BAKE
EMISSION_RUNTIME_DIFFERENCE
EMISSION_SOURCE_SETTINGS
EMISSION_STATIC_APPROXIMATION
EMPTY_MESH
EMPTY_MESH_PRESERVED
EXPORT_ATLAS_PRIMITIVE
EXPORT_MATERIAL_ALPHA
EXPORT_RENDERER_READY
EXPORT_RENDERER_SKIPPED
EXPORT_RENDERER_WRITTEN
EXPORT_SUBMESH
EXPRESSION_ASSIGNED
EXPRESSION_ASSIGNED_FX
EXPRESSION_ASSIGNMENT_UNCHANGED
EXPRESSION_BINDING_SKIPPED
EXPRESSION_BINDING_UNAVAILABLE
EXPRESSION_DUPLICATE
EXPRESSION_INVALID
EXPRESSION_MATERIAL_BAKE
EXPRESSION_MATERIAL_CONFLICT
EXPRESSION_MATERIAL_INVALID
EXPRESSION_MATERIAL_SKIPPED
EXPRESSION_NON_MORPH
EXPRESSION_PATH_RECOVERED
EXPRESSION_PRESET_UNASSIGNED
EXPRESSION_SETTINGS
EXPRESSION_SHAPE_NO_EFFECT
EXPRESSION_SIDE_MISMATCH
EXPRESSION_UNSUPPORTED_CURVES
EXTERNAL_BONE
EXTRA_MATERIAL_SLOTS
FACIAL_PRESETS_UNRESOLVED
FACIAL_SHAPES_PRESERVED
FINAL_SPRING_COLLIDER_BINDINGS
FINGER_RIBBON_DRAPE
FINGER_RIBBON_DRAPE_SKIPPED
HAIR_ALPHA_DECISION
HIDDEN_ANIMATION_MAY_ENABLE_REMOVED
HIDDEN_BLENDSHAPE_KEPT
HIDDEN_REFERENCES_KEPT
HIDDEN_REMOVED
HIDDEN_RENDERER_REMOVED
HUMANOID
IMPORTED_EXPRESSION_MATERIAL_MISSING
IMPORTED_EXPRESSION_MATERIAL_UNSUPPORTED
IMPORTED_EXPRESSION_NAME
IMPORTED_EXPRESSION_REFERENCE
IMPORTED_EXPRESSION_UV_UNSUPPORTED
IMPORTED_EXPRESSION_WEIGHT
IMPORTED_LICENSE_URL_MISSING
IMPORTED_MTOON_SHADE
IMPORTED_SPRING_COUNT
IMPORTED_SPRING_COUNT_MISMATCH
IMPORTED_SPRING_DUPLICATE
IMPORTED_SPRING_NO_TAIL
IMPORTED_VRM_PREFAB
IMPORTED_VRM_VIEW_SETTINGS
IMPORTED_VRM0_BRANCH
IMPORTED_VRM0_CLIPS_MISSING
IMPORTED_VRM0_LICENSE_REVIEW
IMPORTED_VRM1_CLIPS_MISSING
INVALID_WEIGHT
LILTOON_BACKLIGHT_NOT_EXPORTED
LILTOON_BAKE
LILTOON_BUMP2ND_BAKED
LILTOON_BUMP2ND_SKIPPED
LILTOON_COLOR_SOURCE
LILTOON_COLORS_BAKED
LILTOON_DERIVATIVE_FEATURES
LILTOON_EMISSION_BAKED
LILTOON_LIGHT_LIMIT_COMPENSATED
LILTOON_LIGHT_MINIMUM_APPROXIMATED
LILTOON_LIGHTING_SOURCE
LILTOON_MATCAP_ALBEDO_MASK
LILTOON_MATCAP_ALBEDO_SCALE
LILTOON_MATCAP_BASE_FALLBACK
LILTOON_MATCAP_GAIN
LILTOON_MATCAP_SAMPLE
LILTOON_MATCAP_SOURCE
LILTOON_METALLIC_DIFFUSE_ATTENUATED
LILTOON_OUTLINE_APPROXIMATION
LILTOON_OUTLINE_COLOR_APPROXIMATION
LILTOON_OUTLINE_DELETE_MESH_SPLIT
LILTOON_OUTLINE_DELETE_MESH_OMITTED
LILTOON_OUTLINE_EXPORTED
LILTOON_REFLECTION_BASE_FALLBACK
LILTOON_REFLECTION_SOURCE
LILTOON_RIM_NOT_EXPORTED
LILTOON_RIMSHADE_NOT_EXPORTED
LILTOON_SHADE_APPROXIMATION
LILTOON_SHADE_BASE_PRESERVED
LILTOON_SHADOW_AO_EXPORTED
LILTOON_SHADOW_BANDS_MERGED
LILTOON_SOFT_ALPHA_RESTORED
LILTOON_SPECIAL_COLOR_COVERAGE
LILTOON_SPECIAL_COLOR_UNRESOLVED
LILTOON_VERTEX_COLOR_IGNORED
LOOKAT_DEFAULT_RANGES
LOOKAT_EXPORTED
LOOKAT_NOT_EXPORTED
LOOKAT_OFFSET_APPROXIMATED
LOWER_CLOTHING_COLLIDER_MISSING
MANUAL_SPRING
MASK_WOULD_HIDE_MATERIAL
MATCAP_BLEND_UNSUPPORTED
MATCAP_DISABLED
MATCAP_EXPORTED
MATCAP_MASK_UNSUPPORTED
MATCAP_REQUIRES_MTOON
MATCAP_SECOND_LIGHTING_UNSUPPORTED
MATCAP_SECOND_MASK_UNSUPPORTED
MATCAP_TEXTURE_MISSING
MATCAP_TEXTURE_UNSUPPORTED
MATCAP_UV_MODE_APPROXIMATION
MATERIAL_APPROXIMATION
MATERIAL_ATLAS_FAILED
MATERIAL_ATLAS_MANUAL_MERGED
MATERIAL_ATLAS_MERGED
MATERIAL_ATLAS_SKIPPED
MATERIAL_AUTO_MERGE_EXCLUDED
MATERIAL_CUTOFF_REPAIRED
MATERIAL_EQUIVALENT_MERGED
MATERIAL_IMPORTED_MTOON
MATERIAL_LILTOON_CONVERTED
MATERIAL_MANUAL_ALPHA_MIX_BLOCKED
MATERIAL_MANUAL_GROUP_FAILED
MATERIAL_MANUAL_GROUP_SKIPPED
MATERIAL_OTHER_CONVERTED
MATERIAL_OUTPUT_SUMMARY
MESH_ALL_FACES_REMOVED
MESH_CONTRACT_REJECTED
MESH_NOT_READABLE
MESH_RENDERER_REMOVED
MESH_RESULT
MESH_UNSUPPORTED_TOPOLOGY
MESH_UNSUPPORTED_WEIGHTS
MESHIA_BUILD_PROCESSOR
META_ENUM
META_REQUIRED
MISSING_SCRIPT
MTOON_COLOR_CLAMPED
MULTICHILD_AVERAGE
MULTIFRAME_MORPH
MULTIPLE_RENDERERS
NDMF_ANALYSIS_APPLIED
NDMF_ANALYSIS_FAILED
NDMF_BAKE_REQUIRED
NDMF_BLENDSHAPE_AMBIGUOUS
NDMF_BLENDSHAPE_FOLLOWED
NDMF_BLENDSHAPE_MERGED
NDMF_BLENDSHAPE_REMOVED
NDMF_MATERIAL_RULE_REFERENCE_MISSING
NDMF_MATERIAL_RULE_REMAPPED
NDMF_MESH_RULES_CHANGED
NDMF_MOBILE_TARGET_ACTIVE
NDMF_PC_PLATFORM_FORCED
NDMF_REFERENCES_REMAPPED
NECKTIE_SHAPE_RESPONSE
NEGATIVE_SCALE
NO_MESH
NODE_REDUCTION_SKIPPED
NONFINITE_CONSTRAINT_SCALE_REPAIRED
NONFINITE_SCALE
NORMAL_MAP_OMITTED
NORMAL_VALUES
NORMALS
NULL_MATERIAL
OPTIONAL_NDMF_APPLIED
ORPHAN_ARMATURE_REMOVED
OUTFIT_APPLIED
OUTFIT_BONE_MISMATCH
OUTFIT_MOVED
OUTFIT_NDMF_REQUIRED
OUTFIT_NOT_FOUND
OUTFIT_PREFAB_MISSING
OUTFIT_PREFAB_SETUP
OUTFIT_PRIORITY_APPLIED
OUTFIT_SETUP_FAILED
ORPHAN_ARMATURE_SCAN_SKIPPED
ORPHAN_ARMATURE_SUMMARY
OUTPUT_EXCEPTION
OUTPUT_NODE_REDUCTION
OUTPUT_NODE_REDUCTION_REMAINS
OUTPUT_OVER_100MB
OUTPUT_REFERENCES_VALID
OUTPUT_SIZE
OUTPUT_SIZE_LIMIT
OUTPUT_UNIQUE_NODE_NAMES
PALETTE_INVALID_BONES
PALETTE_INVALID_INDICES
PALETTE_UNREADABLE
PALETTE_WEIGHTS
PHYSBONE_APPROXIMATION
PHYSBONE_DUPLICATE_RESOLVED
PHYSBONE_SCHEMA
PHYSICS_ADVANCED_MAPPED
PHYSICS_ANALYSIS_FAILED
PHYSICS_MODE_APPROXIMATION
PHYSICS_NONUNIFORM_SCALE
PHYSICS_RADIUS_SCALED
PHYSICS_SETTING_NOT_REPRODUCED
PHYSICS_SOURCE_CHAIN_COUNT
PHYSICS_SOURCE_NO_CHAINS
PHYSICS_VALUE
POLYGON_MODE_INACTIVE
POLYGON_REDUCTION_DISABLED
PORTABLE_PHYSICS_ALIAS
PORTABLE_PHYSICS_FALLBACK
PORTABLE_VALUE
READABLE_REQUIRED
RENDERER_OMITTED
REPORT_UPDATE_FAILED
REST_COLLISION_CHECK
REST_COLLISION_OVERLAP
REST_POSE
ROOT_SCALE
ROOT_SCALE_APPLIED
ROUNDTRIP_BINDINGS
ROUNDTRIP_CLUSTER_MATERIALS
ROUNDTRIP_CLUSTER_NODES
ROUNDTRIP_CLUSTER_SPRING
ROUNDTRIP_CLUSTER_SPRING_JOINTS
ROUNDTRIP_EXTENDED_COLLIDER_IMPORT
ROUNDTRIP_EXTENDED_COLLIDERS
ROUNDTRIP_EXTENSION_MISSING
ROUNDTRIP_GLB_INVALID
ROUNDTRIP_IMPORTED_EXPRESSION_MATERIAL_MISSING
ROUNDTRIP_IMPORTED_EXPRESSION_MATERIAL_UNSUPPORTED
ROUNDTRIP_IMPORTED_EXPRESSION_NAME
ROUNDTRIP_IMPORTED_EXPRESSION_REFERENCE
ROUNDTRIP_IMPORTED_EXPRESSION_UV_UNSUPPORTED
ROUNDTRIP_IMPORTED_EXPRESSION_WEIGHT
ROUNDTRIP_IMPORTED_LICENSE_URL_MISSING
ROUNDTRIP_IMPORTED_SPRING_COUNT
ROUNDTRIP_IMPORTED_SPRING_COUNT_MISMATCH
ROUNDTRIP_IMPORTED_SPRING_DUPLICATE
ROUNDTRIP_IMPORTED_SPRING_NO_TAIL
ROUNDTRIP_IMPORTED_VRM_PREFAB
ROUNDTRIP_IMPORTED_VRM_VIEW_SETTINGS
ROUNDTRIP_IMPORTED_VRM0_BRANCH
ROUNDTRIP_IMPORTED_VRM0_CLIPS_MISSING
ROUNDTRIP_IMPORTED_VRM0_LICENSE_REVIEW
ROUNDTRIP_IMPORTED_VRM1_CLIPS_MISSING
ROUNDTRIP_INSPECTION_INCOMPLETE
ROUNDTRIP_MATERIAL
ROUNDTRIP_NODE_REDUCTION
ROUNDTRIP_PREVIEW_IMPORT
ROUNDTRIP_RUNTIME_DISPOSE_FAILED
ROUNDTRIP_SKIN_JOINT
ROUNDTRIP_SKIN_LOST
ROUNDTRIP_SOURCE_MATERIAL
ROUNDTRIP_SPRING_MAP
ROUNDTRIP_STRUCTURE
ROUNDTRIP_UNIVRM_EXPRESSIONS
ROUNDTRIP_UNIVRM_FAILED
ROUNDTRIP_UNIVRM_IMPORTED
ROUNDTRIP_UNIVRM_UNAVAILABLE
ROUNDTRIP_UNIVRM_VRM_FEATURES_PARTIAL
ROUNDTRIP_WINDOW_FAILED
SHARED_MATERIAL_RENDERERS_MERGED
SKIN_BINDINGS
SKIN_DIAGNOSTICS_FAILED
SKIN_DIAGNOSTICS_PARTIAL
SKIN_EXTERNAL_BONE_RETARGETED
SKIN_PALETTE
SKIN_RETARGET_BINDPOSE_CONFLICT
SKIN_UNUSED_BONE_COMPACTED
SKIN_UNUSED_INVALID_BONE_REMOVED
SKIN_WEIGHTED_BONE_INVALID
SKIRT_BODY_FIT_SKIPPED
SKIRT_THIGH_CAPSULE_EXTENDED
SKIRT_THIGH_COLLIDER_MISSING
SKIRT_WAIST_COLLIDER_ASSIGNED
SKIRT_WAIST_COLLIDER_SKIPPED
SOURCE_BODY_COLLIDERS_AUTO_ASSIGNED
SOURCE_COLLIDER_BINDINGS
SOURCE_COLLIDER_PRESERVED
SOURCE_COLLIDER_REGISTRY
SOURCE_COLLIDER_REGISTRY_SKIPPED
SOURCE_COLLIDER_SKIPPED
SOURCE_COLLIDER_UNAVAILABLE
SOURCE_COLLIDER_UNSUPPORTED
SOURCE_VERTEX_COLOR
SPRING_AUXILIARY_DISABLED
SPRING_CENTER_SELECTED
SPRING_CHAIN_FIXED
SPRING_COLLIDERS_ASSIGNED
SPRING_COLLISION_DISABLED
SPRING_FIXED_NESTED_VRM0
SPRING_GRAVITY_OVERRIDDEN
SPRING_GRAVITY_SUPPRESSED
SPRING_IMMOBILE_APPROXIMATION
SPRING_LIMIT_APPROXIMATED
SPRING_LIMIT_APPROXIMATED_VRM0
SPRING_LIMIT_EXPORTED
SPRING_NESTED_ENDPOINT_SYNTHESIZED
SPRING_NO_COLLIDERS
SPRING_NO_TAIL
SPRING_OUTPUT_SUMMARY
SPRING_REST_COLLIDER_FITTED
SPRING_REST_COLLIDER_SKIPPED
SPRING_SELF_COLLIDER_SKIPPED
SPRING_SOURCE_HIT_RADIUS_FITTED
SPRING_SOURCE_REST_OVERLAP
SPRING_STABLE_CONVERSION
SPRING_ZERO_LENGTH
SUPPORT_SNAPSHOT_FAILED
TANGENT_VALUES
TANGENTS_OMITTED
TEXTURE_RESIZE_UNAVAILABLE
TEXTURE_SHARED
TEXTURE_SIZE
TEXTURES_DOWNSIZED
TOPOLOGY
TORSO_BODY_COLLIDER_GENERATED
TORSO_BODY_COLLIDER_SKIPPED
UNASSIGNED_HAIR_SPRING_CREATED
UNASSIGNED_HAIR_SPRING_SUMMARY
UNUSED_BLENDSHAPES_REMOVED
VRC_INITIAL_STATE_APPLIED
VRC_INITIAL_STATE_BUILTINS
VRC_INITIAL_STATE_LAYER_SKIPPED
VRC_INITIAL_STATE_UNRESOLVED
VRM_PREFAB_CREATED
VRM_PREFAB_NOT_CREATED
VRM_PREFAB_ROLLBACK
VRM_PREFAB_ROLLBACK_FAILED
VRM0_ATLAS_ENABLED
VRM0_BONE_REQUIRED
VRM0_BONES_NORMALIZED
VRM0_CAPSULE_APPROXIMATION
VRM0_COMPATIBILITY_EXPORT
VRM0_FORWARD_CONVERTED
VRM0_INSIDE_COLLIDER_SKIPPED
VRM0_LICENSE_DOWNGRADE
VRM0_MATCAP_HDR_APPROXIMATION
VRM0_MATCAP_LIGHTING_APPROXIMATION
VRM0_MATCAP_MASK_UNSUPPORTED
VRM0_MATERIAL_MAPPING
VRM0_NESTED_PARENT_PRESERVED
VRM0_PLANE_COLLIDER_APPROXIMATED
VRM0_PLANE_COLLIDER_SKIPPED
VRM0_SHADING_RANGE_APPROXIMATION
VRM0_SPRING_EXTRA_DESCENDANTS_INCLUDED
VRM0_SPRING_FINAL_COUNT
VRM0_SPRING_MERGE_NONE
VRM0_SPRING_MERGE_OFF
VRM0_SPRING_MERGED
VRM0_SPRING_OVERLAP_SKIPPED
VRM0_SPRING_ROOT_LOST
VRM0_SPRING_ROOT_SHIFTED
VRM0_SPRING_TOO_SHORT
VRM0_SPRING_TOPOLOGY_CONVERTED
VRM0_SPRING_TOPOLOGY_EMPTY
VRM0_TPOSE_NOTE
VRM1_PLANE_FALLBACK_LOCAL
VRM1_SPRING_MERGE_NONE
VRM1_SPRING_MERGE_OFF
VRM1_SPRING_MERGED
WEIGHTS_OVER_FOUR
";
        private const string FindingTermInventory = @"
ACCESSORY|アクセサリ|Accessory|配饰|配件|액세서리
ACTIVE|有効|Active|已启用|已啟用|활성
ADVANCED|高度な|Advanced|高级|高級|고급
ALBEDO|アルベド|Albedo|反照率|反照率|앨버도
ALIAS|別名|Alias|别名|別名|별칭
ALL|全て|All|全部|全部|전체
ALPHA|Alpha|Alpha|Alpha|Alpha|알파
ALREADY|既に|Already|已|已|이미
AMBIGUOUS|曖昧|Ambiguous|不明确|不明確|모호
ANALYSIS|解析|Analysis|分析|分析|분석
ANIMATION|アニメーション|Animation|动画|動畫|애니메이션
APPEARANCE|外観|Appearance|外观|外觀|외형
APPLIED|適用済み|Applied|已应用|已套用|적용됨
APPROXIMATED|近似した|Approximated|已近似|已近似|근사됨
APPROXIMATION|近似|Approximation|近似|近似|근사
ARM|Arm|Arm|手臂|手臂|팔
ARMATURE|Armature|Armature|骨架|骨架|아마추어
ASSETS|アセット|Assets|资源|資源|에셋
ASSIGNED|割り当て済み|Assigned|已分配|已分配|할당됨
ASSIGNMENT|割り当て|Assignment|分配|分配|할당
ATLAS|Atlas|Atlas|图集|圖集|아틀라스
ATTENUATED|減衰|Attenuated|已衰减|已衰減|감쇠됨
AUTO|自動|Automatic|自动|自動|자동
AUXILIARY|補助|Auxiliary|辅助|輔助|보조
AVERAGE|平均|Average|平均|平均|평균
BACKLIGHT|逆光|Backlight|逆光|逆光|역광
BAKE|Bake|Bake|烘焙|烘焙|베이크
BAKED|Bake済み|Baked|已烘焙|已烘焙|베이크됨
BANDS|段階|Bands|层级|層級|단계
BASE|基本|Base|基础|基礎|기본
BINDING|バインド|Binding|绑定|綁定|바인딩
BINDINGS|バインド|Bindings|绑定|綁定|바인딩
BINDPOSE|Bind Pose|Bind Pose|绑定姿势|綁定姿勢|바인드 포즈
BLEND|Blend|Blend|混合|混合|블렌드
BLENDSHAPE|BlendShape|BlendShape|BlendShape|BlendShape|BlendShape
BLENDSHAPES|BlendShapes|BlendShapes|BlendShape|BlendShape|BlendShape
BLINK|まばたき|Blink|眨眼|眨眼|깜박임
BLOCKED|阻止|Blocked|受阻|受阻|차단됨
BODY|身体|Body|身体|身體|신체
BONE|ボーン|Bone|骨骼|骨骼|본
BONES|ボーン|Bones|骨骼|骨骼|본
BOX|Box|Box|框|框|박스
BRANCH|枝|Branch|分支|分支|분기
BREAKDOWN|内訳|Breakdown|明细|明細|내역
BUDGET|上限|Budget|预算|預算|예산
BUILD|ビルド|Build|构建|建置|빌드
BUILTINS|組み込み|Built-ins|内置|內建|기본 제공
BUMP2ND|Bump 2nd|Bump 2nd|Bump 2nd|Bump 2nd|Bump 2nd
BYTES|Bytes|Bytes|字节|位元組|바이트
CANDIDATE|候補|Candidate|候选|候選|후보
CANDIDATES|候補|Candidates|候选|候選|후보
CAPSULE|Capsule|Capsule|胶囊|膠囊|캡슐
CENTER|中心|Center|中心|中心|중심
CHAIN|チェーン|Chain|链|鏈|체인
CHAINS|チェーン|Chains|链|鏈|체인
CHANGED|変更済み|Changed|已更改|已變更|변경됨
CHECK|検査|Check|检查|檢查|검사
CHOSEN|選択済み|Chosen|已选|已選擇|선택됨
CLIP|Clip|Clip|动画片段|動畫片段|클립
CLIPS|Clip|Clips|动画片段|動畫片段|클립
CLOTHING|衣装|Clothing|衣物|服裝|의상
CLUSTER|cluster|cluster|cluster|cluster|cluster
COLLAPSE|Collapse|Collapse|折叠|折疊|접힘
COLLIDER|Collider|Collider|碰撞体|碰撞體|콜라이더
COLLIDERS|Collider|Colliders|碰撞体|碰撞體|콜라이더
COLLISION|衝突|Collision|碰撞|碰撞|충돌
COLOR|色|Color|颜色|顏色|색상
COLORS|色|Colors|颜色|顏色|색상
COMPACTED|圧縮済み|Compacted|已压缩|已壓縮|압축됨
COMPATIBILITY|互換性|Compatibility|兼容性|相容性|호환성
COMPENSATED|補正済み|Compensated|已补偿|已補償|보정됨
COMPONENT|コンポーネント|Component|组件|元件|컴포넌트
CONFLICT|競合|Conflict|冲突|衝突|충돌
CONSTRAINT|Constraint|Constraint|约束|Constraint|Constraint
CONTRACT|契約|Contract|契约|契約|계약
CONVERSION|変換|Conversion|转换|轉換|변환
CONVERTED|変換済み|Converted|已转换|已轉換|변환됨
COUNT|数|Count|数量|數量|수
COVER|衣装による遮蔽|Cover|衣物遮挡|衣物遮蔽|의상 가림
COVERAGE|範囲|Coverage|覆盖范围|覆蓋範圍|범위
CREATED|作成済み|Created|已创建|已建立|생성됨
CURRENT|現在|Current|当前|目前|현재
CURVES|カーブ|Curves|曲线|曲線|커브
CUTOFF|Cutoff|Cutoff|Cutoff|Cutoff|Cutoff
CYCLE|循環|Cycle|循环|循環|순환
DECIMATE|Decimation|Decimation|简化|精簡|감소
DECISION|判定|Decision|判定|判定|판정
DECISIONS|判定内容|Decisions|判定|判定|판정 내역
DEFAULT|初期|Default|默认|預設|기본값
DEGENERATE|縮退|Degenerate|退化|退化|퇴화
DESCENDANTS|子孫|Descendants|后代|後代|하위 항목
DETACHED|分離|Detached|已分离|已分離|분리됨
DETAIL|詳細|Detail|详情|詳情|상세
DIAGNOSTIC|診断|Diagnostic|诊断|診斷|진단
DIAGNOSTICS|診断情報|Diagnostics|诊断信息|診斷資訊|진단 정보
DIFFERENCE|差|Difference|差异|差異|차이
DIFFUSE|拡散|Diffuse|漫反射|漫反射|확산
DISABLED|無効|Disabled|已禁用|已停用|비활성화됨
DISPLAY|表示|Display|显示|顯示|표시
DISPOSE|解放|Dispose|释放|釋放|해제
DOWNGRADE|低下|Downgrade|降级|降級|하향
DOWNSIZED|縮小済み|Downsized|已缩小|已縮小|축소됨
DRAPE|垂れ|Drape|垂坠|垂墜|늘어짐
DUPLICATE|重複|Duplicate|重复|重複|중복
EFFECT|効果|Effect|效果|效果|효과
EMISSION|Emission|Emission|自发光|自發光|자발광
EMPTY|空|Empty|空|空|비어 있음
ENABLE|有効化|Enable|启用|啟用|활성화
ENABLED|有効|Enabled|已启用|已啟用|활성화됨
ENDPOINT|端点|Endpoint|端点|端點|엔드포인트
ENUM|Enum|Enum|枚举|列舉|열거형
EQUIVALENT|同等|Equivalent|等效|等效|동등
EXCEED|超過|Exceed|超出|超出|초과
EXCEEDED|超過|Exceeded|已超出|已超出|초과됨
EXCEPTION|例外|Exception|异常|例外|예외
EXCLUDED|除外済み|Excluded|已排除|已排除|제외됨
EXPORT|出力|Export|导出|匯出|내보내기
EXPORTED|出力済み|Exported|已导出|已匯出|내보냄
EXPORTER|出力処理|Exporter|导出器|匯出處理|내보내기 처리
EXPOSURE|露出|Exposure|暴露|暴露|노출
EXPRESSION|表情|Expression|表情|表情|표정
EXPRESSIONS|表情|Expressions|表情|表情|표정
EXTENDED|拡張|Extended|扩展|擴充|확장
EXTENSION|拡張|Extension|扩展|擴充|확장
EXTERNAL|外部|External|外部|外部|외부
EXTRA|追加|Extra|额外|額外|추가
FACE|面|Face|面|面|면
FACES|面|Faces|面|面|면
FACIAL|顔|Facial|面部|臉部|얼굴
FAILED|失敗|Failed|失败|失敗|실패
FALLBACK|代替|Fallback|回退|回退|대체
FEATURES|機能|Features|功能|功能|기능
FINAL|最終|Final|最终|最終|최종
FINGER|指|Finger|手指|手指|손가락
FIT|フィット|Fit|贴合|貼合|맞춤
FITTED|調整済み|Fitted|已调整|已調整|조정됨
FIXED|固定|Fixed|已固定|已固定|고정됨
FOLLOW|追従|Follow|跟随|跟隨|추종
FOLLOWED|追従済み|Followed|已跟随|已跟隨|추종됨
FORCED|強制|Forced|已强制|已強制|강제됨
FORWARD|順方向|Forward|正向|正向|정방향
FOUND|検出|Found|已找到|已找到|발견됨
FOUR|4|Four|四|四|4
FULLSPAN|全体範囲|Full span|全跨度|全跨度|전체 범위
GAIN|Gain|Gain|增益|增益|게인
GARMENTS|衣装|Garments|衣物|衣物|의상
GENERATED|生成済み|Generated|已生成|已生成|생성됨
GRAVITY|重力|Gravity|重力|重力|중력
GROUP|グループ|Group|组|群組|그룹
GUARDED|保護|Guarded|受保护|受保護|보호됨
HAIR|髪|Hair|头发|頭髮|머리카락
HEAD|頭|Head|头部|頭部|머리
HIDDEN|非表示|Hidden|隐藏|隱藏|숨겨짐
HIDE|非表示|Hide|隐藏|隱藏|숨기기
HIGH|高|High|高|高|높음
HIT|Hit|Hit|命中|命中|적중
HUMANOID|Humanoid|Humanoid|Humanoid|Humanoid|Humanoid
IGNORED|無視|Ignored|已忽略|已忽略|무시됨
IMMOBILE|Immobile|Immobile|Immobile|Immobile|Immobile
IMPORT|インポート|Import|导入|匯入|가져오기
IMPORTED|インポート済み|Imported|已导入|已匯入|가져옴
INACTIVE|非アクティブ|Inactive|未激活|未啟用|비활성
INCLUDED|含む|Included|已包含|已包含|포함됨
INCOMPLETE|未完了|Incomplete|不完整|不完整|미완료
INDICES|インデックス|Indices|索引|索引|인덱스
INITIAL|初期|Initial|初始|初始|초기
INPUT|入力|Input|输入|輸入|입력
INSIDE|内側|Inside|内部|內部|내부
INSPECTION|検査|Inspection|检查|檢查|검사
INTERSECTION|交差|Intersection|相交|相交|교차
INVALID|不正|Invalid|无效|無效|잘못됨
JOINT|Joint|Joint|关节|關節|조인트
JOINTS|Joint|Joints|关节|關節|조인트
KEEP|保持|Keep|保留|保留|유지
KEPT|保持済み|Kept|已保留|已保留|유지됨
LAYER|レイヤー|Layer|图层|圖層|레이어
LENGTH|長さ|Length|长度|長度|길이
LICENSE|ライセンス|License|许可|授權|라이선스
LIGHT|光|Light|光|光|빛
LIGHTING|照明|Lighting|光照|光照|조명
LILTOON|lilToon|lilToon|lilToon|lilToon|lilToon
LIMIT|上限|Limit|上限|上限|한도
LOCAL|ローカル|Local|局部|局部|로컬
LOOKAT|LookAt|LookAt|LookAt|LookAt|LookAt
LOST|消失|Lost|丢失|遺失|유실
LOWER|下部|Lower|下部|下部|하단
MANUAL|手動|Manual|手动|手動|수동
MAP|Map|Map|映射|對應|매핑
MAPPED|対応済み|Mapped|已映射|已對應|매핑됨
MAPPING|対応|Mapping|映射|對應|매핑
MASK|Mask|Mask|遮罩|遮罩|마스크
MASS|多数|Mass|大量|大量|대량
MATCAP|MatCap|MatCap|MatCap|MatCap|MatCap
MATERIAL|マテリアル|Material|材质|材質|머티리얼
MATERIALS|マテリアル|Materials|材质|材質|머티리얼
MAY|可能性|May|可能|可能|가능
MERGE|統合|Merge|合并|合併|병합
MERGED|統合済み|Merged|已合并|已合併|병합됨
MESH|メッシュ|Mesh|网格|網格|메시
MESHIA|Meshia|Meshia|Meshia|Meshia|Meshia
META|メタデータ|Meta|元数据|中繼資料|메타데이터
METALLIC|メタリック|Metallic|金属度|金屬度|메탈릭
MISMATCH|不一致|Mismatch|不匹配|不符|불일치
MISS|見落とし|Miss|未命中|漏失|누락
MISSING|欠落|Missing|缺失|缺失|누락됨
MIX|混合|Mix|混合|混合|혼합
MOBILE|モバイル|Mobile|移动端|行動端|모바일
MODE|モード|Mode|模式|模式|모드
MORPH|Morph|Morph|Morph|Morph|Morph
MTOON|MToon|MToon|MToon|MToon|MToon
MULTICHILD|複数子|Multi-child|多子项|多子項|다중 자식
MULTIFRAME|複数フレーム|Multi-frame|多帧|多影格|다중 프레임
MULTIPLE|複数|Multiple|多个|多個|다중
NAME|名前|Name|名称|名稱|이름
NAMES|名前|Names|名称|名稱|이름
NDMF|NDMF|NDMF|NDMF|NDMF|NDMF
NECKTIE|ネクタイ|Necktie|领带|領帶|넥타이
NEGATIVE|負|Negative|负|負|음수
NESTED|入れ子|Nested|嵌套|巢狀|중첩
NO|なし|No|无|無|없음
NODE|ノード|Node|节点|節點|노드
NODES|ノード|Nodes|节点|節點|노드
NON|非|Non|非|非|비
NONE|なし|None|无|無|없음
NONFINITE|有限値以外|Non-finite|非有限|非有限|유한하지 않음
NONUNIFORM|不均一|Non-uniform|非均匀|非均勻|비균일
NORMAL|法線|Normal|法线|法線|노멀
NORMALIZED|正規化済み|Normalized|已归一化|已正規化|정규화됨
NORMALS|法線|Normals|法线|法線|노멀
NOT|未|Not|未|未|미
NOTE|注記|Note|说明|註記|참고
NULL|Null|Null|空|空|Null
OFF|無効|Off|关闭|關閉|끔
OFFSET|オフセット|Offset|偏移|偏移|오프셋
OMITTED|省略|Omitted|已省略|已省略|생략됨
OPTIONAL|任意|Optional|可选|選用|선택 사항
ORPHAN|孤立|Orphan|孤立|孤立|고립
OTHER|その他|Other|其他|其他|기타
OUTLINE|輪郭|Outline|描边|描邊|외곽선
OUTPUT|出力|Output|输出|輸出|출력
OVER|超過|Over|超过|超過|초과
OVERLAP|重なり|Overlap|重叠|重疊|겹침
OVERRIDDEN|上書き済み|Overridden|已覆盖|已覆寫|재정의됨
OVERRIDE|上書き|Override|覆盖|覆寫|재정의
PAIR|組|Pair|配对|配對|쌍
PALETTE|パレット|Palette|调色板|調色盤|팔레트
PARENT|親|Parent|父级|父級|부모
PARENTED|親子化|Parented|已设为子项|已設為子項|부모 지정됨
PARTIAL|一部|Partial|部分|部分|일부
PATH|パス|Path|路径|路徑|경로
PHYSBONE|PhysBone|PhysBone|PhysBone|PhysBone|PhysBone
PHYSICS|物理|Physics|物理|物理|물리
PLAN|計画|Plan|计划|計畫|계획
PLANE|平面|Plane|平面|平面|평면
PLANNED|計画済み|Planned|已规划|已規劃|계획됨
PLATFORM|プラットフォーム|Platform|平台|平台|플랫폼
POLYGON|ポリゴン|Polygon|多边形|多邊形|폴리곤
PORTABLE|Portable|Portable|Portable|Portable|Portable
POSE|ポーズ|Pose|姿势|姿勢|포즈
POSES|ポーズ|Poses|姿势|姿勢|포즈
PREFAB|Prefab|Prefab|Prefab|Prefab|Prefab
PRESERVED|保持|Preserved|已保留|已保留|유지됨
PRESET|プリセット|Preset|预设|預設|프리셋
PRESETS|プリセット|Presets|预设|預設|프리셋
PREVIEW|プレビュー|Preview|预览|預覽|미리보기
PRIMITIVE|プリミティブ|Primitive|图元|圖元|기본 도형
PROBE|プローブ|Probe|探针|探針|프로브
PROCESSOR|プロセッサー|Processor|处理器|處理器|프로세서
PROTECTED|保護済み|Protected|已保护|已保護|보호됨
PROTECTION|保護|Protection|保护|保護|보호
RADIUS|半径|Radius|半径|半徑|반경
RANGE|範囲|Range|范围|範圍|범위
RANGES|範囲|Ranges|范围|範圍|범위
READABLE|読み取り可能|Readable|可读|可讀|읽기 가능
READY|準備完了|Ready|已就绪|已就緒|준비됨
REBOUND|再バインド|Rebound|重新绑定|重新綁定|다시 바인딩됨
RECOVERED|復旧済み|Recovered|已恢复|已恢復|복구됨
REDUCED|削減済み|Reduced|已减少|已減少|감소됨
REDUCTION|削減|Reduction|减少|減少|감소
REFERENCE|参照|Reference|引用|參照|참조
REFERENCES|参照|References|引用|參照|참조
REFLECTION|反射|Reflection|反射|反射|반사
REGISTRY|レジストリ|Registry|注册表|註冊表|레지스트리
REJECTED|拒否|Rejected|已拒绝|已拒絕|거부됨
REMAINS|残り|Remains|剩余|剩餘|남음
REMAPPED|再対応済み|Remapped|已重新映射|已重新對應|다시 매핑됨
REMOVED|削除済み|Removed|已移除|已移除|제거됨
RENDERER|Renderer|Renderer|Renderer|Renderer|Renderer
RENDERERS|Renderer|Renderers|Renderer|Renderer|Renderer
REPAIRED|修復済み|Repaired|已修复|已修復|복구됨
REPORT|レポート|Report|报告|報告|보고서
REPRODUCED|再現|Reproduced|复现|重現|재현됨
REQUIRED|必須|Required|必需|必需|필수
REQUIRES|必要|Requires|需要|需要|필요
RESIZE|リサイズ|Resize|调整大小|調整大小|크기 조정
RESOLVED|解決済み|Resolved|已解决|已解決|해결됨
RESPONSE|応答|Response|响应|回應|응답
REST|静止|Rest|静止|靜止|정지
RESTORED|復元済み|Restored|已恢复|已還原|복원됨
RESULT|結果|Result|结果|結果|결과
RETARGET|再割り当て|Retarget|重定向|重定向|리타기팅
RETARGETED|再割り当て済み|Retargeted|已重定向|已重定向|리타기팅됨
REVIEW|確認|Review|检查|檢查|확인
RIBBON|リボン|Ribbon|丝带|緞帶|리본
RIM|Rim|Rim|Rim|Rim|Rim
RIMSHADE|RimShade|RimShade|RimShade|RimShade|RimShade
ROLLBACK|ロールバック|Rollback|回滚|回滾|롤백
ROOT|起点|Root|根节点|根節點|루트
ROOTS|起点|Roots|根节点|根節點|루트
ROUNDTRIP|再読込|Round trip|往返|往返|재가져오기
RULE|ルール|Rule|规则|規則|규칙
RULES|ルール|Rules|规则|規則|규칙
RUNTIME|ランタイム|Runtime|运行时|執行階段|런타임
SAMPLE|サンプル|Sample|样本|樣本|샘플
SCALE|スケール|Scale|缩放|縮放|스케일
SCALED|反映済み|Scaled|已缩放|已縮放|스케일 적용됨
SCAN|スキャン|Scan|扫描|掃描|스캔
SCHEMA|スキーマ|Schema|架构|架構|스키마
SCRIPT|スクリプト|Script|脚本|指令碼|스크립트
SECOND|第2|Second|第二|第二|두 번째
SELECTED|選択済み|Selected|已选择|已選擇|선택됨
SELECTION|選択|Selection|选择|選擇|선택
SELF|自身|Self|自身|自身|자기
SETTING|設定|Setting|设置|設定|설정
SETTINGS|設定|Settings|设置|設定|설정
SHADE|影|Shade|阴影|陰影|그림자
SHADING|陰影|Shading|阴影|陰影|셰이딩
SHADOW|影|Shadow|阴影|陰影|그림자
SHAPE|形状|Shape|形状|形狀|형태
SHAPES|形状|Shapes|形状|形狀|형태
SHARED|共有|Shared|共享|共享|공유
SHIFTED|移動済み|Shifted|已偏移|已偏移|이동됨
SHORT|短い|Short|过短|過短|짧음
SIDE|側|Side|侧|側|측면
SIZE|サイズ|Size|大小|大小|크기
SKIN|スキン|Skin|蒙皮|蒙皮|스킨
SKIPPED|省略|Skipped|已跳过|已略過|건너뜀
SKIRT|スカート|Skirt|裙子|裙子|치마
SLOTS|スロット|Slots|槽位|槽位|슬롯
SNAPSHOT|スナップショット|Snapshot|快照|快照|스냅샷
SOFT|ソフト|Soft|柔和|柔和|부드러움
SOURCE|元|Source|来源|來源|원본
SPECIAL|特殊|Special|特殊|特殊|특수
SPRING|SpringBone|SpringBone|SpringBone|SpringBone|SpringBone
SPRINGBONE|SpringBone|SpringBone|SpringBone|SpringBone|SpringBone
STABLE|安定|Stable|稳定|穩定|안정
STAGES|段階|Stages|阶段|階段|단계
STATE|状態|State|状态|狀態|상태
STATIC|静的|Static|静态|靜態|정적
STRUCTURE|構造|Structure|结构|結構|구조
SUBMESH|サブメッシュ|Submesh|子网格|子網格|서브메시
SUMMARY|概要|Summary|摘要|摘要|요약
SUPPORT|対応|Support|支持|支援|지원
SUPPRESSED|抑制済み|Suppressed|已抑制|已抑制|억제됨
SYNTHESIZED|生成済み|Synthesized|已合成|已合成|합성됨
TAIL|尻尾|Tail|尾部|尾部|꼬리
TANGENT|接線|Tangent|切线|切線|탄젠트
TANGENTS|接線|Tangents|切线|切線|탄젠트
TARGET|目標|Target|目标|目標|대상
TARGETS|目標|Targets|目标|目標|대상
TEXTURE|テクスチャ|Texture|纹理|紋理|텍스처
TEXTURES|テクスチャ|Textures|纹理|紋理|텍스처
THIGH|太もも|Thigh|大腿|大腿|허벅지
TIGHT|密着|Tight|紧密|緊密|밀착
TOO|過剰|Too|过于|過於|과도
TOPOLOGY|トポロジー|Topology|拓扑|拓撲|토폴로지
TRANSFORM|Transform|Transform|变换|變換|Transform
UNASSIGNED|未割り当て|Unassigned|未分配|未分配|미할당
UNAVAILABLE|利用不可|Unavailable|不可用|不可用|사용 불가
UNCHANGED|変更なし|Unchanged|未更改|未變更|변경 없음
UNIQUE|一意|Unique|唯一|唯一|고유
UNIVRM|UniVRM|UniVRM|UniVRM|UniVRM|UniVRM
UNREADABLE|読み取り不可|Unreadable|不可读|無法讀取|읽을 수 없음
UNRESOLVED|未解決|Unresolved|未解决|未解決|미해결
UNSUPPORTED|非対応|Unsupported|不支持|不支援|지원되지 않음
UNUSED|未使用|Unused|未使用|未使用|미사용
UNVERIFIED|未検証|Unverified|未验证|未驗證|미검증
UPDATE|更新|Update|更新|更新|업데이트
USED|使用済み|Used|已使用|已使用|사용됨
VALID|有効|Valid|有效|有效|유효
VALIDATION|検証|Validation|验证|驗證|검증
VALUE|値|Value|值|值|값
VALUES|値|Values|值|值|값
VERIFIED|確認済み|Verified|已验证|已驗證|확인됨
VERTEX|頂点|Vertex|顶点|頂點|정점
VIEW|表示|View|视图|檢視|보기
WAIST|腰|Waist|腰部|腰部|허리
WEIGHT|ウェイト|Weight|权重|權重|가중치
WEIGHTED|ウェイトあり|Weighted|已加权|已加權|가중됨
WEIGHTS|ウェイト|Weights|权重|權重|가중치
WHOLE|全体|Whole|整体|整體|전체
WILL|予定|Will|将|將|예정
WINDOW|ウィンドウ|Window|窗口|視窗|창
WOULD|可能|Would|可能|可能|가능
WRITTEN|書き込み済み|Written|已写入|已寫入|기록됨
ZERO|ゼロ|Zero|零|零|영
100MB|100MB|100 MB|100MB|100MB|100MB
AAO|AAO|Avatar Optimizer|AAO|AAO|AAO
AO|AO|AO|AO|AO|AO
FX|FX|FX|FX|FX|FX
GLB|GLB|GLB|GLB|GLB|GLB
HDR|HDR|HDR|HDR|HDR|HDR
PC|PC|PC|PC|PC|PC
RGB|RGB|RGB|RGB|RGB|RGB
TPOSE|Tポーズ|T-pose|T姿势|T 姿勢|T 포즈
URL|URL|URL|URL|URL|URL
UV|UV|UV|UV|UV|UV
VRC|VRC|VRC|VRC|VRC|VRC
VRM|VRM|VRM|VRM|VRM|VRM
VRM0|VRM0.x|VRM 0.x|VRM 0.x|VRM 0.x|VRM 0.x
VRM1|VRM1.0|VRM 1.0|VRM 1.0|VRM 1.0|VRM 1.0
";
        private static readonly Dictionary<string, string[]> FindingTerms = BuildFindingTerms();

        static Localizer()
        {
            Register(BuildFindingCoverage());
        }

        private static Dictionary<string, string[]> BuildFindingTerms()
        {
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var line in FindingTermInventory.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('|');
                if (fields.Length == 6) result[fields[0]] = new[] { fields[1], fields[2], fields[3], fields[4], fields[5] };
            }
            return result;
        }

        private static Dictionary<string, string[]> BuildFindingCoverage()
        {
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var code in FindingCodeInventory.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var key = "finding." + code;
                if (Table.ContainsKey(key)) continue;
                result[key] = new[]
                {
                    FindingTitle(code, 0), FindingTitle(code, 1), FindingTitle(code, 2),
                    FindingTitle(code, 3), FindingTitle(code, 4)
                };
            }
            return result;
        }

        private static string FindingTitle(string code, int language)
        {
            if (code == "EXPRESSION_ASSIGNED_FX")
                return language switch
                {
                    0 => "FX表情を反映",
                    1 => "FX expression applied",
                    2 => "已应用 FX 表情",
                    3 => "已套用 FX 表情",
                    _ => "FX 표정 적용"
                };

            var translated = new List<string>();
            foreach (var token in code.Split('_'))
            {
                if (FindingTerms.TryGetValue(token, out var terms)) translated.Add(terms[language]);
                else if (language == 1 && token.Length > 0)
                    translated.Add(char.ToUpperInvariant(token[0]) + token.Substring(1).ToLowerInvariant());
                else translated.Add(token);
            }
            return string.Join(language == 1 || language == 4 ? " " : "", translated.ToArray());
        }

        internal static IEnumerable<KeyValuePair<string, string[]>> AllEntries()
        {
            foreach (var entry in Table) yield return entry;
            if (extraTables == null) yield break;
            foreach (var table in extraTables) foreach (var entry in table) yield return entry;
        }
        private static bool TryLookup(string key, out string[] translations)
        {
            if (Table.TryGetValue(key, out translations)) return true;
            if (extraTables != null) foreach (var table in extraTables) if (table.TryGetValue(key, out translations)) return true;
            translations = null;
            return false;
        }
        public static string Get(string key)
        {
            if (!TryLookup(key, out var translations))
                return key;
            if (translations.Length > LanguageIndex)
                return translations[LanguageIndex];
            return translations.Length > 1 ? translations[1] : translations[0];
        }
        // Returns the raw [ja, en, zh-Hans, zh-Hant, ko] array for a key by searching Table and every
        // registered extraTable (partial files register via Register()). Callers must not mutate the
        // result; the command palette clones it. Direct Table[] access misses keys that live only in
        // extraTables.
        public static string[] GetTranslations(string key) =>
            TryLookup(key, out var translations) ? translations : null;
        public static string Format(string key, params object[] args) => string.Format(Get(key), args);
        public static string Finding(string code, string original)
        {
            var key = "finding." + code;
            return TryLookup(key, out _) ? Get(key) : original;
        }

        // MAT-01 diagnostics are appended here so the main Table stays untouched.
        private static readonly Dictionary<string, string[]> Mat01Table = Register(
            new Dictionary<string, string[]>
            {
                { "finding.MTOON_RENDER_QUEUE_COMPRESSED", new[] {
                    "半透明の描画順を10段へ詰めました",
                    "Transparent draw order was compressed to ten levels",
                    "已将半透明绘制顺序压缩为十级",
                    "已將半透明繪製順序壓縮為十級",
                    "반투명 그리기 순서를 10단계로 압축했습니다" } },
                { "finding.LILTOON_MATCAP_WEAK_SUPPRESSED", new[] {
                    "実効寄与のほぼないMatCap出力を省略しました",
                    "MatCap output with almost no effective contribution was omitted",
                    "已省略几乎没有实际贡献的 MatCap 输出",
                    "已省略幾乎沒有實際貢獻的 MatCap 輸出",
                    "실효 기여가 거의 없는 MatCap 출력을 생략했습니다" } },
            });
    }
}
