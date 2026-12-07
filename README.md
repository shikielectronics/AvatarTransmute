# Avatar Transmute

Unity 上でアバターの診断・軽量化・VRM 0.x / 1.0 変換を行う Editor 拡張です。SHIKI™ Avatar Tools の一部として配布しています。元のアバターは変更せず、コピーを作って調整・出力します。他の Editor 拡張からは公開 API で呼び出せます。
An Editor extension for Unity that diagnoses, optimizes and converts avatars to VRM 0.x / 1.0, part of SHIKI™ Avatar Tools. (English summary below.)

> **プレリリース（2.0.0-alpha.1）です。** 使う前にプロジェクトをバックアップしてください。変換後の衣装の追従・表情・透明部分・揺れ物とコライダーは、出力先の環境で確認してください。

## 主な機能

- **アバター診断**：メッシュ・ボーン・ウェイト・マテリアル・揺れ物の状態を調べ、変換時の問題と警告をレポートにまとめます。
- **軽量化**：
  - 衣服に隠れた面と、指定した箱の中の面の削除
  - メッシュ単位のポリゴン削減（目標三角形数、用途別プリセット、メッシュごとの比率と固定）
  - ボーン統合
  - BlendShape の保護
  - 最適化エンジンは Avatar Dynamics Optimizer と共通です。
- **VRM 0.x / 1.0 出力**：
  - 表情の自動割り当てと編集
  - VRChat の PhysBone とコライダーから SpringBone への変換
  - VRChat の初期表示（FX の初期ステート）の反映
  - 出力データの検証
  - UniVRM で読み込んだ VRM Prefab の再出力
- **マテリアル**：lilToon から MToon への変換と色の焼き込み、MatCap の反映、同一材質の統合、テクスチャのアトラス化に対応します。
- **Modular Avatar / NDMF / Meshia / AAO 連携**：導入されている場合は、処理済みのコピーを入力に使います。いずれも必須ではありません。
- **cluster 向けプリセット**：VRM 0.x / 1.0 の両方で使えます。出力先サービスでの受け入れを保証するものではありません。
- **プレビュー**：出力した VRM を、モーション・ライティング付きで確認できます。
- **5 言語 UI**：日本語・英語・簡体字・繁体字・韓国語に対応します。
- **公開 API**：設定の適用・軽量化・VRM 出力・診断を、他の Editor 拡張から呼び出せます（下記の API リファレンス）。

## 動作環境

- Unity 2022.3（検証環境 2022.3.22f1）
- 依存パッケージ
  - `com.shiki.avatar-tools-framework`（SHIKI Avatar Tools Framework）`^1.0.0-beta.1`
  - `com.shiki.avatar-dynamics-optimizer`（Avatar Dynamics Optimizer。最適化エンジンを同梱）`^1.0.0-beta.1`
  - `com.unity.burst` 1.8.21、`com.unity.collections` 2.5.7、`com.unity.mathematics` 1.3.2
- 任意
  - UniVRM（VRM 1.0 Prefab の生成とプレビュー）
  - Modular Avatar / NDMF / Meshia / AAO
  - VRChat SDK

## 導入

VCC（VRChat Creator Companion）で、SHIKI の VPM リポジトリ `https://shikielectronics.github.io/vpm-repository/vpm.json` を追加し、プロジェクトに Avatar Transmute を追加します。依存する SHIKI パッケージは自動で導入されます。プレリリースは Settings → Packages → Show Pre-Release Packages を有効にすると表示されます。

1.0.0-beta 系の `.unitypackage` 版を使っていた場合は、`Assets/AvatarTransmute` を削除してから導入してください。自分で保存した設定 `.asset` があれば、事前に別の場所へ移してください。

## 使い方

1. メニューの **Tools → SHIKI Avatar Tools → Avatar Transmute** を開きます。
2. Hierarchy に置いたアバターを選び、診断結果を確認します。
3. 軽量化・VRM 出力の各ページで設定し、出力します。元のアバターとアセットは変更されません。

## 制限事項

- **規格の違い**：
  - VRM 0.x には揺れ物の角度制限を保存する項目がないため、近似して出力します。
  - lilToon の RimShade や逆光などは、MToon では同じ見た目を再現できません。
  - PhysBone の一部の挙動（姿勢に依存する Immobile など）には、SpringBone に対応する機能がありません。
- **揺れ物の変換**：PhysBone から SpringBone への換算は近似です。揺れ方は元と完全には一致しないことがあります。実際に歩く・走る動作での確認が必要です。
- **ポリゴン削減**：形状や表情を守るため、目標の三角形数に届かない場合があります。届かなかった理由は、レポートに記録します。
- **検証範囲**：
  - 出力と再読込の確認は、Unity Editor と導入済みの UniVRM の経路で行っています。
  - 出力先のビューアや実環境での挙動は、別途確認してください。

## ライセンス

独自のコードは [MIT License](LICENSE.md) © 2026 zukki です。同梱・参照している第三者のコードと素材は、[Third Party Notices](Third%20Party%20Notices.md) を参照してください。

## English

**Avatar Transmute** works on a copy of the avatar and never changes the original. Its features are:

- avatar diagnostics
- optimization: hidden-face and box removal, polygon reduction, bone merging
- VRM 0.x / 1.0 export, including expression assignment and PhysBone-to-SpringBone conversion
- lilToon-to-MToon material conversion
- an Editor API for other tools

- **Status:** pre-release (2.0.0-alpha.1). Back up your project and check the output in your target environment.
- **Requirements:**
  - Unity 2022.3
  - SHIKI Avatar Tools Framework and Avatar Dynamics Optimizer, installed automatically by VCC
  - Burst, Collections, Mathematics
- **Open it from:** Tools → SHIKI Avatar Tools → Avatar Transmute.
- **License:** MIT. See Third Party Notices for bundled third-party code and assets.

## API リファレンス

対象バージョンは `2.0.0-alpha.1` です。API バージョンは `3.2` です。

### 呼び出し条件

名前空間は`AvatarTransmute`、入口は`AvatarTransmuteApi`です。Unity Editorのメインスレッド・Edit Modeで使用してください。asmdefを使用する呼び出し側はEditor専用にし、`AvatarTransmute.Editor`を参照します。

設定適用・自動割り当てAPIは渡されたoptionsを変更します。処理中にCompletedから次の変更処理を呼ぶと再入チェックで停止するため、必要ならEditorApplication.delayCall等で後続処理を予約してください。

### プロパティ・イベント

| メンバー | 内容 |
|---|---|
| `const string ApiVersion` | `"3.2"` |
| `bool CanCreateVrmPrefab` | UniVRM10.Vrm10Instance型がロードされているか。インポート成功を保証するものではありません。 |
| `event Action<OperationEvent> Completed` | optimize / export-vrm / create-vrm-prefab / bake-modular-avatar完了時に通知。全API共通のイベントではありません。購読先の例外はログへ記録されます。 |

### メソッド

#### `ApplyDecimatePreset`

```csharp
public static void ApplyDecimatePreset(OptimizationOptions options, float remainingRatio = 0.7f);
```

Unity内デシメートを有効化。remainingRatioは削除率ではなく残す比率です。

#### `ApplyBoneMergePreset`

```csharp
public static void ApplyBoneMergePreset(OptimizationOptions options, float remainingRatio = 0.75f, bool aggressive = false);
```

ボーン統合を設定。Humanoid・物理・Constraint・アニメーション等の保護を有効化します。

#### `ApplyAppearanceReductionPreset`

```csharp
public static void ApplyAppearanceReductionPreset(OptimizationOptions options);
```

外観優先削減とポーズを考慮する隠れ面削除を有効化。通常デシメートとテクスチャ縮小は無効化します。

#### `ApplyClusterPreset`

```csharp
public static void ApplyClusterPreset(OptimizationOptions optimization, VrmExportOptions export);
```

cluster向け設定を適用。version付きのオーバーロードはVRM形式も指定します。

#### `ApplyClusterPreset`

```csharp
public static void ApplyClusterPreset(OptimizationOptions optimization, VrmExportOptions export, VrmSpecVersion version);
```

cluster向け設定を適用。version付きのオーバーロードはVRM形式も指定します。

#### `ApplyStableSpringPreset`

```csharp
public static void ApplyStableSpringPreset(VrmExportOptions options);
```

Stableの揺れ物変換設定を適用し、追加身体Colliderを無効化します。

#### `ApplyVrm0SpringMergePreset`

```csharp
public static void ApplyVrm0SpringMergePreset(VrmExportOptions options, Vrm0SpringMergeMode mode = Vrm0SpringMergeMode.Balanced, int maxRootsPerGroup = 32);
```

VRM0の互換Springグループ統合設定。maxRootsPerGroupは2～128。

#### `ApplyVrm1SpringMergePreset`

```csharp
public static void ApplyVrm1SpringMergePreset(VrmExportOptions options, Vrm1SpringMergeMode mode = Vrm1SpringMergeMode.Balanced, int maxJointsPerSpring = 64);
```

VRM1の連続した互換SpringChain統合設定。maxJointsPerSpringは2～256。

#### `AutoAssignSpringRoots`

```csharp
public static AvatarReport AutoAssignSpringRoots(GameObject avatar, VrmExportOptions options);
```

揺れ物ルートを検出しoptionsへ割り当て、診断を返します。

#### `CreateVrmPrefab`

```csharp
public static VrmPrefabResult CreateVrmPrefab(GameObject avatar, VrmExportOptions options, string outputFolder = "Assets/AvatarTransmuteVRM");
```

VRM1専用。Assets内にVRMとUniVRMコンポーネント付きPrefabを生成。UniVRM1対応パッケージが必要です。

#### `AutoAssignVrc`

```csharp
public static AvatarReport AutoAssignVrc(GameObject avatar, VrmExportOptions options);
```

VRCの表情・揺れ物・Colliderを検出しoptionsへ割り当てます。

#### `GetVrmExpressionPresets`

```csharp
public static string[] GetVrmExpressionPresets();
```

割り当て可能な表情プリセット名の配列コピーを返します。

#### `Analyze`

```csharp
public static AvatarReport Analyze(GameObject avatar);
```

アバターを診断します。

MAまたはMeshiaの未処理コンポーネントを検出した場合は、元のHierarchyを変更せずにNDMFの一時コピーを作成してから診断します。レポートには`NDMF_ANALYSIS_APPLIED`が追加され、処理前後の三角形数が記録されます。NDMFが導入されていない、またはベイクに失敗した場合は、元状態の診断へ`NDMF_ANALYSIS_FAILED`を追加して返します。

#### `AnalyzeCoveredFaces`

```csharp
public static AvatarReport AnalyzeCoveredFaces(GameObject avatar, OptimizationOptions options);
```

隠れ面の削除候補を解析します。

#### `RegisterPass`

```csharp
public static void RegisterPass(IAvatarOptimizationPass pass);
```

軽量化拡張パスを登録。null・空ID・重複IDはArgumentExceptionです。

#### `UnregisterPass`

```csharp
public static void UnregisterPass(string id);
```

IDに一致する軽量化拡張パスを解除します。

#### `OptimizeCopy`

```csharp
public static OptimizationResult OptimizeCopy(GameObject avatar, OptimizationOptions options);
```

コピー上で軽量化し、生成物と前後の診断結果を返します。

#### `ValidateVrm`

```csharp
public static AvatarReport ValidateVrm(GameObject avatar, VrmExportOptions options);
```

VRM出力前の検証結果を返します。

#### `ExportVrm`

```csharp
public static ExportResult ExportVrm(GameObject avatar, VrmExportOptions options, string absolutePath);
```

指定した絶対パスへVRMを出力。VRM1ではUniVRM Prefab生成も試み、生成失敗はVRM_PREFAB_NOT_CREATED警告として残します。

#### `BakeModularAvatarCopy`

```csharp
public static GameObject BakeModularAvatarCopy(GameObject avatar);
```

MA/Meshia/NDMFによるベイク済みのシーンコピーを返します。Meshia Mesh Simplificationの`MeshiaMeshSimplifier`および`MeshiaCascadingAvatarMeshSimplifier`を、Meshiaの公式NDMF処理順序で確定します。返されたコピーを軽量化・VRM出力の入力にしてください。元Hierarchyは変更しません。

#### `HasModularAvatar`

```csharp
public static bool HasModularAvatar(GameObject avatar);
```

MAコンポーネントの有無を確認します。

#### `HasMeshiaMeshSimplification`

```csharp
public static bool HasMeshiaMeshSimplification(GameObject avatar);
```

Meshia Mesh Simplificationの未処理NDMFコンポーネントの有無を確認します。Meshia本体へのコンパイル時依存はなく、パッケージが導入されている場合だけ反射で検出します。

#### `HasPendingNdmfBuild`

```csharp
public static bool HasPendingNdmfBuild(GameObject avatar);
```

MA、Meshia、AAOの未処理コンポーネントがあるか確認します。UIの「NDMFコピーを作成」ボタン表示にも使用しています。

AAOコンポーネントも対象です。`HasAvatarOptimizer(GameObject avatar)` でAAOだけを確認できます。

#### `GetVrcExpressionClips`

```csharp
public static UnityEngine.AnimationClip[] GetVrcExpressionClips(GameObject avatar);
```

表情用AnimationClip候補を検出します。

#### `AssignVrcExpression`

```csharp
public static AvatarReport AssignVrcExpression(GameObject avatar, UnityEngine.AnimationClip clip, float time, string preset, VrmExportOptions options);
```

指定clipのtime時点をpresetへ割り当てます。

### 結果・拡張用の型

| 型 | 公開フィールド・メンバー |
|---|---|
| `OptimizationResult` | `avatar`, `prefabPath`, `reportPath`, `before`, `after` |
| `ExportResult` | `filePath`, `reportPath`, `bytes`, `textureSizeUsed`, `report` |
| `VrmPrefabResult` | `prefab`, `prefabPath`, `vrmAssetPath`, `report` |
| `OperationEvent` | `operation`, `source`, `output`, `outputPath`, `report` |
| `AvatarTransmuteExportException` | `report`に失敗時の診断結果を保持 |
| `IAvatarOptimizationPass` | `string Id { get; }` / `void Execute(GameObject workingCopy, AvatarReport report)`。処理対象は渡されたコピー。元アセットを変更しないでください。 |

設定型は`OptimizationOptions`、`VrmExportOptions`、詳細なフィールド・enumは`Editor/Api/Contracts.cs`を参照してください。

### 出力パスの扱い

`ExportVrm` APIはabsolutePathそのものへ保存します。ウィンドウの「名前/名前.vrm」構成をAPIから作る場合は、呼び出し側でフォルダーを作成し、そのパスを渡します。
VRM1の自動PrefabはVRMがAssets内なら隣へ、Assets外なら`Assets/AvatarTransmuteVRM`内へ参照用VRMと一緒に生成します。既存Prefabは上書きしません。参照元VRMを保持してください。
`CreateVrmPrefab`は独立した従来APIで、outputFolder配下に`VRM_<GUID>/Avatar.vrm`と`Avatar_VRM.prefab`を生成します。

### 使用例（Editorスクリプト内）

```csharp
using System.IO;
using AvatarTransmute;
using UnityEngine;

public static class TransmuteExample
{
    public static ExportResult Export(GameObject avatar, string directory, string name)
    {
        var options = new VrmExportOptions { vrmVersion = VrmSpecVersion.Vrm1 };
        AvatarTransmuteApi.AutoAssignVrc(avatar, options);
        var folder = Path.Combine(directory, name);
        Directory.CreateDirectory(folder);
        return AvatarTransmuteApi.ExportVrm(
            avatar, options, Path.GetFullPath(Path.Combine(folder, name + ".vrm")));
    }
}
```

nameはファイル名として使用できる単一要素を渡してください。診断結果は`result.report`で確認できます。ファイル保存・変換は例外を送出する場合があるため、呼び出し側で処理してください。

### 不具合の問い合わせ

Avatar Transmute ウィンドウ右上の **ヘルプ** メニューから **問い合わせ・診断** を開きます。

1. 件名、再現手順、期待した結果、実際の結果を記入します。
2. 「問い合わせデータを作成・更新して確認」で診断データを作成します。Sceneや設定を変更した場合は更新してください。
3. 確認用JSONまたは問い合わせZIPを保存します。ZIPには `diagnostics.json` と `issue.md` のみを収録します。
4. 本文をコピーし、GitHub Issuesの問い合わせ画面で貼り付けてZIPを添付します。Discordなどにも同じZIPを添付できます。自動投稿・自動アップロードは行いません。

GitHub Issuesは公開のため、添付前にデータを確認してください。未ログイン・Issues無効・ネットワーク未接続の場合もローカル保存は使用できます。問い合わせ本文の下書きは現在のUnityセッション中、閉じて開き直しても保持します。

診断JSON（schemaVersion 1）にはツール/API/Unity/OS/GPU/パッケージ版、出力・軽量化設定、構造ID付き骨階層、Humanoid参照、メッシュ・BlendShapeの集計と現在値、バインド行列、材質パラメータと画像寸法、揺れ物・コライダー・Constraintの設定と参照先を記録します。出力処理が構造生成まで進んだ場合は、最後に生成した骨・表情・揺れ物の構造も記録します。同一オブジェクト上の複数コンポーネントはcomponentIndexで区別できます。

処理中の例外は現在のUnityセッションで直近80件まで収集し、段階・日時・スタックを記録します。ツールに関係する例外に限定し、Editor.log全体は収集しません。通常のVRM出力レポートにも `diagnosticsJson` を追加します。メイン画面のJSON保存は同じ診断形式です。

メッシュ頂点・面のデータ、テクスチャ画像、VRM本体、AnimationClip本体は含みません。既定では既知のオブジェクト等の名前を置換し、一般的なローカルパスとメールを除去します。自由記述や任意のログ文字列の完全な匿名化は保証できません。共有したくない記述は削除してください。

このレポートは参照切れや設定・変換処理の調査に役立ちますが、テクスチャ・形状・実行先アプリに依存する全不具合を本体なしで再現できるものではありません。コンパイルエラーでツール自体が起動しない場合は、まずConsoleのエラー本文を共有してください。

#### `CreateSupportReport`

```csharp
public static string CreateSupportReport(GameObject avatar,
    VrmExportOptions export = null, OptimizationOptions optimization = null,
    AvatarReport report = null, bool includeNames = false);
```

Editorのメインスレッドで診断JSON文字列を取得します。avatarがnullでも環境・例外情報を取得できます。ファイル保存や外部送信はしません。診断セクションの収集失敗は `collectionWarnings` に記録します。

### 表情の再検出

`AvatarTransmuteApi.AutoAssignExpressions(GameObject avatar, VrmExportOptions options)` は揺れ物の状態に依存せず、口形・まばたき・感情表情を検出します。既存割当を保持するため、再設定したい表情は表情タブの解除ボタンから解除して再検出してください。未解決の場合はクリップを指定して割当するか、BlendShapeの検索から追加し、重みと顔プレビューを確認してください。MA衣装は最終コピーにベイクしてから最終的な出力設定を確認してください。
