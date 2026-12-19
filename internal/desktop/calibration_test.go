package desktop

import (
	"context"
	"io"
	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func TestMeasurementUsesBoundedSeparateUploadAndDownload(t *testing.T) {
	var received, sent atomic.Int64
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.HasPrefix(r.UserAgent(), "NetMerge/") {
			http.Error(w, "identify the client", 403)
			return
		}
		if r.URL.Path == "/__down" {
			n, _ := strconv.ParseInt(r.URL.Query().Get("bytes"), 10, 64)
			if n > 1_000_000 {
				http.Error(w, "request too large", 403)
				return
			}
			count, _ := io.Copy(w, io.LimitReader(zeroReader{}, n))
			sent.Add(count)
			return
		}
		if r.URL.Path == "/__up" {
			count, _ := io.Copy(io.Discard, r.Body)
			received.Add(count)
			w.Write([]byte("ok"))
			return
		}
		http.NotFound(w, r)
	}))
	defer server.Close()
	var maximum atomic.Int64
	down, up, bytes, err := measureCapacity(context.Background(), server.Client(), server.URL, 8_000_000, 4_000_000, func(n int64) {
		for {
			old := maximum.Load()
			if old >= n || maximum.CompareAndSwap(old, n) {
				break
			}
		}
	}, func(string) {})
	if err != nil {
		t.Fatal(err)
	}
	if sent.Load() != 8_000_000 || received.Load() != 4_000_000 || bytes != 12_000_000 || maximum.Load() != bytes {
		t.Fatalf("wrong byte budget: down %d up %d total %d", sent.Load(), received.Load(), bytes)
	}
	if down <= 0 || up <= 0 {
		t.Fatal("missing independent measurements", down, up)
	}
}

// Optional real-endpoint smoke check, never run by default and never saves a
// reference: NETMERGE_LIVE_CALIBRATION must name the explicitly selected adapter.
func TestLiveCalibrationEndpoint(t *testing.T) {
	name := os.Getenv("NETMERGE_LIVE_CALIBRATION")
	if name == "" {
		t.Skip("live network test is opt-in")
	}
	adapters, _, err := nics.DiscoverNicsDetailed(nil, nil)
	if err != nil {
		t.Fatal(err)
	}
	for _, adapter := range adapters {
		if adapter.Name != name {
			continue
		}
		link := engine.SlotStats{Name: name, Index: adapter.Index, State: "up"}
		if adapter.IP != nil {
			link.IP = adapter.IP.String()
		}
		if adapter.IP6 != nil {
			link.IP6 = adapter.IP6.String()
		}
		if os.Getenv("NETMERGE_LIVE_CALIBRATION_FAMILY") == "6" {
			link.IP = ""
		}
		client, transport := calibrationClient(link)
		defer transport.CloseIdleConnections()
		ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
		defer cancel()
		downBytes, upBytes := int64(1<<20), int64(1<<18)
		if os.Getenv("NETMERGE_LIVE_CALIBRATION_FULL") == "1" {
			downBytes, upBytes = 64_000_000, 16_000_000
		}
		down, up, bytes, err := measureCapacity(ctx, client, calibrationEndpoint, downBytes, upBytes, nil, func(string) {})
		if err != nil {
			t.Fatal(err)
		}
		t.Logf("explicit adapter smoke test: down %.1f / up %.1f Mbps; %d payload bytes; no settings saved", down, up, bytes)
		return
	}
	t.Fatal("explicit adapter not found")
}
func TestFailedOrCancelledMeasurementReturnsNoUsableReference(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { http.Error(w, "unavailable", 503) }))
	defer server.Close()
	down, up, _, err := measureCapacity(context.Background(), server.Client(), server.URL, 1<<20, 1<<19, nil, func(string) {})
	if err == nil || down != 0 || up != 0 {
		t.Fatal("HTTP error produced a reference")
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	_, _, _, err = measureCapacity(ctx, server.Client(), server.URL, 1<<20, 1<<19, nil, func(string) {})
	if err == nil {
		t.Fatal("cancel was ignored")
	}
}
func TestCalibrationAndRuleDeletionPreserveOtherSettingsAfterRestart(t *testing.T) {
	dir := t.TempDir()
	s, err := NewService(dir, "test", true)
	if err != nil {
		t.Fatal(err)
	}
	cfg := DefaultConfig()
	cfg.CalibrationPrompted = true
	cfg.Adapters["phone"] = AdapterConfig{Mode: "backup", Metered: true, MonthlyGB: 5, ResetDay: 12, NotifyPercent: 80, LimitMbps: 3}
	cfg.Rules = []AppRule{{Executable: "game.exe", Mode: "pin", Adapter: "phone", Enabled: true}}
	if err = s.SaveConfig(cfg); err != nil {
		t.Fatal(err)
	}
	s.hits["game.exe"] = RuleHit{Executable: "game.exe", Matches: 12}
	handler := s.Handler("secret")
	request := httptest.NewRequest("DELETE", "/api/rules?executable=GAME.EXE", nil)
	request.Header.Set("Authorization", "Bearer secret")
	response := httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	if response.Code != 200 || len(s.routing.Load().Rules) != 0 || len(s.hits) != 0 {
		t.Fatal("deletion did not publish immediately", response.Body.String())
	}
	if err = s.saveCalibration("phone", 60, 10); err != nil {
		t.Fatal(err)
	}
	if s.config.Adapters["phone"].Mode != "backup" || !s.config.Adapters["phone"].Metered || len(s.config.Rules) != 0 {
		t.Fatal("calibration replaced concurrent settings")
	}
	s.Close()
	next, err := NewService(dir, "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer next.Close()
	if len(next.config.Rules) != 0 || !next.config.CalibrationPrompted || next.config.Adapters["phone"].UploadMbps != 10 {
		t.Fatal("restart lost deletion, prompt choice or calibration")
	}
	var stored Config
	if err = readJSON(filepath.Join(dir, "desktop-settings.json"), &stored); err != nil || len(stored.Rules) != 0 {
		t.Fatal("deletion was only in memory")
	}
}
func TestCalibrationNeedsExplicitUsableAdapterAndWritableMode(t *testing.T) {
	s, err := NewService(t.TempDir(), "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if s.StartCalibration([]string{"phone"}) == nil {
		t.Fatal("inspect mode sent measurement traffic")
	}
	request := httptest.NewRequest("POST", "/api/calibration", strings.NewReader(`{"adapters":["phone"]}`))
	request.Header.Set("Authorization", "Bearer secret")
	response := httptest.NewRecorder()
	s.Handler("secret").ServeHTTP(response, request)
	if response.Code != 400 || s.CalibrationSnapshot().Running {
		t.Fatal("rejected measurement still started")
	}
}
