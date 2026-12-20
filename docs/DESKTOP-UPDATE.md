# Windows版のワンクリック更新を配布する

「設定 → アプリの更新」で、利用者が更新ボタンを押したときだけ、GitHubから取得した新しい安定版をインストールできます。自動チェックは12時間ごとですが、知らない間にダウンロード・実行することはありません。署名がない、署名が合わない、または公開鍵を組み込んでいない場合は、自動実行せず手動保存の案内に戻ります。

## 初回だけ：更新用の鍵を用意する

リポジトリの外に、配布担当者だけがアクセスできる鍵を作ります。以下は Windows の Git Bash など、OpenSSL がある環境で実行します。WSLを使う場合は、後のPowerShellから公開鍵のファイルを参照できる場所を使ってください。

```bash
umask 077
mkdir -p "$HOME/netmerge-release-key"
cd "$HOME/netmerge-release-key"
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:prime256v1 -aes-256-cbc -out private.pem
openssl pkey -in private.pem -pubout -out public.pem
openssl pkey -pubin -in public.pem -outform DER | openssl base64 -A > public-key.b64
```

**公開鍵だけ**をアプリに組み込みます。秘密鍵は GitHub、リポジトリ、配布物、チャットに置かず、暗号化したバックアップを保管してください。一度配布したアプリは組み込んだ鍵の署名だけを信頼します。鍵を替える場合は、新しい鍵を組み込んだ版に手動で入れ替えてください。

## リリースごと：ビルド、署名、公開

1. WindowsのPowerShellでアプリとインストーラーを同じバージョン番号で作ります（例は `0.4.4`）。

   ```powershell
   $publicKey = (Get-Content -Raw "$HOME/netmerge-release-key/public-key.b64").Trim()
   .\scripts\build-desktop.ps1 -Version 0.4.4 -UpdatePublicKey $publicKey
   .\scripts\build-desktop-installer.ps1 -Version 0.4.4
   ```

2. **最終のインストーラー**に署名します。Windowsのコード署名も利用する場合は、そちらを先に行ってください。

   ```bash
   scripts/sign-desktop-update.sh windows-v0.4.4 \
     dist/net-merge-desktop-setup-0.4.4-win-x64.exe \
     "$HOME/netmerge-release-key/private.pem" \
     "$HOME/netmerge-release-key/public.pem"
   ```

3. GitHubの安定リリース `windows-v0.4.4` に `.exe` と同名の `.exe.update-sig` を添付します。公開後にファイルを差し替えるより、次のバージョン番号で再公開してください。
4. **最初の1回は手動導入**です。更新機能のない既存版、公開鍵なしでビルドした版、ポータブル版からはワンクリック更新を実行しません。たとえば公開鍵入りの0.4.4を手動導入し、同じ鍵で署名した0.4.5を公開すると、0.4.4からボタンで更新できます。

この署名はNetMergeが更新元を確認するためのものです。WindowsのAuthenticode署名やSmartScreenの評価とは別で、Windowsの警告は無効にしません。インストール時は通信エンジンを正常終了するため、NetMerge経由の通信が一時的に切れます。更新ではPCを自動再起動しません。

## Windows実機での出荷前確認

- テスト用Windowsアカウントで、旧版を通常のユーザー用インストーラーで導入。回線設定と通信量の記録がある状態で「更新して再起動」を押し、更新後に版番号と設定が残っているか確認します。
- 次に、ポータブル版・署名なし・別鍵・通信中断・空き容量不足で、インストーラーが始まらないことを確認します。テストには本番の秘密鍵や利用者の設定を使わないでください。
- 通信エンジンが停止しないケースは更新を打ち切り、PCや他のプロセスを強制終了しないことを確認します。
