package desktop

import (
	"context"
	"encoding/binary"
	"net"
	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net/netip"
	"os"
	"path/filepath"
	"testing"
)

func TestLiveWindowsSocketOwnerAndApplicationRouting(t *testing.T) {
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	client, err := net.Dial("tcp4", listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer client.Close()
	server, err := listener.Accept()
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	flow := engine.Flow{Protocol: "tcp", Source: client.LocalAddr().(*net.TCPAddr).AddrPort(), Destination: client.RemoteAddr().(*net.TCPAddr).AddrPort()}
	resolver := OwnerResolver{}
	owner := resolver.Resolve(flow)
	if owner.PID != uint32(os.Getpid()) || owner.Executable == "" {
		t.Fatalf("wrong TCP owner: %+v", owner)
	}
	udp, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer udp.Close()
	udpFlow := engine.Flow{Protocol: "udp", Source: udp.LocalAddr().(*net.UDPAddr).AddrPort(), Destination: netip.MustParseAddrPort("127.0.0.1:53")}
	if got := resolver.Resolve(udpFlow); got.PID != uint32(os.Getpid()) {
		t.Fatalf("wrong UDP owner: %+v", got)
	}
	s := &Service{hits: map[string]RuleHit{}}
	cfg := DefaultConfig()
	cfg.Rules = []AppRule{{Executable: filepath.Base(owner.Executable), Mode: "auto", Enabled: true}, {Executable: owner.Executable, Mode: "pin", Adapter: "B", Enabled: true}}
	s.routing.Store(compileRouting(cfg))
	route := s.routeFor(flow)
	if route.Adapter != "B" || route.Fallback {
		t.Fatal("full-path app rule was not applied", route)
	}
	sched := engine.NewScheduler([]nics.Nic{{Name: "A", IP: net.ParseIP("127.0.0.1"), Weight: 1}, {Name: "B", IP: net.ParseIP("127.0.0.2"), Weight: 1}})
	bal := engine.NewBalancer(sched)
	upstream, err := bal.DialPinned(engine.WithRoute(context.Background(), route), "127.0.0.1", listener.Addr().(*net.TCPAddr).Port)
	if err != nil {
		t.Fatal(err)
	}
	defer upstream.Close()
	if !upstream.LocalAddr().(*net.TCPAddr).IP.Equal(net.ParseIP("127.0.0.2")) {
		t.Fatal("application rule did not pin actual outbound socket")
	}
	s.dir = t.TempDir()
	s.config = cfg
	s.sched = sched
	s.bal = bal
	if err = s.DeleteRule(owner.Executable); err != nil {
		t.Fatal(err)
	}
	if got := s.routeFor(flow); got.Adapter != "" || !got.Fallback {
		t.Fatal("deleted rule remained active on a new routing decision", got)
	}
}
func TestWindowsOwnerIPv6LayoutAndAmbiguity(t *testing.T) {
	data := make([]byte, 4+56)
	binary.LittleEndian.PutUint32(data, 1)
	row := data[4:]
	local := netip.MustParseAddr("2001:db8::1").As16()
	remote := netip.MustParseAddr("2001:db8::2").As16()
	copy(row, local[:])
	binary.BigEndian.PutUint16(row[20:], 54321)
	copy(row[24:], remote[:])
	binary.BigEndian.PutUint16(row[44:], 443)
	binary.LittleEndian.PutUint32(row[52:], 1234)
	table := map[endpoint]uint32{}
	parseOwnerTable(table, data, "tcp", true)
	key := endpoint{"tcp", netip.MustParseAddrPort("[2001:db8::1]:54321"), netip.MustParseAddrPort("[2001:db8::2]:443")}
	if table[key] != 1234 {
		t.Fatal(table)
	}
	binary.LittleEndian.PutUint32(row[52:], 5678)
	parseOwnerTable(table, data, "tcp", true)
	if table[key] != 0 {
		t.Fatal("ambiguous owner was assigned arbitrarily")
	}
}
