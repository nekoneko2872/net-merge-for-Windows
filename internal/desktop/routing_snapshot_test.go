package desktop

import (
	"fmt"
	"net/netip"
	"path/filepath"
	"strings"
	"testing"
	"time"
	"unicode"

	"net-merge/internal/engine"
)

// Mirror the pre-index path/name matching semantics for comparison.
func referenceRule(rules []AppRule, owner string) *AppRule {
	for _, full := range []bool{true, false} {
		for i := range rules {
			r := &rules[i]
			if !r.Enabled || strings.ContainsAny(r.Executable, "/\\") != full {
				continue
			}
			target := owner
			if !full {
				target = filepath.Base(owner)
			}
			if strings.EqualFold(r.Executable, target) {
				return r
			}
		}
	}
	return nil
}

func testRules(n int) []AppRule {
	var rules []AppRule
	for i := 0; i < n; i++ {
		path := fmt.Sprintf("tool%03d.exe", i)
		if i%2 == 1 {
			path = filepath.Join("bin", path)
		}
		rules = append(rules, AppRule{Executable: path, Enabled: true})
	}
	return rules
}

func TestCompiledRulesMatchLegacy(t *testing.T) {
	for _, count := range []int{0, 2, 30} {
		rules := append(testRules(count),
			AppRule{Executable: "none.exe", Enabled: false}, AppRule{Executable: "s.exe", Enabled: true, Mode: "auto"},
			AppRule{Executable: "ſ.exe", Enabled: true, Mode: "latency"}, AppRule{Executable: filepath.Join("Games", "S.exe"), Enabled: true, Mode: "pin"},
			AppRule{Executable: "ς.EXE", Enabled: true, Mode: "save-data"})
		cfg := Config{Rules: rules}
		s := compileRouting(cfg)
		for _, path := range []string{"NO.exe", "none.exe", filepath.Join("Else", "Σ.exe"), filepath.Join("x", "ſ.exe"), filepath.Join("Games", "ſ.exe"), filepath.Join("bin", "TOOL011.exe")} {
			got, want := s.match(path), referenceRule(rules, path)
			if (got == nil) != (want == nil) || got != nil && *got != *want {
				t.Fatalf("count=%d path=%q got %v want %v", count, path, got, want)
			}
		}
	}
}

// Every member of every non-trivial simple-fold orbit must hash to the same key.
func TestRuleKeysPreserveAllSimpleFolds(t *testing.T) {
	for r := rune(0); r <= unicode.MaxRune; r++ {
		if next := unicode.SimpleFold(r); next != r && foldedRuleKey(string(r)) != foldedRuleKey(string(next)) {
			t.Fatalf("%U and %U differ", r, next)
		}
	}
}

func TestIndexedRouteForKnownOwner(t *testing.T) {
	f := engine.Flow{Protocol: "tcp", Source: netip.MustParseAddrPort("127.0.0.1:2000"), Destination: netip.MustParseAddrPort("127.0.0.1:3000")}
	path := filepath.Join("Bin", "GAME.exe")
	s := &Service{hits: map[string]RuleHit{}}
	s.owners.tcp.table = map[endpoint]uint32{{f.Protocol, f.Source, f.Destination}: 111}
	s.owners.tcp.at = time.Now().Add(time.Minute)
	s.owners.paths = map[uint32]cachedOwner{111: {Owner: Owner{111, path}, Until: time.Now().Add(time.Minute)}}
	cfg := DefaultConfig()
	cfg.Rules = append(testRules(100), AppRule{Executable: "game.exe", Enabled: true, Mode: "auto"}, AppRule{Executable: path, Enabled: true, Mode: "pin", Adapter: "B"})
	s.routing.Store(compileRouting(cfg))
	got := s.routeFor(f)
	if got.Adapter != "B" || got.Fallback || s.hits[path].Matches != 1 {
		t.Fatal(got, s.hits)
	}
	cfg.Rules = cfg.Rules[:len(cfg.Rules)-1]
	s.routing.Store(compileRouting(cfg))
	if got = s.routeFor(f); got.Adapter != "" || !got.Fallback || s.hits["game.exe"].Matches != 1 {
		t.Fatal(got, s.hits)
	}
}

var ruleResult *AppRule

func BenchmarkMixedAppRuleLookup(b *testing.B) {
	for _, n := range []int{2, 32, 256} {
		rules := testRules(n)
		keys := []string{rules[n-1].Executable, filepath.Join("Other", rules[n-2].Executable), filepath.Join("Other", "missing.exe")}
		s := compileRouting(Config{Rules: rules})
		b.Run(fmt.Sprintf("%d/linear", n), func(b *testing.B) {
			for i := 0; i < b.N; i++ {
				ruleResult = referenceRule(rules, keys[i%len(keys)])
			}
		})
		b.Run(fmt.Sprintf("%d/indexed", n), func(b *testing.B) {
			for i := 0; i < b.N; i++ {
				ruleResult = s.match(keys[i%len(keys)])
			}
		})
	}
}

func TestOwnerSnapshotSeesNewSocketsWithoutExpiry(t *testing.T) {
	f := engine.Flow{Protocol: "tcp", Source: netip.MustParseAddrPort("127.0.0.1:1234"), Destination: netip.MustParseAddrPort("127.0.0.1:5678")}
	key := endpoint{f.Protocol, f.Source, f.Destination}
	var s ownerSnapshot
	fullReads, familyReads := 0, 0
	full := func(protocol string) map[endpoint]uint32 {
		if protocol != f.Protocol {
			t.Fatalf("unnecessary %s refresh", protocol)
		}
		fullReads++
		return map[endpoint]uint32{}
	}
	family := func(flow engine.Flow) map[endpoint]uint32 {
		familyReads++
		if familyReads < 2 {
			return nil
		}
		return map[endpoint]uint32{key: 55}
	}
	now := time.Now()
	for _, want := range []uint32{0, 55, 55} {
		if got := s.lookup(now, f, full, family); got != want {
			t.Fatalf("got %d want %d", got, want)
		}
	}
	if fullReads != 1 || familyReads != 2 {
		t.Fatalf("unexpected full/miss refresh counts %d/%d", fullReads, familyReads)
	}
}
