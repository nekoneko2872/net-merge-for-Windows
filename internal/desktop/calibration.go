package desktop

import (
	"context"
	"errors"
	"fmt"
	"io"
	"maps"
	"net"
	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net/http"
	"path/filepath"
	"sync/atomic"
	"time"
)

const calibrationBudget = 80_000_000
const calibrationEndpoint = "https://speed.cloudflare.com"

type CalibrationResult struct {
	Name         string  `json:"name"`
	DownloadMbps float64 `json:"downloadMbps"`
	UploadMbps   float64 `json:"uploadMbps"`
	Bytes        int64   `json:"bytes"`
	Saved        bool    `json:"saved"`
	Error        string  `json:"error,omitempty"`
}
type CalibrationStatus struct {
	Running      bool                `json:"running"`
	Adapter      string              `json:"adapter"`
	Phase        string              `json:"phase"`
	Bytes        int64               `json:"bytes"`
	MaximumBytes int64               `json:"maximumBytes"`
	Results      []CalibrationResult `json:"results"`
}

func (s *Service) CalibrationSnapshot() CalibrationStatus {
	s.mu.Lock()
	defer s.mu.Unlock()
	result := s.calibration
	result.Results = append([]CalibrationResult{}, result.Results...)
	return result
}
func (s *Service) StartCalibration(names []string) error {
	links := s.sched.Snapshot()
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.readOnly {
		return errors.New("確認モードでは速度測定できません。")
	}
	if s.closing || s.calibration.Running {
		return errors.New("測定中または終了処理中です。")
	}
	if len(names) == 0 || len(names) > 16 {
		return errors.New("測定する回線を1〜16本選択してください。")
	}
	selected := []engine.SlotStats{}
	seen := map[string]bool{}
	for _, name := range names {
		if seen[name] {
			continue
		}
		seen[name] = true
		found := false
		for _, link := range links {
			if link.Name != name || !link.Present {
				continue
			}
			cfg := s.config.Adapter(name)
			if cfg.Mode == "excluded" {
				return fmt.Errorf("%s は除外されています。", name)
			}
			if cfg.MonthlyGB > 0 {
				used := uint64(0)
				if usage := s.usage[name]; usage != nil && usage.Period == billingPeriod(time.Now(), cfg.ResetDay) {
					used = usage.Bytes
				}
				if cfg.MonthlyGB*1e9-float64(used) < calibrationBudget*1.1 {
					return fmt.Errorf("%s: 測定に必要な通信量の残量がありません。", name)
				}
			}
			if link.IP == "" && link.IP6 == "" {
				return fmt.Errorf("%s にIPアドレスがありません。", name)
			}
			selected = append(selected, link)
			found = true
			break
		}
		if !found {
			return fmt.Errorf("%s が見つかりません。", name)
		}
	}
	next := s.config
	next.CalibrationPrompted = true
	if err := writeJSON(filepath.Join(s.dir, "desktop-settings.json"), next); err != nil {
		return err
	}
	s.config = next
	s.applyLocked()
	ctx, cancel := context.WithCancel(context.Background())
	s.calibrationCancel = cancel
	s.calibration = CalibrationStatus{Running: true, MaximumBytes: int64(len(selected)) * calibrationBudget, Results: []CalibrationResult{}}
	s.calibrationDone.Add(1)
	go func() { defer s.calibrationDone.Done(); defer cancel(); s.runCalibration(ctx, selected) }()
	return nil
}
func (s *Service) runCalibration(ctx context.Context, links []engine.SlotStats) {
	var total int64
	for _, link := range links {
		if ctx.Err() != nil {
			break
		}
		s.mu.Lock()
		s.calibration.Adapter = link.Name
		s.calibration.Phase = "preparing"
		s.mu.Unlock()
		client, transport := calibrationClient(link)
		result := CalibrationResult{Name: link.Name}
		progress := func(n int64) { s.mu.Lock(); s.calibration.Bytes = max(s.calibration.Bytes, total+n); s.mu.Unlock() }
		phase := func(value string) { s.mu.Lock(); s.calibration.Phase = value; s.mu.Unlock() }
		down, up, bytes, err := measureCapacity(ctx, client, calibrationEndpoint, 64_000_000, 16_000_000, progress, phase)
		transport.CloseIdleConnections()
		result.DownloadMbps, result.UploadMbps, result.Bytes = down, up, bytes
		total += bytes
		if ctx.Err() != nil {
			result.Error = "キャンセルしました。"
		} else if err != nil {
			result.Error = err.Error()
		} else {
			unchanged := false
			for _, current := range s.sched.Snapshot() {
				if current.Present && current.Name == link.Name && current.Index == link.Index && current.IP == link.IP && current.IP6 == link.IP6 {
					unchanged = true
					break
				}
			}
			if !unchanged {
				err = errors.New("測定中に回線が変わったため、基準速度は変更していません。")
			} else {
				err = s.saveCalibration(link.Name, down, up)
			}
			if err == nil {
				result.Saved = true
			} else {
				result.Error = err.Error()
			}
		}
		s.mu.Lock()
		s.calibration.Bytes = total
		s.calibration.Results = append(s.calibration.Results, result)
		s.mu.Unlock()
	}
	s.mu.Lock()
	s.calibration.Running = false
	s.calibrationCancel = nil
	if ctx.Err() != nil {
		s.calibration.Phase = "cancelled"
	} else {
		s.calibration.Phase = "finished"
	}
	s.mu.Unlock()
}
func (s *Service) saveCalibration(name string, down, up float64) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.config
	next.Adapters = maps.Clone(s.config.Adapters)
	adapter := next.Adapter(name)
	adapter.DownloadMbps, adapter.UploadMbps = down, up
	next.Adapters[name] = adapter
	if err := next.Validate(); err != nil {
		return err
	}
	if err := writeJSON(filepath.Join(s.dir, "desktop-settings.json"), next); err != nil {
		return err
	}
	s.config = next
	s.applyLocked()
	return nil
}
func calibrationClient(link engine.SlotStats) (*http.Client, *http.Transport) {
	ip, family := link.IP, "tcp4"
	ipv6 := false
	if ip == "" || link.State != "up" && link.State6 == "up" {
		ip, family, ipv6 = link.IP6, "tcp6", true
	}
	dialer := &net.Dialer{LocalAddr: &net.TCPAddr{IP: net.ParseIP(ip)}, Control: nics.ForceEgress(link.Index, ipv6), Timeout: 5 * time.Second}
	transport := &http.Transport{Proxy: nil, MaxConnsPerHost: 4, MaxIdleConnsPerHost: 4, DisableCompression: true,
		TLSHandshakeTimeout: 5 * time.Second, ResponseHeaderTimeout: 15 * time.Second,
		DialContext: func(ctx context.Context, _ string, address string) (net.Conn, error) {
			return dialer.DialContext(ctx, family, address)
		}}
	return &http.Client{Transport: transport, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}, transport
}

type calibrationCounter struct {
	total  atomic.Int64
	report func(int64)
}

func (c *calibrationCounter) add(n int) {
	if n > 0 {
		value := c.total.Add(int64(n))
		if c.report != nil {
			c.report(value)
		}
	}
}

type countedReader struct {
	reader  io.Reader
	counter *calibrationCounter
}

func (c countedReader) Read(p []byte) (int, error) {
	n, err := c.reader.Read(p)
	c.counter.add(n)
	return n, err
}

type zeroReader struct{}

func (zeroReader) Read(p []byte) (int, error) { clear(p); return len(p), nil }

// Four parallel streams per direction, with a hard byte budget and a 15s phase
// deadline. Upload bytes are counted while supplied to HTTP; no user file is sent.
func measureCapacity(ctx context.Context, client *http.Client, base string, downBytes, upBytes int64, progress func(int64), phase func(string)) (float64, float64, int64, error) {
	counter := &calibrationCounter{report: progress}
	phase("preparing")
	warmCtx, warmCancel := context.WithTimeout(ctx, 5*time.Second)
	warmErrors := make(chan error, 4)
	for range 4 {
		go func() {
			request, err := http.NewRequestWithContext(warmCtx, "GET", base+"/__down?bytes=0", nil)
			if err != nil {
				warmErrors <- err
				return
			}
			request.Header.Set("User-Agent", "NetMerge/0.4.2 (+https://github.com/net-merge/net-merge)")
			response, err := client.Do(request)
			if err == nil {
				defer response.Body.Close()
				if response.StatusCode != 200 {
					err = fmt.Errorf("速度測定サーバー: HTTP %d", response.StatusCode)
				} else {
					_, err = io.Copy(io.Discard, io.LimitReader(response.Body, 1))
				}
			}
			warmErrors <- err
		}()
	}
	var warmError error
	for range 4 {
		if err := <-warmErrors; err != nil && warmError == nil {
			warmError = err
		}
	}
	warmCancel()
	if warmError != nil {
		return 0, 0, 0, warmError
	}
	measure := func(upload bool, budget int64) (float64, error) {
		phaseCtx, cancel := context.WithTimeout(ctx, 15*time.Second)
		defer cancel()
		started := time.Now()
		before := counter.total.Load()
		var completed atomic.Int64
		errs := make(chan error, 4)
		worker := func() error {
			buffer := make([]byte, 32<<10)
			for remaining := budget / 4; remaining > 0; {
				count := min(int64(1_000_000), remaining)
				method, url := "GET", fmt.Sprintf("%s/__down?bytes=%d", base, count)
				var body io.Reader
				if upload {
					method, url = "POST", base+"/__up"
					body = countedReader{io.LimitReader(zeroReader{}, count), counter}
				}
				request, err := http.NewRequestWithContext(phaseCtx, method, url, body)
				if err != nil {
					return err
				}
				if upload {
					request.ContentLength = count
					request.Header.Set("Content-Type", "application/octet-stream")
				}
				request.Header.Set("Cache-Control", "no-cache")
				request.Header.Set("User-Agent", "NetMerge/0.4.2 (+https://github.com/net-merge/net-merge)")
				response, err := client.Do(request)
				if err != nil {
					return err
				}
				if response.StatusCode != 200 {
					response.Body.Close()
					return fmt.Errorf("速度測定サーバー: HTTP %d", response.StatusCode)
				}
				if upload {
					_, err = io.Copy(io.Discard, io.LimitReader(response.Body, 4096))
				} else {
					var received int64
					// Read through EOF so chunked responses release their framing and
					// the next sample can reuse the established TLS connection.
					received, err = io.CopyBuffer(io.Discard, countedReader{io.LimitReader(response.Body, count+1), counter}, buffer)
					if err == nil && received != count {
						err = io.ErrUnexpectedEOF
					}
				}
				response.Body.Close()
				if err != nil {
					return err
				}
				completed.Add(count)
				remaining -= count
			}
			return nil
		}
		for i := 0; i < 4; i++ {
			go func() {
				err := worker()
				if err != nil {
					cancel()
				}
				errs <- err
			}()
		}
		var first error
		for i := 0; i < 4; i++ {
			if err := <-errs; err != nil && !errors.Is(err, context.DeadlineExceeded) && !errors.Is(err, context.Canceled) && first == nil {
				first = err
			}
		}
		bytes := counter.total.Load() - before
		if upload {
			bytes = completed.Load()
		}
		if ctx.Err() != nil {
			return 0, ctx.Err()
		}
		if first != nil {
			return 0, first
		}
		if bytes < 64<<10 {
			return 0, errors.New("測定に十分なデータを転送できませんでした。")
		}
		return float64(bytes) * 8 / time.Since(started).Seconds() / 1e6, nil
	}
	phase("download")
	down, err := measure(false, downBytes)
	if err != nil {
		return 0, 0, counter.total.Load(), err
	}
	phase("upload")
	up, err := measure(true, upBytes)
	return down, up, counter.total.Load(), err
}
