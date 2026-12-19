package main

import (
	"net-merge/internal/engine"
	"strings"
	"testing"
)

func TestAllocation(t *testing.T) {
	a, b := &Link{Policy: Policy{ID: 1, Weight: 1, Priority: 1}}, &Link{Policy: Policy{ID: 2, Weight: 3, Priority: 1}}
	a.Health[0].Live = true
	b.Health[0].Live = true
	a.Paths[0].Index = 2
	b.Paths[0].Index = 3
	top := Topology{Links: []*Link{a, b}, Default: 2}
	c := Config{Manual: true, Failover: true}
	if x := shares(c, top, false); x[0] != 256 || x[1] != 768 {
		t.Fatal(x)
	}
	c.Manual = false
	a.Score = engine.KernelScore{Weight: 10, Game: 1}
	b.Score = engine.KernelScore{Weight: 1, Game: 2}
	if x := shares(c, top, false); x[0] <= x[1] || x[0]+x[1] != 1024 {
		t.Fatal(x)
	}
	if x := shares(c, top, true); x[1] != 1024 {
		t.Fatal(x)
	}
	a.Priority = 2
	if x := shares(c, top, false); x[1] != 1024 {
		t.Fatal(x)
	}
	b.Health[0].Live = false
	c.Failover = false
	if x := shares(c, top, false); x[0]+x[1] != 0 {
		t.Fatal("backup used while failover disabled", x)
	}
	c.Failover = true
	if x := shares(c, top, false); x[0] != 1024 {
		t.Fatal(x)
	}
	c.Pause = true
	if x := shares(c, top, false); x[0] != 0 {
		t.Fatal(x)
	}
	top.Default = 3
	if x := shares(c, top, false); x[0] != 1024 {
		t.Fatal(x)
	}
	if strings.Contains(choices(c, top), "flush table") {
		t.Fatal("weight change discarded state")
	}
}
func TestPolicyInput(t *testing.T) {
	v := map[string]options{"main": {".type": "global"}, "a": {".type": "uplink", "network": "wan", "slot": "1"}}
	if _, e := parseConfig(v); e != nil {
		t.Fatal(e)
	}
	v["b"] = options{".type": "uplink", "network": "wan2", "slot": "1"}
	if _, e := parseConfig(v); e == nil {
		t.Fatal("duplicate ID")
	}
	v["b"]["slot"] = "2"
	for _, n := range []string{"lan", "eth0;", "bad\n", "a b"} {
		v["b"]["network"] = n
		if _, e := parseConfig(v); e == nil {
			t.Fatal(n)
		}
	}
}
func TestPreserveForeignRule(t *testing.T) {
	r := rule(families[0], 1, false)
	if !ours(*r) {
		t.Fatal("owned rule not detected")
	}
	r.Protocol = 0
	if ours(*r) {
		t.Fatal("foreign rule")
	}
}
