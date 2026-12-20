package desktop

import (
	"net-merge/internal/engine"
	"net/netip"
	"sync"
	"time"
)

type endpoint struct {
	Protocol            string
	Source, Destination netip.AddrPort
}
type Owner struct {
	PID        uint32 `json:"pid"`
	Executable string `json:"executable"`
}
type OwnerResolver struct {
	listMu   sync.Mutex // UI enumerations share no cache with Resolve.
	mu       sync.Mutex
	tcp, udp ownerSnapshot
	paths    map[uint32]cachedOwner
}
type ownerSnapshot struct {
	at    time.Time
	table map[endpoint]uint32
}
type cachedOwner struct {
	Owner
	Until time.Time
}

func (o *OwnerResolver) Resolve(f engine.Flow) Owner {
	o.mu.Lock()
	defer o.mu.Unlock()
	now := time.Now()
	// TCP decisions do not need the UDP owner tables (or vice versa).
	// Keep both address families in each snapshot for IPv4-mapped endpoints.
	group := &o.tcp
	switch f.Protocol {
	case "udp":
		group = &o.udp
	case "tcp":
	default:
		return Owner{}
	}
	pid := group.lookup(now, f, readProtocolOwners, readFlowOwners)
	if pid == 0 {
		return Owner{}
	}
	if p, ok := o.paths[pid]; ok && now.Before(p.Until) {
		return p.Owner
	}
	if o.paths == nil || len(o.paths) > 1024 {
		o.paths = map[uint32]cachedOwner{}
	}
	owner := Owner{PID: pid, Executable: processPath(pid)}
	o.paths[pid] = cachedOwner{Owner: owner, Until: now.Add(2 * time.Second)}
	return owner
}

func (s *ownerSnapshot) lookup(now time.Time, f engine.Flow, refresh func(string) map[endpoint]uint32, refreshFamily func(engine.Flow) map[endpoint]uint32) uint32 {
	if now.Sub(s.at) > 100*time.Millisecond || s.table == nil {
		s.table = refresh(f.Protocol)
		s.at = now
	}
	if pid := ownerPID(s.table, f); pid != 0 {
		return pid
	}
	// No negative cache: a newly opened socket may already have appeared.
	for k, pid := range refreshFamily(f) {
		s.table[k] = pid
	}
	return ownerPID(s.table, f)
}

// Owners returns current socket-owning applications, deduplicated by executable.
func (o *OwnerResolver) Owners() []Owner {
	o.listMu.Lock()
	defer o.listMu.Unlock()
	seen := map[string]bool{}
	seenPID := map[uint32]bool{}
	result := []Owner{}
	for _, pid := range readOwners() {
		if pid == 0 || seenPID[pid] {
			continue
		}
		seenPID[pid] = true
		path := processPath(pid)
		if path == "" || seen[path] {
			continue
		}
		seen[path] = true
		result = append(result, Owner{pid, path})
		if len(result) >= 256 {
			break
		}
	}
	return result
}

func ownerPID(table map[endpoint]uint32, flow engine.Flow) uint32 {
	if flow.Protocol != "udp" {
		return table[endpoint{flow.Protocol, flow.Source, flow.Destination}]
	}
	if pid, exists := table[endpoint{Protocol: "udp", Source: flow.Source}]; exists {
		return pid
	}
	wildcard := netip.IPv4Unspecified()
	if flow.Source.Addr().Is6() {
		wildcard = netip.IPv6Unspecified()
	}
	return table[endpoint{Protocol: "udp", Source: netip.AddrPortFrom(wildcard, flow.Source.Port())}]
}
