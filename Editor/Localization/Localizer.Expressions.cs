using System.Collections.Generic;

namespace AvatarTransmute
{
    public static partial class Localizer
    {
        private static readonly Dictionary<string, string[]> ExpressionsTable = Register(
            new Dictionary<string, string[]>
            {
                { "ui.next.exp_custom_title", new[] {
                    "VRChat カスタム表情",
                    "VRChat custom expressions",
                    "VRChat 自定义表情", "VRChat 自訂表情", "VRChat 사용자 지정 표정" } },
                { "ui.next.exp_custom_desc", new[] {
                    "Expression Menu と FX を、NDMF 処理後の書き出しコピー上で Animator として実際に動かし、メニュー操作で変化する BlendShape を VRM のカスタム表情として出力します。BlendShape 以外の変化は診断に表示します。無効にした項目は出力しません。",
                    "Runs the Expression Menu and FX Animator on the NDMF-processed export copy, then exports the BlendShape changes produced by each menu operation as VRM custom expressions. Non-BlendShape changes are reported as diagnostics. Disabled items are not exported.",
                    "在 NDMF 处理后的导出副本上实际运行 Expression Menu 和 FX Animator，并将每个菜单操作产生的 BlendShape 变化作为 VRM 自定义表情导出。非 BlendShape 的变化会显示为诊断。已禁用的项目不会导出。", "在 NDMF 處理後的匯出副本上實際執行 Expression Menu 和 FX Animator，並將每個選單操作產生的 BlendShape 變化作為 VRM 自訂表情匯出。非 BlendShape 的變化會顯示為診斷。已停用的項目不會匯出。", "NDMF 처리된 내보내기 사본에서 Expression Menu와 FX Animator를 실제로 실행하고, 각 메뉴 조작으로 발생한 BlendShape 변화를 VRM 사용자 지정 표정으로 내보냅니다. BlendShape 이외의 변화는 진단으로 표시됩니다. 비활성화된 항목은 내보내지 않습니다." } },
                { "ui.next.exp_custom_empty", new[] {
                    "変換できるカスタム表情は検出されませんでした。",
                    "No convertible custom expressions were detected.",
                    "未检测到可转换的自定义表情。", "未偵測到可轉換的自訂表情。", "변환할 수 있는 사용자 지정 표정을 찾지 못했습니다." } },
                { "ui.next.exp_custom_morphs", new[] {
                    "{0} シェイプ",
                    "{0} shapes",
                    "{0} 个形状", "{0} 個形狀", "{0}개 형태" } },
                { "ui.next.exp_custom_clip", new[] {
                    "クリップ: {0}",
                    "Clip: {0}",
                    "剪辑：{0}", "剪輯：{0}", "클립: {0}" } },
                { "ui.next.exp_custom_source_states", new[] {
                    "FX: {0}",
                    "FX: {0}",
                    "FX：{0}", "FX：{0}", "FX: {0}" } },
                { "ui.next.exp_custom_partial", new[] {
                    "BlendShape 部分のみ出力します。BlendShape 以外の変化は診断を確認してください。",
                    "Only the BlendShape part is exported. See the diagnostics for other changes.",
                    "仅导出 BlendShape 部分。其他变化请查看诊断。", "僅匯出 BlendShape 部分。其他變化請查看診斷。", "BlendShape 부분만 내보냅니다. 그 외 변화는 진단을 확인하세요." } },
                { "ui.next.exp_custom_time_varying", new[] {
                    "時間で変化するクリップのため、1つの時点のポーズのみ採用しています。",
                    "The clip changes over time, so only one sampled pose is used.",
                    "由于剪辑随时间变化，仅采用一个时间点的姿势。", "由於剪輯隨時間變化，僅採用一個時間點的姿勢。", "시간에 따라 변하는 클립이라 한 시점의 포즈만 사용합니다." } },
                { "ui.next.exp_custom_menu", new[] {
                    "メニュー: {0}",
                    "Menu: {0}",
                    "菜单：{0}", "選單：{0}", "메뉴: {0}" } },
                { "ui.next.exp_custom_name", new[] {
                    "VRM 名: {0}",
                    "VRM name: {0}",
                    "VRM 名称：{0}", "VRM 名稱：{0}", "VRM 이름: {0}" } },
                { "ui.next.exp_custom_toggle", new[] {
                    "このカスタム表情を出力する",
                    "Export this custom expression",
                    "导出此自定义表情", "匯出此自訂表情", "이 사용자 지정 표정 내보내기" } },
                { "ui.next.exp_custom_manual", new[] {
                    "手動設定を保持しています。この項目は自動では変更しません。",
                    "A manual setting is preserved; this item is not changed automatically.",
                    "已保留手动设置；此项目不会被自动更改。", "已保留手動設定；此項目不會被自動變更。", "수동 설정이 유지되며 이 항목은 자동으로 변경되지 않습니다." } },
                { "ui.next.exp_custom_disabled", new[] {
                    "ユーザーが無効にしました",
                    "Disabled by the user",
                    "已由用户禁用", "已由使用者停用", "사용자가 비활성화함" } },
                { "ui.next.exp_custom_diag_title", new[] {
                    "カスタム表情の診断",
                    "Custom expression diagnostics",
                    "自定义表情诊断", "自訂表情診斷", "사용자 지정 표정 진단" } },
                { "ui.next.exp_custom_diag_empty", new[] {
                    "変換できない表情はありません。",
                    "No expressions failed conversion.",
                    "没有转换失败的表情。", "沒有轉換失敗的表情。", "변환에 실패한 표정이 없습니다." } },
                { "ui.next.exp_custom_source", new[] {
                    "VRChat Expression Menu / FX",
                    "VRChat Expression Menu / FX",
                    "VRChat Expression Menu / FX", "VRChat Expression Menu / FX", "VRChat Expression Menu / FX" } },
                { "finding.CUSTOM_EXPRESSION_IMPORTED", new[] {
                    "VRChat カスタム表情を追加しました",
                    "VRChat custom expression added",
                    "已添加 VRChat 自定义表情", "已新增 VRChat 自訂表情", "VRChat 사용자 지정 표정을 추가했습니다" } },
                { "finding.CUSTOM_EXPRESSION_UNSUPPORTED", new[] {
                    "カスタム表情へ変換できないクリップ",
                    "Clip cannot be converted to a custom expression",
                    "剪辑无法转换为自定义表情", "剪輯無法轉換為自訂表情", "클립을 사용자 지정 표정으로 변환할 수 없음" } },
                { "finding.CUSTOM_EXPRESSION_COMPOSITE", new[] {
                    "複数レイヤーの合成が必要なため変換できません",
                    "Cannot convert because multiple layers must be combined",
                    "由于需要合成多个层，无法转换", "由於需要合成多個層，無法轉換", "여러 레이어를 합성해야 해서 변환할 수 없음" } },
                { "finding.CUSTOM_EXPRESSION_PRESET_CONFLICT", new[] {
                    "プリセット表情と名前が重複しました",
                    "Name conflicts with a preset expression",
                    "名称与预设表情冲突", "名稱與預設表情衝突", "이름이 프리셋 표정과 충돌함" } },
                { "finding.EXPRESSION_VRM0_PRESET_CONFLICT", new[] {
                    "VRM0 の予約プリセット識別子と衝突するカスタム表情名です",
                    "Custom expression name conflicts with a VRM0 reserved preset identifier",
                    "自定义表情名称与 VRM0 保留预设标识符冲突", "自訂表情名稱與 VRM0 保留預設識別碼衝突", "사용자 지정 표정 이름이 VRM0 예약 프리셋 식별자와 충돌함" } },
                { "finding.EXPRESSION_VRM0_IDENTIFIER_CONFLICT", new[] {
                    "VRM0 識別子が重複する表情があります",
                    "Multiple expressions resolve to the same VRM0 identifier",
                    "存在重复的 VRM0 表达式标识符", "存在重複的 VRM0 表情識別碼", "VRM0 식별자가 중복되는 표정이 있음" } },
                { "finding.CUSTOM_EXPRESSION_DUPLICATE_NAME", new[] {
                    "重複したカスタム表情名を変更しました",
                    "Duplicate custom expression name was changed",
                    "已更改重复的自定义表情名称", "已變更重複的自訂表情名稱", "중복된 사용자 지정 표정 이름을 변경했습니다" } },
                { "finding.CUSTOM_EXPRESSION_VRM0_RENAMED", new[] {
                    "VRM0 予約プリセット識別子と衝突するためカスタム表情の出力名を変更しました",
                    "Renamed custom expression output name to avoid VRM0 reserved preset identifier",
                    "已更改自定义表情导出名称以避免与 VRM0 保留预设标识符冲突", "已變更自訂表情匯出名稱以避免與 VRM0 保留預設識別碼衝突", "VRM0 예약 프리셋 식별자와 충돌하지 않도록 사용자 지정 표정 내보내기 이름을 변경했습니다" } },
                { "finding.PERFECT_SYNC_EMPTY_CUSTOM_CONFLICT", new[] {
                    "空のカスタム表情が Perfect Sync の同名表情を抑止しています",
                    "Empty custom expression overrides a Perfect Sync expression",
                    "空的自定义表情覆盖了同名的 Perfect Sync 表情", "空的自訂表情覆蓋了同名的 Perfect Sync 表情", "빈 사용자 지정 표정이 같은 이름의 Perfect Sync 표정을 덮어씀" } },
                { "finding.CUSTOM_EXPRESSION_MANUAL_KEPT", new[] {
                    "手動のカスタム表情設定を保持しました",
                    "Manual custom expression setting was preserved",
                    "已保留手动自定义表情设置", "已保留手動自訂表情設定", "수동 사용자 지정 표정 설정을 유지했습니다" } },
                { "finding.CUSTOM_EXPRESSION_DISABLED", new[] {
                    "ユーザーが無効にしたカスタム表情です",
                    "Custom expression disabled by the user",
                    "用户已禁用此自定义表情", "使用者已停用此自訂表情", "사용자가 비활성화한 사용자 지정 표정" } },
                { "finding.CUSTOM_EXPRESSION_GESTURE_SKIPPED", new[] {
                    "ジェスチャー由来の表情は対象外です",
                    "Gesture-driven expressions are excluded",
                    "手势驱动的表情不在处理范围内", "手勢驅動的表情不在處理範圍內", "제스처 기반 표정은 대상에서 제외됨" } },
                { "finding.CUSTOM_EXPRESSION_SCAN_FAILED", new[] {
                    "カスタム表情の解析に失敗しました",
                    "Custom expression scan failed",
                    "自定义表情分析失败", "自訂表情分析失敗", "사용자 지정 표정 분석 실패" } },
                { "finding.CUSTOM_EXPRESSION_SUMMARY", new[] {
                    "VRChat カスタム表情の変換結果",
                    "VRChat custom expression conversion result",
                    "VRChat 自定义表情转换结果", "VRChat 自訂表情轉換結果", "VRChat 사용자 지정 표정 변환 결과" } },
                { "finding.CUSTOM_EXPRESSION_NO_CONTROLLER", new[] {
                    "FX コントローラーが見つかりません",
                    "FX controller was not found",
                    "未找到 FX 控制器", "找不到 FX 控制器", "FX 컨트롤러를 찾을 수 없음" } },
                { "finding.CUSTOM_EXPRESSION_UNRESOLVED", new[] {
                    "メニュー操作から表情を解決できません",
                    "The menu operation did not resolve to an expression",
                    "无法从菜单操作解析出表情", "無法從選單操作解析出表情", "메뉴 조작에서 표정을 확인할 수 없음" } },
                { "finding.CUSTOM_EXPRESSION_NOT_EXPRESSION", new[] {
                    "表情ではなく表示切替などです",
                    "Not an expression (display toggle or similar)",
                    "不是表情（显示切换等）", "不是表情（顯示切換等）", "표정이 아님 (표시 전환 등)" } },
                { "finding.CUSTOM_EXPRESSION_PARTIAL", new[] {
                    "BlendShape 部分のみカスタム表情へ出力します",
                    "Only the BlendShape part is exported as a custom expression",
                    "仅将 BlendShape 部分导出为自定义表情", "僅將 BlendShape 部分匯出為自訂表情", "BlendShape 부분만 사용자 지정 표정으로 내보냄" } },
                { "finding.CUSTOM_EXPRESSION_UNSETTLED", new[] {
                    "Animator の遷移が時間内に安定しません",
                    "The Animator transition did not settle in time",
                    "Animator 过渡未在限定时间内稳定", "Animator 過渡未在限定時間內穩定", "Animator 전환이 제한 시간 내에 안정되지 않음" } },
                { "finding.CUSTOM_EXPRESSION_TIME_VARYING", new[] {
                    "時間で変化するクリップの1ポーズを採用しました",
                    "A single pose from a time-varying clip was used",
                    "已采用随时间变化的剪辑中的一个姿势", "已採用隨時間變化剪輯中的一個姿勢", "시간에 따라 변하는 클립의 포즈 하나를 사용했습니다" } },
                { "finding.CUSTOM_EXPRESSION_ANIMATOR_UNAVAILABLE", new[] {
                    "FX Animator をサンプリングできません",
                    "The FX Animator could not be sampled",
                    "无法采样 FX Animator", "無法取樣 FX Animator", "FX Animator를 샘플링할 수 없음" } },
                { "finding.CUSTOM_EXPRESSION_MA_UNPROCESSED", new[] {
                    "未処理の Modular Avatar 設定があります",
                    "Unprocessed Modular Avatar settings remain",
                    "存在未处理的 Modular Avatar 设置", "存在未處理的 Modular Avatar 設定", "처리되지 않은 Modular Avatar 설정이 있음" } },
                { "finding.CUSTOM_EXPRESSION_STATE_BEHAVIOUR", new[] {
                    "State Behaviour は EditMode サンプリングから除外されます",
                    "State Behaviours are excluded from EditMode sampling",
                    "EditMode 采样中已排除 State Behaviour", "EditMode 取樣中已排除 State Behaviour", "EditMode 샘플링에서 State Behaviour를 제외함" } },
                { "finding.CUSTOM_EXPRESSION_MULTIPLE_CONTROLLERS", new[] {
                    "複数の FX コントローラーが見つかりました",
                    "Multiple FX controllers were found",
                    "找到多个 FX 控制器", "找到多個 FX 控制器", "FX 컨트롤러가 여러 개 발견됨" } },
                { "finding.CUSTOM_EXPRESSION_PUPPET_APPROXIMATED", new[] {
                    "Puppet は軸の端点のみを候補にします",
                    "Puppet expressions use the axis endpoints only",
                    "Puppet 表情仅使用轴的端点", "Puppet 表情僅使用軸的端點", "Puppet 표정은 축 끝점만 사용함" } },
                { "expression.custom.imported", new[] {
                    "{0}: {1} シェイプを {2} として出力します（メニュー {3}）。",
                    "{0}: exporting {1} shapes as {2} (menu {3}).",
                    "{0}：将 {1} 个形状作为 {2} 导出（菜单 {3}）。", "{0}：將 {1} 個形狀作為 {2} 匯出（選單 {3}）。", "{0}: {1}개 형태를 {2}(으)로 내보냅니다 (메뉴 {3})." } },
                { "expression.custom.unsupported", new[] {
                    "{0}: クリップ {1} は{2}のため変換しません。",
                    "{0}: clip {1} was not converted because {2}.",
                    "{0}：由于{2}，未转换剪辑 {1}。", "{0}：由於{2}，未轉換剪輯 {1}。", "{0}: {2} 때문에 클립 {1}을 변환하지 않았습니다." } },
                { "expression.custom.composite", new[] {
                    "{0}: 複数レイヤー/ステートの合成が必要なため変換しません（{1}）。",
                    "{0}: not converted because multiple layers or states must be combined ({1}).",
                    "{0}：由于需要合成多个层或状态，未转换（{1}）。", "{0}：由於需要合成多個層或狀態，未轉換（{1}）。", "{0}: 여러 레이어 또는 상태를 합성해야 해서 변환하지 않았습니다 ({1})." } },
                { "expression.custom.preset_conflict", new[] {
                    "{0}: プリセット表情 {1} と重複するため、カスタム表情に追加しません。",
                    "{0}: not added as a custom expression because it conflicts with preset {1}.",
                    "{0}：由于与预设表情 {1} 冲突，未添加为自定义表情。", "{0}：由於與預設表情 {1} 衝突，未新增為自訂表情。", "{0}: 프리셋 표정 {1}과(와) 충돌하여 사용자 지정 표정으로 추가하지 않았습니다." } },
                { "expression.custom.duplicate_name", new[] {
                    "{0}: 名前が重複するため {1} に変更しました（{2}）。",
                    "{0}: renamed to {1} because the name was duplicated ({2}).",
                    "{0}：由于名称重复，已更改为 {1}（{2}）。", "{0}：由於名稱重複，已變更為 {1}（{2}）。", "{0}: 이름이 중복되어 {1}(으)로 변경했습니다 ({2})." } },
                { "expression.custom.vrm0_renamed", new[] {
                    "カスタム表情「{0}」は VRM0 の予約プリセット識別子と衝突するため、出力ファイル内のみ「{0} → {1}」として書き出します。",
                    "Custom expression \"{0}\" conflicts with a VRM0 reserved preset identifier and is exported as \"{0} -> {1}\" in the output file only.",
                    "自定义表情“{0}”与 VRM0 保留预设标识符冲突，仅在导出文件中输出为“{0} -> {1}”。", "自訂表情「{0}」與 VRM0 保留預設識別碼衝突，僅在匯出檔內輸出為「{0} → {1}」。", "사용자 지정 표정 「{0}」이(가) VRM0 예약 프리셋 식별자와 충돌하여 내보내기 파일에서만 「{0} -> {1}」로 출력합니다." } },
                { "expression.perfect_sync.empty_custom_conflict", new[] {
                    "空のカスタム表情「{0}」が Perfect Sync の同名表情より優先され、Perfect Sync 側の morph が出力されません。Perfect Sync を使うにはこのカスタム表情を別名へ変更するか削除し、手動で上書きする場合は morph を割り当ててください。",
                    "Empty custom expression \"{0}\" overrides the Perfect Sync expression of the same name and suppresses its morphs. Rename or delete this custom expression to use Perfect Sync, or assign morphs to it.",
                    "空的自定义表情“{0}”优先于同名的 Perfect Sync 表情，导致 Perfect Sync 的 morph 无法导出。若要使用 Perfect Sync，请重命名或删除此自定义表情；若要手动覆盖，请为其分配 morph。", "空的自訂表情「{0}」優先於同名的 Perfect Sync 表情，導致 Perfect Sync 的 morph 無法匯出。若要使用 Perfect Sync，請重新命名或刪除此自訂表情；若要手動覆寫，請為其分配 morph。", "빈 사용자 지정 표정 「{0}」이(가) 같은 이름의 Perfect Sync 표정보다 우선하여 Perfect Sync의 morph가 내보내지지 않습니다. Perfect Sync를 사용하려면 이 사용자 지정 표정의 이름을 바꾸거나 삭제하고, 수동으로 덮어쓰려면 morph를 할당하세요." } },
                { "expression.custom.manual_kept", new[] {
                    "{0}: 手動設定が既にあるため自動追加しません（{1}）。",
                    "{0}: not added automatically because a manual setting already exists ({1}).",
                    "{0}：由于已存在手动设置，未自动添加（{1}）。", "{0}：由於已存在手動設定，未自動新增（{1}）。", "{0}: 수동 설정이 이미 있어서 자동으로 추가하지 않았습니다 ({1})." } },
                { "expression.custom.disabled", new[] {
                    "{0}: ユーザーが無効にしたため出力しません（{1}）。",
                    "{0}: not exported because the user disabled it ({1}).",
                    "{0}：由于用户已禁用，未导出（{1}）。", "{0}：由於使用者已停用，未匯出（{1}）。", "{0}: 사용자가 비활성화하여 내보내지 않았습니다 ({1})." } },
                { "expression.custom.gesture_skipped", new[] {
                    "{0}: ジェスチャー由来のためカスタム表情の対象外です。",
                    "{0}: excluded from custom expressions because it is gesture-driven.",
                    "{0}：由于来自手势，不属于自定义表情的处理范围。", "{0}：由於來自手勢，不屬於自訂表情的處理範圍。", "{0}: 제스처 기반이라 사용자 지정 표정 대상이 아닙니다." } },
                { "expression.custom.scan_failed", new[] {
                    "カスタム表情の解析に失敗しました: {0}",
                    "Custom expression analysis failed: {0}",
                    "自定义表情分析失败：{0}", "自訂表情分析失敗：{0}", "사용자 지정 표정 분석 실패: {0}" } },
                { "expression.custom.summary", new[] {
                    "VRChat カスタム表情: 出力 {0} 件 / 無効 {1} 件 / 変換不可 {2} 件。",
                    "VRChat custom expressions: {0} exported / {1} disabled / {2} unconvertible.",
                    "VRChat 自定义表情：导出 {0} 个 / 禁用 {1} 个 / 无法转换 {2} 个。", "VRChat 自訂表情：匯出 {0} 個 / 停用 {1} 個 / 無法轉換 {2} 個。", "VRChat 사용자 지정 표정: 내보냄 {0}개 / 비활성화 {1}개 / 변환 불가 {2}개." } },
                { "expression.custom.no_morph", new[] {
                    "有効な BlendShape がない",
                    "it has no effective BlendShape",
                    "没有有效的 BlendShape", "沒有有效的 BlendShape", "유효한 BlendShape가 없음" } },
                { "expression.custom.no_clip", new[] {
                    "AnimationClip がない",
                    "the AnimationClip is missing",
                    "缺少 AnimationClip", "缺少 AnimationClip", "AnimationClip이 없음" } },
                { "expression.custom.object_reference", new[] {
                    "オブジェクト参照のカーブを含む",
                    "it contains object reference curves",
                    "包含对象引用曲线", "包含物件參照曲線", "오브젝트 참조 커브를 포함함" } },
                { "expression.custom.blend_tree", new[] {
                    "複数クリップの BlendTree を含む",
                    "it uses a BlendTree with multiple clips",
                    "包含多个剪辑的 BlendTree", "包含多個剪輯的 BlendTree", "여러 클립을 사용하는 BlendTree를 포함함" } },
                { "expression.custom.unsupported_curve", new[] {
                    "BlendShape 以外のカーブ（{0}）を含む",
                    "it contains a non-BlendShape curve ({0})",
                    "包含非 BlendShape 曲线（{0}）", "包含非 BlendShape 曲線（{0}）", "BlendShape 이외의 커브 포함 ({0})" } },
                { "expression.custom.missing_target", new[] {
                    "対象の SkinnedMeshRenderer が見つからない（{0}）",
                    "the target SkinnedMeshRenderer was not found ({0})",
                    "未找到目标 SkinnedMeshRenderer（{0}）", "找不到目標的 SkinnedMeshRenderer（{0}）", "대상 SkinnedMeshRenderer를 찾을 수 없음 ({0})" } },
                { "expression.custom.missing_shape", new[] {
                    "BlendShape「{0}」が見つからない",
                    "BlendShape \"{0}\" was not found",
                    "未找到 BlendShape“{0}”", "找不到 BlendShape「{0}」", "BlendShape 「{0}」을(를) 찾을 수 없음" } },
                { "expression.custom.inactive_target", new[] {
                    "対象の Renderer が無効または非表示（{0}）",
                    "the target Renderer is disabled or hidden ({0})",
                    "目标 Renderer 已禁用或隐藏（{0}）", "目標 Renderer 已停用或隱藏（{0}）", "대상 Renderer가 비활성화되었거나 숨겨짐 ({0})" } },
                { "expression.custom.invalid_weight", new[] {
                    "BlendShape の重みが 0–100 の範囲外（{0}）",
                    "the BlendShape weight is outside 0-100 ({0})",
                    "BlendShape 权重超出 0–100 范围（{0}）", "BlendShape 權重超出 0–100 範圍（{0}）", "BlendShape 가중치가 0-100 범위를 벗어남 ({0})" } },
                { "expression.custom.zero_delta", new[] {
                    "BlendShape「{0}」の変形量が 0",
                    "BlendShape \"{0}\" has zero deformation",
                    "BlendShape“{0}”的变形量为 0", "BlendShape「{0}」的變形量為 0", "BlendShape 「{0}」의 변형량이 0" } },
                { "expression.custom.unsupported_morph", new[] {
                    "BlendShape「{0}」のフレーム重みが不正で、重み 100 の形を計算できない",
                    "BlendShape \"{0}\" has invalid frame weights, so its shape at weight 100 cannot be computed",
                    "BlendShape“{0}”的帧权重无效，无法计算权重 100 的形状", "BlendShape「{0}」的影格權重無效，無法計算權重 100 的形狀", "BlendShape 「{0}」의 프레임 가중치가 올바르지 않아 가중치 100의 형태를 계산할 수 없음" } },
                { "expression.custom.curved_morph", new[] {
                    "BlendShape「{0}」は複数フレームで、VRM の直線的な動きでは形が最大 {1} mm ずれるため自動登録しない（必要なら手動で割り当ててください）",
                    "BlendShape \"{0}\" has multiple frames and VRM's straight-line motion would be off by up to {1} mm, so it is not registered automatically (assign it manually if needed)",
                    "BlendShape“{0}”包含多个帧，VRM 的直线运动最多会偏差 {1} mm，因此不自动注册（如有需要请手动分配）",
                    "BlendShape「{0}」包含多個影格，VRM 的直線運動最多會偏差 {1} mm，因此不自動註冊（如有需要請手動指派）",
                    "BlendShape 「{0}」은(는) 여러 프레임이며 VRM의 직선 움직임으로는 최대 {1} mm 어긋나므로 자동 등록하지 않음(필요하면 직접 할당하세요)" } },
                { "expression.custom.no_controller", new[] {
                    "カスタム FX コントローラーが見つかりません。NDMF 処理後の最終 FX とメニューを確認してください。",
                    "No custom FX controller was found. Check the final FX and menu after NDMF processing.",
                    "未找到自定义 FX 控制器。请检查 NDMF 处理后的最终 FX 和菜单。", "找不到自訂 FX 控制器。請檢查 NDMF 處理後的最終 FX 和選單。", "사용자 지정 FX 컨트롤러를 찾을 수 없습니다. NDMF 처리 후의 최종 FX와 메뉴를 확인하세요." } },
                { "expression.custom.unresolved", new[] {
                    "{0}: メニュー操作（{1}={2}）で表情を取得できませんでした: {3}",
                    "{0}: Could not resolve an expression for menu operation ({1}={2}): {3}",
                    "{0}：无法通过菜单操作（{1}={2}）获取表情：{3}", "{0}：無法透過選單操作（{1}={2}）取得表情：{3}", "{0}: 메뉴 조작({1}={2})으로 표정을 가져올 수 없습니다: {3}" } },
                { "expression.custom.unsupported_reason", new[] {
                    "{0}: 表情として出力できません: {1}",
                    "{0}: Cannot export as an expression: {1}",
                    "{0}：无法作为表情导出：{1}", "{0}：無法作為表情匯出：{1}", "{0}: 표정으로 내보낼 수 없습니다: {1}" } },
                { "expression.custom.non_shape_only", new[] {
                    "BlendShape 以外の変化のみのため出力できません（{0}）",
                    "only non-BlendShape changes were found ({0})",
                    "仅检测到非 BlendShape 变化（{0}）", "僅有非 BlendShape 變化，無法匯出（{0}）", "BlendShape 이외의 변화만 있어 내보낼 수 없음 ({0})" } },
                { "expression.custom.no_change", new[] {
                    "操作しても BlendShape が変化しません",
                    "BlendShapes do not change after the menu operation",
                    "执行菜单操作后 BlendShape 没有变化", "執行選單操作後 BlendShape 沒有變化", "메뉴 조작 후 BlendShape가 변하지 않음" } },
                { "expression.custom.not_expression", new[] {
                    "{0}: BlendShape ではなく、表示切替などの変化のみのため表情として出力しません（{1}）。",
                    "{0}: Not exported as an expression because only non-BlendShape changes such as display toggles were found ({1}).",
                    "{0}：由于仅检测到显示切换等非 BlendShape 变化，未作为表情导出（{1}）。", "{0}：由於僅偵測到顯示切換等非 BlendShape 變化，未作為表情匯出（{1}）。", "{0}: 표시 전환 등 BlendShape 이외의 변화만 있어 표정으로 내보내지 않았습니다 ({1})." } },
                { "expression.custom.not_expression_alternate", new[] {
                    "{0}: この値では初期状態から変化しませんが、反対の値または同じパラメーターの別の値で表示などが変化するため、表情ではなく表示切替などとして扱います（{1}）。",
                    "{0}: This value does not change the initial state, but the opposite value or another value of the same parameter changes the display, so this is treated as a display toggle rather than an expression ({1}).",
                    "{0}：此值不会改变初始状态，但相反的值或同一参数的其他值会改变显示，因此视为显示切换而非表情（{1}）。", "{0}：此值不會改變初始狀態，但相反的值或同一參數的其他值會改變顯示，因此視為顯示切換而非表情（{1}）。", "{0}: 이 값은 초기 상태를 바꾸지 않지만 반대 값 또는 같은 파라미터의 다른 값이 표시를 바꾸므로 표정이 아닌 표시 전환으로 처리합니다 ({1})." } },
                { "expression.custom.not_expression_unsupported", new[] {
                    "{0}: 表示切替などの変化と、VRM 表情に変換できない BlendShape の変化が含まれるため、カスタム表情として出力しません（{1}）。変換できない BlendShape: {2}",
                    "{0}: Not exported as a custom expression because it contains display toggles and BlendShape changes that cannot be converted to VRM expressions ({1}). Unconvertible BlendShapes: {2}",
                    "{0}：由于同时包含显示切换等变化和无法转换为 VRM 表情的 BlendShape 变化，未作为自定义表情导出（{1}）。无法转换的 BlendShape：{2}", "{0}：由於同時包含顯示切換等變化和無法轉換為 VRM 表情的 BlendShape 變化，未作為自訂表情匯出（{1}）。無法轉換的 BlendShape：{2}", "{0}: 표시 전환과 VRM 표정으로 변환할 수 없는 BlendShape 변화가 함께 있어 사용자 지정 표정으로 내보내지 않았습니다 ({1}). 변환할 수 없는 BlendShape: {2}" } },
                { "expression.custom.alternate_unsupported", new[] {
                    "{0}: この値では初期状態から変化しませんが、反対の値または同じパラメーターの別の値で変化が発生します。VRM 表情に変換できない BlendShape が含まれるため出力しません（{1}）。変換できない BlendShape: {2}",
                    "{0}: This value does not change the initial state, but the opposite value or another value of the same parameter does. It is not exported because it contains BlendShape changes that cannot be converted to VRM expressions ({1}). Unconvertible BlendShapes: {2}",
                    "{0}：此值不会改变初始状态，但相反的值或同一参数的其他值会产生变化。由于包含无法转换为 VRM 表情的 BlendShape 变化，未导出（{1}）。无法转换的 BlendShape：{2}", "{0}：此值不會改變初始狀態，但相反的值或同一參數的其他值會產生變化。由於包含無法轉換為 VRM 表情的 BlendShape 變化，未匯出（{1}）。無法轉換的 BlendShape：{2}", "{0}: 이 값은 초기 상태를 바꾸지 않지만 반대 값 또는 같은 파라미터의 다른 값은 변화를 일으킵니다. VRM 표정으로 변환할 수 없는 BlendShape 변화가 있어 내보내지 않았습니다 ({1}). 변환할 수 없는 BlendShape: {2}" } },
                { "expression.custom.change_active", new[] {
                    "オブジェクト表示 {0} 件",
                    "{0} object visibility change(s)",
                    "{0} 个对象显示变化", "物件顯示 {0} 項", "오브젝트 표시 {0}건" } },
                { "expression.custom.change_enabled", new[] {
                    "Renderer 有効状態 {0} 件",
                    "{0} renderer enabled change(s)",
                    "{0} 个渲染器启用状态变化", "Renderer 啟用狀態 {0} 項", "Renderer 활성화 상태 {0}건" } },
                { "expression.custom.change_material", new[] {
                    "マテリアル {0} 件",
                    "{0} material change(s)",
                    "{0} 个材质变化", "材質 {0} 項", "머티리얼 {0}건" } },
                { "expression.custom.change_transform", new[] {
                    "Transform {0} 件",
                    "{0} transform change(s)",
                    "{0} 个 Transform 变化", "Transform {0} 項", "Transform {0}건" } },
                { "expression.custom.change_shapes", new[] {
                    "BlendShape {0} 件",
                    "{0} BlendShape change(s)",
                    "{0} 个 BlendShape 变化", "BlendShape {0} 項", "BlendShape {0}건" } },
                { "expression.custom.change_other", new[] {
                    "その他の変化 {0} 件",
                    "{0} other change(s)",
                    "{0} 个其他变化", "其他變化 {0} 項", "기타 변화 {0}건" } },
                { "expression.custom.radial_no_change", new[] {
                    "Radial Puppet の端点（{0}）で BlendShape も表示も変化しません。体型変更などの非表情か、FX ステートにモーションが設定されていない可能性があります。中間値は再現しません。",
                    "The Radial Puppet endpoint ({0}) changes neither BlendShapes nor the display. It may be a non-expression such as a body morph, or its FX state may have no motion. Intermediate values are not reproduced.",
                    "Radial Puppet 的端点（{0}）既不会改变 BlendShape 也不会改变显示。它可能是体型变更等非表情，或其 FX 状态未设置运动。中间值不会重现。", "Radial Puppet 的端點（{0}）既不會改變 BlendShape 也不會改變顯示。它可能是體型變更等非表情，或其 FX 狀態未設定動作。中間值不會重現。", "Radial Puppet 끝점({0})에서 BlendShape도 표시도 변하지 않습니다. 체형 변경 같은 비표정이거나 FX 상태에 모션이 설정되지 않았을 수 있습니다. 중간 값은 재현하지 않습니다." } },
                { "expression.custom.radial_empty_motion", new[] {
                    "{0}: Radial Puppet の端点（{1}）で変化がありません。FX ステート「{2}」にモーションクリップが設定されていません。体型変更は VRM 表情として常時適用できないため、この項目は出力しません。中間値は再現しません。",
                    "{0}: The Radial Puppet endpoint ({1}) has no effect. FX state \"{2}\" has no motion clip. Body morphs cannot be applied continuously as a VRM expression, so this item is not exported. Intermediate values are not reproduced.",
                    "{0}：Radial Puppet 的端点（{1}）没有变化。FX 状态“{2}”未设置运动剪辑。体型变更无法作为 VRM 表情持续应用，因此不导出此项目。中间值不会重现。", "{0}：Radial Puppet 的端點（{1}）沒有變化。FX 狀態「{2}」未設定動作剪輯。體型變更無法作為 VRM 表情持續套用，因此不匯出此項目。中間值不會重現。", "{0}: Radial Puppet 끝점({1})에서 변화가 없습니다. FX 상태 「{2}」에 모션 클립이 설정되지 않았습니다. 체형 변경은 VRM 표정으로 상시 적용할 수 없어 이 항목을 내보내지 않습니다. 중간 값은 재현하지 않습니다." } },
                { "expression.custom.toggle_empty_motion", new[] {
                    "FX ステート「{0}」にモーションクリップが設定されていません。",
                    "The FX state(s) \"{0}\" have no motion clip.",
                    "FX 状态“{0}”未设置运动剪辑。", "FX 狀態「{0}」未設定動作剪輯。", "FX 상태 「{0}」에 모션 클립이 설정되지 않았습니다." } },
                { "expression.custom.empty_motion_behaviour", new[] {
                    "StateMachineBehaviour が設定されているため、実際の動作は VRChat で確認してください。",
                    "A StateMachineBehaviour is configured, so verify the actual behavior in VRChat.",
                    "由于设置了 StateMachineBehaviour，请在实际 VRChat 中确认其行为。", "由於設定了 StateMachineBehaviour，請在實際 VRChat 中確認其行為。", "StateMachineBehaviour가 설정되어 있으므로 실제 VRChat에서 동작을 확인하세요." } },
                { "expression.custom.no_change_reason", new[] {
                    "操作しても表情が変化しません",
                    "the expression does not change after the operation",
                    "执行操作后表情没有变化", "執行操作後表情沒有變化", "조작해도 표정이 변하지 않음" } },
                { "expression.custom.partial", new[] {
                    "{0}: BlendShape 部分のみ出力します。次の変化は VRM カスタム表情では再現できません: {1}",
                    "{0}: Only the BlendShape part is exported. These changes cannot be represented by a VRM custom expression: {1}",
                    "{0}：仅导出 BlendShape 部分。以下的变化无法通过 VRM 自定义表情重现：{1}", "{0}：僅匯出 BlendShape 部分。以下的變化無法透過 VRM 自訂表情重現：{1}", "{0}: BlendShape 부분만 내보냅니다. 다음 변화는 VRM 사용자 지정 표정으로 재현할 수 없습니다: {1}" } },
                { "expression.custom.unsettled", new[] {
                    "{0}: サンプリングが時間内に収束しなかったため出力しません（{1}）",
                    "{0}: Not exported because sampling did not settle in time ({1})",
                    "{0}：由于采样未在限定时间内收敛，未导出（{1}）", "{0}：由於取樣未在限定時間內收斂，未匯出（{1}）", "{0}: 샘플링이 제한 시간 내에 수렴하지 않아 내보내지 않았습니다 ({1})" } },
                { "expression.custom.time_varying", new[] {
                    "{0}: クリップが時間で変化するため、{1} 時点の1ポーズを採用しました。",
                    "{0}: The clip changes over time; the pose at {1} was used.",
                    "{0}：剪辑随时间变化，已采用 {1} 时刻的姿势。", "{0}：剪輯隨時間變化，已採用 {1} 時刻的姿勢。", "{0}: 클립이 시간에 따라 변하므로 {1} 시점의 포즈를 사용했습니다." } },
                { "expression.custom.animator_unavailable", new[] {
                    "FX Animator をサンプリングできませんでした: {0}",
                    "The FX Animator could not be sampled: {0}",
                    "无法采样 FX Animator：{0}", "無法取樣 FX Animator：{0}", "FX Animator를 샘플링할 수 없습니다: {0}" } },
                { "expression.custom.ma_unprocessed", new[] {
                    "未処理の MA 衣装の設定があります。MA衣装を反映してください。出力時に自動で反映するか、確定コピーで確認できます。",
                    "Unprocessed MA outfit settings remain. Apply MA outfits. They are applied automatically on export, or you can check a finalized copy.",
                    "存在未处理的 MA 服装设置。请应用 MA 服装。导出时会自动应用，也可使用最终副本确认。", "存在未處理的 MA 服裝設定。請套用 MA 服裝。匯出時會自動套用，也可使用確定副本確認。", "처리되지 않은 MA 의상 설정이 있습니다. MA 의상을 반영하세요. 내보낼 때 자동으로 반영되거나 확정 복사본에서 확인할 수 있습니다." } },
                { "expression.custom.state_behaviour", new[] {
                    "FX の State Behaviour（Parameter Driver など）は、共有アセットへの副作用を防ぐためサンプリング用コピーからすべて除去して評価します。State Behaviour が変更するパラメーターや VRChat 上での実際の動作は VRChat で確認してください。",
                    "State Behaviours in the FX (such as Parameter Drivers) are stripped from the sampling copy so user code cannot run or modify shared assets. Verify parameter changes driven by State Behaviours and actual behavior in VRChat.",
                    "为防止对共享资产产生副作用，采样副本已移除 FX 中的所有 State Behaviour（如 Parameter Driver）。由 State Behaviour 更改的参数及实际效果请在 VRChat 中确认。", "為防止對共享資產產生副作用，取樣副本已移除 FX 中的所有 State Behaviour（如 Parameter Driver）。由 State Behaviour 變更的參數及實際效果請在 VRChat 中確認。", "공유 에셋에 부작용을 막기 위해 샘플링 사본에서 FX의 모든 State Behaviour(예: Parameter Driver)를 제거했습니다. State Behaviour가 변경하는 파라미터와 실제 동작은 VRChat에서 확인하세요." } },
                { "expression.custom.multiple_controllers", new[] {
                    "FX コントローラーが {0} 個あります。最初のコントローラーをサンプリングします。NDMF 処理後の FX が1つになるよう確認してください。",
                    "{0} FX controllers were found. The first controller is sampled. Check that NDMF processing leaves a single FX controller.",
                    "找到 {0} 个 FX 控制器。将采样第一个控制器。请确认 NDMF 处理后仅保留一个 FX 控制器。", "找到 {0} 個 FX 控制器。將取樣第一個控制器。請確認 NDMF 處理後僅保留一個 FX 控制器。", "FX 컨트롤러가 {0}개 있습니다. 첫 번째 컨트롤러를 샘플링합니다. NDMF 처리 후 FX 컨트롤러가 하나만 남는지 확인하세요." } },
                { "expression.custom.puppet_without_axis", new[] {
                    "{0}: Puppet の軸パラメーターが見つかりません",
                    "{0}: The Puppet axis parameter was not found",
                    "{0}：未找到 Puppet 轴参数", "{0}：找不到 Puppet 軸參數", "{0}: Puppet 축 파라미터를 찾을 수 없음" } },
                { "expression.custom.puppet_approximated", new[] {
                    "{0}: Puppet は連続値のため、各軸の -1/+1（Radial は 1）の姿勢のみを候補にします。中間値は再現しません。",
                    "{0}: Puppet controls are continuous; only the -1/+1 poses of each axis (1 for Radial) become candidates. Intermediate values are not reproduced.",
                    "{0}：Puppet 为连续值，仅将各轴的 -1/+1（Radial 为 1）姿势作为候选。中间值不会重现。", "{0}：Puppet 為連續值，僅將各軸的 -1/+1（Radial 為 1）姿勢作為候選。中間值不會重現。", "{0}: Puppet은 연속 값이라 각 축의 -1/+1(Radial은 1) 포즈만 후보로 사용합니다. 중간 값은 재현하지 않습니다." } },
                { "expression.custom.more_details", new[] {
                    "ほか{0}件",
                    "{0} more",
                    "另有 {0} 项", "另有 {0} 項", "{0}개 더" } },
                { "expression.sample.no_avatar", new[] {
                    "アバターが指定されていません",
                    "No avatar was specified",
                    "未指定虚拟形象", "未指定虛擬形象", "아바타가 지정되지 않았습니다" } },
                { "expression.sample.no_controller", new[] {
                    "FX コントローラーが指定されていません",
                    "No FX controller was specified",
                    "未指定 FX 控制器", "未指定 FX 控制器", "FX 컨트롤러가 지정되지 않았습니다" } },
                { "expression.sample.unsupported_controller", new[] {
                    "AnimatorController ではない FX コントローラーはサンプリングできません",
                    "The FX controller is not an AnimatorController and cannot be sampled",
                    "FX 控制器不是 AnimatorController，无法采样", "FX 控制器不是 AnimatorController，無法取樣", "FX 컨트롤러가 AnimatorController가 아니어서 샘플링할 수 없습니다" } },
                { "expression.sample.no_layers", new[] {
                    "FX コントローラーにレイヤーがありません",
                    "The FX controller has no layers",
                    "FX 控制器没有层", "FX 控制器沒有層", "FX 컨트롤러에 레이어가 없습니다" } },
                { "expression.sample.baseline_failed", new[] {
                    "初期状態の BlendShape を取得できませんでした",
                    "Could not capture the baseline BlendShapes",
                    "无法获取初始 BlendShape", "無法取得初始 BlendShape", "초기 BlendShape를 가져올 수 없습니다" } },
                { "expression.sample.baseline_unsettled", new[] {
                    "初期状態の遷移が時間内に安定しませんでした",
                    "The initial transition did not settle in time",
                    "初始状态的过渡未在限定时间内稳定", "初始狀態的過渡未在限定時間內穩定", "초기 상태 전환이 제한 시간 내에 안정되지 않았습니다" } },
                { "expression.sample.unsettled", new[] {
                    "遷移が {0} 秒以内に安定しませんでした",
                    "The transition did not settle within {0} seconds",
                    "过渡未在 {0} 秒内稳定", "過渡未在 {0} 秒內穩定", "전환이 {0}초 이내에 안정되지 않았습니다" } },
                { "expression.sample.observation_incomplete", new[] {
                    "現在ステートのクリップ長を {0} 秒以内に観測できませんでした（クリップが長いか、再生速度が 0 に近い可能性があります）",
                    "The current state's clip could not be observed to its end within {0} seconds (the clip may be long or its speed may be near zero)",
                    "无法在 {0} 秒内观测到当前状态剪辑的结尾（剪辑可能过长，或播放速度接近 0）", "無法在 {0} 秒內觀測到目前狀態剪輯的結尾（剪輯可能過長，或播放速度接近 0）", "{0}초 이내에 현재 상태 클립의 끝을 관측할 수 없었습니다 (클립이 길거나 재생 속도가 0에 가까울 수 있습니다)" } },
                { "expression.sample.time_varying", new[] {
                    "サンプリング開始から約 {0} 秒",
                    "about {0} seconds after sampling started",
                    "采样开始后约 {0} 秒", "取樣開始後約 {0} 秒", "샘플링 시작 후 약 {0}초" } },
                { "expression.sample.hidden_renderer_change", new[] {
                    "「{0}」は初期状態で非表示のため、BlendShape「{1}」を出力できません",
                    "\"{0}\" is hidden in the initial state, so BlendShape \"{1}\" cannot be exported",
                    "“{0}”在初始状态下隐藏，无法导出 BlendShape“{1}”", "「{0}」在初始狀態下隱藏，無法匯出 BlendShape「{1}」", "「{0}」이(가) 초기 상태에서 숨겨져 있어 BlendShape 「{1}」을(를) 내보낼 수 없습니다" } },
                { "expression.sample.hidden_renderer", new[] {
                    "「{0}」は初期状態で非表示のため出力対象外です",
                    "\"{0}\" is hidden in the initial state and is not exported",
                    "“{0}”在初始状态下隐藏，不在导出范围内", "「{0}」在初始狀態下隱藏，不在匯出範圍內", "「{0}」이(가) 초기 상태에서 숨겨져 있어 내보내기 대상이 아닙니다" } },
                { "expression.sample.negative_delta", new[] {
                    "「{0}」の「{1}」が初期状態 {2} から {3} へ下がるため、VRM 表情では再現できません",
                    "\"{1}\" on \"{0}\" decreases from the initial {2} to {3}, which a VRM expression cannot represent",
                    "“{0}”的“{1}”从初始 {2} 降低到 {3}，VRM 表情无法重现", "「{0}」的「{1}」從初始 {2} 降低到 {3}，VRM 表情無法重現", "「{0}」의 「{1}」이(가) 초기 {2}에서 {3}(으)로 감소하여 VRM 표정으로 재현할 수 없습니다" } },
                { "expression.sample.active_change", new[] {
                    "「{0}」の表示が {1} → {2} に変わります",
                    "The visibility of \"{0}\" changes from {1} to {2}",
                    "“{0}”的显示从 {1} 变为 {2}", "「{0}」的顯示從 {1} 變為 {2}", "「{0}」의 표시가 {1}에서 {2}(으)로 바뀝니다" } },
                { "expression.sample.enabled_change", new[] {
                    "「{0}」の Renderer 有効状態が {1} → {2} に変わります",
                    "The Renderer enabled state of \"{0}\" changes from {1} to {2}",
                    "“{0}”的 Renderer 启用状态从 {1} 变为 {2}", "「{0}」的 Renderer 啟用狀態從 {1} 變為 {2}", "「{0}」의 Renderer 활성화 상태가 {1}에서 {2}(으)로 바뀝니다" } },
                { "expression.sample.material_change", new[] {
                    "「{0}」の材質スロット {1} が {2} → {3} に変わります",
                    "Material slot {1} of \"{0}\" changes from {2} to {3}",
                    "“{0}”的材质槽 {1} 从 {2} 变为 {3}", "「{0}」的材質槽 {1} 從 {2} 變為 {3}", "「{0}」의 머티리얼 슬롯 {1}이(가) {2}에서 {3}(으)로 바뀝니다" } },
                { "expression.sample.transform_change", new[] {
                    "「{0}」の Transform が変化します",
                    "The Transform of \"{0}\" changes",
                    "“{0}”的 Transform 发生变化", "「{0}」的 Transform 發生變化", "「{0}」의 Transform이 변합니다" } },
                { "expression.sample.unsupported_property", new[] {
                    "クリップ「{0}」の未対応プロパティ「{1}」",
                    "Unsupported property \"{1}\" in clip \"{0}\"",
                    "剪辑“{0}”中不受支持的属性“{1}”", "剪輯「{0}」中不受支援的屬性「{1}」", "클립 「{0}」의 지원되지 않는 속성 「{1}」" } },
                { "expression.sample.unresolved_binding", new[] {
                    "クリップ「{0}」のバインド先「{1}」を解決できません",
                    "The binding target \"{1}\" of clip \"{0}\" could not be resolved",
                    "无法解析剪辑“{0}”的绑定目标“{1}”", "無法解析剪輯「{0}」的綁定目標「{1}」", "클립 「{0}」의 바인딩 대상 「{1}」을(를) 확인할 수 없습니다" } },
                { "expression.sample.material_swap", new[] {
                    "クリップ「{0}」の材質差し替え「{1}」は VRM カスタム表情では再現されません",
                    "The material swap \"{1}\" in clip \"{0}\" is not reproduced by a VRM custom expression",
                    "剪辑“{0}”的材质替换“{1}”无法通过 VRM 自定义表情重现", "剪輯「{0}」的材質替換「{1}」無法透過 VRM 自訂表情重現", "클립 「{0}」의 머티리얼 교체 「{1}」은(는) VRM 사용자 지정 표정으로 재현되지 않습니다" } },
                { "expression.sample.clip_inspection_failed", new[] {
                    "クリップ「{0}」を検査できませんでした: {1}",
                    "Could not inspect clip \"{0}\": {1}",
                    "无法检查剪辑“{0}”：{1}", "無法檢查剪輯「{0}」：{1}", "클립 「{0}」을(를) 검사할 수 없습니다: {1}" } },
                { "expression.faceemo.detected", new[] {
                    "FaceEmo の FX を検出しました（モード {0} 件 / 表情 {1} 件 / 既定顔 {2} 件）。",
                    "Detected a FaceEmo FX controller ({0} modes / {1} expressions / {2} default faces).",
                    "检测到 FaceEmo FX 控制器（模式 {0} 个 / 表情 {1} 个 / 默认脸 {2} 个）。", "偵測到 FaceEmo FX 控制器（模式 {0} 個 / 表情 {1} 個 / 預設臉 {2} 個）。", "FaceEmo FX 컨트롤러를 찾았습니다 (모드 {0}개 / 표정 {1}개 / 기본 얼굴 {2}개)." } },
                { "expression.faceemo.machinery_excluded", new[] {
                    "FaceEmo の制御レイヤー {0} 件を VRM 表情から除外しました。",
                    "Excluded {0} FaceEmo control layers from VRM expressions.",
                    "已从 VRM 表情中排除 {0} 个 FaceEmo 控制层。", "已從 VRM 表情中排除 {0} 個 FaceEmo 控制層。", "FaceEmo 제어 레이어 {0}개를 VRM 표정에서 제외했습니다." } },
                { "expression.faceemo.imported", new[] {
                    "{0}: {1} シェイプをカスタム表情 {2} として出力します（{3}）。",
                    "{0}: exporting {1} shapes as custom expression {2} ({3}).",
                    "{0}：将 {1} 个形状作为自定义表情 {2} 导出（{3}）。", "{0}：將 {1} 個形狀作為自訂表情 {2} 匯出（{3}）。", "{0}: {1}개 형태를 사용자 지정 표정 {2}(으)로 내보냅니다 ({3})." } },
                { "expression.faceemo.mapped", new[] {
                    "{0}: VRM プリセット {1} に対応付けました（{2}）。",
                    "{0}: mapped to VRM preset {1} ({2}).",
                    "{0}：已映射到 VRM 预设 {1}（{2}）。", "{0}：已對應到 VRM 預設 {1}（{2}）。", "{0}: VRM 프리셋 {1}에 매핑했습니다 ({2})." } },
                { "expression.faceemo.merged", new[] {
                    "{0}: 同じ BlendShape 変化のため既存の割当と統合しました（{1}）。",
                    "{0}: merged into the existing assignment because the BlendShape change is identical ({1}).",
                    "{0}：由于 BlendShape 变化相同，已合并到现有分配（{1}）。", "{0}：由於 BlendShape 變化相同，已合併到現有分配（{1}）。", "{0}: BlendShape 변화가 같아 기존 할당으로 병합했습니다 ({1})." } },
                { "expression.faceemo.merged_clips", new[] {
                    "同じクリップを使う FaceEmo 表情状態 {0} 件を1件へまとめました。",
                    "Merged {0} FaceEmo expression states that shared the same clip.",
                    "已将 {0} 个使用同一剪辑的 FaceEmo 表情状态合并为一个。", "已將 {0} 個使用同一剪輯的 FaceEmo 表情狀態合併為一個。", "같은 클립을 사용하는 FaceEmo 표정 상태 {0}개를 하나로 병합했습니다." } },
                { "expression.faceemo.skipped_states", new[] {
                    "FaceEmo の表情として扱えない状態 {0} 件を除外しました。",
                    "Excluded {0} states that are not FaceEmo expressions.",
                    "已排除 {0} 个不能作为 FaceEmo 表情的状态。", "已排除 {0} 個不能作為 FaceEmo 表情的狀態。", "FaceEmo 표정으로 처리할 수 없는 상태 {0}개를 제외했습니다." } },
                { "expression.faceemo.disabled", new[] {
                    "{0}: ユーザーが無効にしたため出力しません（{1}）。",
                    "{0}: not exported because the user disabled it ({1}).",
                    "{0}：用户已禁用，因此不导出（{1}）。", "{0}：使用者已停用，因此不匯出（{1}）。", "{0}: 사용자가 비활성화하여 내보내지 않습니다 ({1})." } },
                { "expression.faceemo.unselectable", new[] {
                    "{0}: FaceEmo の選択パラメーターに接続されていないため表情として取り込めません。",
                    "{0}: cannot be imported because it is not connected to a FaceEmo selection parameter.",
                    "{0}：未连接到 FaceEmo 选择参数，无法作为表情导入。", "{0}：未連接到 FaceEmo 選擇參數，無法作為表情匯入。", "{0}: FaceEmo 선택 파라미터에 연결되어 있지 않아 표정으로 가져올 수 없습니다." } },
                { "expression.faceemo.default_neutral", new[] {
                    "既定顔 {0} を VRM の neutral 表情へ {1} シェイプで反映しました。",
                    "The default face {0} was applied to the VRM neutral expression with {1} shapes.",
                    "已将默认脸 {0} 通过 {1} 个形状反映到 VRM neutral 表情。", "已將預設臉 {0} 透過 {1} 個形狀反映到 VRM neutral 表情。", "기본 얼굴 {0}을(를) VRM neutral 표정에 {1}개 형태로 반영했습니다." } },
                { "expression.faceemo.default_skipped", new[] {
                    "既定顔 {0} を neutral 表情へ変換できませんでした: {1}",
                    "Could not convert the default face {0} to the neutral expression: {1}",
                    "无法将默认脸 {0} 转换为 neutral 表情：{1}", "無法將預設臉 {0} 轉換為 neutral 表情：{1}", "기본 얼굴 {0}을(를) neutral 표정으로 변환할 수 없습니다: {1}" } },
                { "expression.faceemo.no_shapes", new[] {
                    "有効な BlendShape 変化がありません",
                    "there are no effective BlendShape changes",
                    "没有有效的 BlendShape 变化", "沒有有效的 BlendShape 變化", "유효한 BlendShape 변화가 없습니다" } },
                { "expression.faceemo.no_clip", new[] {
                    "表情クリップがありません",
                    "there is no expression clip",
                    "没有表情剪辑", "沒有表情剪輯", "표정 클립이 없습니다" } },
                { "expression.faceemo.skipped", new[] {
                    "{0}: 表情として取り込めませんでした（{1}）。",
                    "{0}: could not be imported as an expression ({1}).",
                    "{0}：无法作为表情导入（{1}）。", "{0}：無法作為表情匯入（{1}）。", "{0}: 표정으로 가져올 수 없습니다 ({1})." } },
                { "expression.faceemo.source_read", new[] {
                    "FaceEmo のメニューデータから {0} モードの表情フラグを読み取りました。",
                    "Read expression flags for {0} modes from the FaceEmo menu data.",
                    "已从 FaceEmo 菜单数据读取 {0} 个模式的表情标志。", "已從 FaceEmo 選單資料讀取 {0} 個模式的表情旗標。", "FaceEmo 메뉴 데이터에서 {0}개 모드의 표정 플래그를 읽었습니다." } },
                { "ui.next.exp_faceemo", new[] {
                    "FaceEmo",
                    "FaceEmo",
                    "FaceEmo", "FaceEmo", "FaceEmo" } },
                { "ui.next.exp_faceemo_group", new[] {
                    "FaceEmo モード",
                    "FaceEmo mode",
                    "FaceEmo 模式", "FaceEmo 模式", "FaceEmo 모드" } },
                { "finding.FACEEMO_DETECTED", new[] {
                    "FaceEmo の FX を検出しました",
                    "FaceEmo FX detected",
                    "检测到 FaceEmo FX", "偵測到 FaceEmo FX", "FaceEmo FX 감지됨" } },
                { "finding.FACEEMO_EXPRESSION_IMPORTED", new[] {
                    "FaceEmo 表情をカスタム表情として追加しました",
                    "FaceEmo expression added as a custom expression",
                    "已将 FaceEmo 表情添加为自定义表情", "已將 FaceEmo 表情新增為自訂表情", "FaceEmo 표정을 사용자 지정 표정으로 추가했습니다" } },
                { "finding.FACEEMO_EXPRESSION_MAPPED", new[] {
                    "FaceEmo 表情を VRM プリセットへ対応付けました",
                    "FaceEmo expression mapped to a VRM preset",
                    "已将 FaceEmo 表情映射到 VRM 预设", "已將 FaceEmo 表情對應到 VRM 預設", "FaceEmo 표정을 VRM 프리셋에 매핑했습니다" } },
                { "finding.FACEEMO_EXPRESSION_MERGED", new[] {
                    "FaceEmo 表情を既存の割当へ統合しました",
                    "FaceEmo expression merged into an existing assignment",
                    "已将 FaceEmo 表情合并到现有分配", "已將 FaceEmo 表情合併到現有分配", "FaceEmo 표정을 기존 할당으로 병합했습니다" } },
                { "finding.FACEEMO_EXPRESSION_DISABLED", new[] {
                    "無効化された FaceEmo 表情です",
                    "FaceEmo expression is disabled",
                    "FaceEmo 表情已禁用", "FaceEmo 表情已停用", "FaceEmo 표정이 비활성화됨" } },
                { "finding.FACEEMO_EXPRESSION_UNSELECTABLE", new[] {
                    "FaceEmo の選択パラメーターに接続されていない表情状態",
                    "FaceEmo expression state not connected to a selection parameter",
                    "未连接到 FaceEmo 选择参数的表情状态", "未連接到 FaceEmo 選擇參數的表情狀態", "FaceEmo 선택 파라미터에 연결되지 않은 표정 상태" } },
                { "finding.FACEEMO_EXPRESSION_SKIPPED", new[] {
                    "FaceEmo 表情を変換できませんでした",
                    "FaceEmo expression could not be converted",
                    "FaceEmo 表情无法转换", "FaceEmo 表情無法轉換", "FaceEmo 표정을 변환할 수 없습니다" } },
                { "finding.FACEEMO_MACHINERY_EXCLUDED", new[] {
                    "FaceEmo の制御レイヤーを除外しました",
                    "FaceEmo control layers were excluded",
                    "已排除 FaceEmo 控制层", "已排除 FaceEmo 控制層", "FaceEmo 제어 레이어를 제외했습니다" } },
                { "finding.FACEEMO_DEFAULT_FACE_NEUTRAL", new[] {
                    "FaceEmo の既定顔を neutral 表情へ反映しました",
                    "FaceEmo default face applied to neutral",
                    "已将 FaceEmo 默认脸反映到 neutral", "已將 FaceEmo 預設臉反映到 neutral", "FaceEmo 기본 얼굴을 neutral에 반영했습니다" } },
                { "finding.FACEEMO_DEFAULT_FACE_SKIPPED", new[] {
                    "FaceEmo の既定顔を neutral 表情へ変換できませんでした",
                    "FaceEmo default face could not be converted to neutral",
                    "无法将 FaceEmo 默认脸转换为 neutral", "無法將 FaceEmo 預設臉轉換為 neutral", "FaceEmo 기본 얼굴을 neutral로 변환할 수 없습니다" } },
                { "finding.FACEEMO_SOURCE_MENU_READ", new[] {
                    "FaceEmo のメニューデータを読み取りました",
                    "FaceEmo menu data was read",
                    "已读取 FaceEmo 菜单数据", "已讀取 FaceEmo 選單資料", "FaceEmo 메뉴 데이터를 읽었습니다" } },
            });
    }
}
