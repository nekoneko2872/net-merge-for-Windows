package engine

import (
	"net-merge/internal/nics"
	"testing"
	"time"
)

func TestKernelDirectionAndLimits(t *testing.T) {
	s := NewScheduler([]nics.Nic{nic("fiber", "192.0.2.1", 1), nic("radio", "192.0.2.2", 1)})
	a := []KernelSample{{Name: "fiber", Live: true, Baseline: [2]float64{20e6, 1e6}, RTT: time.Millisecond * 30}, {Name: "radio", Live: true, Baseline: [2]float64{1e6, 20e6}, RTT: time.Millisecond * 10}}
	out := make([]KernelScore, 2)
	a[0].Rate[0] = 5e6
	s.KernelScores(time.Second, a, out)
	if out[0].Weight <= out[1].Weight || out[0].Game >= out[1].Game {
		t.Fatal(out)
	}
	a[0].Rate = [2]float64{0, 1e6}
	s.KernelScores(time.Second, a, out)
	if out[0].Weight >= out[1].Weight {
		t.Fatal(out)
	}
	a[1].Limit[1] = 200000
	s.KernelScores(time.Second, a, out)
	if out[1].Weight >= out[0].Weight || out[1].Capacity[1] != 20e6 {
		t.Fatal(out)
	}
	a[1].Live = false
	s.KernelScores(time.Second, a, out)
	if out[1].Weight != 0 {
		t.Fatal(out)
	}
}
func BenchmarkKernelScores(b *testing.B) {
	s := NewScheduler([]nics.Nic{nic("a", "192.0.2.1", 1), nic("b", "192.0.2.2", 1)})
	a := []KernelSample{{Name: "a", Live: true, Connections: 20000}, {Name: "b", Live: true, Connections: 12000}}
	out := make([]KernelScore, 2)
	b.ReportAllocs()
	for b.Loop() {
		s.KernelScores(time.Second, a, out)
	}
}
