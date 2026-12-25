# .unitypackage 版の導入

Unity 2022.3 用です。Avatar Transmute は VCC/UPM 版か `.unitypackage` 版のどちらか一方を導入してください。

1. VCC でプレリリースの表示を有効にして、以下の SHIKI パッケージを追加します。配布 ZIP から導入する場合は、各 ZIP を展開し、`package.json` が直下にあるフォルダを VCC の **Settings > Packages > User Packages** に追加してから、対象プロジェクトにインストールします。
   - `com.shiki.avatar-tools-framework`（SHIKI Avatar Tools Framework）— `1.0.0-beta.1`
   - `com.shiki.avatar-dynamics-optimizer`（最適化エンジンを同梱）— `1.0.0-beta.1`
2. Unity の **Window > Package Manager** で、次のパッケージを確認します。不足しているものは `+` > **Add package by name...** から追加します。
   - `com.unity.nuget.newtonsoft-json` — `3.2.1`
   - `com.unity.burst` — `1.8.21`
   - `com.unity.collections` — `2.5.7`
   - `com.unity.mathematics` — `1.3.2`
3. 旧 `.unitypackage` 版から更新する場合は、まず `Assets/AvatarTransmute` 内に自分で保存した設定 `.asset` があれば別の場所へ移します。生成した VRM や軽量化コピーもパッケージフォルダ外に保存されていることを確認してください。次に Unity の **Project** ウィンドウで `Assets/AvatarTransmute` を削除してから、新しい `.unitypackage` をインポートします。これにより配布対象外になった旧 UI ファイルが残ってメニューに重複表示されるのを防げます。`ProjectSettings/AvatarTransmuteWindowState.asset` のアバター設定はそのまま保持されます。
4. 全パッケージのインストールが完了したら `AvatarTransmute-2.0.0-beta.3.unitypackage` をインポートします。
5. **Tools > SHIKI Avatar Tools > Avatar Transmute** から開きます。

`.unitypackage` で導入するときは、SHIKI と Unity の依存パッケージを先に用意してください。
