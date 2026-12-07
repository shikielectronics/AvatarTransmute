# Third-party notices

Avatar Transmute の独自コードには [MIT ライセンス](LICENSE.md)が適用されます。同梱の第三者コード、第三者の実装を参照した処理、同梱素材の出典とライセンスは以下のとおりです。

## コード

- UnityMeshSimplifier (MIT) は `Editor/ThirdParty/MeshSimplifier/` に同梱しています。[ライセンス](Editor/ThirdParty/MeshSimplifier/LICENSE.md) · [出典と変更点](Editor/ThirdParty/MeshSimplifier/NOTICE.md)
- Newtonsoft.Json 13.0.2 (MIT, Copyright (c) 2007 James Newton-King) を `Editor/ThirdParty/NewtonsoftJson/` に同梱しています。他パッケージの Newtonsoft.Json と競合しないよう、名前空間を `AvatarTransmute.ThirdParty.Newtonsoft.Json` に変更し、独自のアセンブリとしてビルドしています（各ファイル冒頭に変更点を記載）。[ライセンス](ThirdParty/Newtonsoft.Json-LICENSE.txt) · [出典](https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.2)
- lilToon (MIT) の色・影のベイク処理を `Editor/Vrm/LilToonBaker.cs` で参照しています。[ライセンス](ThirdParty/lilToon-LICENSE.txt) · [出典](https://github.com/lilxyzw/lilToon)
- UniVRM (MIT) の MToon 1.0 移行処理を `Editor/Vrm/MaterialWriter.cs` で参照しています。`Editor/Vrm/SpringResponseModel.cs` の VRM 0.x と VRM 1.0 の揺れ物モデルは、SoulFlame VRM Exporter 0.7.2 に同梱された UniVRM v0.131.2 の更新式に基づきます。VRM 1.0 の更新式の出典は UniGLTF (`com.vrmc.gltf`) です。[UniVRM のライセンス](ThirdParty/UniVRM-LICENSE.txt) · [UniGLTF のライセンス](ThirdParty/UniGLTF-LICENSE.txt) · [MToon の出典](https://github.com/vrm-c/UniVRM/blob/f3479190c330ec6ecd2b40be919285aa93a53aff/Assets/VRMShaders/VRM10/MToon10/Runtime/MToon10Migrator.cs) · [SpringBone の出典](https://github.com/vrm-c/UniVRM/tree/v0.131.2)

## プレビューモーション

`Editor/PreviewMotions/*.anim` の 10 ファイルは、Quaternius の Universal Animation Library (Standard) v3.0 (2026-06-16) から Humanoid AnimationClip として抽出したものです。[配布元](https://quaternius.itch.io/universal-animation-library) · [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) · "Models by @Quaternius" · [ライセンス全文](ThirdParty/UniversalAnimationLibrary-LICENSE.txt)
