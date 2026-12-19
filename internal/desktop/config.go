// Package desktop implements the independently running desktop control service.
package desktop

import (
	"encoding/json"
	"errors"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"strings"
	"time"
)

type AdapterConfig struct {
	Mode          string  `json:"mode"`
	Metered       bool    `json:"metered"`
	LimitMbps     float64 `json:"limitMbps"`
	DownloadMbps  float64 `json:"downloadMbps"`
	UploadMbps    float64 `json:"uploadMbps"`
	MonthlyGB     float64 `json:"monthlyGB"`
	ResetDay      int     `json:"resetDay"`
	NotifyPercent int     `json:"notifyPercent"`
}
type AppRule struct {
	Executable string `json:"executable"`
	Mode       string `json:"mode"`
	Adapter    string `json:"adapter"`
	Fallback   bool   `json:"fallback"`
	Enabled    bool   `json:"enabled"`
}
type Config struct {
	CalibrationPrompted bool                     `json:"calibrationPrompted"`
	Schema              int                      `json:"schema"`
	Preset              string                   `json:"preset"`
	IPv6                string                   `json:"ipv6"`
	Adapters            map[string]AdapterConfig `json:"adapters"`
	Rules               []AppRule                `json:"rules"`
}

func DefaultConfig() Config {
	return Config{Schema: 1, Preset: "speed", IPv6: "auto", Adapters: map[string]AdapterConfig{}, Rules: []AppRule{}}
}
func DefaultAdapter() AdapterConfig {
	return AdapterConfig{Mode: "primary", ResetDay: 1, NotifyPercent: 80}
}
func (c Config) Adapter(name string) AdapterConfig {
	if a, ok := c.Adapters[name]; ok {
		return a
	}
	return DefaultAdapter()
}
func (c *Config) Validate() error {
	if c.Schema != 1 {
		return errors.New("unsupported settings version")
	}
	if c.Preset != "speed" && c.Preset != "latency" && c.Preset != "save-data" {
		return errors.New("unknown preset")
	}
	if c.IPv6 != "auto" && c.IPv6 != "on" && c.IPv6 != "off" {
		return errors.New("invalid IPv6 mode")
	}
	if len(c.Adapters) > 256 || len(c.Rules) > 256 {
		return errors.New("too many adapters or rules (maximum 256)")
	}
	if c.Adapters == nil {
		c.Adapters = map[string]AdapterConfig{}
	}
	if c.Rules == nil {
		c.Rules = []AppRule{}
	}
	for name, a := range c.Adapters {
		if strings.TrimSpace(name) == "" || len(name) > 512 {
			return errors.New("invalid adapter name")
		}
		if a.Mode != "primary" && a.Mode != "backup" && a.Mode != "excluded" {
			return fmt.Errorf("%s: invalid participation mode", name)
		}
		if math.IsNaN(a.LimitMbps) || math.IsInf(a.LimitMbps, 0) || a.LimitMbps < 0 || a.LimitMbps > 1e6 {
			return fmt.Errorf("%s: invalid speed limit", name)
		}
		if math.IsNaN(a.MonthlyGB) || math.IsInf(a.MonthlyGB, 0) || a.MonthlyGB < 0 || a.MonthlyGB > 1e6 {
			return fmt.Errorf("%s: invalid quota", name)
		}
		for _, speed := range []float64{a.DownloadMbps, a.UploadMbps} {
			if math.IsNaN(speed) || math.IsInf(speed, 0) || speed < 0 || speed > 1e6 {
				return fmt.Errorf("%s: invalid reference bandwidth", name)
			}
		}
		if a.ResetDay < 1 || a.ResetDay > 28 || a.NotifyPercent < 1 || a.NotifyPercent > 100 {
			return fmt.Errorf("%s: invalid billing day or notification threshold", name)
		}
	}
	seen := map[string]bool{}
	for _, r := range c.Rules {
		key := strings.ToLower(strings.TrimSpace(r.Executable))
		if key == "" || len(key) > 32767 || strings.ContainsAny(key, "\x00\r\n*?") {
			return errors.New("specify an executable filename or absolute path")
		}
		if seen[key] {
			return fmt.Errorf("duplicate application rule: %s", r.Executable)
		}
		seen[key] = true
		if r.Mode != "auto" && r.Mode != "pin" && r.Mode != "latency" && r.Mode != "save-data" {
			return errors.New("invalid application routing mode")
		}
		if r.Mode == "pin" && strings.TrimSpace(r.Adapter) == "" {
			return errors.New("a pinned rule needs an adapter")
		}
	}
	return nil
}

func writeJSON(path string, value any) error {
	data, err := json.MarshalIndent(value, "", "  ")
	if err != nil {
		return err
	}
	f, err := os.CreateTemp(filepath.Dir(path), ".net-merge-*.tmp")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	if err = f.Chmod(0600); err == nil {
		_, err = f.Write(data)
	}
	if err == nil {
		err = f.Sync()
	}
	closeErr := f.Close()
	if err == nil {
		err = closeErr
	}
	if err != nil {
		return err
	}
	return os.Rename(f.Name(), path)
}

func readJSON(path string, value any) error {
	b, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	return json.Unmarshal(b, value)
}

func billingPeriod(now time.Time, reset int) string {
	if reset < 1 || reset > 28 {
		reset = 1
	}
	start := time.Date(now.Year(), now.Month(), reset, 0, 0, 0, 0, now.Location())
	if now.Before(start) {
		start = start.AddDate(0, -1, 0)
	}
	return start.Format("2006-01-02")
}

type Usage struct {
	Period          string `json:"period"`
	Bytes           uint64 `json:"bytes"`
	LastIn, LastOut uint64
	Index           int
	Primed          bool
}

func (u *Usage) Observe(stIn, stOut uint64, index int, period string) {
	if u.Period != period {
		u.Period = period
		u.Bytes = 0
	}
	if u.Primed && u.Index == index {
		if stIn >= u.LastIn {
			u.Bytes += stIn - u.LastIn
		}
		if stOut >= u.LastOut {
			u.Bytes += stOut - u.LastOut
		}
	}
	u.LastIn, u.LastOut, u.Index, u.Primed = stIn, stOut, index, true
}
