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
                { "finding.SPRING_RESPONSE_FIT", new[] {
                    "揺れ物応答フィットの比較",
                    "Spring response-fit comparison",
                    "Spring 响应拟合比较", "Spring 回應擬合比較", "Spring 응답 피팅 비교" } },
                { "finding.SPRING_RESPONSE_FIT_EXPERIMENTAL_DISABLED", new[] {
                    "揺れ物応答フィットの実験的採用は現在無効です",
                    "Experimental spring response-fit adoption is currently disabled",
                    "Spring 响应拟合的实验性采用当前已禁用", "Spring 回應擬合的實驗性採用目前停用", "Spring 응답 피팅의 실험적 적용은 현재 비활성화되어 있습니다" } },
                { "finding.SPRING_RESPONSE_FIT_VRM0_UNSUPPORTED", new[] {
                    "VRM 0.xは応答フィットの対象外",
                    "VRM 0.x is not supported by response fitting",
                    "响应拟合不支持 VRM 0.x", "回應擬合不支援 VRM 0.x", "응답 피팅은 VRM 0.x를 지원하지 않습니다" } },
                { "finding.SPRING_RESPONSE_FIT_SIDECAR_REJECTED", new[] {
                    "出力パス拒否により応答フィットをLegacyへ戻しました",
                    "Response fitting fell back to Legacy because the report path was rejected",
                    "因报告路径被拒绝，响应拟合已回退到 Legacy", "因報告路徑被拒絕，回應擬合已回退到 Legacy", "보고서 경로가 거부되어 응답 피팅이 Legacy로 되돌아갔습니다" } },
                { "message.SPRING_RESPONSE_FIT_CHAIN", new[] {
                    "Legacy s/d/g={0} / {1} / {2}, center={3}; 最良候補 s/d/g={4} / {5} / {6}, center={7}; root_trans E={8} -> {9}, parent_rot E={10} -> {11}; 照会={12}; 判定={13}。",
                    "Legacy s/d/g={0} / {1} / {2}, center={3}; best candidate s/d/g={4} / {5} / {6}, center={7}; root_trans E={8} -> {9}, parent_rot E={10} -> {11}; lookup={12}; decision={13}.",
                    "Legacy s/d/g={0} / {1} / {2}, center={3}; 最佳候选 s/d/g={4} / {5} / {6}, center={7}; root_trans E={8} -> {9}, parent_rot E={10} -> {11}; 查询={12}; 判定={13}。", "Legacy s/d/g={0} / {1} / {2}, center={3}; 最佳候選 s/d/g={4} / {5} / {6}, center={7}; root_trans E={8} -> {9}, parent_rot E={10} -> {11}; 查詢={12}; 判定={13}。", "Legacy s/d/g={0} / {1} / {2}, center={3}; 최적 후보 s/d/g={4} / {5} / {6}, center={7}; root_trans E={8} -> {9}, parent_rot E={10} -> {11}; 조회={12}; 판정={13}." } },
                { "message.SPRING_RESPONSE_FIT_VRM0_UNSUPPORTED", new[] {
                    "VRM 0.xは対象外です。従来のLegacy出力を保持しました。",
                    "VRM 0.x is outside this feature; the existing Legacy output was kept.",
                    "VRM 0.x 不在此功能范围内，已保留现有 Legacy 输出。", "VRM 0.x 不在此功能範圍內，已保留現有 Legacy 輸出。", "VRM 0.x는 이 기능 범위 밖이며 기존 Legacy 출력을 유지했습니다." } },
                { "message.SPRING_RESPONSE_FIT_SIDECAR_REJECTED", new[] {
                    "応答フィットの比較レポート先が無効または拒否されたパスです。実験値を適用せずLegacy出力を保持しました。",
                    "The response-fit report path is invalid or rejected. Experimental values were not applied; Legacy output was kept.",
                    "响应拟合报告路径无效或被拒绝。未应用实验值，已保留 Legacy 输出。", "回應擬合報告路徑無效或被拒絕。未套用實驗值，已保留 Legacy 輸出。", "응답 피팅 보고서 경로가 잘못되었거나 거부되었습니다. 실험 값을 적용하지 않고 Legacy 출력을 유지했습니다." } },
                { "message.SPRING_RESPONSE_FIT_EXPERIMENTAL_DISABLED", new[] {
                    "実験的採用は現在無効（{0}: {1}）。比較結果を記録し、揺れ物の出力は Legacy と同一に保ちました。",
                    "Experimental adoption is currently disabled ({0}: {1}). Comparison results were recorded and spring output remained identical to Legacy.",
                    "实验性采用当前已禁用（{0}：{1}）。已记录比较结果，摆动输出保持与 Legacy 一致。", "實驗性採用目前停用（{0}：{1}）。已記錄比較結果，擺動輸出保持與 Legacy 一致。", "실험적 적용은 현재 비활성화되어 있습니다 ({0}: {1}). 비교 결과를 기록하고 흔들림 출력은 Legacy와 동일하게 유지했습니다." } },
                { "springFit.lookup.DirectMeasurement", new[] { "直接実測", "Direct measurement", "直接测量", "直接量測", "직접 측정" } },
                { "springFit.lookup.InRangeInterpolation", new[] { "較正範囲内補間", "In-range interpolation", "校准范围内插值", "校準範圍內插值", "교정 범위 내 보간" } },
                { "springFit.lookup.Uncalibrated", new[] { "未較正", "Uncalibrated", "未校准", "未校準", "미교정" } },
                { "springFit.lookup.NotQueried", new[] { "未照会", "Not queried", "未查询", "未查詢", "조회 안 함" } },
                { "springFit.decision.compare", new[] { "比較のみ・出力はLegacy", "Comparison only; output remains Legacy", "仅比较；输出保持 Legacy", "僅比較；輸出保持 Legacy", "비교만; 출력은 Legacy 유지" } },
                { "springFit.decision.compareFallback", new[] { "比較のみ・出力はLegacy / 理由: {0}", "Comparison only; output remains Legacy / reason: {0}", "仅比较；输出保持 Legacy / 原因: {0}", "僅比較；輸出保持 Legacy / 原因: {0}", "비교만; 출력은 Legacy 유지 / 사유: {0}" } },
                { "springFit.decision.applied", new[] { "実験値を適用し後処理後も採用", "Experimental values applied and retained after post-processing", "已应用实验值并通过后处理复核", "已套用實驗值並通過後處理複核", "실험 값을 적용하고 후처리 후에도 유지" } },
                { "springFit.decision.reverted", new[] { "後処理後にLegacyへ差し戻し", "Reverted to Legacy after post-processing", "后处理后已回退到 Legacy", "後處理後已回退到 Legacy", "후처리 후 Legacy로 되돌림" } },
                { "springFit.decision.revertedReason", new[] { "後処理後にLegacyへ差し戻し / 理由: {0}", "Reverted to Legacy after post-processing / reason: {0}", "后处理后已回退到 Legacy / 原因: {0}", "後處理後已回退到 Legacy / 原因: {0}", "후처리 후 Legacy로 되돌림 / 사유: {0}" } },
                { "springFit.center.none", new[] { "なし（ワールド空間）", "none (world space)", "无（世界空间）", "無（世界空間）", "없음 (월드 공간)" } },
                { "springFit.center.node", new[] { "ノード {0}", "node {0}", "节点 {0}", "節點 {0}", "노드 {0}" } },
                { "springFit.reason.none", new[] { "比較のみ", "Comparison only", "仅比较", "僅比較", "비교만" } },
                { "springFit.reason.tableMissing", new[] { "較正テーブルが未指定", "Calibration table not specified", "未指定校准表", "未指定校準表", "교정 테이블이 지정되지 않음" } },
                { "springFit.reason.tablePathRejected", new[] { "較正テーブルのパスが拒否された", "Calibration table path was rejected", "校准表路径被拒绝", "校準表路徑被拒絕", "교정 테이블 경로가 거부됨" } },
                { "springFit.reason.tableReadFailed", new[] { "較正テーブルを読み込めない", "Calibration table could not be loaded", "无法读取校准表", "無法讀取校準表", "교정 테이블을 읽을 수 없음" } },
                { "springFit.reason.sdkUnavailable", new[] { "VRChat SDK版を取得できない", "VRChat SDK version is unavailable", "无法取得 VRChat SDK 版本", "無法取得 VRChat SDK 版本", "VRChat SDK 버전을 가져올 수 없음" } },
                { "springFit.reason.sdkMismatch", new[] { "SDK版が較正テーブルと一致しない", "SDK version does not match the calibration table", "SDK 版本与校准表不匹配", "SDK 版本與校準表不匹配", "SDK 버전이 교정 테이블과 일치하지 않음" } },
                { "springFit.reason.sourceMissing", new[] { "出力チェーンに対応するPhysBone設定がない", "No PhysBone settings map to the output chain", "没有与输出链对应的 PhysBone 设置", "沒有與輸出鏈對應的 PhysBone 設定", "출력 체인에 대응하는 PhysBone 설정이 없음" } },
                { "springFit.reason.nonPhysBone", new[] { "PhysBone以外の揺れ物経路", "Non-PhysBone spring source", "非 PhysBone 摆动来源", "非 PhysBone 擺動來源", "PhysBone 이외의 흔들림 경로" } },
                { "springFit.decision.experimentalLegacy", new[] { "Legacyを維持 / 理由: {0}", "Legacy kept / reason: {0}", "保持 Legacy / 原因: {0}", "保持 Legacy / 原因: {0}", "Legacy 유지 / 사유: {0}" } },
                { "springFit.reason.gravityOverridden", new[] { "起点ごとの重力無効化・上書きが指定されている", "A per-root gravity suppression or override is set", "已指定按起点的重力禁用或覆盖", "已指定按起點的重力停用或覆寫", "루트별 중력 비활성화 또는 재정의가 지정됨" } },
                { "springFit.reason.repeatUnmeasured", new[] { "再生ばらつき（反復誤差）が未測定のため未判定", "Undetermined: the repeat error is not measured", "未判定：未测量重复误差", "未判定：未測量重複誤差", "미판정: 반복 오차가 측정되지 않음" } },
                { "springFit.reason.multipleSources", new[] { "複数PhysBone設定が1チェーンに含まれる", "One chain contains multiple PhysBone sources", "一条链包含多个 PhysBone 来源", "一條鏈包含多個 PhysBone 來源", "하나의 체인에 여러 PhysBone 설정이 포함됨" } },
                { "springFit.reason.curvesVary", new[] { "力学カーブがチェーン内で一定でない", "Physics curves are not constant across the chain", "物理曲线在链内不是常量", "物理曲線在鏈內不是常數", "물리 커브가 체인 내에서 일정하지 않음" } },
                { "springFit.reason.settingsOutOfRange", new[] { "PhysBone設定値が対応範囲外", "PhysBone settings are outside supported ranges", "PhysBone 设置超出支持范围", "PhysBone 設定超出支援範圍", "PhysBone 설정이 지원 범위를 벗어남" } },
                { "springFit.reason.immobileMissing", new[] { "Immobile Typeを取得できない", "Immobile Type is unavailable", "无法取得 Immobile Type", "無法取得 Immobile Type", "Immobile Type을 가져올 수 없음" } },
                { "springFit.reason.versionUncalibrated", new[] { "PhysBone版が未較正", "PhysBone version is uncalibrated", "PhysBone 版本未校准", "PhysBone 版本未校準", "PhysBone 버전이 교정되지 않음" } },
                { "springFit.reason.integrationUncalibrated", new[] { "Integrationが未較正", "Integration is uncalibrated", "Integration 未校准", "Integration 未校準", "Integration이 교정되지 않음" } },
                { "springFit.reason.immobileUncalibrated", new[] { "Immobile Typeが未較正", "Immobile Type is uncalibrated", "Immobile Type 未校准", "Immobile Type 未校準", "Immobile Type이 교정되지 않음" } },
                { "springFit.reason.timeStepUncalibrated", new[] { "更新間隔が未較正", "Time step is uncalibrated", "更新间隔未校准", "更新間隔未校準", "갱신 간격이 교정되지 않음" } },
                { "springFit.reason.branching", new[] { "分岐トポロジーは未対応", "Branching topology is unsupported", "不支持分支拓扑", "不支援分支拓撲", "분기 토폴로지는 지원되지 않음" } },
                { "springFit.reason.virtualEndpoint", new[] { "仮想末端を含むチェーンは未対応", "Chains with virtual endpoints are unsupported", "不支持包含虚拟末端的链", "不支援包含虛擬末端的鏈", "가상 끝점을 포함한 체인은 지원되지 않음" } },
                { "springFit.reason.topology", new[] { "出力ノード階層が適合モデルに未対応", "Output node topology is unsupported by the fit model", "输出节点拓扑不受拟合模型支持", "輸出節點拓撲不受擬合模型支援", "출력 노드 토폴로지가 피팅 모델에서 지원되지 않음" } },
                { "springFit.reason.segmentLength", new[] { "節長がゼロ近傍または不正", "A segment length is near zero or invalid", "节长接近零或无效", "節長接近零或無效", "절 길이가 0에 가깝거나 잘못됨" } },
                { "springFit.reason.scale", new[] { "実効スケールが不定または不正", "Effective scale is indeterminate or invalid", "有效缩放不确定或无效", "有效縮放不確定或無效", "유효 스케일이 불확정 또는 잘못됨" } },
                { "springFit.reason.queryUncalibrated", new[] { "設定キーが較正テーブルにない", "Settings key is not calibrated", "设置键未校准", "設定鍵未校準", "설정 키가 교정 테이블에 없음" } },
                { "springFit.reason.measurementRejected", new[] { "対応する実測点が採用されていない", "The matching measurement was not adopted", "对应的测量点未被采用", "對應的量測點未被採用", "대응하는 측정점이 채택되지 않음" } },
                { "springFit.reason.lowConfidence", new[] { "較正信頼度がMedium未満", "Calibration confidence is below Medium", "校准置信度低于 Medium", "校準置信度低於 Medium", "교정 신뢰도가 Medium 미만" } },
                { "springFit.reason.fitFailed", new[] { "安定・有効な適合候補がない", "No stable, valid fit candidate", "没有稳定且有效的拟合候选", "沒有穩定且有效的擬合候選", "안정적이고 유효한 피팅 후보가 없음" } },
                { "springFit.reason.noImprovement", new[] { "Legacyより誤差が十分に改善しない", "Error does not improve enough over Legacy", "误差相较 Legacy 未充分改善", "誤差相較 Legacy 未充分改善", "Legacy보다 오차가 충분히 개선되지 않음" } },
                { "springFit.reason.limitCollision", new[] { "limitまたはColliderを適合モデルが評価できない", "The fit model cannot evaluate limits or colliders", "拟合模型无法评估 limit 或 Collider", "擬合模型無法評估 limit 或 Collider", "피팅 모델이 limit 또는 Collider를 평가할 수 없음" } },
                { "springFit.reason.postProcess", new[] { "後処理後の再評価が閾値を外れたためLegacyへ差し戻した", "Post-process re-evaluation exceeded the threshold; reverted to Legacy", "后处理重新评估超出阈值，已回退到 Legacy", "後處理重新評估超出閾值，已回退到 Legacy", "후처리 재평가가 임계값을 벗어나 Legacy로 되돌렸습니다" } },
                { "springFit.reason.fixed", new[] { "既存のLegacy固定判定で出力対象外", "Omitted by the existing Legacy fixed-chain policy", "按现有 Legacy 固定链策略省略", "按現有 Legacy 固定鏈策略省略", "기존 Legacy 고정 체인 정책으로 제외됨" } },
                { "springFit.reason.conversionDisabled", new[] { "PhysBone変換が無効", "PhysBone conversion is disabled", "PhysBone 转换已禁用", "PhysBone 轉換已停用", "PhysBone 변환이 비활성화됨" } },
                { "springFit.reason.experimentalDisabled", new[] {
                    "実験的採用は現在無効（SDK実測目標と後処理後再判定の整備待ち）",
                    "Experimental adoption is currently disabled (awaiting measured SDK targets and end-to-end post-process re-evaluation)",
                    "实验性采用当前已禁用（等待实测 SDK 目标与后处理全链路复核完成）", "實驗性採用目前停用（等待實測 SDK 目標與後處理全鏈路複核完成）", "실험적 적용은 현재 비활성화되어 있습니다 (실측 SDK 목표와 후처리 전 구간 재검증 대기 중)" } },
                { "springFit.reason.dynamicBone", new[] { "Dynamic BoneなどPhysBone以外の経路", "Dynamic Bone or another non-PhysBone path", "Dynamic Bone 等非 PhysBone 路径", "Dynamic Bone 等非 PhysBone 路徑", "Dynamic Bone 등 PhysBone 이외의 경로" } },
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
                { "finding.SOURCE_BODY_COLLIDERS_AUTO_SKIPPED", new[] {
                    "許可条件により身体コライダーの自動追加を省略しました",
                    "Body collider auto-assignment was skipped by permission",
                    "因许可条件跳过了身体碰撞体的自动分配", "因授權條件略過了身體碰撞體的自動分配", "허용 조건으로 인해 신체 콜라이더 자동 할당을 건너뛰었습니다" } },
            });
    }
}
