# Net Merge for OpenWrt 0.1.0

MIT。net-merge 0.3.7（2b333a3）と作業ツリーのWindows版の帯域・転送時間推定を利用。OpenWrt版の実行時にデスクトップ環境、TUN、gVisor、tun2socksは不要です。

## 導入条件

今回のAPKは aarch64_cortex-a53、OpenWrt SNAPSHOT、apk用です。実機の記録は OPPO CKB01、qualcommax/ipq807x、r39248+13-4fa2eaec7f、カーネル6.18.67、overlay空き38.5 MiB、RAM 413208 KiBです。SDKは同じターゲットの r39348-b9ebc82043 を使いました。実機の現時点の空き容量、カーネルABI、パッケージ配布元は未確認です。

標準のfirewall4、LuCI、netifd、WANごとのデフォルト経路が前提です。IPv4は各WANのマスカレード、LANからの転送許可が必要です。既存の network / firewall 設定は書き換えません。USBテザリングやWi-Fiのドライバーと接続設定は導入容量に含みません。管理接続を残したまま確認してください。

予約範囲は inet net_merge、mark 0x4e4d0001〜0x4e4d0010、経路表27401〜27416、ルール優先度27400〜27416、経路プロトコル197。mwan3、pbr、VPN等と併用する場合は、mark、優先順位、経路表の競合を確認してください。既存のmarkがある通信は割り当てません。

## APKの確認と導入

3個のAPK、SHA256SUMS、net-merge-public.pemを同じ一時ディレクトリに配置します。公開鍵のSHA-256は 9b4f98f6e2b235fbaaa83d2eea629c67472907a0b3e8b838dfc3959b50481c85 です。配布版の一時署名鍵です。以下はルーター上での確認用です。

```sh
ubus call system board
df -h /overlay
apk info -v kernel
sha256sum -c SHA256SUMS
keys="$(mktemp -d /tmp/net-merge-keys.XXXXXX)"
cp /etc/apk/keys/*.pem "$keys/"
cp net-merge-public.pem "$keys/"
apk --keys-dir "$keys" add --simulate ./net-merge-*.apk ./luci-app-net-merge-*.apk ./luci-i18n-net-merge-ja-*.apk
```

カーネルに一致する kmod-nf-conntrack-netlink、kmod-nft-connlimit、kmod-nf-conncount を解決できることが必要です。ABI不一致、未充足の依存、既存システムの更新や削除が出た場合は導入を中止します。確認後に導入する場合のみ上の最後のコマンドから `--simulate` を外します。署名検証を無効にする必要はありません。

## LuCI

「ネットワーク → Net Merge」を開きます。初期状態はOFF、自動起動OFF、対象LANは lan、WANは wan です。WANを追加し、各回線に重複しない固定スロット番号1〜16を割り当てて「保存＆適用」を使います。LANは空白区切りの論理名です。有線、USB、Wi-Fiの区別はnetifd側で管理します。

- 数字の小さい優先順位を先に使います。手動はウェイト比、自動は上下別の帯域学習・負荷・接続数・RTT・推定転送時間で新しい通信の比率を更新します。未知の転送量には既存の4 MiBモデルを使います。ゲームモードはUDPの低遅延回線を優先します。
- 自動一時停止は利用可能なIPv4回線が1本で通常経路が使える場合に新規分散を休止します。フェイルオーバー有効時は通常経路の障害時に健全な代替回線を優先します。
- 疎通確認は初期値で 1.1.1.1:443、予備 8.8.8.8:443 へのTCP接続です。IPv6を有効にすると [2606:4700:4700::1111]:443 を使います。任意の到達可能な数値アドレスとポートに変更できます。
- 基準測定は自動実行しません。管理下のHTTPサーバーをIPv4:ポートで指定し保存後に実行します。GET /__down?bytes=8388608 で8 MiBの固定長本文を返し、POST /__up で8 MiBを受信してから2xxを返すサーバーが必要です。1回線ずつ測定し、各方向15秒まで、再測定は5分後です。
- 学習ファイルは /etc/net-merge/learning.json です。更新は変化があるときに原則6時間以上空けます。24時間を超えたデータは起動時に使いません。IP、ゲートウェイ、デバイス名、論理名が同じまま回線を替える場合は回線識別名を変更してください。ログはRAM上に直近32件です。
- CPUはシステム全体、RSSはデーモン、通信量はデバイスの累計、接続数は管理対象のconntrack登録数です。TIME_WAIT等を含み、回線切り替え直後は旧スロットの登録が満了まで残る場合があります。
- 速度制限は対象通信へのパケット破棄方式です。キュー整形ではありません。フローオフロードを使うと一部のフックを通らず、制限が効かないことがあります。UDPの予算を超えた新規通信は標準経路のままです。UDPタイムアウトの拡張が使えない場合はカーネル既定値を使います。
- IPv6はWANに対応する送信元アドレスと委譲プレフィックスに限定します。NAT66は設定しません。単一接続の合算や、送信元IPが変わる障害時の既存TCPの継続は保証しません。
- 緊急停止は `/etc/init.d/net-merge stop` です。強制終了時はprocdで再起動し、再起動できなければ最大約24秒でnftの有効期限が切れ、新規のmark適用を停止します。残存ルールは停止後に `/usr/sbin/net-merge cleanup` で撤去できます。

## 実機外でのビルド

Linux上で対象SDKのmake defconfigを済ませ、Go 1.27、file、LuCIのpo2lmoを用意します。リポジトリ直下で次を実行します。

```sh
SDK=/path/to/sdk PO2LMO=/path/to/po2lmo GOARCH=arm64 sh openwrt/build.sh
```

ビルド済みバイナリを使う場合は BINARY を指定します。CGO_ENABLED=0、-trimpath、-ldflags="-s -w" を使用。SDKのbin/packages以下に3つのAPKが出ます。ビルドごとの公開鍵はSDKから別途取得してください。

テストはLinuxで `go test ./internal/engine ./cmd/net-merge-openwrt` を使います。隔離試験は openwrt/lab のDockerfileで nm-lab-peer を作成し、.tools/net-merge-amd64 を用意して setup.ps1 を実行します。nm-router にバイナリを /tmp/nm としてコピーし、check.py と udp.py を順に実行します。仮想ネットワークは10.211.1〜3.0/24を使用し、WAN側のデフォルト経路は削除します。
