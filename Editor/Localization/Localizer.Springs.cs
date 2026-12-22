using System.Collections.Generic;

namespace AvatarTransmute
{
    public static partial class Localizer
    {
        // Spring conversion diagnostics that do not belong to the material tables.
        private static readonly Dictionary<string, string[]> SpringsTable = Register(
            new Dictionary<string, string[]>
            {
                { "finding.SPRING_PLANE_FALLBACK_SCALE_MISMATCH", new[] {
                    "平面コライダーの代替球がUniVRMの版によってずれます",
                    "Plane collider fallback sphere differs between UniVRM versions",
                    "平面碰撞体的替代球会因 UniVRM 版本而偏移", "平面碰撞體的替代球會因 UniVRM 版本而偏移", "평면 콜라이더 대체 구가 UniVRM 버전에 따라 어긋납니다" } },
                { "finding.VRM0_SPEC_CHAIN_FIT", new[] {
                    "VRM 0.x揺れ物を同定",
                    "VRM 0.x spring fitted",
                    "已拟合 VRM 0.x 摇晃物", "已擬合 VRM 0.x 搖晃物", "VRM 0.x 흔들림을 식별" } },
                { "finding.VRM0_SPEC_QA", new[] {
                    "VRM 0.xで揺れを十分に再現できません",
                    "VRM 0.x cannot fully reproduce this spring",
                    "VRM 0.x 无法充分再现此摇晃", "VRM 0.x 無法充分重現此搖晃", "VRM 0.x에서 흔들림을 충분히 재현할 수 없습니다" } },
                { "finding.VRM0_SPEC_SUMMARY", new[] {
                    "VRM 0.x揺れ物変換の概要",
                    "VRM 0.x spring conversion summary",
                    "VRM 0.x 摇晃物转换概要", "VRM 0.x 搖晃物轉換概要", "VRM 0.x 흔들림 변환 요약" } },
                { "finding.VRM1_SPEC_CHAIN_FIT", new[] {
                    "VRM 1.0揺れ物をJointごとに同定",
                    "VRM 1.0 spring fitted per joint",
                    "已按关节拟合 VRM 1.0 摇晃物", "已按關節擬合 VRM 1.0 搖晃物", "VRM 1.0 흔들림을 조인트별로 식별" } },
                { "finding.VRM1_SPEC_QA", new[] {
                    "VRM 1.0で揺れを十分に再現できません",
                    "VRM 1.0 cannot fully reproduce this spring",
                    "VRM 1.0 无法充分再现此摇晃", "VRM 1.0 無法充分重現此搖晃", "VRM 1.0에서 흔들림을 충분히 재현할 수 없습니다" } },
                { "finding.VRM1_SPEC_SUMMARY", new[] {
                    "VRM 1.0揺れ物変換の概要",
                    "VRM 1.0 spring conversion summary",
                    "VRM 1.0 摇晃物转换概要", "VRM 1.0 搖晃物轉換概要", "VRM 1.0 흔들림 변환 요약" } },
                { "finding.VRM1_SPEC_LOCOMOTION_GUARD", new[] {
                    "歩行・ジャンプ時の揺れ物貫通・捲れを防ぐ補正を適用しました",
                    "Applied a locomotion guard to prevent spring penetration and roll-up while walking and jumping",
                    "已应用行走与跳跃时的摇晃物防穿透、防翻卷保护校正", "已套用行走與跳躍時的搖晃物防穿透、防翻捲保護校正", "걸음·점프 시 흔들림 관통과 말림을 막는 보정을 적용했습니다" } },
                { "finding.VRM1_ULTRA_CAPTURED", new[] {
                    "Ultraモードで実機PhysBoneを採取（VRM 1.0）",
                    "Real PhysBone captured for Ultra mode (VRM 1.0)",
                    "已在 Ultra 模式中采集真实 PhysBone（VRM 1.0）", "已在 Ultra 模式中採集真實 PhysBone（VRM 1.0）", "Ultra 모드에서 실제 PhysBone을 측정 (VRM 1.0)" } },
                { "finding.VRM1_ULTRA_CAPTURE_FAILED", new[] {
                    "Ultraモードの実機採取に失敗しました（VRM 1.0）",
                    "Ultra mode capture failed (VRM 1.0)",
                    "Ultra 模式的真实采集失败（VRM 1.0）", "Ultra 模式的真實採集失敗（VRM 1.0）", "Ultra 모드 실측에 실패했습니다 (VRM 1.0)" } },
                { "finding.VRM1_ULTRA_SUMMARY", new[] {
                    "Ultraモードの概要（VRM 1.0）",
                    "Ultra mode summary (VRM 1.0)",
                    "Ultra 模式概要（VRM 1.0）", "Ultra 模式概要（VRM 1.0）", "Ultra 모드 요약 (VRM 1.0)" } },
                { "finding.VRM1_ULTRA_FALLBACK", new[] {
                    "一部の揺れ物は実機採取なしで同定しました（VRM 1.0）",
                    "Some springs were fitted without a real capture (VRM 1.0)",
                    "部分摇晃物未经真实采集而拟合（VRM 1.0）", "部分搖晃物未經真實採集而擬合（VRM 1.0）", "일부 흔들림은 실측 없이 식별했습니다 (VRM 1.0)" } },
                { "finding.VRM0_ULTRA_CAPTURED", new[] {
                    "Ultraモードで実機PhysBoneを採取",
                    "Real PhysBone captured for Ultra mode",
                    "已在 Ultra 模式中采集真实 PhysBone", "已在 Ultra 模式中採集真實 PhysBone", "Ultra 모드에서 실제 PhysBone을 측정" } },
                { "finding.VRM0_ULTRA_CAPTURE_FAILED", new[] {
                    "Ultraモードの実機採取に失敗しました",
                    "Ultra mode capture failed",
                    "Ultra 模式的真实采集失败", "Ultra 模式的真實採集失敗", "Ultra 모드 실측에 실패했습니다" } },
                { "finding.VRM0_ULTRA_SUMMARY", new[] {
                    "Ultraモードの概要",
                    "Ultra mode summary",
                    "Ultra 模式概要", "Ultra 模式概要", "Ultra 모드 요약" } },
                { "finding.VRM0_ULTRA_FALLBACK", new[] {
                    "一部の揺れ物は実機採取なしで同定しました",
                    "Some springs were fitted without a real capture",
                    "部分摇晃物未经真实采集而拟合", "部分搖晃物未經真實採集而擬合", "일부 흔들림은 실측 없이 식별했습니다" } },
                { "finding.VRM0_SPEC_VIRTUAL_LIMIT", new[] {
                    "角度制限用の仮想コライダーを追加",
                    "Virtual limit collider added",
                    "已添加角度限制用虚拟碰撞体", "已新增角度限制用虛擬碰撞體", "각도 제한용 가상 콜라이더 추가" } },
                { "finding.VRM0_LIMIT_CAGE", new[] {
                    "角度制限を巨大球ケージで再現",
                    "Angle limit reproduced with a giant-sphere cage",
                    "已用巨型球笼再现角度限制", "已用巨型球籠重現角度限制", "거대 구 케이지로 각도 제한 재현" } },
                { "finding.VRM0_LIMIT_CAGE_NOT_NEEDED", new[] {
                    "角度制限ケージは不要でした",
                    "No angle-limit cage was needed",
                    "无需角度限制球笼", "無需角度限制球籠", "각도 제한 케이지가 필요하지 않았습니다" } },
                { "finding.VRM0_LIMIT_CAGE_SUMMARY", new[] {
                    "角度制限ケージの概要",
                    "Angle-limit cage summary",
                    "角度限制球笼概要", "角度限制球籠概要", "각도 제한 케이지 요약" } },
                { "finding.VRM0_SPEC_COLLIDER_BUDGET", new[] {
                    "コライダー球の数が多すぎます",
                    "Too many collider spheres",
                    "碰撞球数量过多", "碰撞球數量過多", "콜라이더 구가 너무 많습니다" } },
                { "finding.COLLIDER_ORIGIN_SUMMARY", new[] {
                    "コライダー割当の出所",
                    "Collider assignment origins",
                    "碰撞体分配来源", "碰撞體分配來源", "콜라이더 할당 출처" } },
                { "finding.COLLIDER_GLOBAL_ADDED", new[] {
                    "同一アバターのGlobal Colliderを追加しました",
                    "Same-avatar global colliders were added",
                    "已添加同一虚拟形象内的全局碰撞体", "已新增同一虛擬形象內的全局碰撞體", "같은 아바타의 전역 콜라이더를 추가했습니다" } },
                { "finding.COLLIDER_GLOBAL_DISABLED", new[] {
                    "Global Colliderの自動追加を無効にしました",
                    "Global collider auto-assignment was disabled",
                    "已禁用全局碰撞体的自动分配", "已停用全局碰撞體的自動分配", "전역 콜라이더 자동 할당을 비활성화했습니다" } },
                { "finding.COLLIDER_GLOBAL_FILTERED", new[] {
                    "Global Colliderを許可条件で除外しました",
                    "Global colliders were filtered by permission",
                    "全局碰撞体已按许可条件排除", "全局碰撞體已依授權條件排除", "전역 콜라이더를 허용 조건으로 제외했습니다" } },
                { "finding.COLLIDER_AUTO_ASSIGNED", new[] {
                    "自動生成コライダーを割り当てました",
                    "Generated colliders were assigned",
                    "已分配自动生成的碰撞体", "已分配自動產生的碰撞體", "자동 생성 콜라이더를 할당했습니다" } },
                { "finding.COLLIDER_INSIDE_RADIUS_SCALED", new[] {
                    "Insideコライダーの半径にスケールを反映しました",
                    "Node scale was applied to the inside collider radius",
                    "已将节点缩放应用于内部碰撞体半径", "已將節點縮放套用於內部碰撞體半徑", "노드 스케일을 내부 콜라이더 반경에 적용했습니다" } },
                { "finding.COLLIDER_INSIDE_CAPSULE_DEGENERATE", new[] {
                    "軸長ゼロのInside CapsuleをInside Sphereとして出力しました",
                    "A zero-axis inside capsule was exported as an inside sphere",
                    "已将零轴内部胶囊导出为内部球体", "已將零軸內部膠囊匯出為內部球體", "축 길이가 0인 내부 캡슐을 내부 구로 내보냈습니다" } },
                { "finding.SPRING_SELF_COLLIDER_RETAINED", new[] {
                    "自己追従する明示コライダーを保持しました",
                    "A self-following explicit collider was retained",
                    "已保留自我跟随的显式碰撞体", "已保留自我跟隨的顯式碰撞體", "스스로를 추종하는 명시적 콜라이더를 유지했습니다" } },
                { "finding.SPRING_NO_TAIL_ADO_MARKER", new[] {
                    "末端のないPhysBoneがあります（ADO適用済みアバター）",
                    "A PhysBone has no tail on an ADO-applied avatar",
                    "此虚拟形象已应用 ADO，存在没有末端的 PhysBone",
                    "此虛擬形象已套用 ADO，存在沒有末端的 PhysBone",
                    "ADO가 적용된 아바타에 끝이 없는 PhysBone이 있습니다" } },
                { "finding.SOURCE_BODY_COLLIDERS_AUTO_SKIPPED", new[] {
                    "許可条件により身体コライダーの自動追加を省略しました",
                    "Body collider auto-assignment was skipped by permission",
                    "因许可条件跳过了身体碰撞体的自动分配", "因授權條件略過了身體碰撞體的自動分配", "허용 조건으로 인해 신체 콜라이더 자동 할당을 건너뛰었습니다" } },
            });
    }
}
