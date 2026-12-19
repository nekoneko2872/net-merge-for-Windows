package desktop

import (
	"errors"
	"path/filepath"
	"strings"
)

// DeleteRule writes through immediately, without replacing unrelated settings
// from a stale editor snapshot. Existing sockets retain their established route.
func (s *Service) DeleteRule(executable string) error {
	if executable == "" {
		return errors.New("削除するアプリを指定してください。")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.config
	next.Rules = make([]AppRule, 0, len(s.config.Rules))
	for _, rule := range s.config.Rules {
		if !strings.EqualFold(rule.Executable, executable) {
			next.Rules = append(next.Rules, rule)
		}
	}
	if err := writeJSON(filepath.Join(s.dir, "desktop-settings.json"), next); err != nil {
		return err
	}
	s.config = next
	s.pruneRuleHitsLocked()
	s.applyLocked()
	return nil
}
func (s *Service) pruneRuleHitsLocked() {
	for key := range s.hits {
		found := false
		for _, rule := range s.config.Rules {
			if rule.Enabled && strings.EqualFold(rule.Executable, key) {
				found = true
				break
			}
		}
		if !found {
			delete(s.hits, key)
		}
	}
}
