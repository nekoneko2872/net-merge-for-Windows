package desktop

import (
	"archive/zip"
	"context"
	"crypto/rand"
	"crypto/subtle"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net-merge/internal/platform"
	"net-merge/internal/tun"
)

type Notice struct {
	ID      string    `json:"id"`
	Level   string    `json:"level"`
	Message string    `json:"message"`
	At      time.Time `json:"at"`
}
type Diagnosis struct {
	Code    string `json:"code"`
	Level   string `json:"level"`
	Message string `json:"message"`
	Action  string `json:"action"`
}
type LinkStatus struct {
	AvailableDownloadMbps float64 `json:"availableDownloadMbps"`
	AvailableUploadMbps   float64 `json:"availableUploadMbps"`
	Name                  string  `json:"name"`
	State                 string  `json:"state"`
	IP                    string  `json:"ip"`
	IP6                   string  `json:"ip6"`
	Mode                  string  `json:"mode"`
	DownMbps              float64 `json:"downMbps"`
	UpMbps                float64 `json:"upMbps"`
	RTTMillis             float64 `json:"rttMillis"`
	Active                int64   `json:"active"`
	UsageGB               float64 `json:"usageGB"`
	Period                string  `json:"period"`
	QuotaGB               float64 `json:"quotaGB"`
	Metered               bool    `json:"metered"`
	Blocked               bool    `json:"blocked"`
	LimitMbps             float64 `json:"limitMbps"`
	DownloadCapacityMbps  float64 `json:"downloadCapacityMbps"`
	UploadCapacityMbps    float64 `json:"uploadCapacityMbps"`
	DownloadWeight        float64 `json:"downloadWeight"`
	UploadWeight          float64 `json:"uploadWeight"`
	CurrentWeight         float64 `json:"currentWeight"`
	BalancingDirection    string  `json:"balancingDirection"`
	Busy                  int64   `json:"busy"`
	Assigned              int64   `json:"assigned"`
	ViaDownMbps           float64 `json:"viaDownMbps"`
	ViaUpMbps             float64 `json:"viaUpMbps"`
}
type RuleHit struct {
	Executable string    `json:"executable"`
	Matches    uint64    `json:"matches"`
	LastMatch  time.Time `json:"lastMatch"`
}
type Status struct {
	CalibrationAvailable bool         `json:"calibrationAvailable"`
	CPUCount             int          `json:"cpuCount"`
	CPUThreads           int          `json:"cpuThreads"`
	WorkloadModels       int          `json:"workloadModels"`
	Version              string       `json:"version"`
	BalancingVersion     int          `json:"balancingVersion"`
	Mode                 string       `json:"mode"`
	ReadOnly             bool         `json:"readOnly"`
	Since                time.Time    `json:"since"`
	Updated              time.Time    `json:"updated"`
	Preset               string       `json:"preset"`
	IPv6                 string       `json:"ipv6"`
	DownMbps             float64      `json:"downMbps"`
	UpMbps               float64      `json:"upMbps"`
	MemoryMB             float64      `json:"memoryMB"`
	CPUPercent           float64      `json:"cpuPercent"`
	Goroutines           int          `json:"goroutines"`
	Links                []LinkStatus `json:"links"`
	Diagnoses            []Diagnosis  `json:"diagnoses"`
	Notices              []Notice     `json:"notices"`
	RuleHits             []RuleHit    `json:"ruleHits"`
	UnresolvedFlows      uint64       `json:"unresolvedFlows"`
	LastError            string       `json:"lastError"`
}
type Service struct {
	calibration       CalibrationStatus
	calibrationCancel context.CancelFunc
	calibrationDone   sync.WaitGroup
	closing           bool
	mu                sync.Mutex
	switchMu          sync.Mutex
	dir, version      string
	readOnly          bool
	config            Config
	routing           atomic.Pointer[Config]
	usage             map[string]*Usage
	notices           []Notice
	notified          map[string]bool
	hits              map[string]RuleHit
	unresolved        uint64
	skipped           []nics.Skip
	lastError         string
	since             time.Time
	sched             *engine.Scheduler
	bal               *engine.Balancer
	tun               *tun.Tun
	owners            OwnerResolver
	stop              chan struct{}
	stopped           chan struct{}
	shutdown          chan struct{}
	stopOnce          sync.Once
	stats             processSampler
}

func NewService(dir, version string, readOnly bool) (*Service, error) {
	runtime.GOMAXPROCS(runtime.NumCPU())
	if err := os.MkdirAll(dir, 0700); err != nil {
		return nil, err
	}
	if err := secureDir(dir); err != nil {
		return nil, err
	}
	s := &Service{dir: dir, version: version, readOnly: readOnly, config: DefaultConfig(), usage: map[string]*Usage{}, notified: map[string]bool{}, hits: map[string]RuleHit{}, since: time.Now(), stop: make(chan struct{}), stopped: make(chan struct{}), shutdown: make(chan struct{})}
	if err := readJSON(filepath.Join(dir, "desktop-settings.json"), &s.config); err != nil && !os.IsNotExist(err) {
		return nil, fmt.Errorf("read settings: %w", err)
	}
	if err := s.config.Validate(); err != nil {
		return nil, err
	}
	if err := readJSON(filepath.Join(dir, "desktop-usage.json"), &s.usage); err != nil && !os.IsNotExist(err) {
		return nil, fmt.Errorf("read usage: %w", err)
	}
	if s.usage == nil {
		s.usage = map[string]*Usage{}
	}
	ns, skips, err := nics.DiscoverNicsDetailed(nil, nil)
	if err != nil {
		return nil, err
	}
	s.skipped = skips
	s.sched = engine.NewScheduler(ns)
	s.sched.SetAuto(true)
	var learning engine.LearnedBandwidth
	if err := readJSON(filepath.Join(dir, "desktop-learning.json"), &learning); err == nil {
		s.sched.ImportLearning(learning)
	} else if !os.IsNotExist(err) {
		s.lastError = "保存済みの学習データを読み込めなかったため、再学習します。"
	}
	s.bal = engine.NewBalancer(s.sched)
	s.bal.RouteFor = s.routeFor
	s.tun = tun.New(s.bal)
	s.applyLocked()
	go s.sched.RunProbes(s.stop)
	go s.loop()
	return s, nil
}
func (s *Service) Close() {
	s.stopOnce.Do(func() {
		s.mu.Lock()
		s.closing = true
		if s.calibrationCancel != nil {
			s.calibrationCancel()
		}
		s.mu.Unlock()
		s.calibrationDone.Wait()
		close(s.stop)
		<-s.stopped
		s.switchMu.Lock()
		s.tun.Close()
		s.switchMu.Unlock()
		s.mu.Lock()
		_ = writeJSON(filepath.Join(s.dir, "desktop-usage.json"), s.usage)
		_ = writeJSON(filepath.Join(s.dir, "desktop-learning.json"), s.sched.ExportLearning())
		s.mu.Unlock()
	})
}
func (s *Service) loop() {
	defer close(s.stopped)
	ticker := time.NewTicker(time.Second)
	defer ticker.Stop()
	last := time.Now()
	ticks := 0
	for {
		select {
		case <-s.stop:
			return
		case now := <-ticker.C:
			ticks++
			if ticks%3 == 0 {
				if ns, skips, err := nics.DiscoverNicsDetailed(nil, nil); err == nil {
					s.sched.Update(ns)
					s.mu.Lock()
					s.skipped = skips
					s.mu.Unlock()
				}
			}
			s.sched.Tick(now.Sub(last))
			last = now
			snap := s.sched.Snapshot()
			s.mu.Lock()
			for _, link := range snap {
				if !link.Present {
					continue
				}
				in, out, ok := nics.Octets(link.Index)
				if !ok {
					continue
				}
				u := s.usage[link.Name]
				if u == nil {
					u = &Usage{}
					s.usage[link.Name] = u
				}
				cfg := s.config.Adapter(link.Name)
				u.Observe(in, out, link.Index, billingPeriod(now, cfg.ResetDay))
				if cfg.MonthlyGB > 0 {
					percent := float64(u.Bytes) / 1e9 / cfg.MonthlyGB * 100
					if percent >= float64(cfg.NotifyPercent) {
						s.noticeLocked(link.Name+u.Period+"threshold", "warning", fmt.Sprintf("%s: 今月の通信量が %.0f%% に達しました。", link.Name, percent))
					}
					if percent >= 100 {
						s.noticeLocked(link.Name+u.Period+"limit", "warning", link.Name+": 通信量の上限に達したため、新規接続の割り当てを停止しました。")
					}
				}
			}
			s.applyPoliciesLocked()
			if ticks%10 == 0 {
				_ = writeJSON(filepath.Join(s.dir, "desktop-learning.json"), s.sched.ExportLearning())
				if err := writeJSON(filepath.Join(s.dir, "desktop-usage.json"), s.usage); err != nil {
					s.lastError = "通信量の保存: " + err.Error()
				}
			}
			s.mu.Unlock()
		}
	}
}
func (s *Service) noticeLocked(id, level, message string) {
	if s.notified[id] {
		return
	}
	s.notified[id] = true
	if len(s.notified) > 2048 {
		s.notified = map[string]bool{id: true}
	}
	s.notices = append(s.notices, Notice{id, level, message, time.Now()})
	if len(s.notices) > 100 {
		s.notices = s.notices[len(s.notices)-100:]
	}
}
func (s *Service) applyPoliciesLocked() {
	policies := map[string]engine.LinkPolicy{}
	for name, c := range s.config.Adapters {
		blocked := false
		if u := s.usage[name]; u != nil && u.Period == billingPeriod(time.Now(), c.ResetDay) {
			blocked = c.MonthlyGB > 0 && float64(u.Bytes) >= c.MonthlyGB*1e9
		}
		policies[name] = engine.LinkPolicy{Mode: c.Mode, Metered: c.Metered, Blocked: blocked, DownloadMbps: c.DownloadMbps, UploadMbps: c.UploadMbps}
	}
	s.sched.SetPolicies(policies)
}
func (s *Service) applyLocked() {
	limits := map[string]float64{}
	for name, c := range s.config.Adapters {
		limits[name] = c.LimitMbps
	}
	s.sched.SetLimits(limits)
	v6, _ := engine.ParseV6Mode(s.config.IPv6)
	s.bal.SetV6Mode(v6)
	// Config maps and slices published here are immutable until replaced by the next save.
	cfg := s.config
	s.routing.Store(&cfg)
	s.applyPoliciesLocked()
}
func (s *Service) SaveConfig(c Config) error {
	if err := c.Validate(); err != nil {
		return err
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := writeJSON(filepath.Join(s.dir, "desktop-settings.json"), c); err != nil {
		return err
	}
	// Own the collections before publishing an immutable routing snapshot.
	data, err := json.Marshal(c)
	if err != nil {
		return err
	}
	var owned Config
	if err = json.Unmarshal(data, &owned); err != nil {
		return err
	}
	s.config = owned
	s.pruneRuleHitsLocked()
	s.applyLocked()
	return nil
}
func (s *Service) routeFor(f engine.Flow) engine.Route {
	c := s.routing.Load()
	r := engine.Route{Fallback: true, LowLatency: c.Preset == "latency", SaveData: c.Preset == "save-data"}
	any := false
	for _, rule := range c.Rules {
		if rule.Enabled {
			any = true
			break
		}
	}
	if !any {
		return r
	}
	owner := s.owners.Resolve(f)
	if owner.Executable == "" {
		s.mu.Lock()
		s.unresolved++
		s.mu.Unlock()
		return r
	}
	// A full executable path has precedence over a filename-only rule.
	for _, full := range []bool{true, false} {
		for _, rule := range c.Rules {
			if !rule.Enabled {
				continue
			}
			isFull := strings.ContainsAny(rule.Executable, "/\\")
			if isFull != full {
				continue
			}
			match := strings.EqualFold(rule.Executable, owner.Executable)
			if !isFull {
				match = strings.EqualFold(rule.Executable, filepath.Base(owner.Executable))
			}
			if !match {
				continue
			}
			switch rule.Mode {
			case "pin":
				r.Adapter, r.Fallback = rule.Adapter, rule.Fallback
			case "latency":
				r.LowLatency, r.SaveData = true, false
			case "save-data":
				r.LowLatency, r.SaveData = false, true
			}
			s.mu.Lock()
			hit := s.hits[rule.Executable]
			hit.Executable = rule.Executable
			hit.Matches++
			hit.LastMatch = time.Now()
			s.hits[rule.Executable] = hit
			s.mu.Unlock()
			return r
		}
	}
	return r
}
func (s *Service) SetMerging(on bool) error {
	s.switchMu.Lock()
	defer s.switchMu.Unlock()
	if on && s.readOnly {
		return errors.New("確認モードでは通信経路を変更できません。通常起動してください。")
	}
	var err error
	if on {
		if !platform.IsAdmin() {
			err = errors.New("通信の開始には管理者権限が必要です。アプリを通常起動し、Windowsの確認画面を承認してください。")
		} else if err = platform.CheckDriver(); err == nil {
			err = s.tun.On()
		}
	} else {
		s.tun.Off()
	}
	s.mu.Lock()
	if err != nil {
		s.lastError = err.Error()
	} else {
		s.lastError = ""
	}
	s.mu.Unlock()
	return err
}
func (s *Service) Snapshot() Status {
	links := s.sched.Snapshot()
	on := s.tun.IsOn()
	s.mu.Lock()
	defer s.mu.Unlock()
	var mem runtime.MemStats
	runtime.ReadMemStats(&mem)
	workingSet, cpu := s.stats.sample()
	st := Status{Version: s.version, Mode: "paused", ReadOnly: s.readOnly, Since: s.since, Updated: time.Now(), Preset: s.config.Preset, IPv6: s.bal.V6State(), MemoryMB: float64(mem.HeapAlloc) / 1048576, Goroutines: runtime.NumGoroutine(), Links: []LinkStatus{}, Diagnoses: []Diagnosis{}, Notices: append([]Notice{}, s.notices...), RuleHits: []RuleHit{}, UnresolvedFlows: s.unresolved, LastError: s.lastError}
	if on {
		st.Mode = "merging"
	}
	st.BalancingVersion = 2
	st.CalibrationAvailable = true
	st.CPUCount, st.CPUThreads, st.WorkloadModels = runtime.NumCPU(), runtime.GOMAXPROCS(0), s.sched.WorkloadModels()
	if workingSet > 0 {
		st.MemoryMB = float64(workingSet) / 1048576
	}
	st.CPUPercent = cpu
	if s.readOnly {
		st.Mode = "inspect"
	}
	usable := 0
	participating := 0
	for _, link := range links {
		if !link.Present {
			continue
		}
		c := s.config.Adapter(link.Name)
		u := s.usage[link.Name]
		item := LinkStatus{Name: link.Name, State: link.State, IP: link.IP, IP6: link.IP6, Mode: c.Mode, DownMbps: link.LinkIn * 8 / 1e6, UpMbps: link.LinkOut * 8 / 1e6, RTTMillis: link.RTTMillis, Active: link.Active, QuotaGB: c.MonthlyGB, Metered: c.Metered, LimitMbps: c.LimitMbps}
		item.DownloadCapacityMbps, item.UploadCapacityMbps = link.DownloadCapacityMbps, link.UploadCapacityMbps
		item.DownloadWeight, item.UploadWeight, item.CurrentWeight = link.DownloadWeight, link.UploadWeight, link.Weight
		item.BalancingDirection, item.Busy, item.Assigned = link.Direction, link.Busy, link.Total
		item.ViaDownMbps, item.ViaUpMbps = link.RateIn*8/1e6, link.RateOut*8/1e6
		item.AvailableDownloadMbps, item.AvailableUploadMbps = link.AvailableDownloadMbps, link.AvailableUploadMbps
		if link.State6 == "up" && link.State != "up" {
			item.State = "up"
			item.RTTMillis = link.RTT6Millis
			item.DownloadCapacityMbps, item.UploadCapacityMbps = link.DownloadCapacity6Mbps, link.UploadCapacity6Mbps
			item.DownloadWeight, item.UploadWeight, item.CurrentWeight = link.DownloadWeight6, link.UploadWeight6, link.Weight6
			item.BalancingDirection = link.Direction6
			item.AvailableDownloadMbps, item.AvailableUploadMbps = link.AvailableDownload6Mbps, link.AvailableUpload6Mbps
		}
		if u != nil {
			item.UsageGB = float64(u.Bytes) / 1e9
			item.Period = u.Period
			item.Blocked = c.MonthlyGB > 0 && u.Period == billingPeriod(time.Now(), c.ResetDay) && item.UsageGB >= c.MonthlyGB
		}
		st.Links = append(st.Links, item)
		st.DownMbps += item.DownMbps
		st.UpMbps += item.UpMbps
		if c.Mode != "excluded" && !item.Blocked {
			participating++
			if item.State == "up" {
				usable++
			}
		}
		if item.State == "no internet" {
			st.Diagnoses = append(st.Diagnoses, Diagnosis{"no-internet", "warning", link.Name + ": インターネットへの到達を確認できません。", "Wi-Fiの認証画面、テザリング、回線契約を確認してください。詳細診断で認証ページも検査できます。"})
		}
		if item.Blocked {
			st.Diagnoses = append(st.Diagnoses, Diagnosis{"quota", "warning", link.Name + ": 今月の通信量上限に達しています。", "新規割り当てを停止しています。既存接続と直接接続するアプリの通信は継続します。"})
		}
	}
	if participating < 2 {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"one-link", "info", "参加する回線が2本未満です。", "独立したインターネット回線を追加し、回線設定で参加させてください。"})
	} else if usable < 2 {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"waiting", "info", "複数回線のインターネット到達性を確認しています。", "回線が復旧すると、新規接続の割り当てに再び参加します。"})
	}
	if s.config.IPv6 == "auto" && !s.sched.V6CoversAll() {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"ipv6", "info", "回線ごとのIPv6対応が揃っていないため、IPv4を優先しています。", "IPv6専用の接続先が必要な場合は、設定でIPv6を「常に許可」に変更してください。"})
	}
	for _, skip := range s.skipped {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"skipped", "info", skip.Name + ": 対象外", skip.Reason})
	}
	if runtime.GOOS != "windows" && len(s.config.Rules) > 0 {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"app-rules", "warning", "アプリ別ルールはWindows版で利用できます。", "このOSでは共通プリセットを適用します。"})
	}
	if s.unresolved > 0 {
		st.Diagnoses = append(st.Diagnoses, Diagnosis{"unresolved", "info", fmt.Sprintf("アプリを識別できない通信が %d 件あります。", s.unresolved), "共有UDPポートやプロセス終了直後の通信には、共通プリセットを適用します。"})
	}
	for _, hit := range s.hits {
		st.RuleHits = append(st.RuleHits, hit)
	}
	sort.Slice(st.RuleHits, func(i, j int) bool { return st.RuleHits[i].Executable < st.RuleHits[j].Executable })
	return st
}

type Session struct {
	URL      string `json:"url"`
	Token    string `json:"token"`
	PID      int    `json:"pid"`
	ReadOnly bool   `json:"readOnly"`
}

func (s *Service) Handler(token string) http.Handler {
	mux := http.NewServeMux()
	respond := func(w http.ResponseWriter, value any) {
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		_ = json.NewEncoder(w).Encode(value)
	}
	fail := func(w http.ResponseWriter, err error) {
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		w.WriteHeader(http.StatusBadRequest)
		_ = json.NewEncoder(w).Encode(map[string]string{"error": err.Error()})
	}
	mux.HandleFunc("GET /api/status", func(w http.ResponseWriter, r *http.Request) { respond(w, s.Snapshot()) })
	mux.HandleFunc("GET /api/settings", func(w http.ResponseWriter, r *http.Request) { s.mu.Lock(); defer s.mu.Unlock(); respond(w, s.config) })
	mux.HandleFunc("PUT /api/settings", func(w http.ResponseWriter, r *http.Request) {
		var c Config
		d := json.NewDecoder(http.MaxBytesReader(w, r.Body, 1<<20))
		d.DisallowUnknownFields()
		if err := d.Decode(&c); err != nil {
			fail(w, err)
			return
		}
		if err := s.SaveConfig(c); err != nil {
			fail(w, err)
			return
		}
		respond(w, map[string]bool{"saved": true})
	})
	mux.HandleFunc("POST /api/merging", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			On bool `json:"on"`
		}
		if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 256)).Decode(&req); err != nil {
			fail(w, err)
			return
		}
		if err := s.SetMerging(req.On); err != nil {
			fail(w, err)
			return
		}
		respond(w, map[string]bool{"on": req.On})
	})
	mux.HandleFunc("GET /api/apps", func(w http.ResponseWriter, r *http.Request) { respond(w, s.owners.Owners()) })
	mux.HandleFunc("GET /api/calibration", func(w http.ResponseWriter, r *http.Request) { respond(w, s.CalibrationSnapshot()) })
	mux.HandleFunc("POST /api/calibration", func(w http.ResponseWriter, r *http.Request) {
		var request struct {
			Adapters []string `json:"adapters"`
		}
		if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 8192)).Decode(&request); err != nil {
			fail(w, err)
			return
		}
		if err := s.StartCalibration(request.Adapters); err != nil {
			fail(w, err)
			return
		}
		respond(w, s.CalibrationSnapshot())
	})
	mux.HandleFunc("POST /api/calibration/cancel", func(w http.ResponseWriter, r *http.Request) {
		s.mu.Lock()
		if s.calibrationCancel != nil {
			s.calibrationCancel()
		}
		s.mu.Unlock()
		respond(w, map[string]bool{"cancelled": true})
	})
	mux.HandleFunc("DELETE /api/rules", func(w http.ResponseWriter, r *http.Request) {
		if err := s.DeleteRule(r.URL.Query().Get("executable")); err != nil {
			fail(w, err)
			return
		}
		respond(w, map[string]bool{"deleted": true})
	})
	mux.HandleFunc("POST /api/balancing/reset", func(w http.ResponseWriter, r *http.Request) {
		s.sched.ResetLearning()
		respond(w, map[string]bool{"reset": true})
	})
	mux.HandleFunc("POST /api/diagnose", func(w http.ResponseWriter, r *http.Request) { respond(w, s.Diagnose(r.Context())) })
	mux.HandleFunc("GET /api/report", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/zip")
		w.Header().Set("Content-Disposition", "attachment; filename=net-merge-diagnostics.zip")
		s.WriteReport(w, r.URL.Query().Get("private") == "true")
	})
	mux.HandleFunc("POST /api/shutdown", func(w http.ResponseWriter, r *http.Request) {
		respond(w, map[string]bool{"stopping": true})
		select {
		case s.shutdown <- struct{}{}:
		default:
		}
	})
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-store")
		w.Header().Set("X-Content-Type-Options", "nosniff")
		expected := "Bearer " + token
		if subtle.ConstantTimeCompare([]byte(r.Header.Get("Authorization")), []byte(expected)) != 1 || r.Header.Get("Origin") != "" {
			http.Error(w, "unauthorized", http.StatusUnauthorized)
			return
		}
		mux.ServeHTTP(w, r)
	})
}
func (s *Service) Serve(ctx context.Context) error {
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		return err
	}
	var secret [32]byte
	if _, err = rand.Read(secret[:]); err != nil {
		listener.Close()
		return err
	}
	session := Session{"http://" + listener.Addr().String(), hex.EncodeToString(secret[:]), os.Getpid(), s.readOnly}
	if err = writeJSON(filepath.Join(s.dir, "desktop-session.json"), session); err != nil {
		listener.Close()
		return err
	}
	defer os.Remove(filepath.Join(s.dir, "desktop-session.json"))
	server := &http.Server{Handler: s.Handler(session.Token), ReadHeaderTimeout: 3 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 30 * time.Second, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 8192}
	done := make(chan error, 1)
	go func() { done <- server.Serve(listener) }()
	select {
	case <-ctx.Done():
	case <-s.shutdown:
	case err = <-done:
	}
	shutdownCtx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	_ = server.Shutdown(shutdownCtx)
	if errors.Is(err, http.ErrServerClosed) {
		return nil
	}
	return err
}

func (s *Service) WriteReport(w io.Writer, private bool) {
	st := s.Snapshot()
	s.mu.Lock()
	cfg := s.config
	s.mu.Unlock()
	if !private {
		st.LastError = ""
		for i := range st.Links {
			st.Links[i].IP = "[redacted]"
			st.Links[i].IP6 = "[redacted]"
		}
		cfg.Rules = append([]AppRule{}, cfg.Rules...)
		for i := range cfg.Rules {
			cfg.Rules[i].Executable = filepath.Base(cfg.Rules[i].Executable)
		}
		for i := range st.RuleHits {
			st.RuleHits[i].Executable = filepath.Base(st.RuleHits[i].Executable)
		}
	}
	z := zip.NewWriter(w)
	defer z.Close()
	for _, entry := range []struct {
		name  string
		value any
	}{{"status.json", st}, {"settings.json", cfg}, {"system.json", map[string]any{"os": runtime.GOOS, "arch": runtime.GOARCH, "go": runtime.Version(), "version": s.version, "generated": time.Now(), "privateDetails": private}}} {
		f, err := z.Create(entry.name)
		if err == nil {
			_ = json.NewEncoder(f).Encode(entry.value)
		}
	}
	f, err := z.Create("README.txt")
	if err == nil {
		fmt.Fprintln(f, "net-merge diagnostic report\nSpeeds and usage are adapter totals; quotas stop new relayed flows only.\nApp rules apply to new TCP/UDP flows observed by the TUN.\nUnresolved process owners use the default preset.\nIP addresses and executable directories are removed unless private details were requested.")
	}
	if private {
		if data, err := os.ReadFile(filepath.Join(s.dir, "desktop-engine.log")); err == nil {
			if len(data) > 128<<10 {
				data = data[len(data)-(128<<10):]
			}
			if f, err := z.Create("engine.log"); err == nil {
				_, _ = f.Write(data)
			}
		}
	} else {
		if f, err := z.Create("events.json"); err == nil {
			_ = json.NewEncoder(f).Encode(st.Notices)
		}
	}
}
