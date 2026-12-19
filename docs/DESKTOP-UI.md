# Desktop UI review, 0.4.2

目的は「回線の状態を確認し、意図した設定を確実に適用できること」です。
視覚表現は機能の区別を補助し、情報や操作を妨げない範囲に限定します。

## 参照したガイド

- [Apple Human Interface Guidelines — Materials](https://developer.apple.com/design/human-interface-guidelines/materials)：Liquid Glassは操作・ナビゲーションの層に限定し、内容を載せる面は読みやすさを優先する。
- [Microsoft — Scroll viewer controls](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/scroll-controls)：縦方向のスクロール、入力手段に合った操作、スクロールバー付近の余白。
- [Nielsen Norman Group — 10 Usability Heuristics](https://www.nngroup.com/articles/ten-usability-heuristics/)：状態の可視化、利用者の制御、慣習との整合、必要な情報への絞り込み、エラーからの回復。
- [Microsoft — DWM system backdrop](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type)：Windows 11 Build 22621以降のDesktop Acrylic。非対応・透明効果無効時はフォールバックする。

これらをWindows/WPF向けに適用した設計で、AppleのプラットフォームUIそのものを再現する実装ではありません。

## 修正した点

| 問題 | 適用した修正 | 検証 |
| --- | --- | --- |
| 宣伝調の見出し・副題が情報を圧迫 | 機能名の見出しに変更。ブランドのコピーを削除し、通常の通知は6秒後に非表示 | 実画面 |
| 半透明の面が同じ階層で重なる | ナビゲーションを薄いガラス、表と数値を濃い面に分離 | 黒・白・青・赤背景への合成コントラスト |
| 表がホイール操作を消費する | 短い表と長い表の端ではページへ引き継ぎ | WPFの実コントロールを使ったイベント検証と実画面 |
| ルール削除が画面内だけに留まる | 専用DELETE APIで設定を即時保存。古い適用履歴を除去 | API・再起動・Windowsの所有プロセスを伴う新規割り当て |
| 接続開始の反応が見えない | 操作直後に読み込み表示・処理名・ボタン名を更新し、処理中の二重実行を防止 | 表示状態と実操作 |
| 初回の速度測定で従量制回線を消費し得る | 明示選択、スキップ、通信量上限、従量制は未選択、進捗、キャンセル | バイト上限・失敗・キャンセル・設定保持テスト |
| 補足説明が常時場所を占める | 技術情報・ルール説明を折りたたむ | 実画面 |

既存TCP接続は移動できません。ルールの削除は即時に保存され、新しい接続から反映します。
既存接続にも反映する際は対象アプリを再接続する必要があり、折りたたみの説明欄にも表示します。

基準速度の測定は[Cloudflareの公開測定エンドポイント](https://github.com/cloudflare/speedtest)へ
4本の並列HTTPS接続を張り、選択した回線の送信元IPと出力インターフェースを固定します。
TLS接続の準備後に測定し、各リクエストを最大1 MB、各方向を最大15秒・指定バイト数までに制限します。
上り速度にはサーバーの応答まで完了したリクエストのバイト数を使い、送信バッファだけで速度を過大評価しないようにします。
ユーザーのファイルや通信履歴はアップロードしません。
