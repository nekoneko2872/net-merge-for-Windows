package desktop

import (
	"path/filepath"
	"strings"
	"unicode"

	"net-merge/internal/engine"
)

type routingSnapshot struct {
	defaultRoute engine.Route
	full, base   ruleGroup
}

type ruleGroup struct {
	small []AppRule
	index map[string]*AppRule
}

func compileRouting(c Config) *routingSnapshot {
	s := &routingSnapshot{defaultRoute: engine.Route{Fallback: true, LowLatency: c.Preset == "latency", SaveData: c.Preset == "save-data"}}
	for _, rule := range c.Rules {
		if !rule.Enabled {
			continue
		}
		group := &s.base
		if strings.ContainsAny(rule.Executable, "/\\") {
			group = &s.full
		}
		group.small = append(group.small, rule)
	}
	s.full.build()
	s.base.build()
	return s
}

func (s *routingSnapshot) hasRules() bool {
	return len(s.full.small)+len(s.base.small) > 0
}

func (s *routingSnapshot) match(executable string) *AppRule {
	if r := s.full.match(executable); r != nil {
		return r
	}
	if len(s.base.small) == 0 {
		return nil
	}
	return s.base.match(filepath.Base(executable))
}

func (g *ruleGroup) build() {
	// For tiny lists a few EqualFold comparisons are cheaper than building a key.
	if len(g.small) <= 4 {
		return
	}
	g.index = make(map[string]*AppRule, len(g.small))
	for i := range g.small {
		r := &g.small[i]
		key := foldedRuleKey(r.Executable)
		if g.index[key] == nil {
			g.index[key] = r // first enabled match wins, as in the linear scan
		}
	}
}

func (g *ruleGroup) match(s string) *AppRule {
	if g.index != nil {
		return g.index[foldedRuleKey(s)]
	}
	for i := range g.small {
		if strings.EqualFold(s, g.small[i].Executable) {
			return &g.small[i]
		}
	}
	return nil
}

// EqualFold uses Unicode simple folding; plain ToLower would distinguish e.g.
// Greek final and ordinary sigma. Canonicalize each orbit, favoring lowercase
// ASCII so the common already-lowercase filename need not allocate a copy.
func foldedRuleKey(s string) string {
	return strings.Map(func(r rune) rune {
		if r > unicode.MaxASCII {
			minimum := r
			for k := unicode.SimpleFold(r); k != r; k = unicode.SimpleFold(k) {
				minimum = min(minimum, k)
			}
			r = minimum
		}
		if r >= 'A' && r <= 'Z' {
			return r + ('a' - 'A')
		}
		return r
	}, s)
}
