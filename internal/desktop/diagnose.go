package desktop

import (
	"context"
	"fmt"
	"io"
	"net"
	"net-merge/internal/nics"
	"net/http"
	"strings"
	"sync"
	"time"
)

// Diagnose tests each link explicitly; a TCP handshake alone cannot identify a captive portal.
func (s *Service) Diagnose(ctx context.Context) []Diagnosis {
	snapshot := s.sched.Snapshot()
	result := []Diagnosis{}
	var mu sync.Mutex
	var wg sync.WaitGroup
	for _, link := range snapshot {
		if !link.Present || link.IP == "" {
			continue
		}
		wg.Add(1)
		go func() {
			defer wg.Done()
			dialer := &net.Dialer{LocalAddr: &net.TCPAddr{IP: net.ParseIP(link.IP)}, Control: nics.ForceEgress(link.Index, false), Timeout: 3 * time.Second}
			// DNS is pinned too, so a failed/default route doesn't obscure this adapter's result.
			dialer.Resolver = &net.Resolver{PreferGo: true, Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
				d := net.Dialer{LocalAddr: &net.UDPAddr{IP: net.ParseIP(link.IP)}, Control: nics.ForceEgress(link.Index, false), Timeout: 2 * time.Second}
				return d.DialContext(ctx, "udp4", "1.1.1.1:53")
			}}
			transport := &http.Transport{Proxy: nil, DialContext: func(ctx context.Context, network, address string) (net.Conn, error) {
				return dialer.DialContext(ctx, "tcp4", address)
			}, DisableKeepAlives: true}
			defer transport.CloseIdleConnections()
			client := &http.Client{Transport: transport, Timeout: 5 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
			request, _ := http.NewRequestWithContext(ctx, "GET", "http://www.msftconnecttest.com/connecttest.txt", nil)
			response, err := client.Do(request)
			item := Diagnosis{Code: "reachability", Level: "success", Message: link.Name + ": インターネット接続を確認しました。", Action: "HTTP到達性テストに成功しました。"}
			if err != nil {
				item.Level = "warning"
				item.Message = link.Name + ": 詳細診断に失敗しました。"
				item.Action = "DNS、ファイアウォール、回線契約を確認してください。 " + err.Error()
			} else {
				body, readErr := io.ReadAll(io.LimitReader(response.Body, 4096))
				response.Body.Close()
				if readErr != nil || response.StatusCode != 200 || strings.TrimSpace(string(body)) != "Microsoft Connect Test" {
					item.Code = "portal"
					item.Level = "warning"
					item.Message = link.Name + ": Wi-Fi認証またはHTTP通信の制限がある可能性があります。"
					item.Action = fmt.Sprintf("期待した応答と異なります（HTTP %d）。ブラウザでWi-Fiの認証画面を確認してください。", response.StatusCode)
				}
			}
			mu.Lock()
			result = append(result, item)
			mu.Unlock()
		}()
	}
	wg.Wait()
	if len(result) == 0 {
		result = append(result, Diagnosis{"no-adapter", "warning", "診断できるIPv4回線がありません。", "回線を接続し、IPアドレスとデフォルトゲートウェイを確認してください。"})
	}
	return result
}
