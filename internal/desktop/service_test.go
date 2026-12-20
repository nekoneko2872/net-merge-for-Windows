package desktop

import (
	"archive/zip"
	"bytes"
	"context"
	"io"
	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestUsageBillingAndCounterReset(t *testing.T) {
	now := time.Date(2026, 11, 5, 12, 0, 0, 0, time.FixedZone("JST", 9*3600))
	if got := billingPeriod(now, 10); got != "2026-10-10" {
		t.Fatal(got)
	}
	u := Usage{}
	u.Observe(100, 200, 1, "2026-10-10")
	u.Observe(150, 220, 1, "2026-10-10")
	if u.Bytes != 70 {
		t.Fatal(u.Bytes)
	}
	u.Observe(2, 3, 1, "2026-10-10")
	if u.Bytes != 70 {
		t.Fatal("counter reset underflowed")
	}
	u.Observe(1000, 2000, 2, "2026-10-10")
	if u.Bytes != 70 {
		t.Fatal("new interface was charged historic traffic")
	}
	u.Observe(1001, 2002, 2, "2026-11-10")
	if u.Bytes != 3 {
		t.Fatal("monthly reset failed", u.Bytes)
	}
}
func TestInvalidSettingsNeverReplaceSavedSettings(t *testing.T) {
	s, err := NewService(t.TempDir(), "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	c := DefaultConfig()
	c.Preset = "latency"
	if err = s.SaveConfig(c); err != nil {
		t.Fatal(err)
	}
	c.Adapters["bad"] = AdapterConfig{Mode: "primary", ResetDay: 31, NotifyPercent: 80}
	if len(s.config.Adapters) != 0 {
		t.Fatal("caller mutated published settings")
	}
	if err = s.SaveConfig(c); err == nil {
		t.Fatal("invalid billing day accepted")
	}
	var saved Config
	if err = readJSON(filepath.Join(s.dir, "desktop-settings.json"), &saved); err != nil {
		t.Fatal(err)
	}
	if len(saved.Adapters) != 0 || saved.Preset != "latency" {
		t.Fatal("invalid write changed persisted config")
	}
}
func TestControlAPIAuthenticationAndReport(t *testing.T) {
	s, err := NewService(t.TempDir(), "test-version", true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	handler := s.Handler("secret")
	call := func(method, path, body, token, origin string) *httptest.ResponseRecorder {
		r := httptest.NewRequest(method, path, strings.NewReader(body))
		if token != "" {
			r.Header.Set("Authorization", "Bearer "+token)
		}
		if origin != "" {
			r.Header.Set("Origin", origin)
		}
		w := httptest.NewRecorder()
		handler.ServeHTTP(w, r)
		return w
	}
	if call("GET", "/api/status", "", "", "").Code != 401 {
		t.Fatal("missing authentication accepted")
	}
	if call("GET", "/api/status", "", "secret", "https://evil.example").Code != 401 {
		t.Fatal("web origin accepted")
	}
	if call("GET", "/api/status", "", "secret", "").Code != 200 {
		t.Fatal("status failed")
	}
	if call("POST", "/api/merging", `{"on":true}`, "secret", "").Code != 400 {
		t.Fatal("inspect mode changed routes")
	}
	if call("PUT", "/api/settings", `{"schema":1,"preset":"bogus"}`, "secret", "").Code != 400 {
		t.Fatal("invalid settings accepted")
	}
	report := call("GET", "/api/report", "", "secret", "")
	if report.Code != 200 {
		t.Fatal(report.Code)
	}
	zr, err := zip.NewReader(bytes.NewReader(report.Body.Bytes()), int64(report.Body.Len()))
	if err != nil {
		t.Fatal(err)
	}
	names := map[string]bool{}
	for _, f := range zr.File {
		names[f.Name] = true
		if f.Name == "status.json" {
			r, _ := f.Open()
			data, _ := io.ReadAll(r)
			r.Close()
			if !bytes.Contains(data, []byte("test-version")) {
				t.Fatal("report lost version")
			}
		}
	}
	if !names["settings.json"] || !names["events.json"] || names["engine.log"] {
		t.Fatal(names)
	}
}
func TestSettingsAndQuotaSurviveRestart(t *testing.T) {
	dir := t.TempDir()
	s, err := NewService(dir, "test", true)
	if err != nil {
		t.Fatal(err)
	}
	cfg := DefaultConfig()
	cfg.Adapters["phone"] = AdapterConfig{Mode: "primary", Metered: true, MonthlyGB: 1, ResetDay: 1, NotifyPercent: 80}
	cfg.Rules = []AppRule{{Executable: "game.exe", Mode: "pin", Adapter: "phone", Fallback: true, Enabled: true}}
	if err = s.SaveConfig(cfg); err != nil {
		t.Fatal(err)
	}
	s.mu.Lock()
	s.usage["phone"] = &Usage{Period: billingPeriod(time.Now(), 1), Bytes: 2e9}
	s.mu.Unlock()
	s.Close()
	next, err := NewService(dir, "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer next.Close()
	if next.config.Rules[0].Executable != "game.exe" || next.usage["phone"].Bytes != 2e9 {
		t.Fatal("restart lost rule or usage")
	}
	next.sched.Update([]nics.Nic{{Name: "phone", IP: []byte{127, 0, 0, 1}, Weight: 1}})
	if next.sched.Acquire(nil) != nil {
		t.Fatal("restart bypassed saved quota")
	}
}
func TestRuleValidationAndFullPathPrecedence(t *testing.T) {
	c := DefaultConfig()
	c.Rules = []AppRule{{Executable: "game.exe", Mode: "pin", Adapter: "Wi-Fi", Enabled: true}, {Executable: "GAME.EXE", Mode: "auto"}}
	if c.Validate() == nil {
		t.Fatal("duplicate rule accepted")
	}
	c.Rules = []AppRule{{Executable: "game.exe", Mode: "pin", Enabled: true}}
	if c.Validate() == nil {
		t.Fatal("missing adapter accepted")
	}
}
func TestSessionLifecycle(t *testing.T) {
	dir := t.TempDir()
	s, err := NewService(dir, "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan error, 1)
	go func() { done <- s.Serve(ctx) }()
	var session Session
	for range 100 {
		if readJSON(filepath.Join(dir, "desktop-session.json"), &session) == nil {
			break
		}
		time.Sleep(5 * time.Millisecond)
	}
	if len(session.Token) != 64 {
		t.Fatal("missing strong token")
	}
	req, _ := http.NewRequest("GET", session.URL+"/api/status", nil)
	req.Header.Set("Authorization", "Bearer "+session.Token)
	client := &http.Client{Timeout: time.Second}
	response, err := client.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	response.Body.Close()
	if response.StatusCode != 200 {
		t.Fatal(response.StatusCode)
	}
	cancel()
	if err = <-done; err != nil {
		t.Fatal(err)
	}
	if _, err = os.Stat(filepath.Join(dir, "desktop-session.json")); !os.IsNotExist(err) {
		t.Fatal("stale session retained")
	}
}
func TestRouteDefaults(t *testing.T) {
	s := &Service{hits: map[string]RuleHit{}}
	cfg := DefaultConfig()
	cfg.Preset = "save-data"
	s.routing.Store(compileRouting(cfg))
	route := s.routeFor(engine.Flow{})
	if !route.SaveData || !route.Fallback {
		t.Fatal(route)
	}
}

func TestReportRedactsPrivateDetails(t *testing.T) {
	s, err := NewService(t.TempDir(), "test", true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	cfg := DefaultConfig()
	cfg.Rules = []AppRule{{Executable: filepath.Join("private-directory", "game.exe"), Mode: "auto", Enabled: true}}
	if err = s.SaveConfig(cfg); err != nil {
		t.Fatal(err)
	}
	var buf bytes.Buffer
	s.WriteReport(&buf, false)
	z, err := zip.NewReader(bytes.NewReader(buf.Bytes()), int64(buf.Len()))
	if err != nil {
		t.Fatal(err)
	}
	for _, f := range z.File {
		r, _ := f.Open()
		data, _ := io.ReadAll(r)
		r.Close()
		if bytes.Contains(data, []byte("private-directory")) {
			t.Fatal("private path leaked", f.Name)
		}
	}
}
