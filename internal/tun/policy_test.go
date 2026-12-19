package tun

import (
	"context"
	M "github.com/xjasonlyu/tun2socks/v2/metadata"
	"net"
	"net-merge/internal/engine"
	"net-merge/internal/nics"
	"net/netip"
	"testing"
	"time"
)

func TestTunUsesApplicationRouteForTCPAndUDP(t *testing.T) {
	scheduler := engine.NewScheduler([]nics.Nic{{Name: "A", IP: net.ParseIP("127.0.0.1"), Weight: 1}, {Name: "B", IP: net.ParseIP("127.0.0.2"), Weight: 1}})
	bal := engine.NewBalancer(scheduler)
	var flows []engine.Flow
	bal.RouteFor = func(f engine.Flow) engine.Route { flows = append(flows, f); return engine.Route{Adapter: "B"} }
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	metadata := &M.Metadata{SrcIP: netip.MustParseAddr("127.0.0.1"), SrcPort: 12345, DstIP: netip.MustParseAddr("127.0.0.1"), DstPort: uint16(listener.Addr().(*net.TCPAddr).Port)}
	proxy := tunProxy{bal}
	tcp, err := proxy.DialContext(context.Background(), metadata)
	if err != nil {
		t.Fatal(err)
	}
	defer tcp.Close()
	if tcp.LocalAddr().(*net.TCPAddr).IP.String() != "127.0.0.2" {
		t.Fatal("TUN ignored TCP rule")
	}
	metadata.DstPort = 443
	udp, err := proxy.DialUDP(metadata)
	if err != nil {
		t.Fatal(err)
	}
	defer udp.Close()
	if udp.LocalAddr().(*net.UDPAddr).IP.String() != "127.0.0.2" {
		t.Fatal("TUN ignored UDP rule")
	}
	if len(flows) != 2 || flows[0].Protocol != "tcp" || flows[1].Protocol != "udp" || flows[0].Source.Port() != 12345 {
		t.Fatal("lost originating flow metadata", flows)
	}
}

type deadlinePacket struct {
	net.PacketConn
	deadline time.Time
}

func (p *deadlinePacket) SetReadDeadline(d time.Time) error { p.deadline = d; return nil }
func TestDNSDeadlineIsShortButPreservesEarlierTimeout(t *testing.T) {
	raw := &deadlinePacket{}
	dns := &dnsPacketConn{raw}
	now := time.Now()
	dns.SetReadDeadline(now.Add(30 * time.Second))
	if raw.deadline.After(now.Add(6*time.Second)) || raw.deadline.Before(now.Add(4*time.Second)) {
		t.Fatal("DNS retained long-lived session buffers")
	}
	earlier := now.Add(time.Second)
	dns.SetReadDeadline(earlier)
	if raw.deadline != earlier {
		t.Fatal("overrode earlier deadline")
	}
	dns.SetReadDeadline(time.Time{})
	if !raw.deadline.IsZero() {
		t.Fatal("could not clear deadline")
	}
}
