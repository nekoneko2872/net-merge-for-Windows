package engine

import (
	"context"
	"net"
	"net/netip"
	"sync"
	"time"

	"net-merge/internal/nics"
)

// Internet reachability probes: a TCP connect to a well-known anycast IP, bound to the NIC.
var probeTargets = [2][]string{
	Fam4: {"1.1.1.1:443", "8.8.8.8:443"},
	Fam6: {"[2606:4700:4700::1111]:443", "[2001:4860:4860::8888]:443"},
}

const (
	probeHedgeDelay = 250 * time.Millisecond
	probeHintWindow = 8 * time.Second
	probeTimeout    = 2 * time.Second
	probeEveryUp    = 15 * time.Second
	probeEveryDown  = 4 * time.Second
)

func probe(sl *Slot, f Family) bool {
	up, _ := probeLatency(context.Background(), sl.Index, sl.addr.Load(), f)
	return up
}

// Slow or silent primary targets should not impose two sequential timeouts.
// The backup is normally idle: start it on a failure or after a short head start.
// A successful socket measures *its own* RTT, not time waiting for the hedge.
func probeLatency(ctx context.Context, idx int, addr *slotAddr, f Family) (bool, float64) {
	ip, network := addr.ip4, "tcp4"
	if f == Fam6 {
		ip, network = addr.ip6, "tcp6"
	}
	if ip == nil {
		return false, 0
	}
	d := net.Dialer{LocalAddr: &net.TCPAddr{IP: ip}, Control: nics.ForceEgress(idx, f == Fam6), Timeout: probeTimeout}
	return probeFirst(ctx, probeTargets[f], probeHedgeDelay, func(ctx context.Context, target string) (time.Duration, error) {
		start := time.Now()
		c, err := d.DialContext(ctx, network, target)
		if err != nil {
			return 0, err
		}
		elapsed := time.Since(start)
		c.Close()
		return elapsed, nil
	})
}

func probeFirst(ctx context.Context, targets []string, headStart time.Duration, dial func(context.Context, string) (time.Duration, error)) (bool, float64) {
	if len(targets) == 0 || ctx.Err() != nil {
		return false, 0
	}
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	type result struct {
		rtt time.Duration
		err error
	}
	// A canceled loser can always report and exit after the winner has returned.
	done := make(chan result, len(targets))
	started, pending := 0, 0
	start := func() {
		t := targets[started]
		started++
		pending++
		go func() { rtt, err := dial(ctx, t); done <- result{rtt, err} }()
	}
	start()
	timer := time.NewTimer(headStart)
	defer timer.Stop()
	for pending > 0 {
		var tick <-chan time.Time
		if started < len(targets) {
			tick = timer.C
		}
		select {
		case <-ctx.Done():
			return false, 0
		case r := <-done:
			pending--
			if r.err == nil {
				return true, float64(r.rtt) / float64(time.Millisecond)
			}
		case <-tick:
		}
		if started < len(targets) {
			start()
			timer.Reset(headStart)
		}
	}
	return false, 0
}

// Hints never change routing themselves. Only two different numeric peers on
// this address generation can advance the next independent reachability check.
// Hostnames are ignored: a DNS failure need not say anything about this NIC.
type probeHint struct {
	addr     *slotAddr
	first    netip.Addr
	expires  time.Time
	multiple bool
}

func (s *Scheduler) hintProbe(sl *Slot, f Family, addr *slotAddr, host string) {
	peer, err := netip.ParseAddr(host)
	if err != nil {
		return
	}
	peer = peer.Unmap()
	s.mu.Lock()
	defer s.mu.Unlock()
	if !sl.present || sl.addr.Load() != addr || sl.state[f] != stateUp || sl.probing[f].Load() {
		return
	}
	now := s.now()
	h := &sl.probeHints[f]
	if h.addr != addr || !now.Before(h.expires) {
		*h = probeHint{addr: addr, first: peer, expires: now.Add(probeHintWindow)}
	} else if h.first != peer {
		h.multiple = true
	}
}

type probeJob struct {
	sl   *Slot
	f    Family
	addr *slotAddr
}

// RunProbes checks every adapter's internet access per address family: new ones immediately,
// healthy ones occasionally, dead ones more often so they rejoin quickly. A tether with no data
// or a captive-portal Wi-Fi therefore never receives flows, and a recovered link is used again
// within seconds. Runs until stop is closed (nil = forever).
func (s *Scheduler) RunProbes(stop <-chan struct{}) {
	ctx, cancel := context.WithCancel(context.Background())
	var wg sync.WaitGroup
	defer func() { cancel(); wg.Wait() }()
	t := time.NewTicker(time.Second)
	defer t.Stop()
	for {
		select {
		case <-stop:
			return
		case <-t.C:
		}
		for _, j := range s.probeDue() {
			wg.Add(1)
			go func() {
				defer wg.Done()
				defer j.sl.probing[j.f].Store(false)
				up, rtt := probeLatency(ctx, j.sl.Index, j.addr, j.f)
				if ctx.Err() != nil {
					return
				}
				s.SetProbeResult(j.sl, j.f, j.addr, up, rtt)
			}()
		}
	}
}

// probeDue returns the (slot, family) pairs that need a probe now and marks them in flight.
func (s *Scheduler) probeDue() []probeJob {
	s.mu.Lock()
	defer s.mu.Unlock()
	now := s.now()
	var due []probeJob
	for _, sl := range s.slots {
		if !sl.present {
			continue
		}
		for _, f := range []Family{Fam4, Fam6} {
			if sl.ip(f) == nil || sl.probing[f].Load() {
				continue
			}
			every := probeEveryUp
			switch sl.state[f] {
			case stateUp:
				h := &sl.probeHints[f]
				if h.multiple && h.addr == sl.addr.Load() && now.Before(h.expires) {
					every = probeEveryDown
				}
			case stateUnknown:
				every = 0
			case stateDown:
				every = probeEveryDown
			}
			if now.Sub(sl.lastProbe[f]) >= every {
				sl.probeHints[f] = probeHint{}
				sl.lastProbe[f] = now
				sl.probing[f].Store(true)
				due = append(due, probeJob{sl, f, sl.addr.Load()})
			}
		}
	}
	return due
}
