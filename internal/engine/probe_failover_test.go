package engine

import (
	"context"
	"net"
	"sync/atomic"
	"testing"
	"testing/synctest"
	"time"

	"net-merge/internal/nics"
)

func TestStaggeredReachability(t *testing.T) {
	// Virtual rather than wall-clock timings. A silent peer consumes its full
	// timeout. The same sockets dialed sequentially take 4s when both go silent.
	for _, tc := range []struct {
		name              string
		first, second     time.Duration
		firstUp, secondUp bool
		wantDelay         time.Duration
		wantDials         int32
		wantRTT           float64
	}{
		{"healthy", 17 * time.Millisecond, 0, true, false, 17 * time.Millisecond, 1, 17},
		{"refused-primary", time.Millisecond, 10 * time.Millisecond, false, true, 11 * time.Millisecond, 2, 10},
		{"silent-primary", probeTimeout, 10 * time.Millisecond, false, true, 260 * time.Millisecond, 2, 10},
		{"slow-primary-fast-backup-failure", 500 * time.Millisecond, 10 * time.Millisecond, true, false, 500 * time.Millisecond, 2, 500},
		{"both-silent", probeTimeout, probeTimeout, false, false, 2250 * time.Millisecond, 2, 0},
	} {
		t.Run(tc.name, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				start := time.Now()
				var dials, closed atomic.Int32
				up, rtt := probeFirst(t.Context(), []string{"a", "b"}, probeHedgeDelay, func(ctx context.Context, target string) (time.Duration, error) {
					dials.Add(1)
					defer closed.Add(1)
					d, ok := tc.first, tc.firstUp
					if target == "b" {
						d, ok = tc.second, tc.secondUp
					}
					select {
					case <-ctx.Done():
						return 0, ctx.Err()
					case <-time.After(d):
						if !ok {
							return 0, context.DeadlineExceeded
						}
						return d, nil
					}
				})
				if elapsed := time.Since(start); elapsed != tc.wantDelay || up != (tc.firstUp || tc.secondUp) || rtt != tc.wantRTT || dials.Load() != tc.wantDials {
					t.Fatalf("elapsed=%v up=%v rtt=%v dials=%v", elapsed, up, rtt, dials.Load())
				}
				synctest.Wait()
				if closed.Load() != tc.wantDials {
					t.Fatal("loser not canceled")
				}
			})
		})
	}
}

func TestStaggeredProbeStopsOnCancellation(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		ctx, cancel := context.WithTimeout(t.Context(), 10*time.Millisecond)
		defer cancel()
		var dials atomic.Int32
		up, _ := probeFirst(ctx, []string{"a", "b"}, probeHedgeDelay, func(ctx context.Context, _ string) (time.Duration, error) {
			dials.Add(1)
			<-ctx.Done()
			return 0, ctx.Err()
		})
		if up || dials.Load() != 1 {
			t.Fatal("stop must not launch a backup")
		}
	})
}

func TestProbeHintsNeedDistinctRecentPeersAndCannotChangeRouting(t *testing.T) {
	n := nic("A", "127.0.0.2", 1)
	n.IP6 = net.ParseIP("2001:db8::a")
	s := NewScheduler([]nics.Nic{n})
	sl := s.slots[0]
	addr := sl.addr.Load()
	clock := time.Unix(1000, 0)
	s.now = func() time.Time { return clock }
	sl.state = [2]linkState{stateUp, stateUp}
	sl.lastProbe = [2]time.Time{clock, clock}
	wantNone := func() {
		t.Helper()
		if jobs := s.probeDue(); len(jobs) != 0 {
			t.Fatalf("unexpected probe: %+v", jobs)
		}
	}
	s.hintProbe(sl, Fam4, addr, "192.0.2.1")
	s.hintProbe(sl, Fam4, addr, "::ffff:192.0.2.1")
	s.hintProbe(sl, Fam4, addr, "example.invalid")
	clock = clock.Add(probeEveryDown)
	wantNone()
	s.hintProbe(sl, Fam4, addr, "192.0.2.2")
	jobs := s.probeDue()
	if len(jobs) != 1 || jobs[0].f != Fam4 || sl.state[Fam4] != stateUp || sl.failed.Load() != 0 {
		t.Fatalf("bad early probe or premature down: %+v", jobs)
	}
	s.hintProbe(sl, Fam4, addr, "192.0.2.3")
	wantNone()
	sl.probing[Fam4].Store(false)
	s.hintProbe(sl, Fam4, addr, "192.0.2.4")
	wantNone()
	s.hintProbe(sl, Fam4, addr, "192.0.2.5")
	wantNone() // early checks are rate limited even after the worker returns
	clock = clock.Add(probeHintWindow)
	wantNone() // stale evidence, not yet time for the normal check
	n.IP = net.ParseIP("127.0.0.3")
	s.Update([]nics.Nic{n})
	s.SetProbeResult(sl, Fam4, sl.addr.Load(), true, 5)
	sl.lastProbe[Fam4] = clock
	s.hintProbe(sl, Fam4, addr, "192.0.2.6")
	s.hintProbe(sl, Fam4, addr, "192.0.2.7")
	clock = clock.Add(probeEveryDown)
	// V6 may be due for its regular check. Only examine the changed IPv4 path.
	for _, j := range s.probeDue() {
		if j.f == Fam4 {
			t.Fatal("old address hinted a new path")
		}
	}
}
