using System.Collections.Generic;

namespace AvatarTransmute
{
    public static partial class Localizer
    {
        private static readonly Dictionary<string, string[]> NextOutfits = Register(new Dictionary<string, string[]>
        {
            { "ui.next.outfits", new[] { "EX メニュー", "EX Menu", "EX 菜单", "EX 選單", "EX 메뉴" } },
            { "ui.next.desc_outfits", new[] { "EX メニューの衣装切り替えを出力時の初期状態に反映し、右のプレビューで確認します。", "Apply outfit switches from the EX menu to the exported initial state and check them in the preview.", "将 EX 菜单的服装切换应用到导出初始状态，并在右侧预览中确认。", "將 EX 選單的服裝切換套用到匯出初始狀態，並在右側預覽中確認。", "EX 메뉴의 의상 전환을 내보내기 초기 상태에 반영하고 오른쪽 미리보기에서 확인합니다." } },
            { "ui.next.outfits_clone_note", new[] { "プレビューと出力は同じ VRChat 初期状態の評価経路を使い、変更は複製にだけ適用します。", "Preview and export use the same VRChat initial-state sampling path; changes apply only to the clone.", "预览与导出使用相同的 VRChat 初始状态采样路径，修改仅应用于副本。", "預覽與匯出使用相同的 VRChat 初始狀態取樣路徑，修改僅套用於副本。", "미리보기와 내보내기는 동일한 VRChat 초기 상태 샘플링 경로를 사용하며, 변경은 복제본에만 적용됩니다." } },
            { "ui.next.outfits_reset_all", new[] { "すべて既定に戻す", "Reset all to defaults", "全部恢复默认", "全部還原為預設", "모두 기본값으로 되돌리기" } },
            { "ui.next.outfits_reset_one", new[] { "この項目を既定に戻す", "Reset this item to its default", "将此项目恢复默认", "將此項目還原為預設", "이 항목을 기본값으로 되돌리기" } },
            { "ui.next.outfits_search", new[] { "衣装パラメーターを検索", "Search outfit parameters", "搜索服装参数", "搜尋服裝參數", "의상 파라미터 검색" } },
            { "ui.next.outfits_count", new[] { "{0} 件のパラメーター", "{0} parameters", "{0} 个参数", "{0} 個參數", "{0}개 파라미터" } },
            { "ui.next.outfits_empty", new[] { "このアバターには衣装切り替えのパラメーターが見つかりませんでした。", "No outfit toggle parameters were found on this avatar.", "未在此模型上找到服装切换参数。", "在此虛擬形象上找不到服裝切換參數。", "이 아바타에서 의상 전환 파라미터를 찾을 수 없습니다." } },
            { "ui.next.outfits_group_other", new[] { "その他の衣装パラメーター", "Other outfit parameters", "其他服装参数", "其他服裝參數", "기타 의상 파라미터" } },
            { "ui.next.outfits_group_count", new[] { "{0} 件", "{0} items", "{0} 项", "{0} 項", "{0}개" } },
            { "ui.next.outfits_option_detail", new[] { "{0} · {1} · 既定 {2}", "{0} · {1} · default {2}", "{0} · {1} · 默认 {2}", "{0} · {1} · 預設 {2}", "{0} · {1} · 기본 {2}" } },
            { "ui.next.outfits_preview_title", new[] { "衣装プレビュー", "Outfit preview", "服装预览", "服裝預覽", "의상 미리보기" } },
            { "ui.next.outfits_preview_controls", new[] { "左ドラッグで移動、右ドラッグで回転、ホイールで拡大・縮小、ダブルクリックで視点をリセットします。", "Left-drag to pan, right-drag to orbit, scroll to zoom, and double-click to reset the view.", "左键拖动平移，右键拖动旋转，滚轮缩放，双击重置视角。", "左鍵拖曳平移，右鍵拖曳旋轉，滾輪縮放，雙擊重設視角。", "왼쪽 드래그로 이동, 오른쪽 드래그로 회전, 스크롤로 확대/축소, 더블 클릭으로 시점을 초기화합니다." } },
            { "ui.next.outfits_preview_choose_avatar", new[] { "アバターを選択すると衣装プレビューを表示します。", "Choose an avatar to show its outfit preview.", "选择模型后即可显示服装预览。", "選擇虛擬形象後即可顯示服裝預覽。", "아바타를 선택하면 의상 미리보기가 표시됩니다." } },
            { "ui.next.outfits_preview_unavailable", new[] { "衣装プレビューを準備できませんでした。", "The outfit preview could not be prepared.", "无法准备服装预览。", "無法準備服裝預覽。", "의상 미리보기를 준비할 수 없습니다." } },
            { "ui.next.outfits_exmenu_empty", new[] { "このアバターには VRChat の EX メニュー（Expressions Menu）が設定されていないため、メニューを表示できません。", "This avatar has no VRChat Expressions Menu set, so there is no menu to show.", "此模型未设置 VRChat 表情菜单（Expressions Menu），因此无法显示菜单。", "此虛擬形象未設定 VRChat 表情選單（Expressions Menu），因此無法顯示選單。", "이 아바타에는 VRChat 익스프레션 메뉴(Expressions Menu)가 설정되어 있지 않아 메뉴를 표시할 수 없습니다." } },
            { "ui.next.outfits_exmenu_root", new[] { "メインメニュー", "Main menu", "主菜单", "主選單", "메인 메뉴" } },
            { "ui.next.outfits_exmenu_back", new[] { "< 戻る", "< Back", "< 返回", "< 返回", "< 뒤로" } },
            { "ui.next.outfits_exmenu_select_hint", new[] { "項目を選ぶと、ここに詳細と操作が表示されます。", "Select an item to see its details and controls here.", "选择一个项目后，此处将显示详情和操作。", "選擇一個項目後，此處將顯示詳細資訊和操作。", "항목을 선택하면 여기에 세부 정보와 조작이 표시됩니다." } },
            { "ui.next.outfits_exmenu_on", new[] { "ON", "ON", "ON", "ON", "ON" } },
            { "ui.next.outfits_exmenu_off", new[] { "OFF", "OFF", "OFF", "OFF", "OFF" } },
            { "ui.next.outfits_exmenu_type_toggle", new[] { "トグル", "Toggle", "开关", "開關", "토글" } },
            { "ui.next.outfits_exmenu_type_submenu", new[] { "サブメニュー", "Submenu", "子菜单", "子選單", "하위 메뉴" } },
            { "ui.next.outfits_exmenu_type_button", new[] { "ボタン", "Button", "按钮", "按鈕", "버튼" } },
            { "ui.next.outfits_exmenu_type_radial", new[] { "ラジアルパペット", "Radial puppet", "径向木偶", "徑向木偶", "방사형 퍼펫" } },
            { "ui.next.outfits_exmenu_type_two_axis", new[] { "2 軸パペット", "2-axis puppet", "双轴木偶", "雙軸木偶", "2축 퍼펫" } },
            { "ui.next.outfits_exmenu_type_four_axis", new[] { "4 軸パペット", "4-axis puppet", "四轴木偶", "四軸木偶", "4축 퍼펫" } },
            { "ui.next.outfits_exmenu_type_menu", new[] { "メニュー", "Menu", "菜单", "選單", "메뉴" } },
            { "ui.next.outfits_exmenu_type_unknown", new[] { "不明", "Unknown", "未知", "不明", "알 수 없음" } },
            { "ui.next.outfits_exmenu_submenu_count", new[] { "{0} 個の項目", "{0} controls", "{0} 个项目", "{0} 個項目", "{0}개 항목" } },
            { "ui.next.outfits_exmenu_cycle", new[] { "このサブメニューは、すでに開いているメニューを指しているため開けません（循環参照）。", "This submenu points back to a menu that is already open, so it cannot be opened (cycle).", "此子菜单指向已打开的菜单，无法打开（循环引用）。", "此子選單指向已開啟的選單，無法開啟（循環參照）。", "이 하위 메뉴는 이미 열려 있는 메뉴를 가리키므로 열 수 없습니다(순환 참조)." } },
            { "ui.next.outfits_exmenu_button_note", new[] { "ボタンは押している間だけ働く一時操作のため、操作自体は出力時の初期状態に影響しません。ただし、このパラメーターに保存済みの上書きがある場合は出力に反映されます。", "Buttons are temporary actions active only while pressed, so pressing them does not affect the initial state on export. However, if a saved override exists for this parameter, it will still be applied to the output.", "按钮仅在按下期间生效，属于临时操作，操作本身不影响导出时的初始状态。但如果该参数已有保存的覆盖值，仍会反映到导出结果中。", "按鈕僅在按下期間生效，屬於臨時操作，操作本身不影響匯出時的初始狀態。但若該參數已有儲存的覆寫值，仍會反映到匯出結果中。", "버튼은 누르고 있는 동안만 동작하는 임시 조작이므로 조작 자체는 내보내기 시의 초기 상태에 영향을 주지 않습니다. 단, 이 파라미터에 저장된 오버라이드가 있으면 내보내기 결과에 반영됩니다." } },
            { "ui.next.outfits_exmenu_button_saved_override", new[] { "このパラメーターには保存済みの上書き（{0}）があり、出力に反映されます。不要な場合は下の「メニューから操作できない上書き」欄または一括リセットから解除してください。", "This parameter has a saved override ({0}) that will be applied on export. Clear it from the unreachable overrides section below or with Reset all if you no longer need it.", "此参数存在已保存的覆盖值（{0}），将反映到导出结果中。如不需要，请在下方的“菜单无法操作的覆盖”栏或通过“全部恢复默认”清除。", "此參數存在已儲存的覆寫值（{0}），將反映到匯出結果中。如不需要，請在下方的「選單無法操作的覆寫」欄或透過「全部還原為預設」清除。", "이 파라미터에는 저장된 오버라이드({0})가 있어 내보내기에 반영됩니다. 필요하지 않으면 아래의 '메뉴에서 조작할 수 없는 오버라이드' 항목이나 모두 기본값으로 되돌리기로 해제하세요." } },
            { "ui.next.outfits_exmenu_unmapped", new[] { "この項目のパラメーターは衣装パラメーターの対象外のため、変更できません。", "This item's parameter is outside the outfit parameter set, so it cannot be changed.", "此项目的参数不在服装参数范围内，无法更改。", "此項目的參數不在服裝參數範圍內，無法變更。", "이 항목의 파라미터는 의상 파라미터 대상이 아니므로 변경할 수 없습니다." } },
            { "ui.next.outfits_exmenu_detail_control_type", new[] { "種類", "Type", "类型", "類型", "종류" } },
            { "ui.next.outfits_exmenu_detail_value_type", new[] { "パラメーター型", "Parameter type", "参数类型", "參數類型", "파라미터 유형" } },
            { "ui.next.outfits_exmenu_detail_parameter", new[] { "パラメーター", "Parameter", "参数", "參數", "파라미터" } },
            { "ui.next.outfits_exmenu_detail_children", new[] { "内容", "Contents", "内容", "內容", "내용" } },
            { "ui.next.outfits_exmenu_detail_on_value", new[] { "ON 時の値", "Value when ON", "ON 时的值", "ON 時的值", "ON 시의 값" } },
            { "ui.next.outfits_exmenu_detail_default", new[] { "既定値", "Default", "默认值", "預設值", "기본값" } },
            { "ui.next.outfits_exmenu_detail_current", new[] { "現在の値", "Current value", "当前值", "目前的值", "현재 값" } },
            { "ui.next.outfits_exmenu_detail_override", new[] { "現在の上書き", "Current override", "当前覆盖", "目前的覆寫", "현재 오버라이드" } },
            { "ui.next.outfits_exmenu_detail_none", new[] { "上書きなし", "No override", "无覆盖", "無覆寫", "오버라이드 없음" } },
            { "ui.next.outfits_exmenu_detail_turn_off", new[] { "OFF にする", "Turn OFF", "设为 OFF", "設為 OFF", "OFF로 설정" } },
            { "ui.next.outfits_exmenu_detail_reset", new[] { "既定に戻す", "Reset to default", "恢复默认", "還原為預設", "기본값으로 되돌리기" } },
            { "ui.next.outfits_exmenu_detail_open", new[] { "開く", "Open", "打开", "開啟", "열기" } },
            { "ui.next.outfits_exmenu_toggle_off_note", new[] { "OFF にすると値が 0 になります（同じパラメーターを使う値 0 の項目がある場合はそちらが有効になります）。既定値に戻す場合は「既定に戻す」を使ってください。", "Turning this OFF sets the value to 0 (if another item sharing this parameter uses value 0, it becomes active). Use \"Reset to default\" to restore the default value.", "设为 OFF 后值将变为 0（如果共用同一参数的其他项目使用值 0，则该项目将生效）。如需恢复默认值，请使用“恢复默认”。", "設為 OFF 後值將變為 0（如果共用同一參數的其他項目使用值 0，則該項目將生效）。如需還原預設值，請使用「還原為預設」。", "OFF로 설정하면 값이 0이 됩니다(같은 파라미터를 사용하는 다른 항목이 값 0을 사용하면 해당 항목이 활성화됩니다). 기본값으로 되돌리려면 '기본값으로 되돌리기'를 사용하세요." } },
            { "ui.next.outfits_exmenu_toggle_off_note_named", new[] { "OFF にすると値が 0 になり、同じパラメーターを使う「{0}」が有効になります。既定値に戻す場合は「既定に戻す」を使ってください。", "Turning this OFF sets the value to 0 and activates \"{0}\", which shares this parameter. Use \"Reset to default\" to restore the default value.", "设为 OFF 后值将变为 0，并启用共用同一参数的“{0}”。如需恢复默认值，请使用“恢复默认”。", "設為 OFF 後值將變為 0，並啟用共用同一參數的「{0}」。如需還原預設值，請使用「還原為預設」。", "OFF로 설정하면 값이 0이 되고, 같은 파라미터를 사용하는 '{0}'이(가) 활성화됩니다. 기본값으로 되돌리려면 '기본값으로 되돌리기'를 사용하세요." } },
            { "ui.next.outfits_exmenu_puppet_range_warning", new[] { "保存済みの値（{0}）はこのパペットの範囲（{1}〜{2}）外のため、表示のみ範囲内に丸めています。スライダーを操作すると範囲内の値で保存されます。", "The saved value ({0}) is outside this puppet's range ({1} to {2}) and is clamped for display only. Adjusting the slider saves a value within range.", "已保存的值（{0}）超出此木偶的范围（{1} 至 {2}），仅在显示时截断至范围内。操作滑块后会以范围内的值保存。", "已儲存的值（{0}）超出此木偶的範圍（{1} 至 {2}），僅在顯示時截斷至範圍內。操作滑桿後會以範圍內的值儲存。", "저장된 값({0})이 이 퍼펫의 범위({1}~{2})를 벗어나 표시할 때만 범위 내로 클램프됩니다. 슬라이더를 조작하면 범위 내의 값으로 저장됩니다." } },
            { "ui.next.outfits_exmenu_unreached_title", new[] { "メニューから操作できない上書き", "Overrides not reachable from the menu", "菜单无法操作的覆盖", "選單無法操作的覆寫", "메뉴에서 조작할 수 없는 오버라이드" } },
            { "ui.next.outfits_exmenu_unreached_note", new[] { "次のパラメーターは EX メニューから編集・解除できない保存済みの上書きです。ここから個別に既定に戻せます。", "These saved overrides cannot be edited or cleared from the EX menu controls. You can reset them individually here.", "以下已保存的覆盖无法通过 EX 菜单控件编辑或清除，可在此逐项恢复默认。", "以下已儲存的覆寫無法透過 EX 選單控制項編輯或清除，可在此逐項還原為預設。", "다음 저장된 오버라이드는 EX 메뉴 컨트롤에서 편집하거나 해제할 수 없습니다. 여기에서 개별적으로 기본값으로 되돌릴 수 있습니다." } }
        });
    }
}
